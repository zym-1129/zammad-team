// Standalone, opt-in cleanup. Never recursively deletes the common tools directory.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

internal static class ManagedCleanup
{
    internal const string ProductCode = "{5541DCDD-ACC5-51C9-B854-56D33173DF2B}";
    internal static string ReceiptPath { get { return Path.Combine(Program.Tools, "Installations", "team-ticket-tailscale.json"); } }

    internal static string Canonical(string path) { return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar); }
    internal static bool Inside(string path, string parent)
    {
        string child = Canonical(path), root = Canonical(parent);
        return child.Equals(root, StringComparison.OrdinalIgnoreCase) || child.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    internal static void VerifyTree(string path)
    {
        string full = Path.GetFullPath(path);
        if (Canonical(full).Equals(Canonical(Path.GetPathRoot(full)), StringComparison.OrdinalIgnoreCase)) throw new IOException("禁止清理磁盘根目录。");
        for (var ancestor = new DirectoryInfo(full); ancestor != null; ancestor = ancestor.Parent)
            if (ancestor.Exists && (ancestor.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("路径包含链接或联接，未执行清理：" + ancestor.FullName);
        if (!Directory.Exists(full)) return;
        foreach (string entry in Directory.EnumerateFileSystemEntries(full))
        {
            var attributes = File.GetAttributes(entry);
            if ((attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("目录内包含链接，未执行清理：" + entry);
            if ((attributes & FileAttributes.Directory) != 0) VerifyTree(entry);
        }
    }

    internal static bool MatchingProduct(string directory)
    {
        try
        {
            using (RegistryKey machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
            using (RegistryKey product = machine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\" + ProductCode))
            using (RegistryKey service = machine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\Tailscale"))
            {
                if (product == null || service == null || Convert.ToString(product.GetValue("DisplayName")) != "Tailscale") return false;
                string image = Convert.ToString(service.GetValue("ImagePath")).Trim().Trim('"');
                return Canonical(image).Equals(Canonical(Path.Combine(directory, "tailscaled.exe")), StringComparison.OrdinalIgnoreCase);
            }
        }
        catch (Exception error)
        {
            if (!(error is IOException || error is UnauthorizedAccessException || error is System.Security.SecurityException)) throw;
            return false;
        }
    }

    internal static void RecordTailscale(string directory)
    {
        if (!MatchingProduct(directory)) throw new IOException("安装完成，但无法核对 Tailscale 产品和路径；未登记自动卸载记录。");
        Directory.CreateDirectory(Path.GetDirectoryName(ReceiptPath));
        File.WriteAllText(ReceiptPath, Program.Json.Serialize(new Dictionary<string, object> {
            { "owner", "team-ticket" }, { "product_code", ProductCode }, { "directory", Canonical(directory) },
            { "version", TailscaleInstaller.Version }, { "package_sha256", TailscaleInstaller.Sha256 } }), Encoding.UTF8);
    }

    internal static string OwnedTailscale()
    {
        try
        {
            if (!File.Exists(ReceiptPath)) return "";
            var receipt = Program.Json.Deserialize<Dictionary<string, object>>(File.ReadAllText(ReceiptPath));
            if (Convert.ToString(receipt["owner"]) != "team-ticket" || Convert.ToString(receipt["product_code"]) != ProductCode ||
                Convert.ToString(receipt["package_sha256"]) != TailscaleInstaller.Sha256) return "";
            string directory = Convert.ToString(receipt["directory"]);
            return Path.IsPathRooted(directory) && MatchingProduct(directory) ? Canonical(directory) : "";
        }
        catch (Exception error)
        {
            if (!(error is IOException || error is ArgumentException || error is KeyNotFoundException || error is InvalidOperationException || error is UnauthorizedAccessException)) throw;
            return "";
        }
    }

    internal static string RuntimePath(string project)
    {
        var manifest = Program.Json.Deserialize<Dictionary<string, object>>(File.ReadAllText(Path.Combine(project, "runtime", "windows-x64.json")));
        string hash = Convert.ToString(manifest["sha256"]);
        if (!Regex.IsMatch(hash, "^[a-f0-9]{64}$")) throw new IOException("运行环境标识无效，未清理。");
        string runtime = Path.Combine(Program.Tools, "Runtimes", "windows-x64-" + hash.Substring(0, 20));
        if (Directory.Exists(runtime) && (!File.Exists(Path.Combine(runtime, ".ready")) || File.ReadAllText(Path.Combine(runtime, ".ready")).Trim() != hash))
            throw new IOException("运行环境缺少本项目的完整标记，未自动清理：" + runtime);
        return runtime;
    }

    internal static void ValidateProject(string project)
    {
        string full = Canonical(project);
        if (full.Equals(Canonical(Path.GetPathRoot(full)), StringComparison.OrdinalIgnoreCase) ||
            !File.Exists(Path.Combine(full, "manage.py")) || !File.Exists(Path.Combine(full, "desktop", "Launcher.cs")) ||
            !File.Exists(Path.Combine(full, "runtime", "windows-x64.json")) || !Directory.Exists(Path.Combine(full, "helpdesk")))
            throw new IOException("目标不是完整的小组工单仓库，未执行卸载。");
    }

    internal static Mutex AcquireStopLock(string runtime)
    {
        bool created;
        var mutex = new Mutex(true, @"Local\TeamTicket-" + Program.Hash(Encoding.UTF8.GetBytes(Program.Data.ToLowerInvariant())).Substring(0, 24), out created);
        if (!created) { mutex.Dispose(); throw new IOException("工单启动器仍然打开。先停止服务并关闭启动器，再重新点击卸载。"); }
        try
        {
            foreach (var process in Process.GetProcessesByName("python"))
            {
                using (process)
                {
                    try { if (Inside(process.MainModule.FileName, runtime)) throw new IOException("项目运行环境仍被服务使用。请先关闭自己的工单服务，不会自动结束其他进程。"); }
                    catch (System.ComponentModel.Win32Exception) { throw new IOException("无法确认 Python 服务是否已停止，请先关闭工单服务再卸载。"); }
                    catch (InvalidOperationException) { }
                }
            }
            return mutex;
        }
        catch { mutex.ReleaseMutex(); mutex.Dispose(); throw; }
    }

    internal static string OwnedShortcut(string project)
    {
        string link = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "小组工单.lnk");
        if (!File.Exists(link)) return "";
        object shell = null, shortcut = null;
        try
        {
            shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            shortcut = shell.GetType().InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { link });
            string target = Convert.ToString(shortcut.GetType().InvokeMember("TargetPath", BindingFlags.GetProperty, null, shortcut, null));
            return Path.IsPathRooted(target) && Canonical(target).Equals(Canonical(Path.Combine(project, "小组工单.exe")), StringComparison.OrdinalIgnoreCase) ? link : "";
        }
        finally
        {
            if (shortcut != null) System.Runtime.InteropServices.Marshal.ReleaseComObject(shortcut);
            if (shell != null) System.Runtime.InteropServices.Marshal.ReleaseComObject(shell);
        }
    }

    internal static void DeleteOwnedTree(string path, string allowed)
    {
        // Every caller passes an exact, independently computed whitelist target.
        if (!Canonical(path).Equals(Canonical(allowed), StringComparison.OrdinalIgnoreCase)) throw new IOException("清理路径不在允许范围。");
        VerifyTree(path);
        if (!Directory.Exists(path)) return;
        // Git object files can be read-only; normalize files only inside the verified tree.
        foreach (string file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(path, true);
    }

    internal static int RemoveTailscale(string directory)
    {
        if (OwnedTailscale() != Canonical(directory)) throw new IOException("Tailscale 安装记录或版本已变化，未自动卸载，请使用 Windows 已安装的应用处理。");
        string logs = Path.Combine(Program.Tools, "Logs", "Tailscale"); Directory.CreateDirectory(logs);
        string log = Path.Combine(logs, "uninstall-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".log");
        using (var process = Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "msiexec.exe"),
            "/x " + ProductCode + " /passive /norestart /L*v " + Program.Quote(log)) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden }))
        { process.WaitForExit(); return process.ExitCode; }
    }
}

internal static class UninstallProgram
{
    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            if (args.Length == 0)
            {
                string project = Path.GetDirectoryName(Application.ExecutablePath); ManagedCleanup.ValidateProject(project);
                string stage = Path.Combine(Path.GetTempPath(), "TeamTicket-Uninstall-" + Guid.NewGuid().ToString("N"));
                if (ManagedCleanup.Inside(stage, project)) throw new IOException("临时目录位于项目内，请更换 Windows 临时目录后再卸载。");
                Directory.CreateDirectory(stage);
                string runner = Path.Combine(stage, "卸载小组工单.exe"); File.Copy(Application.ExecutablePath, runner);
                Process.Start(new ProcessStartInfo(runner, "--from " + Program.Quote(project)) { UseShellExecute = true });
                return 0;
            }
            if (args.Length != 2 || args[0] != "--from") throw new IOException("请双击仓库根目录的卸载小组工单.exe。");
            string source = ManagedCleanup.Canonical(args[1]); ManagedCleanup.ValidateProject(source);
            Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new UninstallForm(source)); return 0;
        }
        catch (Exception error) { MessageBox.Show(error.Message, "未执行卸载"); return 1; }
    }
}

