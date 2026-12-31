// Internal Windows boot comparison for issue #5. Run beside the official classic emulator directory.
using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.NetworkInformation;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using ArtemisOS.Frontend;
using ArtemisOS.Preview;
using Microsoft.Win32;

internal static class ClassicBootCheck
{
    private const int ServerPort = 5098, ConsolePort = 5578;
    private const string AvdName = "ArtemisIssue5Classic";
    private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

    [STAThread]
    private static int Main(string[] args)
    {
        string kit = AppDomain.CurrentDomain.BaseDirectory;
        string run = Path.Combine(kit, "check-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" +
            Guid.NewGuid().ToString("N").Substring(0, 6));
        string result;
        int status = 1;
        try {
            string installed = args.Length == 0 ? FindInstallation() : args[0];
            if (String.IsNullOrWhiteSpace(installed)) return 2;
            Directory.CreateDirectory(run);
            Console.WriteLine("正在使用全新 AVD 测试官方经典引擎，首次启动可能需要几分钟。");
            result = Probe(kit, run, Path.GetFullPath(installed));
            status = 0;
        } catch (Exception error) {
            result = "经典引擎启动测试未通过。\r\n" + error.Message;
        }
        if (Directory.Exists(run)) {
            File.WriteAllText(Path.Combine(run, "result.txt"), result + Environment.NewLine, Utf8);
            result += "\r\n结果和日志在 " + run;
        }
        Console.WriteLine(result);
        if (args.Length == 0) MessageBox.Show(result, "ArtemisOS 17 启动对照", MessageBoxButtons.OK,
            status == 0 ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
        return status;
    }

    private static string FindInstallation()
    {
        string root = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Uninstall\ArtemisOS2-Release_is1",
            "InstallLocation", null) as string;
        if (!String.IsNullOrEmpty(root) && File.Exists(Path.Combine(root, @"sdk\platform-tools\adb.exe"))) return root;
        using (var picker = new FolderBrowserDialog { Description = "选择已安装的 ArtemisOS 2.x 目录", ShowNewFolderButton = false })
            return picker.ShowDialog() == DialogResult.OK ? picker.SelectedPath : null;
    }

