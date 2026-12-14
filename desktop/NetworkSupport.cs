// Integrates the installed official client; no Tailscale binaries or credentials are bundled.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Microsoft.Win32;

internal sealed class PrivateNetworkStatus
{
    internal string ClientPath = "", State = "NotInstalled", Address = "", Message = "";
    internal bool Connected { get { return State == "Running" && Address.Length > 0; } }
}

internal sealed class ConnectionResult
{
    internal bool Success;
    internal string Message;
}

internal static class NetworkSupport
{
    internal const string DownloadUrl = "https://tailscale.com/download/windows";
    internal const string AdminUrl = "https://login.tailscale.com/admin";

    internal static string FindClient()
    {
        var folders = new List<string> { Path.Combine(Program.Tools, "Tailscale"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Tailscale") };
        var settings = Program.LoadSettings();
        object saved;
        if (settings.TryGetValue("tailscale_install_dir", out saved) && Path.IsPathRooted(Convert.ToString(saved)))
            folders.Insert(0, Convert.ToString(saved));
        foreach (RegistryView view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using (RegistryKey machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
                using (RegistryKey uninstall = machine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"))
                {
                    if (uninstall == null) continue;
                    foreach (string name in uninstall.GetSubKeyNames())
                        using (RegistryKey key = uninstall.OpenSubKey(name))
                            if (key != null && Convert.ToString(key.GetValue("DisplayName")).Equals("Tailscale", StringComparison.OrdinalIgnoreCase))
                            {
                                string location = Convert.ToString(key.GetValue("InstallLocation"));
                                if (Path.IsPathRooted(location)) folders.Add(location);
                            }
                }
            }
            catch (System.Security.SecurityException) { }
            catch (UnauthorizedAccessException) { }
            catch (IOException) { }
        }
        foreach (string folder in folders)
        {
            string candidate = Path.Combine(folder, "tailscale.exe");
            if (File.Exists(candidate)) return candidate;
        }
        return "";
    }

    internal static PrivateNetworkStatus ReadStatus()
    {
        string client = FindClient();
        if (client.Length == 0) return new PrivateNetworkStatus { Message = "未安装 Tailscale。点击“官方安装入口”，安装后再检查。" };
        try
        {
            var info = new ProcessStartInfo(client, "status --json --peers=false") {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
                RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 };
            using (Process process = new Process { StartInfo = info })
            {
                process.Start();
                Task<string> output = process.StandardOutput.ReadToEndAsync();
                Task<string> errors = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(6000))
                {
                    process.Kill(); process.WaitForExit();
                    return new PrivateNetworkStatus { ClientPath = client, State = "Unavailable", Message = "客户端检查超时。请打开 Tailscale 检查服务，然后重新检查。" };
                }
                // CLI may return a nonzero code together with valid NeedsLogin JSON.
                return ParseStatus(output.GetAwaiter().GetResult(), client);
            }
        }
        catch (Exception error)
        {
            if (!(error is IOException || error is System.ComponentModel.Win32Exception || error is InvalidOperationException)) throw;
            return new PrivateNetworkStatus { ClientPath = client, State = "Unavailable", Message = "无法读取客户端状态。请打开 Tailscale 检查服务，再重试。" };
        }
    }

    internal static PrivateNetworkStatus ParseStatus(string json, string client)
    {
        var result = new PrivateNetworkStatus { ClientPath = client, State = "Unavailable" };
        try
        {
            var data = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json);
            object value;
            if (data != null && data.TryGetValue("BackendState", out value)) result.State = Convert.ToString(value);
            if (data != null && data.TryGetValue("TailscaleIPs", out value) && value is IEnumerable)
                foreach (object item in (IEnumerable)value)
                {
                    IPAddress ip;
                    if (IPAddress.TryParse(Convert.ToString(item), out ip) && ip.AddressFamily == AddressFamily.InterNetwork)
                    { result.Address = ip.ToString(); break; }
                }
        }
        catch (ArgumentException) { }
        catch (InvalidOperationException) { }
        if (result.Connected) result.Message = "已连接 Tailscale，私有网络地址：" + result.Address + "。可选择此地址作为主机。";
        else if (result.State == "NeedsLogin") result.Message = "已安装，尚未登录。打开 Tailscale，在托盘菜单点击 Log in，并本人完成网页登录。";
        else if (result.State == "NeedsMachineAuth") result.Message = "设备等待批准。请让小组网络管理员在管理后台批准这台设备。";
        else if (result.State == "Stopped") result.Message = "Tailscale 已断开。打开客户端，在托盘菜单点击 Connect，再重新检查。";
        else result.Message = "客户端未就绪或服务不可用。请打开 Tailscale 检查登录和连接，再点击检查。";
        return result;
    }

    internal static string AddressKind(string name, string description)
    {
        string text = (name + " " + description).ToLowerInvariant();
        if (text.Contains("tailscale")) return "Tailscale 私有网络";
        if (text.Contains("virtualbox")) return "VirtualBox 虚拟网卡，通常不能分享给队友";
        if (text.Contains("mihomo") || text.Contains("meta tunnel") || text.Contains("clash")) return "代理虚拟网卡，不是小组私有网络";
        if (text.Contains("vmware") || text.Contains("hyper-v") || text.Contains("vethernet")) return "虚拟网卡，请核对用途";
        return "局域网：" + name;
    }

    internal static bool TryAddress(string text, out Uri uri)
    {
        return Uri.TryCreate(text.Trim(), UriKind.Absolute, out uri) &&
            (uri.Scheme == "http" || uri.Scheme == "https") && uri.UserInfo.Length == 0 && uri.Host.Length > 0;
    }

    internal static ConnectionResult CheckConnection(Uri uri)
    {
        try
        {
            // Explicitly use a direct connection: system HTTP proxies must not handle private team addresses.
            Task<IPAddress[]> lookup = Dns.GetHostAddressesAsync(uri.DnsSafeHost);
            if (!lookup.Wait(3000)) return Failed("地址解析超时。检查网址、网络连接和 Tailscale 是否已连接。");
            var addresses = lookup.GetAwaiter().GetResult();
            bool reachable = false;
            foreach (IPAddress ip in addresses.OrderBy(ip => ip.AddressFamily == AddressFamily.InterNetwork ? 0 : 1).Take(2))
            {
                using (var tcp = new TcpClient(ip.AddressFamily))
                {
                    try
                    {
                        var pending = tcp.BeginConnect(ip, uri.Port, null, null);
                        using (pending.AsyncWaitHandle)
                        {
                            if (!pending.AsyncWaitHandle.WaitOne(2500)) continue;
                            tcp.EndConnect(pending); reachable = true; break;
                        }
                    }
                    catch (SocketException) { }
                }
            }
            if (!reachable) return Failed("主机端口无法连接。请确认主机仍开机且服务已启动、共享地址正确、双方已加入同一 Tailscale 网络或完成设备共享；再检查网络访问规则和主机防火墙。此检查不能单独确定是哪一项阻止了连接。");
            Uri login = new Uri(uri.GetLeftPart(UriPartial.Authority) + "/accounts/login/");
            var request = (HttpWebRequest)WebRequest.Create(login);
            request.Proxy = null; request.Timeout = 5000; request.ReadWriteTimeout = 5000;
            request.AllowAutoRedirect = false;
            using (var response = (HttpWebResponse)request.GetResponse())
            using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
            {
                var buffer = new char[32768];
                int count = reader.ReadBlock(buffer, 0, buffer.Length);
                string body = new string(buffer, 0, count);
                if (response.StatusCode != HttpStatusCode.OK || !body.Contains("小组工单") || !body.Contains("csrfmiddlewaretoken"))
                    return Failed("端口可以连接，但未识别到小组工单登录页。请核对网址是否来自主机的“复制共享地址”，不要使用其他软件的端口。");
            }
            return new ConnectionResult { Success = true, Message = "已连接到小组工单登录页，正在打开浏览器。" };
        }
        catch (Exception error)
        {
            if (!(error is WebException || error is SocketException || error is IOException || error is AggregateException)) throw;
            return Failed("未能访问工单登录页。检查地址和服务状态；若端口已通但网页失败，请让主机查看 Data 中的日志、允许主机地址配置及 HTTPS 证书。可点击“使用与共享说明”排查。");
        }
    }

    private static ConnectionResult Failed(string message) { return new ConnectionResult { Message = message }; }
}