internal sealed class UninstallForm : Form
{
    private readonly string project, runtime, tailscale, shortcut;
    private CheckBox removeRuntime, removeDownload, removeTailscale, removeShortcut, removeData, removeSource;
    private TextBox preview, confirmation;
    private Button uninstall;
    private bool working;

    internal UninstallForm(string source)
    {
        project = source; runtime = ManagedCleanup.RuntimePath(source); tailscale = ManagedCleanup.OwnedTailscale(); shortcut = ManagedCleanup.OwnedShortcut(source);
        Text = "卸载小组工单"; Width = 760; Height = 735; MinimumSize = new Size(720, 600); AutoScroll = true;
        AutoScaleMode = AutoScaleMode.Dpi; Font = new Font("Microsoft YaHei UI", 10); StartPosition = FormStartPosition.CenterScreen;
        Controls.Add(new Label { Text = "卸载小组工单", Left = 25, Top = 20, Width = 640, Height = 40, Font = new Font(Font.FontFamily, 20, FontStyle.Bold) });
        Controls.Add(new Label { Text = "先关闭工单启动器与服务。默认保留数据及源码；不会清空整个工具目录。", Left = 25, Top = 72, Width = 670, Height = 35 });
        removeRuntime = Option("清理本项目的便携运行环境缓存", 112, Directory.Exists(runtime));
        removeDownload = Option("清理本版本 Tailscale 官方安装包缓存", 145, true);
        removeShortcut = Option("删除指向本仓库的桌面快捷方式", 178, shortcut.Length > 0);
        removeTailscale = Option(tailscale.Length > 0 ? "卸载本项目安装的 Tailscale（会断开私网，可能影响其他用途）" : "Tailscale 不在本项目可验证的安装记录中，将保留", 211, tailscale.Length > 0);
        removeTailscale.Enabled = tailscale.Length > 0;
        removeData = Option("另外删除当前 Data 的工单、账号、截图和本机设置（不可恢复）", 254, false);
        removeSource = Option("另外删除整个 clone 源码文件夹，包括本地未提交修改和 .git", 287, false);
        preview = new TextBox { Left = 25, Top = 330, Width = 675, Height = 180, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false };
        Controls.Add(preview);
        Controls.Add(new Label { Text = "勾选删除数据或源码时，核对路径并在下面输入 DELETE，再确认卸载。", Left = 25, Top = 523, Width = 675, Height = 30 });
        confirmation = new TextBox { Left = 25, Top = 558, Width = 300, AccessibleName = "删除确认文字" }; Controls.Add(confirmation);
        uninstall = new Button { Text = "确认卸载", Left = 25, Top = 610, Width = 155, Height = 40 }; Controls.Add(uninstall);
        var cancel = new Button { Text = "取消 / 关闭", Left = 195, Top = 610, Width = 155, Height = 40 }; Controls.Add(cancel);
        cancel.Click += delegate { if (!working) Close(); };
        uninstall.Click += async delegate { await Execute(); };
        foreach (var option in new[] { removeRuntime, removeDownload, removeShortcut, removeTailscale, removeData, removeSource }) option.CheckedChanged += delegate { UpdatePreview(); };
        FormClosing += delegate(object sender, FormClosingEventArgs e) { if (working) e.Cancel = true; };
        UpdatePreview();
    }