    private static string Probe(string kit, string run, string installed)
    {
        string engine = Path.Combine(kit, @"emulator\emulator.exe");
        string sdk = Path.Combine(installed, "sdk");
        string adb = Path.Combine(sdk, @"platform-tools\adb.exe");
        if (!File.Exists(engine) || !File.Exists(adb) ||
            !File.Exists(Path.Combine(sdk, @"system-images\android-37.0\google_apis\x86_64\system.img")))
            throw new FileNotFoundException("请完整解压对照包，并选择含 Android 17 镜像的 ArtemisOS 2.x 安装目录。");
        foreach (var endpoint in IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners())
            if (endpoint.Port == ServerPort || endpoint.Port == ConsolePort || endpoint.Port == ConsolePort + 1)
                throw new IOException("测试端口 " + endpoint.Port + " 正被占用。");

        string avds = Path.Combine(run, "avd");
        string avd = Directory.CreateDirectory(Path.Combine(avds, AvdName + ".avd")).FullName;
        File.WriteAllLines(Path.Combine(avds, AvdName + ".ini"), new[] {
            "avd.ini.encoding=UTF-8", "path=" + avd, "target=android-37.0" }, Utf8);
        File.WriteAllLines(Path.Combine(avd, "config.ini"), new[] {
            "AvdId=" + AvdName, "abi.type=x86_64", "hw.cpu.arch=x86_64", "hw.cpu.ncore=2", "hw.ramSize=4096",
            "hw.lcd.width=432", "hw.lcd.height=960", "hw.lcd.density=192", "hw.gpu.enabled=yes", "hw.gpu.mode=auto",
            "hw.camera.front=none", "hw.camera.back=none", "disk.dataPartition.size=8G", "vm.heapSize=256",
            "image.sysdir.1=system-images/android-37.0/google_apis/x86_64/", "tag.id=google_apis", "target=android-37.0" }, Utf8);
        string user = Directory.CreateDirectory(Path.Combine(run, "android-user")).FullName;
        string temp = Directory.CreateDirectory(Path.Combine(run, "temp")).FullName;
        foreach (string key in new[] { "ANDROID_HOME", "ANDROID_SDK_ROOT" }) Environment.SetEnvironmentVariable(key, sdk);
        foreach (string key in new[] { "ANDROID_USER_HOME", "ANDROID_EMULATOR_HOME" }) Environment.SetEnvironmentVariable(key, user);
        foreach (string key in new[] { "TEMP", "TMP" }) Environment.SetEnvironmentVariable(key, temp);
        Environment.SetEnvironmentVariable("ANDROID_AVD_HOME", avds);
        string port = ServerPort.ToString(CultureInfo.InvariantCulture);
        Environment.SetEnvironmentVariable("ANDROID_ADB_SERVER_PORT", port);
        Environment.SetEnvironmentVariable("ADB_SERVER_SOCKET", "tcp:" + port);
        string serial = "emulator-" + ConsolePort;
        using (var server = NativeProcess.Start(adb, "-L tcp:" + port + " nodaemon server", run,
            Path.Combine(run, "adb.stdout.log"), Path.Combine(run, "adb.stderr.log"))) {
            try {
                var ready = Stopwatch.StartNew();
                while (!server.HasExited && !IsListening(ServerPort) && ready.ElapsedMilliseconds < 10000) Thread.Sleep(100);
                if (server.HasExited || !IsListening(ServerPort)) throw new IOException("独立 ADB 服务未能启动，见 adb.stderr.log。");
                string args = CommandLine.Join(new[] { "-avd", AvdName, "-port", ConsolePort.ToString(CultureInfo.InvariantCulture),
                    "-accel", "on", "-gpu", "host", "-no-window", "-no-audio", "-no-snapshot", "-no-metrics",
                    "-verbose", "-netsim-args", "--instance 117" });
                using (var vm = NativeProcess.Start(engine, args, run, Path.Combine(run, "classic.stdout.log"), Path.Combine(run, "classic.stderr.log"))) {
                    try {
                        var elapsed = Stopwatch.StartNew();
                        while (!vm.HasExited && elapsed.Elapsed < TimeSpan.FromMinutes(5)) {
                            var boot = ProcessRunner.Run(adb, new[] { "-P", port, "-s", serial, "shell", "getprop", "sys.boot_completed" }, 4000);
                            if (boot.Success && boot.Output.Trim() == "1") {
                                var sdkLevel = ProcessRunner.Run(adb, new[] { "-P", port, "-s", serial, "shell", "getprop", "ro.build.version.sdk" }, 4000);
                                if (sdkLevel.Success && sdkLevel.Output.Trim() == "37" && IsProbeDevice(adb, port, serial))
                                    return "经典引擎 37.3.10 已启动 Android 17。\r\nsys.boot_completed=1，API=37，耗时 " +
                                        (int)elapsed.Elapsed.TotalSeconds + " 秒。";
                            }
                            vm.WaitForExit(1000);
                        }
                        throw new IOException(vm.HasExited ? "Windows 进程退出码 " + vm.ExitCode + "，见 classic.stdout.log 和 classic.stderr.log。"
                            : "五分钟内未检测到 Android 启动完成，见 classic.stdout.log 和 classic.stderr.log。");
                    } finally {
                        if (!vm.HasExited && !server.HasExited && IsProbeDevice(adb, port, serial))
                            ProcessRunner.Run(adb, new[] { "-P", port, "-s", serial, "emu", "kill" }, 4000);
                        if (!vm.WaitForExit(5000)) {
                            string taskkill = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "taskkill.exe");
                            ProcessRunner.Run(taskkill, new[] { "/PID", vm.Id.ToString(CultureInfo.InvariantCulture), "/T", "/F" }, 5000);
                            if (!vm.WaitForExit(5000)) throw new IOException("测试进程仍在退出，请查看运行日志。");
                        }
                    }
                }
            } finally {
                if (!server.HasExited) server.Kill();
            }
        }
    }

    private static bool IsProbeDevice(string adb, string port, string serial)
    {
        var name = ProcessRunner.Run(adb, new[] { "-P", port, "-s", serial, "emu", "avd", "name" }, 3000);
        return name.Success && Array.IndexOf(name.Output.Split(new[] { '\r', '\n' },
            StringSplitOptions.RemoveEmptyEntries), AvdName) >= 0;
    }

    private static bool IsListening(int port)
    {
        foreach (var endpoint in IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners())
            if (endpoint.Port == port) return true;
        return false;
    }
}
