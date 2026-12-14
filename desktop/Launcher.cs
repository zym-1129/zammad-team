// Build with the Windows .NET Framework C# compiler; no installed Python needed.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

internal static class Program
{
    internal static readonly string Root = AppDomain.CurrentDomain.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
    internal static readonly string Tools = Path.GetFullPath(Environment.GetEnvironmentVariable("TICKET_TOOLS_DIR") ??
        (Directory.Exists(@"D:\") ? @"D:\TicketSystemTools" : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "TicketSystemTools")));
    internal static readonly string Data = Path.GetFullPath(Environment.GetEnvironmentVariable("TICKET_DATA_DIR") ?? Path.Combine(Tools, "Data"));
    internal static readonly JavaScriptSerializer Json = new JavaScriptSerializer();

    [STAThread]
    private static int Main(string[] args)
    {
        if (!Environment.Is64BitOperatingSystem)
        {
            MessageBox.Show("内置环境需要 Windows 10/11 64 位。", "小组工单");
            return 1;
        }
        // This exercises the exact packaged runtime and worker without a browser.
        if (args.Length == 2 && args[0] == "--smoke-test") return Smoke(args[1]);
        bool created;
        using (Mutex mutex = new Mutex(true, @"Local\TeamTicket-" + Hash(Encoding.UTF8.GetBytes(Data.ToLowerInvariant())).Substring(0, 24), out created))
        {
            if (!created)
            {
                MessageBox.Show("此数据目录的启动器已打开，请回到原窗口操作。", "小组工单");
                return 0;
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new LauncherForm());
            mutex.ReleaseMutex();
        }
        return 0;
    }

    internal static string Hash(byte[] bytes)
    {
        using (SHA256 sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
    }

    internal static string Quote(string value)
    {
        var result = new StringBuilder("\"");
        int slashes = 0;
        foreach (char character in value)
        {
            if (character == '\\') { slashes++; continue; }
            if (character == '"') result.Append('\\', slashes * 2 + 1).Append('"');
            else result.Append('\\', slashes).Append(character);
            slashes = 0;
        }
        return result.Append('\\', slashes * 2).Append('"').ToString();
    }

    internal static void Log(string message)
    {
        Directory.CreateDirectory(Data);
        lock (Json) File.AppendAllText(Path.Combine(Data, "desktop-launcher.log"), DateTime.Now.ToString("s") + " " + message + Environment.NewLine, Encoding.UTF8);
    }

    internal static Dictionary<string, object> LoadSettings()
    {
        string local = Path.Combine(Data, "desktop-settings.json");
        string example = Path.Combine(Root, "desktop", "settings.example.json");
        try { return Json.Deserialize<Dictionary<string, object>>(File.ReadAllText(File.Exists(local) ? local : example)); }
        catch { return new Dictionary<string, object>(); }
    }

    internal static void SaveSettings(string host, int port, string remote)
    {
        Directory.CreateDirectory(Data);
        File.WriteAllText(Path.Combine(Data, "desktop-settings.json"), Json.Serialize(new Dictionary<string, object> {
            { "host", host }, { "port", port }, { "remote_url", remote } }), Encoding.UTF8);
    }

    internal static string PrepareRuntime(Action<string> progress)
    {
        string manifestPath = Path.Combine(Root, "runtime", "windows-x64.json");
        string bundle = Path.Combine(Root, "runtime", "windows-x64.zip");
        if (!File.Exists(manifestPath) || !File.Exists(bundle)) throw new IOException("缺少 runtime 环境文件，请完整获取仓库，不能只复制 exe。");
        var manifest = Json.Deserialize<Dictionary<string, object>>(File.ReadAllText(manifestPath));
        if (Hash(File.ReadAllBytes(Path.Combine(Root, "requirements.txt"))) != (string)manifest["requirements_sha256"])
            throw new IOException("源码依赖与内置环境版本不一致，请重新获取配套文件或按构建说明更新运行环境。");
        string expected = (string)manifest["sha256"];
        if (!Regex.IsMatch(expected, "^[a-f0-9]{64}$")) throw new IOException("运行环境校验信息不正确。");
        progress("正在检查内置运行环境…");
        if (Hash(File.ReadAllBytes(bundle)) != expected) throw new IOException("运行环境文件损坏，请重新获取完整仓库。");
        string cache = Path.Combine(Tools, "Runtimes", "windows-x64-" + expected.Substring(0, 20));
        using (Mutex extraction = new Mutex(false, @"Local\TeamTicketRuntime-" + expected.Substring(0, 24)))
        {
            try { if (!extraction.WaitOne(TimeSpan.FromMinutes(2))) throw new IOException("另一个程序正在准备运行环境，请稍后重试。"); }
            catch (AbandonedMutexException) { }
            try
            {
                if (!File.Exists(Path.Combine(cache, ".ready")) || !File.Exists(Path.Combine(cache, "python.exe")))
                {
                    progress("首次启动：正在释放独立运行环境…");
                    Directory.CreateDirectory(Path.GetDirectoryName(cache));
                    string staging = cache + "-extracting-" + Guid.NewGuid().ToString("N");
                    Directory.CreateDirectory(staging);
                    using (ZipArchive archive = ZipFile.OpenRead(bundle))
                    {
                        foreach (ZipArchiveEntry entry in archive.Entries)
                        {
                            string target = Path.GetFullPath(Path.Combine(staging, entry.FullName));
                            if (!target.StartsWith(staging + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new IOException("运行环境压缩包包含非法路径。");
                        }
                    }
                    ZipFile.ExtractToDirectory(bundle, staging);
                    File.WriteAllText(Path.Combine(staging, ".ready"), expected);
                    if (Directory.Exists(cache)) Directory.Move(cache, cache + "-incomplete-" + Guid.NewGuid().ToString("N"));
                    Directory.Move(staging, cache);
                }
            }
            finally { extraction.ReleaseMutex(); }
        }
        return Path.Combine(cache, "python.exe");
    }

    private static int Smoke(string output)
    {
        Service service = new Service();
        var result = new Dictionary<string, object>();
        try
        {
            service.Start("127.0.0.1", 0, delegate(string text) { });
            HttpWebRequest request = (HttpWebRequest)WebRequest.Create(service.Url + "/accounts/login/");
            request.Proxy = null; request.Timeout = 10000;
            using (var response = request.GetResponse()) result["http"] = (int)((HttpWebResponse)response).StatusCode;
            result["ready"] = service.Details;
            service.Stop();
            result["stopped"] = service.Process.HasExited;
            File.WriteAllText(output, Json.Serialize(result), Encoding.UTF8);
            return 0;
        }
        catch (Exception error)
        {
            service.Stop(); result["error"] = error.ToString();
            File.WriteAllText(output, Json.Serialize(result), Encoding.UTF8);
            return 1;
        }
    }
}

internal sealed class Service
{
    internal Process Process;
    internal Dictionary<string, object> Details;
    internal string Url { get { return Details == null ? "" : (string)Details["url"]; } }
    private readonly ManualResetEvent ready = new ManualResetEvent(false);
    private string failure;

    internal void Start(string host, int port, Action<string> progress)
    {
        string python = Program.PrepareRuntime(progress);
        Directory.CreateDirectory(Program.Data);
        progress("正在创建或更新数据库，准备初始账号…");
        ProcessStartInfo info = new ProcessStartInfo(python, "-B -X utf8 -u " + Program.Quote(Path.Combine(Program.Root, "desktop", "server.py")) +
            " --data-dir " + Program.Quote(Program.Data) + " --host " + host + " --port " + port);
        info.WorkingDirectory = Program.Root;
        info.UseShellExecute = false; info.CreateNoWindow = true;
        info.RedirectStandardInput = true; info.RedirectStandardOutput = true; info.RedirectStandardError = true;
        info.StandardOutputEncoding = Encoding.UTF8; info.StandardErrorEncoding = Encoding.UTF8;
        info.EnvironmentVariables["PYTHONUTF8"] = "1";
        Process = new Process(); Process.StartInfo = info; Process.EnableRaisingEvents = true;
        Process.OutputDataReceived += delegate(object sender, DataReceivedEventArgs args)
        {
            if (args.Data == null) return;
            Program.Log(args.Data);
            if (args.Data.StartsWith("READY:"))
            {
                try { Details = Program.Json.Deserialize<Dictionary<string, object>>(args.Data.Substring(6)); }
                catch (Exception error) { failure = error.Message; }
                ready.Set();
            }
            else if (args.Data.StartsWith("ERROR:")) { failure = args.Data.Substring(6); ready.Set(); }
        };
        Process.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs args) { if (args.Data != null) Program.Log(args.Data); };
        Process.Exited += delegate { ready.Set(); };
        Process.Start(); Process.BeginOutputReadLine(); Process.BeginErrorReadLine();
        if (!ready.WaitOne(TimeSpan.FromMinutes(2)) || Details == null)
        {
            Stop(); throw new IOException(failure ?? "服务未能启动，请查看数据目录中的 desktop.log 和 desktop-launcher.log。");
        }
    }

    internal void Stop()
    {
        if (Process == null) return;
        try
        {
            if (!Process.HasExited)
            {
                Process.StandardInput.WriteLine("stop"); Process.StandardInput.Flush();
                if (!Process.WaitForExit(15000)) { Process.Kill(); Process.WaitForExit(5000); Program.Log("Worker stop timed out; terminated this launcher's own worker."); }
                Process.WaitForExit();
            }
        }
        catch (InvalidOperationException) { }
        catch (IOException) { if (!Process.HasExited) { Process.Kill(); Process.WaitForExit(); } }
    }
}

internal sealed class HostAddress
{
    internal string Address, Name;
    public override string ToString() { return Name; }
}

internal sealed class LauncherForm : Form
{
    private Label status;
    private TextBox address, remote;
    private ComboBox host;
    private NumericUpDown port;
    private Button start, stop, open, copy;
    private Service service;
    private bool busy, allowClose;

    internal LauncherForm()
    {
        Text = "小组工单"; Width = 800; Height = 640; MinimumSize = new Size(760, 620);
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Microsoft YaHei UI", 10); BackColor = Color.FromArgb(243, 246, 250);
        AutoScaleMode = AutoScaleMode.Dpi;
        var title = new Label { Text = "小组工单", Font = new Font(Font.FontFamily, 22, FontStyle.Bold), Left = 28, Top = 22, Width = 710, Height = 45 };
        Controls.Add(title);
        Controls.Add(new Label { Text = "选择在这台电脑运行，或连接队友已经运行的同一套服务。", Left = 30, Top = 75, Width = 720, Height = 28 });
        var local = new GroupBox { Text = "这台电脑作为主机", Left = 25, Top = 115, Width = 730, Height = 260 };
        Controls.Add(local);
        local.Controls.Add(new Label { Text = "访问范围", Left = 18, Top = 34, Width = 85 });
        host = new ComboBox { Left = 108, Top = 30, Width = 420, DropDownStyle = ComboBoxStyle.DropDownList };
        host.Items.Add(new HostAddress { Address = "127.0.0.1", Name = "仅本机（127.0.0.1）" });
        var addresses = new HashSet<string>();
        foreach (NetworkInterface network in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (network.OperationalStatus != OperationalStatus.Up) continue;
            foreach (UnicastIPAddressInformation ip in network.GetIPProperties().UnicastAddresses)
                if (ip.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ip.Address) && addresses.Add(ip.Address.ToString()))
                    host.Items.Add(new HostAddress { Address = ip.Address.ToString(), Name = ip.Address + "  —  " + network.Name });
        }
        host.SelectedIndex = 0; local.Controls.Add(host);
        local.Controls.Add(new Label { Text = "端口", Left = 540, Top = 34, Width = 45 });
        port = new NumericUpDown { Left = 585, Top = 30, Width = 112, Minimum = 1024, Maximum = 65535, Value = 8000 };
        local.Controls.Add(port);
        status = new Label { Text = "尚未启动。首次点击启动时自动创建数据库和初始账号。", Left = 18, Top = 77, Width = 680, Height = 40 };
        local.Controls.Add(status);
        address = new TextBox { Left = 18, Top = 125, Width = 680, ReadOnly = true, Text = "启动成功后，这里会显示实际访问地址。" };
        local.Controls.Add(address);
        start = MakeButton(local, "启动本机服务", 18, 168, 145); start.Click += async delegate { await StartService(); };
        open = MakeButton(local, "打开系统", 175, 168, 120); open.Enabled = false; open.Click += delegate { Browse(service.Url); };
        copy = MakeButton(local, "复制共享地址", 307, 168, 120); copy.Enabled = false; copy.Click += delegate { Clipboard.SetText(service.Url); MessageBox.Show(this, new Uri(service.Url).IsLoopback ? "已复制本机地址。要让队友访问，请选择局域网或 Tailscale 地址，再应用地址并重启。" : "共享地址已复制。发给队友，并确认网络和防火墙允许连接。", "小组工单"); };
        stop = MakeButton(local, "停止服务", 439, 168, 120); stop.Enabled = false; stop.Click += async delegate { await StopService(); };
        local.Controls.Add(new Label { Text = "初始账号：admin / agent / user，初始密码均为 123456。已有数据和修改后的密码会保留。", Left = 18, Top = 217, Width = 680, Height = 30 });
        var client = new GroupBox { Text = "连接小组的同一套服务", Left = 25, Top = 390, Width = 730, Height = 100 };
        Controls.Add(client);
        remote = new TextBox { Left = 18, Top = 37, Width = 500 };
        client.Controls.Add(remote);
        var connect = MakeButton(client, "连接小组服务", 532, 33, 165);
        connect.Click += delegate
        {
            Uri uri;
            if (!Uri.TryCreate(remote.Text.Trim(), UriKind.Absolute, out uri) || (uri.Scheme != "http" && uri.Scheme != "https") || uri.UserInfo.Length != 0)
            { MessageBox.Show(this, "请填写主机给出的完整 http:// 或 https:// 地址。", "地址不正确"); return; }
            Program.SaveSettings(((HostAddress)host.SelectedItem).Address, (int)port.Value, uri.AbsoluteUri);
            Browse(uri.AbsoluteUri);
        };
        MakeButton(this, "数据文件夹", 28, 510, 140).Click += delegate { Directory.CreateDirectory(Program.Data); Shell(Program.Data); };
        MakeButton(this, "创建桌面快捷方式", 181, 510, 185).Click += delegate { CreateShortcut(); };
        MakeButton(this, "使用与共享说明", 379, 510, 165).Click += delegate { Shell(Path.Combine(Program.Root, "docs", "双击启动与共享使用.md")); };
        Controls.Add(new Label { Text = "关闭启动器会停止本次启动的服务，数据库与截图继续保留。主机关闭后，队友暂时无法访问。", Left = 28, Top = 560, Width = 725, Height = 35 });
        var settings = Program.LoadSettings();
        if (settings.ContainsKey("host"))
            foreach (HostAddress item in host.Items) if (item.Address == Convert.ToString(settings["host"])) { host.SelectedItem = item; break; }
        int savedPort;
        if (settings.ContainsKey("port") && Int32.TryParse(Convert.ToString(settings["port"]), out savedPort) && savedPort >= 1024 && savedPort <= 65535) port.Value = savedPort;
        if (settings.ContainsKey("remote_url")) remote.Text = Convert.ToString(settings["remote_url"]);
        var health = new System.Windows.Forms.Timer { Interval = 1000 };
        health.Tick += delegate {
            if (!busy && service != null && service.Process != null && service.Process.HasExited && open.Enabled)
            { open.Enabled = copy.Enabled = stop.Enabled = false; start.Text = "启动本机服务"; status.Text = "服务已退出，数据保留。可以重新启动，或查看数据文件夹中的日志。"; }
        };
        health.Start(); FormClosed += delegate { health.Dispose(); };
        FormClosing += async delegate(object sender, FormClosingEventArgs args)
        {
            if (allowClose) return;
            args.Cancel = true;
            if (busy) { MessageBox.Show(this, "正在准备或停止服务，请稍等完成后关闭。", "小组工单"); return; }
            await StopService(); allowClose = true; Close();
        };
    }

    private Button MakeButton(Control parent, string text, int left, int top, int width)
    {
        var button = new Button { Text = text, Left = left, Top = top, Width = width, Height = 38, FlatStyle = FlatStyle.System };
        parent.Controls.Add(button); return button;
    }

    private void Progress(string text)
    {
        if (!IsDisposed) BeginInvoke((Action)delegate { status.Text = text; });
    }

    private async Task StartService()
    {
        if (busy) return;
        busy = true; start.Enabled = host.Enabled = port.Enabled = open.Enabled = copy.Enabled = stop.Enabled = false;
        string selected = ((HostAddress)host.SelectedItem).Address; int selectedPort = (int)port.Value;
        try
        {
            if (service != null) await Task.Run(delegate { service.Stop(); });
            service = new Service();
            await Task.Run(delegate { service.Start(selected, selectedPort, Progress); });
            Program.SaveSettings(selected, selectedPort, remote.Text.Trim());
            address.Text = service.Url;
            status.Text = selected == "127.0.0.1" ? "仅本机运行。要共享：上方选局域网/Tailscale 地址，再点应用地址并重启。" : "正在共享运行。复制此地址给队友；所有连接者使用这台主机的同一数据库。";
            open.Enabled = copy.Enabled = stop.Enabled = true;
            start.Enabled = host.Enabled = port.Enabled = true; start.Text = "应用地址并重启";
            Browse(service.Url);
        }
        catch (Exception error)
        {
            status.Text = "启动失败：" + error.Message; start.Enabled = host.Enabled = port.Enabled = true;
            MessageBox.Show(this, error.Message, "启动失败");
        }
        finally { busy = false; }
    }

    private async Task StopService()
    {
        if (busy) return;
        busy = true; stop.Enabled = open.Enabled = copy.Enabled = false;
        status.Text = "正在停止服务，保留数据库和截图…";
        try { if (service != null) await Task.Run(delegate { service.Stop(); }); }
        finally { busy = false; start.Enabled = host.Enabled = port.Enabled = true; start.Text = "启动本机服务"; status.Text = "服务已停止，数据已保留。"; }
    }

    private void Browse(string url) { Shell(url); }
    private void Shell(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
        catch (Exception error) { MessageBox.Show(this, "无法自动打开，请手动打开：\n" + target + "\n" + error.Message, "小组工单"); }
    }

    private void CreateShortcut()
    {
        try
        {
            string link = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "小组工单.lnk");
            if (File.Exists(link)) { MessageBox.Show(this, "桌面已有同名快捷方式。移动仓库后请删除旧快捷方式再创建。", "小组工单"); return; }
            object shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            object shortcut = shell.GetType().InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { link });
            Type type = shortcut.GetType();
            type.InvokeMember("TargetPath", BindingFlags.SetProperty, null, shortcut, new object[] { Path.Combine(Program.Root, "小组工单.exe") });
            type.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, shortcut, new object[] { Program.Root });
            type.InvokeMember("Description", BindingFlags.SetProperty, null, shortcut, new object[] { "启动本机工单服务或连接小组服务" });
            type.InvokeMember("Save", BindingFlags.InvokeMethod, null, shortcut, null);
            MessageBox.Show(this, "已创建桌面快捷方式。请保留仓库文件夹，快捷方式只负责指向它。", "小组工单");
        }
        catch (Exception error) { MessageBox.Show(this, error.Message, "快捷方式创建失败"); }
    }
}
