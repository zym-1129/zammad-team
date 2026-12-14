using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

internal sealed class UpdateInfo
{
    internal string Version, Commit;
    internal bool Newer { get { return new Version(Version) > new Version(UpdateSupport.CurrentVersion); } }
}

internal static class UpdateSupport
{
    internal const string CurrentVersion = "1.1.0";
    internal const string Repository = "zym-1129/zammad-team";

    private static Dictionary<string, object> ReadJson(string url)
    {
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        var request = (HttpWebRequest)WebRequest.Create(url); request.UserAgent = "TeamTicket-UpdateCheck/" + CurrentVersion;
        request.Timeout = request.ReadWriteTimeout = 7000; request.AllowAutoRedirect = false;
        using (var response = (HttpWebResponse)request.GetResponse())
        using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
        {
            var buffer = new char[131073]; int size = reader.ReadBlock(buffer, 0, buffer.Length);
            if (size == buffer.Length) throw new IOException("版本响应过大，未读取。");
            return new System.Web.Script.Serialization.JavaScriptSerializer().Deserialize<Dictionary<string, object>>(new string(buffer, 0, size));
        }
    }

    internal static UpdateInfo ParseVersion(Dictionary<string, object> manifest, string commit)
    {
        Version version;
        if (manifest == null || !manifest.ContainsKey("repository") || Convert.ToString(manifest["repository"]) != Repository ||
            !manifest.ContainsKey("branch") || Convert.ToString(manifest["branch"]) != "main" ||
            !manifest.ContainsKey("version") || !Version.TryParse(Convert.ToString(manifest["version"]), out version) ||
            !Regex.IsMatch(commit, "^[a-f0-9]{40}$")) throw new IOException("更新版本或仓库标识无效。");
        return new UpdateInfo { Version = version.ToString(), Commit = commit };
    }

    internal static UpdateInfo Check()
    {
        var commit = ReadJson("https://api.github.com/repos/" + Repository + "/commits/main");
        string sha = Convert.ToString(commit["sha"]);
        if (!Regex.IsMatch(sha, "^[a-f0-9]{40}$")) throw new IOException("GitHub 未返回有效提交版本。");
        return ParseVersion(ReadJson("https://raw.githubusercontent.com/" + Repository + "/" + sha + "/desktop/version.json"), sha);
    }

    internal static string FindGit()
    {
        var folders = new List<string> { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Git", "cmd") };
        folders.AddRange((Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator));
        foreach (string entry in folders)
        {
            string folder = entry.Trim().Trim('"');
            if (!Path.IsPathRooted(folder)) continue;
            string candidate = Path.Combine(folder, "git.exe"); if (File.Exists(candidate)) return candidate;
        }
        throw new IOException("自动更新需要 Git。请安装 Git 后重试；ZIP/单纯复制的目录请按更新说明下载新版完整仓库，保留外部 Data。");
    }

    internal static string Git(string git, string root, string arguments, int seconds)
    {
        var info = new ProcessStartInfo(git, "-C " + Program.Quote(root) + " " + arguments) { UseShellExecute = false,
            CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 };
        info.EnvironmentVariables["GIT_TERMINAL_PROMPT"] = "0";
        using (var process = Process.Start(info))
        {
            var output = process.StandardOutput.ReadToEndAsync(); var errors = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(seconds * 1000)) { process.Kill(); process.WaitForExit(); throw new IOException("Git 操作超时，请检查网络后重试；未使用强制重置。"); }
            string result = output.GetAwaiter().GetResult();
            if (process.ExitCode != 0) throw new IOException("Git 操作未完成：" + errors.GetAwaiter().GetResult().Trim());
            return result.Trim();
        }
    }

    internal static void Preflight(string root, string git)
    {
        ManagedCleanup.ValidateProject(root); ManagedCleanup.VerifyTree(root);
        if (!Directory.Exists(Path.Combine(root, ".git")) && !File.Exists(Path.Combine(root, ".git")))
            throw new IOException("自动替换适用于 Git clone 目录。ZIP/单纯复制的目录请按更新说明获取新版完整文件，保留外部 Data。");
        if (!ManagedCleanup.Canonical(Git(git, root, "rev-parse --show-toplevel", 8)).Equals(ManagedCleanup.Canonical(root), StringComparison.OrdinalIgnoreCase))
            throw new IOException("项目不是独立的 Git clone 目录，未自动替换文件。请使用更新说明中的手动方式。");
        string origin = Git(git, root, "config --get remote.origin.url", 8).TrimEnd('/');
        if (origin != "https://github.com/" + Repository + ".git" && origin != "https://github.com/" + Repository && origin != "git@github.com:" + Repository + ".git")
            throw new IOException("origin 不是小组仓库，未更新。");
        if (Git(git, root, "branch --show-current", 8) != "main") throw new IOException("自动更新仅用于 main。当前正在功能分支开发，请先保存工作并使用 Git 正常切回 main。");
        if (Git(git, root, "status --porcelain=v1 --untracked-files=all", 8).Length != 0)
            throw new IOException("仓库有未提交修改或未跟踪文件。请先提交、备份或妥善暂存，再更新；不会替你覆盖修改。");
    }

