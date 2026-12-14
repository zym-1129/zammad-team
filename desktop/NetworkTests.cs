// Run with desktop/test_network.ps1. Uses loopback fixtures; never changes a tailnet or firewall.
using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;

internal static class NetworkTests
{
    private static int checks;
    private static void Check(bool value, string label)
    { if (!value) throw new Exception(label); checks++; Console.WriteLine("PASS " + label); }

    private static ConnectionResult Fixture(string body, string status)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var server = Task.Run(delegate {
            // The first socket is the TCP probe; the second serves the actual HTTP check.
            using (var probe = listener.AcceptTcpClient()) { }
            using (var client = listener.AcceptTcpClient())
            using (var stream = client.GetStream())
            {
                stream.ReadTimeout = 5000;
                var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, true);
                string line; while (!String.IsNullOrEmpty(line = reader.ReadLine())) { }
                byte[] content = Encoding.UTF8.GetBytes(body);
                byte[] headers = Encoding.ASCII.GetBytes("HTTP/1.1 " + status + "\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: " + content.Length + "\r\nConnection: close\r\n\r\n");
                stream.Write(headers, 0, headers.Length); stream.Write(content, 0, content.Length);
            }
        });
        try
        {
            var result = NetworkSupport.CheckConnection(new Uri("http://127.0.0.1:" + port));
            if (!server.Wait(8000)) throw new Exception("fixture did not stop");
            return result;
        }
        finally { listener.Stop(); }
    }

    private static int Main(string[] args)
    {
        try
        {
            if (args.Length == 2 && args[0] == "--record-owned-tailscale")
            { ManagedCleanup.RecordTailscale(args[1]); Console.WriteLine("Registered this session's verified project-installed client."); return 0; }
            if (args.Length == 1 && args[0] == "--cleanup-check") return CleanupChecks();
            if (args.Length == 1 && args[0] == "--update-check") return UpdateChecks();
            if (args.Length == 1 && args[0] == "--installer-check")
            {
                string package = TailscaleInstaller.Prepare(Console.WriteLine, System.Threading.CancellationToken.None);
                Check(File.Exists(package), "official cached package hash and publisher verified");
                string unsigned = Path.Combine(Path.GetTempPath(), "ticket-unsigned-" + Guid.NewGuid().ToString("N") + ".msi");
                File.WriteAllText(unsigned, "not a signed installer");
                bool refused = false;
                try { TailscaleInstaller.VerifySignature(unsigned); } catch (IOException) { refused = true; }
                Check(refused, "unsigned installer is refused");
                var cancellation = new System.Threading.CancellationTokenSource(); cancellation.Cancel();
                bool cancelled = false;
                try { TailscaleInstaller.Prepare(Console.WriteLine, cancellation.Token); } catch (OperationCanceledException) { cancelled = true; }
                cancellation.Dispose(); Check(cancelled, "cancelled preparation cannot start installer");
                var state = NetworkSupport.ReadStatus();
                Check(state.ClientPath.Length > 0, "find installed official client");
                Check(state.Connected, "installed client reports connected with IPv4");
                Console.WriteLine("Installed client state: " + state.State); return 0;
            }
            Uri uri;
            Check(!NetworkSupport.TryAddress("file:///C:/secret", out uri), "reject file URL");
            Check(!NetworkSupport.TryAddress("http://name:password@localhost", out uri), "reject embedded credentials");
            Check(!NetworkSupport.TryAddress("127.0.0.1:8000", out uri), "require full URL");
            Check(NetworkSupport.TryAddress(" https://example.test:8443/ ", out uri), "accept HTTP(S) with explicit port");
            Check(NetworkSupport.AddressKind("Ethernet", "VirtualBox Host-Only Ethernet Adapter").Contains("VirtualBox"), "identify VirtualBox by description");
            Check(NetworkSupport.AddressKind("Mihomo", "Meta Tunnel").Contains("代理"), "distinguish proxy adapter");
            Check(NetworkSupport.AddressKind("Tailscale", "Tunnel").Contains("Tailscale"), "identify private adapter");
            Check(NetworkSupport.AddressKind("WLAN", "Realtek WiFi").StartsWith("局域网"), "identify LAN adapter");
            var connected = NetworkSupport.ParseStatus("{\"BackendState\":\"Running\",\"TailscaleIPs\":[\"fd00::1\",\"100.100.100.100\"]}", "client.exe");
            Check(connected.Connected && connected.Address == "100.100.100.100", "select IPv4 from connected client JSON");
            Check(!NetworkSupport.ParseStatus("{\"BackendState\":\"Running\",\"TailscaleIPs\":[]}", "client.exe").Connected, "no address is not ready");
            Check(NetworkSupport.ParseStatus("{\"BackendState\":\"NeedsLogin\"}", "client.exe").Message.Contains("登录"), "login guidance");
            Check(!NetworkSupport.ParseStatus("{\"BackendState\":\"Stopped\",\"TailscaleIPs\":[\"100.100.100.100\"]}", "client.exe").Connected, "stopped address cannot be selected");
            Check(NetworkSupport.ParseStatus("not JSON", "client.exe").State == "Unavailable", "malformed CLI output");
            Check(NetworkSupport.ParseStatus("{\"BackendState\":\"NeedsMachineAuth\"}", "client.exe").Message.Contains("批准"), "device approval guidance");
            Check(Fixture("<html>小组工单<input name='csrfmiddlewaretoken'></html>", "200 OK").Success, "recognize reachable ticket login");
            Check(!Fixture("<html>another app</html>", "200 OK").Success, "reject unrelated service");
            Check(!Fixture("Bad request", "400 Bad Request").Success, "report rejected host configuration");
            var stopped = new TcpListener(IPAddress.Loopback, 0); stopped.Start();
            int closedPort = ((IPEndPoint)stopped.LocalEndpoint).Port; stopped.Stop();
            Check(!NetworkSupport.CheckConnection(new Uri("http://127.0.0.1:" + closedPort)).Success, "closed service gives failure");
            Console.WriteLine("Passed " + checks + " network checks."); return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }

    private static int CleanupChecks()
    {
        string fixture = Path.Combine(Path.GetTempPath(), "TeamTicket-Cleanup-" + Guid.NewGuid().ToString("N"));
        string owned = Path.Combine(fixture, "owned"), protectedData = Path.Combine(fixture, "keep");
        Directory.CreateDirectory(owned); Directory.CreateDirectory(protectedData);
        File.WriteAllText(Path.Combine(owned, "runtime.txt"), "owned test file");
        File.WriteAllText(Path.Combine(protectedData, "db.txt"), "must remain");
        Check(!ManagedCleanup.Inside(protectedData, owned), "sibling directory is outside cleanup target");
        Check(!ManagedCleanup.Inside(owned + "-other", owned), "path prefix is not directory ownership");
        bool refused = false;
        try { ManagedCleanup.DeleteOwnedTree(owned, protectedData); } catch (IOException) { refused = true; }
        Check(refused && File.Exists(Path.Combine(owned, "runtime.txt")), "mismatched whitelist refuses deletion");
        refused = false;
        try { ManagedCleanup.VerifyTree(Path.GetPathRoot(fixture)); } catch (IOException) { refused = true; }
        Check(refused, "drive root cannot be cleaned");
        refused = false;
        try { ManagedCleanup.ValidateProject(protectedData); } catch (IOException) { refused = true; }
        Check(refused, "unrelated directory is not accepted as a repository");
        ManagedCleanup.DeleteOwnedTree(owned, owned);
        Check(!Directory.Exists(owned), "remove only explicitly whitelisted fixture");
        Check(File.ReadAllText(Path.Combine(protectedData, "db.txt")) == "must remain", "unselected data remains unchanged");
        Console.WriteLine("Cleanup checks passed; protected fixture retained at " + fixture); return 0;
    }

    private static int UpdateChecks()
    {
        string fixture = Path.Combine(Path.GetTempPath(), "TeamTicket-UpdateTest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(fixture);
        string git = UpdateSupport.FindGit(), seed = Path.Combine(fixture, "seed"), bare = Path.Combine(fixture, "remote.git"), clone = Path.Combine(fixture, "clone");
        UpdateSupport.Git(git, fixture, "init --bare " + Program.Quote(bare), 8);
        UpdateSupport.Git(git, fixture, "init -b main " + Program.Quote(seed), 8);
        UpdateSupport.Git(git, seed, "config user.name TeamTicketTest", 8);
        UpdateSupport.Git(git, seed, "config user.email test@example.invalid", 8);
        Directory.CreateDirectory(Path.Combine(seed, "desktop")); Directory.CreateDirectory(Path.Combine(seed, "runtime")); Directory.CreateDirectory(Path.Combine(seed, "helpdesk"));
        File.WriteAllText(Path.Combine(seed, "manage.py"), "# QA fixture"); File.WriteAllText(Path.Combine(seed, "desktop", "Launcher.cs"), "// QA fixture");
        File.WriteAllText(Path.Combine(seed, "helpdesk", "sample.txt"), "fixture");
        File.WriteAllText(Path.Combine(seed, "runtime", "windows-x64.json"), "{\"sha256\":\"" + new string('a', 64) + "\"}");
        UpdateSupport.Git(git, seed, "add .", 8); UpdateSupport.Git(git, seed, "commit -m initial", 8);
        UpdateSupport.Git(git, seed, "remote add origin " + Program.Quote(bare), 8); UpdateSupport.Git(git, seed, "push origin main", 8);
        UpdateSupport.Git(git, bare, "symbolic-ref HEAD refs/heads/main", 8);
        UpdateSupport.Git(git, fixture, "clone " + Program.Quote(bare) + " " + Program.Quote(clone), 8);
        UpdateSupport.Git(git, clone, "remote set-url origin https://github.com/" + UpdateSupport.Repository + ".git", 8);
        File.WriteAllText(Path.Combine(seed, "revision.txt"), "new version");
        UpdateSupport.Git(git, seed, "add .", 8); UpdateSupport.Git(git, seed, "commit -m update", 8); UpdateSupport.Git(git, seed, "push origin main", 8);
        string commit = UpdateSupport.Git(git, seed, "rev-parse HEAD", 8);
        var update = UpdateSupport.ParseVersion(new System.Collections.Generic.Dictionary<string, object> {
            { "repository", UpdateSupport.Repository }, { "branch", "main" }, { "version", "1.2.0" } }, commit);
        Check(update.Newer, "newer version recognized");
        bool refused = false;
        try { UpdateSupport.ParseVersion(new System.Collections.Generic.Dictionary<string, object> { { "repository", "other/project" } }, commit); } catch (IOException) { refused = true; }
        Check(refused, "reject update metadata for another repository");
        Directory.CreateDirectory(Program.Data); File.WriteAllText(Path.Combine(Program.Data, "db.sqlite3"), "QA database must remain");
        // Only this test process routes the fixed production URL to a disposable local bare repo.
        string previousCount = Environment.GetEnvironmentVariable("GIT_CONFIG_COUNT"), previousKey = Environment.GetEnvironmentVariable("GIT_CONFIG_KEY_0"), previousValue = Environment.GetEnvironmentVariable("GIT_CONFIG_VALUE_0");
        try
        {
            Environment.SetEnvironmentVariable("GIT_CONFIG_COUNT", "1");
            Environment.SetEnvironmentVariable("GIT_CONFIG_KEY_0", "url." + new Uri(bare + Path.DirectorySeparatorChar).AbsoluteUri.TrimEnd('/') + ".insteadOf");
            Environment.SetEnvironmentVariable("GIT_CONFIG_VALUE_0", "https://github.com/" + UpdateSupport.Repository + ".git");
            string backup = UpdateSupport.Apply(clone, update);
            Check(UpdateSupport.Git(git, clone, "rev-parse HEAD", 8) == commit && File.ReadAllText(Path.Combine(clone, "revision.txt")) == "new version", "real fast-forward replaces tracked files");
            Check(File.ReadAllText(Path.Combine(Program.Data, "db.sqlite3")) == "QA database must remain", "update retains business data");
            Check(File.ReadAllText(Path.Combine(backup, "Data", "db.sqlite3")) == "QA database must remain", "update creates a complete data backup");
            File.WriteAllText(Path.Combine(clone, "revision.txt"), "local change"); refused = false;
            try { UpdateSupport.Preflight(clone, git); } catch (IOException) { refused = true; }
            Check(refused && File.ReadAllText(Path.Combine(clone, "revision.txt")) == "local change", "local edits block update and remain intact");
            UpdateSupport.Git(git, clone, "restore revision.txt", 8);
            UpdateSupport.Git(git, clone, "checkout -b feature-test", 8); refused = false;
            try { UpdateSupport.Preflight(clone, git); } catch (IOException) { refused = true; }
            Check(refused, "feature branch blocks automatic update");
        }
        finally
        {
            Environment.SetEnvironmentVariable("GIT_CONFIG_COUNT", previousCount); Environment.SetEnvironmentVariable("GIT_CONFIG_KEY_0", previousKey); Environment.SetEnvironmentVariable("GIT_CONFIG_VALUE_0", previousValue);
        }
        Console.WriteLine("Update fixtures and backup retained at " + fixture); return 0;
    }
}
