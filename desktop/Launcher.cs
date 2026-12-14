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
        if ((args.Length == 2 || args.Length == 3) && args[0] == "--smoke-test") return Smoke(args[1], args.Length == 3 ? args[2] : "127.0.0.1");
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
        var settings = LoadSettings();
        settings["host"] = host; settings["port"] = port; settings["remote_url"] = remote;
        File.WriteAllText(Path.Combine(Data, "desktop-settings.json"), Json.Serialize(settings), Encoding.UTF8);
    }

    internal static void SaveInstallDirectory(string path)
    {
        Directory.CreateDirectory(Data);
        var settings = LoadSettings(); settings["tailscale_install_dir"] = path;
        File.WriteAllText(Path.Combine(Data, "desktop-settings.json"), Json.Serialize(settings), Encoding.UTF8);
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

    private static int Smoke(string output, string host)
    {
        Service service = new Service();
        var result = new Dictionary<string, object>();
        try
        {
            IPAddress parsed;
            if (!IPAddress.TryParse(host, out parsed) || parsed.AddressFamily != AddressFamily.InterNetwork) throw new IOException("Smoke host must be an IPv4 address.");
            service.Start(host, 0, delegate(string text) { });
            HttpWebRequest request = (HttpWebRequest)WebRequest.Create(service.Url + "/accounts/login/");
            request.Proxy = null; request.Timeout = 10000;
            using (var response = request.GetResponse()) result["http"] = (int)((HttpWebResponse)response).StatusCode;
            ConnectionResult connection = NetworkSupport.CheckConnection(new Uri(service.Url));
            if (!connection.Success) throw new IOException(connection.Message);
            result["connection_check"] = true;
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
    internal bool Virtual;
    public override string ToString() { return Name; }
}

internal sealed class LauncherForm : Form
{
    private Label status;
    private TextBox address, remote;
    private ComboBox host;
    private NumericUpDown port;
    private Button start, stop, open, copy;
    private Button checkNetwork, chooseNetwork, connect;
    private Button installNetwork;
    private Button checkUpdate, applyUpdate;
    private Label updateStatus;
    private UpdateInfo availableUpdate;
    private bool checkingUpdate, updating;
    private Label networkStatus, clientStatus;
    private PrivateNetworkStatus privateNetwork;
    private bool checkingNetwork, connecting;
    private bool installing;
    private CancellationTokenSource downloadCancellation;
    private Service service;
    private bool busy, allowClose;

    internal LauncherForm()
    {
        Text = "小组工单"; Width = 820; Height = Math.Min(845, Screen.PrimaryScreen.WorkingArea.Height - 40); MinimumSize = new Size(760, 620);
        AutoScroll = true; AutoScrollMinSize = new Size(760, 835);
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Microsoft YaHei UI", 10); BackColor = Color.FromArgb(243, 246, 250);
        AutoScaleMode = AutoScaleMode.Dpi;
        var title = new Label { Text = "小组工单", Font = new Font(Font.FontFamily, 22, FontStyle.Bold), Left = 28, Top = 22, Width = 210, Height = 45 };
        Controls.Add(title);
        updateStatus = new Label { Text = "版本 " + UpdateSupport.CurrentVersion + " · 正在后台检查更新…", Left = 240, Top = 25, Width = 495, Height = 42 }; Controls.Add(updateStatus);
        Controls.Add(new Label { Text = "启动本机服务，或连接同一套小组服务。", Left = 30, Top = 77, Width = 400, Height = 28 });
        checkUpdate = MakeButton(this, "检查更新", 455, 65, 110); checkUpdate.Click += async delegate { await CheckUpdates(); };
        applyUpdate = MakeButton(this, "更新到最新版", 577, 65, 145); applyUpdate.Enabled = false;
        applyUpdate.Click += async delegate { await ApplyUpdate(); };
        var networkBox = new GroupBox { Text = "不同网络共享：Tailscale 私有网络", Left = 25, Top = 110, Width = 730, Height = 190 };
        Controls.Add(networkBox);
        networkStatus = new Label { Text = "正在检查 Tailscale… 本机使用不需要安装。", Left = 18, Top = 25, Width = 685, Height = 42 };
        networkBox.Controls.Add(networkStatus);
        installNetwork = MakeButton(networkBox, "安装 Tailscale", 18, 72, 130);
        installNetwork.Click += async delegate { if (installing) { if (downloadCancellation != null) downloadCancellation.Cancel(); } else await InstallPrivateNetwork(); };
        MakeButton(networkBox, "打开 Tailscale", 157, 72, 130).Click += delegate { OpenPrivateClient(); };
        checkNetwork = MakeButton(networkBox, "检查 / 刷新地址", 296, 72, 145);
        checkNetwork.Click += async delegate { await RefreshPrivateNetwork(); };
        chooseNetwork = MakeButton(networkBox, "选择私网地址", 450, 72, 130); chooseNetwork.Enabled = false;
        chooseNetwork.Click += async delegate { await SelectPrivateAddress(); };
        MakeButton(networkBox, "小组邀请", 589, 72, 110).Click += delegate { Browse(NetworkSupport.AdminUrl); };
        MakeButton(networkBox, "打开安装位置", 18, 125, 145).Click += delegate { OpenInstallDirectory(); };
        MakeButton(networkBox, "官方安装说明", 175, 125, 145).Click += delegate { Browse(NetworkSupport.DownloadUrl); };
        networkBox.Controls.Add(new Label { Text = "首次需要本人确认 Windows 安装并登录账号。", Left = 335, Top = 134, Width = 365, Height = 25 });
        var local = new GroupBox { Text = "这台电脑作为主机", Left = 25, Top = 315, Width = 730, Height = 260 };
        Controls.Add(local);
        local.Controls.Add(new Label { Text = "访问范围", Left = 18, Top = 34, Width = 85 });
        host = new ComboBox { Left = 108, Top = 30, Width = 420, DropDownStyle = ComboBoxStyle.DropDownList };
        RefreshAddresses("127.0.0.1"); local.Controls.Add(host);
        host.DropDown += delegate { RefreshAddresses(SelectedHost()); };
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
        var client = new GroupBox { Text = "连接小组的同一套服务（先检查，再打开）", Left = 25, Top = 590, Width = 730, Height = 130 };
        Controls.Add(client);
        remote = new TextBox { Left = 18, Top = 37, Width = 500, AccessibleName = "队友共享地址" };
        client.Controls.Add(remote);
        connect = MakeButton(client, "连接小组服务", 532, 33, 165);
        connect.Click += async delegate { await ConnectRemote(); };
        clientStatus = new Label { Text = "异地访问需要双方先连接 Tailscale，并接受小组邀请或设备共享。", Left = 18, Top = 81, Width = 680, Height = 40 };
        client.Controls.Add(clientStatus);
        MakeButton(this, "数据文件夹", 28, 740, 140).Click += delegate { Directory.CreateDirectory(Program.Data); Shell(Program.Data); };
        MakeButton(this, "创建桌面快捷方式", 181, 740, 185).Click += delegate { CreateShortcut(); };
        MakeButton(this, "使用与共享说明", 379, 740, 165).Click += delegate { Shell(Path.Combine(Program.Root, "docs", "双击启动与共享使用.md")); };
        Controls.Add(new Label { Text = "关闭启动器会停止本次启动的服务，数据库与截图继续保留。主机关闭后，队友暂时无法访问。", Left = 28, Top = 790, Width = 725, Height = 35 });
        var settings = Program.LoadSettings();
        if (settings.ContainsKey("host"))
            foreach (HostAddress item in host.Items) if (item.Address == Convert.ToString(settings["host"])) { host.SelectedItem = item; break; }
        int savedPort;
        if (settings.ContainsKey("port") && Int32.TryParse(Convert.ToString(settings["port"]), out savedPort) && savedPort >= 1024 && savedPort <= 65535) port.Value = savedPort;
        if (settings.ContainsKey("remote_url")) remote.Text = Convert.ToString(settings["remote_url"]);
        Shown += async delegate { await Task.WhenAll(RefreshPrivateNetwork(), CheckUpdates()); };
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
            if (busy || connecting || checkingNetwork || installing) { MessageBox.Show(this, "正在准备服务、安装或检查连接。下载时可先点“取消下载”；安装开始后请等待完成。", "小组工单"); return; }
            await StopService(); allowClose = true; Close();
        };
    }

    private string SelectedHost() { return host.SelectedItem == null ? "127.0.0.1" : ((HostAddress)host.SelectedItem).Address; }

    private async Task CheckUpdates()
    {
        if (checkingUpdate || updating) return;
        checkingUpdate = true; checkUpdate.Enabled = applyUpdate.Enabled = false;
        updateStatus.Text = "版本 " + UpdateSupport.CurrentVersion + " · 正在检查小组仓库 main…";
        try
        {
            var info = await Task.Run(delegate { return UpdateSupport.Check(); });
            if (IsDisposed) return;
            availableUpdate = info; applyUpdate.Enabled = info.Newer;
            updateStatus.Text = info.Newer ? "发现新版 " + info.Version + "，可点击更新。" : "版本 " + UpdateSupport.CurrentVersion + " · 当前已是最新版本。";
        }
        catch (Exception)
        { if (!IsDisposed) updateStatus.Text = "版本 " + UpdateSupport.CurrentVersion + " · 暂未读到更新信息，可稍后重试；本机功能可继续使用。"; }
        finally { checkingUpdate = false; if (!IsDisposed) checkUpdate.Enabled = true; }
    }

    private async Task ApplyUpdate()
    {
        if (busy || installing || connecting || updating || availableUpdate == null || !availableUpdate.Newer) return;
        try
        {
            await Task.Run(delegate { UpdateSupport.Preflight(Program.Root, UpdateSupport.FindGit()); });
            if (MessageBox.Show(this, "更新到 " + availableUpdate.Version + " 需要停止本机服务并关闭启动器。请让队友先保存。\n程序会先备份 Data，再从小组仓库 main 快进更新文件；完成后重新打开。继续吗？", "确认更新", MessageBoxButtons.OKCancel) != DialogResult.OK) return;
            updating = true; Enabled = false;
            await StopService();
            string helper = Path.Combine(Program.Root, "desktop", "更新助手.exe");
            if (!File.Exists(helper)) throw new IOException("缺少配套更新助手，请完整获取仓库。");
            string stage = Path.Combine(Path.GetTempPath(), "TeamTicket-Update-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(stage);
            string runner = Path.Combine(stage, "更新助手.exe"); File.Copy(helper, runner);
            Process.Start(new ProcessStartInfo(runner, Program.Quote(Program.Root) + " " + Process.GetCurrentProcess().Id + " " + availableUpdate.Commit + " " + Program.Quote(availableUpdate.Version)) { UseShellExecute = true });
            allowClose = true; Close();
        }
        catch (Exception error) { Enabled = true; updating = false; MessageBox.Show(this, error.Message, "未执行更新"); }
    }

    private void RefreshAddresses(string selected)
    {
        host.Items.Clear();
        host.Items.Add(new HostAddress { Address = "127.0.0.1", Name = "仅本机（127.0.0.1）" });
        var addresses = new HashSet<string>();
        foreach (NetworkInterface network in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (network.OperationalStatus != OperationalStatus.Up) continue;
            foreach (UnicastIPAddressInformation ip in network.GetIPProperties().UnicastAddresses)
                if (ip.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ip.Address) && addresses.Add(ip.Address.ToString()))
                {
                    string kind = NetworkSupport.AddressKind(network.Name, network.Description);
                    bool isPrivate = privateNetwork != null && privateNetwork.Connected && privateNetwork.Address == ip.Address.ToString();
                    if (isPrivate) kind = "Tailscale 私有网络";
                    host.Items.Add(new HostAddress { Address = ip.Address.ToString(), Name = ip.Address + " — " + kind,
                        Virtual = !isPrivate && kind.Contains("虚拟网卡") });
                }
        }
        host.SelectedIndex = 0;
        foreach (HostAddress item in host.Items) if (item.Address == selected) { host.SelectedItem = item; break; }
    }

    private async Task RefreshPrivateNetwork()
    {
        if (checkingNetwork || busy || installing) return;
        checkingNetwork = true; checkNetwork.Enabled = chooseNetwork.Enabled = false;
        networkStatus.Text = "正在检查 Tailscale 的安装、登录和连接状态…";
        try
        {
            privateNetwork = await Task.Run(delegate { return NetworkSupport.ReadStatus(); });
            networkStatus.Text = privateNetwork.Message;
            RefreshAddresses(SelectedHost());
            chooseNetwork.Enabled = privateNetwork.Connected;
        }
        catch (Exception) { networkStatus.Text = "检查未完成。请打开客户端确认状态后重试。"; }
        finally { checkingNetwork = false; checkNetwork.Enabled = true; }
    }

    private void OpenInstallDirectory()
    {
        string client = NetworkSupport.FindClient();
        if (client.Length == 0) { MessageBox.Show(this, "尚未找到已安装的 Tailscale，请先点击“安装 Tailscale”。", "安装位置"); return; }
        Shell(Path.GetDirectoryName(client));
    }

    private async Task InstallPrivateNetwork()
    {
        if (busy || checkingNetwork || installing) return;
        if (NetworkSupport.FindClient().Length > 0)
        { MessageBox.Show(this, "已经找到 Tailscale，无需重复安装。可以打开安装位置，或打开客户端登录。", "Tailscale"); return; }
        try { Directory.CreateDirectory(Program.Tools); }
        catch (IOException error) { MessageBox.Show(this, error.Message, "无法创建工具目录"); return; }
        catch (UnauthorizedAccessException error) { MessageBox.Show(this, error.Message, "无法创建工具目录"); return; }
        string directory;
        using (var picker = new FolderBrowserDialog { Description = "选择 Tailscale 独立安装目录（建议在工具目录下新建 Tailscale 文件夹）。", SelectedPath = Program.Tools, ShowNewFolderButton = true })
        {
            if (picker.ShowDialog(this) != DialogResult.OK) return;
            directory = Path.GetFullPath(picker.SelectedPath);
            if (!Path.GetFileName(directory.TrimEnd(Path.DirectorySeparatorChar)).Equals("Tailscale", StringComparison.OrdinalIgnoreCase)) directory = Path.Combine(directory, "Tailscale");
        }
        string root = Program.Root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string data = Program.Data.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (directory.StartsWith(root, StringComparison.OrdinalIgnoreCase) || directory.Equals(Program.Root, StringComparison.OrdinalIgnoreCase) ||
            directory.StartsWith(data, StringComparison.OrdinalIgnoreCase) || directory.Equals(Program.Data, StringComparison.OrdinalIgnoreCase) || directory.StartsWith(@"\\"))
        { MessageBox.Show(this, "请在本机磁盘选择仓库和 Data 之外的独立工具目录。", "更换目录"); return; }
        if (MessageBox.Show(this, "将从 Tailscale 官方下载约 164 MiB 的 Windows x64 安装包，校验后安装到：\n" + directory +
            "\n\n安装时需要本人确认 Windows 管理员提示；不自动重启。继续吗？", "安装 Tailscale", MessageBoxButtons.OKCancel) != DialogResult.OK) return;
        installing = true; checkNetwork.Enabled = chooseNetwork.Enabled = false;
        downloadCancellation = new CancellationTokenSource(); installNetwork.Text = "取消下载";
        try
        {
            string package = await Task.Run(delegate { return TailscaleInstaller.Prepare(
                delegate(string text) { if (!IsDisposed) BeginInvoke((Action)delegate { networkStatus.Text = text; }); }, downloadCancellation.Token); });
            installNetwork.Enabled = false;
            networkStatus.Text = "安装包校验通过。请本人确认 Windows 管理员提示，等待安装完成。";
            int exit = await Task.Run(delegate { return TailscaleInstaller.Install(package, directory); });
            if (exit != 0 && exit != 3010) throw new IOException("安装未完成（返回码 " + exit + "）。请查看工具目录 Logs/Tailscale 中的安装日志。");
            Program.SaveInstallDirectory(directory);
            ManagedCleanup.RecordTailscale(directory);
            networkStatus.Text = exit == 3010 ? "安装完成，Windows 提示需要稍后重启；程序不会自动重启电脑。" : "安装完成。请打开 Tailscale 并登录，再点击检查。";
        }
        catch (OperationCanceledException) { networkStatus.Text = "下载已取消。下次点击安装会重新校验缓存；没有启动安装。"; }
        catch (Exception error) { networkStatus.Text = "安装未完成。"; MessageBox.Show(this, error.Message, "Tailscale 安装未完成"); }
        finally
        {
            installing = false; installNetwork.Enabled = checkNetwork.Enabled = true; installNetwork.Text = "安装 Tailscale";
            downloadCancellation.Dispose(); downloadCancellation = null;
        }
        await RefreshPrivateNetwork();
    }

    private async Task SelectPrivateAddress()
    {
        if (busy || checkingNetwork || connecting || installing) return;
        await RefreshPrivateNetwork();
        if (privateNetwork == null || !privateNetwork.Connected) return;
        foreach (HostAddress item in host.Items)
            if (item.Address == privateNetwork.Address)
            {
                host.SelectedItem = item;
                networkStatus.Text = "已选择私网地址。点击“启动本机服务”或“应用地址并重启”，再复制共享地址。";
                return;
            }
        networkStatus.Text = "客户端已连接，但网卡地址尚未就绪。稍等后再次点击检查。";
    }

    private void OpenPrivateClient()
    {
        string client = NetworkSupport.FindClient();
        if (client.Length == 0) { Browse(NetworkSupport.DownloadUrl); return; }
        string gui = Path.Combine(Path.GetDirectoryName(client), "tailscale-ipn.exe");
        if (!File.Exists(gui)) { MessageBox.Show(this, "未找到图形客户端，请按官方安装说明修复 Tailscale。", "Tailscale"); return; }
        Shell(gui);
        networkStatus.Text = "请点击右下角托盘中的 Tailscale 图标，选择 Log in（登录）或 Connect（连接）；完成后点击检查。";
    }

    private async Task ConnectRemote()
    {
        if (connecting || busy) return;
        Uri uri;
        if (!NetworkSupport.TryAddress(remote.Text, out uri))
        { clientStatus.Text = "请粘贴主机复制的完整 http:// 或 https:// 网址，不要填写账号密码。"; return; }
        connecting = true; connect.Enabled = remote.Enabled = false;
        clientStatus.Text = "正在检查主机端口和工单登录页，请稍等…";
        try
        {
            ConnectionResult result = await Task.Run(delegate { return NetworkSupport.CheckConnection(uri); });
            clientStatus.Text = result.Message;
            if (!result.Success) { MessageBox.Show(this, result.Message, "连接检查未通过"); return; }
            Program.SaveSettings(SelectedHost(), (int)port.Value, uri.AbsoluteUri);
            Browse(uri.AbsoluteUri);
        }
        catch (Exception) { clientStatus.Text = "连接检查失败。请核对网址和网络，然后重试。"; }
        finally { connecting = false; connect.Enabled = remote.Enabled = true; }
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
        if (busy || checkingNetwork || connecting || installing) return;
        string requested = SelectedHost();
        RefreshAddresses(requested);
        if (SelectedHost() != requested)
        { MessageBox.Show(this, "之前选择的网卡地址已经变化或断开，请重新选择当前地址再启动。", "地址已变化"); return; }
        if (((HostAddress)host.SelectedItem).Virtual && MessageBox.Show(this,
            "所选地址属于虚拟机或代理虚拟网卡，队友通常无法通过它访问。异地共享请先连接 Tailscale，再点击“选择私网地址”。仍要使用这个地址吗？",
            "请核对共享网卡", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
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