    private static void CopyTree(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (string file in Directory.EnumerateFiles(source)) File.Copy(file, Path.Combine(destination, Path.GetFileName(file)));
        foreach (string folder in Directory.EnumerateDirectories(source)) CopyTree(folder, Path.Combine(destination, Path.GetFileName(folder)));
    }

    internal static string Apply(string root, UpdateInfo update)
    {
        string git = FindGit(); Preflight(root, git);
        string runtime = ManagedCleanup.RuntimePath(root);
        using (var mutex = ManagedCleanup.AcquireStopLock(runtime))
        {
            try
            {
                string backup = Path.Combine(Program.Tools, "Backups", "Updates", DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N").Substring(0, 6));
                if (ManagedCleanup.Inside(backup, root) || ManagedCleanup.Inside(backup, Program.Data)) throw new IOException("备份位置与项目或数据路径重叠，未更新。");
                Directory.CreateDirectory(backup);
                File.WriteAllText(Path.Combine(backup, "before-update.json"), Program.Json.Serialize(new Dictionary<string, object> {
                    { "source", root }, { "before_commit", Git(git, root, "rev-parse HEAD", 8) }, { "target_commit", update.Commit }, { "data", Program.Data } }));
                if (Directory.Exists(Program.Data)) { ManagedCleanup.VerifyTree(Program.Data); CopyTree(Program.Data, Path.Combine(backup, "Data")); }
                Git(git, root, "fetch --no-tags origin main", 90);
                if (Git(git, root, "rev-parse FETCH_HEAD", 8) != update.Commit) throw new IOException("远端版本在检查后发生变化，请重新检查后再更新。备份保留在：" + backup);
                Preflight(root, git);
                Git(git, root, "merge --ff-only " + update.Commit, 45);
                if (Git(git, root, "rev-parse HEAD", 8) != update.Commit) throw new IOException("更新提交未能核对，请检查 Git 状态。备份位于：" + backup);
                return backup;
            }
            finally { mutex.ReleaseMutex(); }
        }
    }
}

internal static class UpdateProgram
{
    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            int parent;
            if (args.Length != 4 || !Int32.TryParse(args[1], out parent) || !Regex.IsMatch(args[2], "^[a-f0-9]{40}$")) throw new IOException("请使用小组工单启动器的更新按钮。");
            var update = UpdateSupport.ParseVersion(new Dictionary<string, object> { { "version", args[3] }, { "repository", UpdateSupport.Repository }, { "branch", "main" } }, args[2]);
            Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
            var progress = new Form { Text = "正在更新小组工单", Width = 600, Height = 190, StartPosition = FormStartPosition.CenterScreen };
            progress.Controls.Add(new Label { Text = "正在等待启动器关闭、备份数据并获取已确认版本。\n请保持网络连接，等待结果；不会强制重置本地修改。", Left = 25, Top = 30, Width = 540, Height = 100 });
            bool working = true;
            progress.FormClosing += delegate(object sender, FormClosingEventArgs e) { if (working) e.Cancel = true; };
            progress.Shown += async delegate {
                try
                {
                    string backup = await System.Threading.Tasks.Task.Run(delegate {
                        try { using (var process = Process.GetProcessById(parent)) if (!process.WaitForExit(30000)) throw new IOException("启动器尚未关闭，未更新文件。"); }
                        catch (ArgumentException) { }
                        return UpdateSupport.Apply(args[0], update);
                    });
                    MessageBox.Show(progress, "已更新到 " + update.Version + "。\n更新前的数据备份：\n" + backup, "更新完成");
                    Process.Start(new ProcessStartInfo(Path.Combine(args[0], "小组工单.exe")) { UseShellExecute = true });
                }
                catch (Exception error) { MessageBox.Show(progress, error.Message + "\n未进行强制重置，请检查 Git 状态及更新前备份。", "更新未完成"); }
                finally { working = false; progress.Close(); }
            };
            Application.Run(progress); return 0;
        }
        catch (Exception error) { MessageBox.Show(error.Message + "\n\n未进行强制重置。请检查 Git 状态与更新前备份，不要删除 Data。", "更新未完成"); return 1; }
    }
}
