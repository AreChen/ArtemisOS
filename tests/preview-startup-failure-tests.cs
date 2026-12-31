using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Threading;
using ArtemisOS.Frontend;
using ArtemisOS.Preview;

internal static class PreviewStartupFailureTests
{
    private const string WhpxError = "WHPX: Unexpected VP exit code 4";

    private static int Main(string[] args)
    {
        string executable = Assembly.GetExecutingAssembly().Location;
        string file = Path.GetFileNameWithoutExtension(executable);
        if (file == "adb") { // This fixture never contacts an ADB server.
            if (Array.IndexOf(args, "sys.boot_completed") >= 0)
                File.WriteAllText(Path.Combine(Path.GetDirectoryName(executable), "boot-probed"), "");
            return 0;
        }
        if (file == "qemu-system-x86_64") {
            string marker = Path.Combine(Path.GetDirectoryName(executable), @"..\..\..\sdk\platform-tools\boot-probed");
            var wait = Stopwatch.StartNew();
            while (!File.Exists(marker) && wait.ElapsedMilliseconds < 12000) Thread.Sleep(50);
            return 0;
        }
        if (file == "emulator") {
            if (Array.FindAll(args, arg => arg == "-no-boot-anim").Length != 1 ||
                Array.IndexOf(args, "-boot-anim") >= 0 || Array.IndexOf(args, "-no-snapshot") < 0 ||
                Array.IndexOf(args, "-read-only") >= 0) return 82;
            string engine = Path.GetDirectoryName(executable);
            string mode = File.ReadAllText(Path.Combine(engine, "fixture-mode"));
            int portArg = Array.IndexOf(args, "-port");
            int port = Int32.Parse(portArg >= 0 ? args[portArg + 1] : args[Array.IndexOf(args, "-ports") + 1].Split(',')[0]);
            if (mode == "port-race" || mode == "occupied-adb") {
                string attempts = Path.Combine(engine, "attempts");
                bool first = !File.Exists(attempts);
                File.AppendAllText(attempts, port + " " + args[Array.IndexOf(args, "-gpu") + 1] + Environment.NewLine);
                if (mode == "port-race" && first) {
                    Console.WriteLine("ERROR | Failed to set ports: Unable to bind the console to IPv4 or IPv6 loopback port " + port);
                    return 1;
                }
            }
            if (mode == "graphics") return 37;
            Console.WriteLine("INFO | Graphics Adapter Intel(R) Graphics");
            Console.WriteLine("INFO | Graphics API Version Vulkan 1.4");
            Console.WriteLine("Gfxstream initialized successfully!");
            var writer = mode == "stderr" ? Console.Error : Console.Out;
            writer.WriteLine("ERROR   QEMU | " + WhpxError);
            writer.Flush();
            if (mode == "during-boot") {
                var child = new ProcessStartInfo(Path.Combine(engine, @"bin\qemu-system-x86_64.exe"),
                    "avdstart,serial_number=" + port + ",adb_port=" + (port + 1) + ",");
                child.UseShellExecute = false;
                child.CreateNoWindow = true;
                using (var process = Process.Start(child)) process.WaitForExit();
            }
            Console.WriteLine("Shutdown requested (cause=8)");
            Console.WriteLine("emulator exited with status 0, signal 0");
            return 0; // Matches the wrapper status in issue #5.
        }
        if (args.Length == 1 && args[0] == "--exit-fast") return 73;

        try {
            string root = Directory.CreateDirectory(args[0]).FullName;
            using (var child = NativeProcess.Start(executable, "--exit-fast", root,
                Path.Combine(root, "child.stdout"), Path.Combine(root, "child.stderr"))) {
                Require(child.WaitForExit(5000) && child.HasExited, "The fixture process did not exit.");
                Require(child.ExitCode == 73, "Lost the original process exit code.");
                Require(child.StartTime <= DateTime.Now, "Lost the original process creation time.");
            }
            Console.WriteLine("PASS: actual Windows handle reports an early child's start time and exit code.");
            foreach (string mode in new[] { "stdout", "stderr", "during-boot", "graphics", "port-race", "occupied-adb" })
                CheckStartup(Path.Combine(root, mode), executable, mode);
            return 0;
        } catch (Exception error) {
            Console.Error.WriteLine(error);
            return 1;
        }
    }

