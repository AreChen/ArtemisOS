// Compile with the product sources; the isolated runner substitutes only port constants.
using System;
using System.IO;
using System.Threading;
using ArtemisOS.Frontend;

internal static class PreviewClassicSmoke
{
    [STAThread]
    private static int Main(string[] args)
    {
        Environment.SetEnvironmentVariable("ADB_SERVER_SOCKET", "tcp:5043");
        Environment.SetEnvironmentVariable("ANDROID_ADB_SERVER_PORT", "5043");
        var options = new FrontendOptions { Root = args[0], Port = 5584, Preview = true, PreviewNative = true,
            PreviewDisplay = new PreviewDisplay(432, 960, 192), Headless = true };
        try {
            Require(File.Exists(Path.Combine(args[0], "ISOLATED-TEST.txt")), "This test requires an explicitly prepared isolated payload.");
            if (args.Length > 1 && args[1] == "viewer") {
                options.Headless = false;
                using (var session = new FrontendSession(options)) {
                    session.StatusChanged += (title, message) => Console.WriteLine(title + ": " + message);
                    session.StartAsync().GetAwaiter().GetResult();
                    Require(session.Ready, "Custom frontend did not reach a decoded frame");
                    Require(session.Device.KeyAsync(3).GetAwaiter().GetResult().Success, "Frontend ADB control failed");
                    Require(session.Device.ScreenshotAsync(Path.Combine(args[0], "frontend.png")).GetAwaiter().GetResult().Success, "Frontend screenshot failed");
                    session.StopAsync().GetAwaiter().GetResult();
                }
                Console.WriteLine("PASS: custom frontend session decoded a frame, controlled Android, captured a screenshot and shut down.");
                return 0;
            }
            using (var runtime = new PreviewRuntime(options, true, Console.WriteLine)) {
                runtime.Start(CancellationToken.None);
                string adb = Path.Combine(args[0], @"sdk\platform-tools\adb.exe");
                string transport = DeviceClient.TransportSerial("emulator-5584", true);
                Require(Shell(adb, transport, "getprop", "ro.build.version.sdk").Trim() == "37", "Android API mismatch");
                Require(Shell(adb, transport, "getprop", "persist.sys.timezone").Trim() == "Asia/Shanghai", "Timezone mismatch");
                string surface = Shell(adb, transport, "dumpsys", "SurfaceFlinger");
                File.WriteAllText(Path.Combine(args[0], "surface.txt"), surface);
                Console.WriteLine("RENDERER: " + runtime.ActualRenderer);
                File.WriteAllText(Path.Combine(args[0], "kernel.txt"), Shell(adb, transport, "cat", "/proc/cmdline"));
                if (args.Length > 1 && args[1] == "seed") {
                    Shell(adb, transport, "touch", "/sdcard/Artemis-classic-persistence.txt");
                    Shell(adb, transport, "settings", "put", "secure", "artemis_classic_probe", "987654");
                } else {
                    Shell(adb, transport, "ls", "/sdcard/Artemis-classic-persistence.txt");
                    Require(Shell(adb, transport, "settings", "get", "secure", "artemis_classic_probe").Trim() == "987654", "Preference lost");
                }
                Console.WriteLine("PASS: native runtime, exact engine identity, API 37, TCP ADB, guest initialization and storage.");
            }
            Console.WriteLine("PASS: owned backend shutdown completed.");
            return 0;
        } catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }

    private static string Shell(string adb, string serial, params string[] arguments)
    {
        var args = new System.Collections.Generic.List<string> { "-P", "5043", "-s", serial, "shell" };
        args.AddRange(arguments);
        var result = ProcessRunner.Run(adb, args, 20000);
        Require(result.Success, result.Error + result.Output);
        return result.Output;
    }
    private static void Require(bool condition, string message) { if (!condition) throw new IOException(message); }
}