    private CheckBox Option(string text, int top, bool selected)
    {
        var item = new CheckBox { Text = text, Left = 25, Top = top, Width = 675, Height = 30, Checked = selected }; Controls.Add(item); return item;
    }

    private void UpdatePreview()
    {
        var lines = new List<string>();
        if (removeRuntime.Checked) lines.Add("运行环境：" + runtime);
        if (removeDownload.Checked) lines.Add("本版本安装包：" + PackagePath());
        if (removeShortcut.Checked && shortcut.Length > 0) lines.Add("快捷方式：" + shortcut);
        if (removeTailscale.Checked) lines.Add("由 Windows MSI 卸载：" + tailscale);
        lines.Add((removeData.Checked ? "删除业务数据：" : "保留业务数据：") + Program.Data);
        lines.Add((removeSource.Checked ? "删除源码目录：" : "保留源码目录：") + project);
        lines.Add("Tailscale 的云端账号、其他设备和系统 Python/Git/VS Code 不会删除。");
        preview.Text = String.Join(Environment.NewLine, lines.ToArray());
    }

    private string PackagePath() { return Path.Combine(Program.Tools, "Downloads", "Tailscale", "tailscale-setup-" + TailscaleInstaller.Version + "-amd64.msi"); }

    private async Task Execute()
    {
        if (working) return;
        if ((removeData.Checked || removeSource.Checked) && confirmation.Text.Trim() != "DELETE")
        { MessageBox.Show(this, "请核对预览中的路径并输入 DELETE。未执行清理。", "需要确认删除"); return; }
        if (MessageBox.Show(this, preview.Text + "\n\n确定执行以上卸载和清理吗？数据或源码删除不会进入回收站。", "确认卸载范围", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        bool runtimeSelected = removeRuntime.Checked, downloadSelected = removeDownload.Checked, shortcutSelected = removeShortcut.Checked,
            tailscaleSelected = removeTailscale.Checked, dataSelected = removeData.Checked, sourceSelected = removeSource.Checked;
        working = true; uninstall.Enabled = false;
        foreach (var option in new[] { removeRuntime, removeDownload, removeShortcut, removeTailscale, removeData, removeSource }) option.Enabled = false;
        try
        {
            string report = await Task.Run(delegate {
                ManagedCleanup.ValidateProject(project);
                using (var stopLock = ManagedCleanup.AcquireStopLock(runtime))
                {
                try
                {
                if (runtimeSelected) ManagedCleanup.VerifyTree(runtime);
                if (dataSelected)
                {
                    if (ManagedCleanup.Inside(project, Program.Data) || ManagedCleanup.Canonical(Program.Data) == ManagedCleanup.Canonical(Program.Tools)) throw new IOException("数据路径包含项目或工具根目录，拒绝清理。");
                    ManagedCleanup.VerifyTree(Program.Data);
                    if (Directory.Exists(Program.Data) && !File.Exists(Path.Combine(Program.Data, "db.sqlite3"))) throw new IOException("未发现工单数据库，无法确认数据目录归属，拒绝删除。");
                }
                if (sourceSelected)
                {
                    if (ManagedCleanup.Inside(Program.Tools, project)) throw new IOException("工具目录位于源码内，请先迁出再删除源码。");
                    if (!dataSelected && ManagedCleanup.Inside(Program.Data, project)) throw new IOException("业务数据位于源码内。请先备份迁出，或取消删除源码。");
                    ManagedCleanup.VerifyTree(project);
                }
                if (downloadSelected) ManagedCleanup.VerifyTree(Path.GetDirectoryName(PackagePath()));
                var done = new List<string>();
                if (tailscaleSelected)
                {
                    int exit = ManagedCleanup.RemoveTailscale(tailscale);
                    if (exit != 0 && exit != 3010 && exit != 1605) throw new IOException("Tailscale 卸载未完成（返回码 " + exit + "），其余文件尚未清理。查看 Logs/Tailscale 日志。");
                    if (File.Exists(ManagedCleanup.ReceiptPath)) File.Delete(ManagedCleanup.ReceiptPath);
                    done.Add(exit == 3010 ? "Tailscale 已卸载，需要本人稍后重启；没有自动重启。" : "Tailscale 已卸载。");
                }
                if (runtimeSelected) { ManagedCleanup.DeleteOwnedTree(runtime, ManagedCleanup.RuntimePath(project)); done.Add("已清理便携运行环境缓存。"); }
                if (downloadSelected)
                {
                    foreach (string file in new[] { PackagePath(), PackagePath() + ".download", PackagePath() + ".sha256" })
                        if (File.Exists(file)) File.Delete(file);
                    done.Add("已清理本版本安装包缓存。");
                }
                if (shortcutSelected && shortcut.Length > 0 && ManagedCleanup.OwnedShortcut(project) == shortcut) { File.Delete(shortcut); done.Add("已删除本仓库的快捷方式。"); }
                if (dataSelected) { ManagedCleanup.DeleteOwnedTree(Program.Data, Program.Data); done.Add("已按确认删除业务数据。"); }
                else done.Add("业务数据保留在：" + Program.Data);
                if (sourceSelected) { ManagedCleanup.DeleteOwnedTree(project, project); done.Add("已按确认删除源码目录。"); }
                else done.Add("源码已保留；以后运行启动器会重新释放运行环境。");
                done.Add("既有备份、安装/卸载日志和 Windows 临时辅助程序保留。没有删除 Tailscale 云端账号或其他设备，官方客户端可能保留系统登录状态。");
                return String.Join(Environment.NewLine, done.ToArray());
                }
                finally { stopLock.ReleaseMutex(); }
                }
            });
            preview.Text = report; uninstall.Text = "已完成"; confirmation.Enabled = false;
            MessageBox.Show(this, report, "卸载完成");
        }
        catch (Exception error)
        {
            // Earlier successful steps may remain applied; never report a partial cleanup as complete.
            preview.Text = "卸载未全部完成。已经成功的步骤不会回滚。\r\n" + error.Message;
            MessageBox.Show(this, preview.Text, "卸载未全部完成"); uninstall.Enabled = true;
            foreach (var option in new[] { removeRuntime, removeDownload, removeShortcut, removeData, removeSource }) option.Enabled = true;
            removeTailscale.Enabled = ManagedCleanup.OwnedTailscale().Length > 0;
        }
        finally { working = false; }
    }
}