    private static void CheckStartup(string root, string executable, string mode)
    {
        string engine = Path.Combine(root, @"preview\emulator");
        string image = Path.Combine(root, @"sdk\system-images\android-37.0\google_apis\x86_64");
        string modem = Path.Combine(image, @"data\misc\modem_simulator");
        Directory.CreateDirectory(Path.Combine(engine, "bin"));
        Directory.CreateDirectory(Path.Combine(root, @"sdk\platform-tools"));
        Directory.CreateDirectory(Path.Combine(modem, @"etc\modem_simulator\files"));
        File.Copy(executable, Path.Combine(root, @"sdk\platform-tools\adb.exe"));
        File.Copy(executable, Path.Combine(engine, "emulator.exe"));
        File.WriteAllText(Path.Combine(engine, "fixture-mode"), mode);
        File.Copy(executable, Path.Combine(engine, @"bin\qemu-system-x86_64.exe"));
        File.WriteAllLines(Path.Combine(engine, "source.properties"),
            new[] { "Pkg.Path=emulators;16969890", "Pkg.Revision=37.1.10" });
        foreach (string name in new[] { "source.properties", "kernel-ranchu", "ramdisk.img", "system.img", "vendor.img" })
            File.WriteAllText(Path.Combine(image, name), "");
        File.WriteAllText(Path.Combine(modem, @"etc\modem_simulator\files\numeric_operator.xml"),
            "<resources><string-array name='numeric_to_operator'/></resources>");
        File.WriteAllText(Path.Combine(modem, "iccprofile_for_sim0.xml"),
            "<sim><EF name='EF_IMSI'><CIMI>001010000000000</CIMI></EF><EF name='EF_AD'><SIMIO cmd='B0'>144,0,00000003</SIMIO></EF></sim>");

        var options = new FrontendOptions { Root = root, Port = 5584, Preview = true, PreviewNative = true,
            PreviewDisplay = new PreviewDisplay(432, 960, 192) };
        TcpListener occupied = null;
        int blockedPort = 0;
        if (mode == "occupied-adb") {
            for (int port = 6400; port <= 6498; port += 2) {
                occupied = new TcpListener(IPAddress.Loopback, port + 1);
                try { occupied.Start(); blockedPort = port; break; }
                catch (SocketException) { occupied.Stop(); }
            }
            Require(blockedPort != 0, "Could not reserve a fixture ADB endpoint.");
            options.Port = blockedPort;
        }
        using (var runtime = new PreviewRuntime(options, true, delegate { })) {
            IOException failure = null;
            try { runtime.Start(CancellationToken.None); }
            catch (IOException ex) { failure = ex; }
            finally { if (occupied != null) occupied.Stop(); }
            Require(failure != null, "Startup failed without reporting the expected IOException.");
            string logs = Path.Combine(root, "logs");
            Require(Directory.Exists(logs), "Fixture did not reach emulator startup: " + failure.Message);
            string[] attempts = Directory.GetFiles(logs, "*.stdout.log");
            if (mode == "graphics") {
                Require(attempts.Length == 2 && failure.Message.Contains("37"),
                    "A graphics failure should still try Lavapipe and report its exit code. Attempts=" + attempts.Length + "; " + failure.Message);
            } else {
                Require(attempts.Length == (mode == "port-race" ? 2 : 1), "Unexpected number of emulator attempts.");
                Require(failure.Message.Contains(WhpxError) && failure.Message.Contains("日志"),
                    "The original WHPX error and its log location should reach the caller.");
                if (mode == "port-race") {
                    string[] pairs = File.ReadAllLines(Path.Combine(engine, "attempts"));
                    Require(pairs[0].Split(' ')[0] != pairs[1].Split(' ')[0] &&
                        pairs[0].Split(' ')[1] == pairs[1].Split(' ')[1], "A late bind failure must retry the same renderer on another pair.");
                }
                if (mode == "occupied-adb")
                    Require(options.Port != blockedPort, "The launcher tried a console whose ADB port was occupied.");
                if (mode == "during-boot") Require(File.Exists(Path.Combine(root, @"sdk\platform-tools\boot-probed")),
                    "The fixture did not reach Android's boot-completion check.");
            }
        }
        Console.WriteLine("PASS: startup failure and retry behavior for " + mode);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
}
