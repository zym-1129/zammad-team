using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

internal static class TailscaleInstaller
{
    // Official artifact, checked against its .sha256 file on 2026-12-14.
    internal const string Version = "1.106.5";
    internal const string Url = "https://pkgs.tailscale.com/stable/tailscale-setup-1.106.5-amd64.msi";
    internal const string Sha256 = "d1ac89d55bbc069f17edc3b8f6cb5f22c279b91b39bec9b6c3bda0de9e9aeb9d";
    internal const long Size = 171614208;

    private static bool CorrectHash(string path)
    {
        if (!File.Exists(path) || new FileInfo(path).Length != Size) return false;
        using (var input = File.OpenRead(path))
        using (var sha = SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(input)).Replace("-", "").ToLowerInvariant() == Sha256;
    }

    internal static string Prepare(Action<string> progress, CancellationToken cancellation)
    {
        if (!Environment.Is64BitOperatingSystem || String.Equals(Environment.GetEnvironmentVariable("PROCESSOR_ARCHITECTURE"), "ARM64", StringComparison.OrdinalIgnoreCase) ||
            String.Equals(Environment.GetEnvironmentVariable("PROCESSOR_ARCHITEW6432"), "ARM64", StringComparison.OrdinalIgnoreCase))
            throw new IOException("此安装入口仅支持 Windows x64；其他架构请使用 Tailscale 官方下载页。");
        string folder = Path.Combine(Program.Tools, "Downloads", "Tailscale");
        Directory.CreateDirectory(folder);
        string package = Path.Combine(folder, "tailscale-setup-" + Version + "-amd64.msi");
        if (!CorrectHash(package))
        {
            if (File.Exists(package)) File.Move(package, package + ".invalid-" + Guid.NewGuid().ToString("N"));
            string partial = package + ".download";
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var request = (HttpWebRequest)WebRequest.Create(Url);
            request.Timeout = 30000; request.ReadWriteTimeout = 30000;
            var clock = Stopwatch.StartNew();
            using (cancellation.Register(request.Abort))
            {
                try
                {
                    using (var response = (HttpWebResponse)request.GetResponse())
                    using (var input = response.GetResponseStream())
                    using (var output = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        if (response.StatusCode != HttpStatusCode.OK || response.ContentLength != Size || response.ResponseUri.Host != "pkgs.tailscale.com")
                            throw new IOException("官方下载响应与固定版本不一致，未继续安装。请使用官方入口或联系维护者更新版本。");
                        var buffer = new byte[65536]; long total = 0; int previous = -1, read;
                        while ((read = input.Read(buffer, 0, buffer.Length)) != 0)
                        {
                            cancellation.ThrowIfCancellationRequested();
                            if (clock.Elapsed > TimeSpan.FromMinutes(15)) throw new IOException("下载超时，请检查网络后重试。");
                            total += read;
                            if (total > Size) throw new IOException("安装包大小异常，未继续安装。");
                            output.Write(buffer, 0, read);
                            int percent = (int)(total * 100 / Size);
                            if (percent != previous) { previous = percent; progress("正在从官方下载 Tailscale：" + percent + "%（约 164 MiB），可取消下载。"); }
                        }
                    }
                }
                catch (WebException)
                { cancellation.ThrowIfCancellationRequested(); throw new IOException("无法完整下载官方安装包。请检查网络或代理后重试，也可使用“官方安装说明”手动安装。"); }
            }
            cancellation.ThrowIfCancellationRequested();
            progress("正在校验安装包 SHA256…");
            if (!CorrectHash(partial)) throw new IOException("安装包 SHA256 不匹配，未继续安装。请重新下载。");
            File.Move(partial, package);
        }
        cancellation.ThrowIfCancellationRequested();
        progress("正在验证 Windows 数字签名及 Tailscale 发布者…");
        VerifySignature(package);
        cancellation.ThrowIfCancellationRequested();
        return package;
    }

    internal static void VerifySignature(string package)
    {
        // Use Windows' trust validation rather than merely extracting an unverified certificate.
        string powershell = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"WindowsPowerShell\v1.0\powershell.exe");
        const string script = "[Console]::OutputEncoding=New-Object System.Text.UTF8Encoding; $ErrorActionPreference='Stop'; $ProgressPreference='SilentlyContinue'; try { $s=Get-AuthenticodeSignature -LiteralPath $env:TEAM_TICKET_MSI; $publisher=''; if($s.SignerCertificate) {$publisher=$s.SignerCertificate.GetNameInfo([System.Security.Cryptography.X509Certificates.X509NameType]::SimpleName,$false)}; if($s.Status -eq 'Valid' -and $publisher -eq 'Tailscale Inc.') {exit 0}; Write-Output ('Status: '+$s.Status+'; publisher: '+$publisher); exit 1 } catch { Write-Output $_.Exception.Message; exit 1 }";
        var info = new ProcessStartInfo(powershell, "-NoProfile -NonInteractive -EncodedCommand " + Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script))) {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8, StandardErrorEncoding = System.Text.Encoding.UTF8 };
        info.EnvironmentVariables["TEAM_TICKET_MSI"] = package;
        // PowerShell 7 parents can pass incompatible modules into Windows PowerShell 5.1.
        // Restrict only this child process to its built-in Windows modules.
        info.EnvironmentVariables["PSModulePath"] = Path.Combine(Path.GetDirectoryName(powershell), "Modules");
        using (var process = Process.Start(info))
        {
            Task<string> output = process.StandardOutput.ReadToEndAsync();
            Task<string> errors = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(45000)) { process.Kill(); throw new IOException("数字签名验证超时。未启动安装，请检查网络或系统证书后重试。"); }
            if (process.ExitCode != 0) throw new IOException("无法确认安装包具有有效的 Tailscale Inc. 数字签名，未启动安装。\n" + output.GetAwaiter().GetResult().Trim());
        }
    }

    internal static int Install(string package, string directory)
    {
        // Validate immediately before elevation, including for reused cache files.
        if (!CorrectHash(package)) throw new IOException("安装包已发生变化，未启动安装。");
        VerifySignature(package);
        string logs = Path.Combine(Program.Tools, "Logs", "Tailscale"); Directory.CreateDirectory(logs);
        string log = Path.Combine(logs, "install-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".log");
        var info = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "msiexec.exe"),
            "/i " + Program.Quote(package) + " INSTALLDIR=" + Program.Quote(directory) + " /passive /norestart /L*v " + Program.Quote(log)) {
            UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
        using (var process = Process.Start(info)) { process.WaitForExit(); return process.ExitCode; }
    }
}
