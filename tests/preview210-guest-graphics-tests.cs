using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using ArtemisOS.Frontend;

internal static class PreviewGuestGraphicsTests
{
    private const string Managed = "com.google.android.apps.docs";
    private const string ManuallyDisabled = "com.google.android.gm";
    private const string AdbFixture = "ARTEMIS_PREVIEW210_ADB_FIXTURE";
    private const string ProbeHttp = "captive_portal_http_url";
    private const string ProbeHttps = "captive_portal_https_url";
    private const string ProbeFallback = "captive_portal_fallback_url";

    public static int Main(string[] args)
    {
        if (args[0] == "-P") return FakeAdb(args);
        string fixture = args[0];
        string root = Path.Combine(fixture, "engine selection");
        string standalone = Path.Combine(root, @"preview\emulator");
        Check(new FrontendPaths(root,true,null,true).EmulatorDir == standalone, "Old installation lost its engine");
        string embedded = Directory.CreateDirectory(Path.Combine(root, @"preview\engine")).FullName;
        Check(new FrontendPaths(root,true,null,true).EmulatorDir == embedded, "Workspace did not use embedded engine");
        Check(new FrontendPaths(root,true).EmulatorDir == standalone, "Native UI lost its Qt launcher");
        Check(new FrontendPaths(root,false,null,true).EmulatorDir == Path.Combine(root, @"sdk\emulator"), "Android 15 engine selection changed");
        CheckCarrier(fixture);
        CheckGuest(fixture);
        CheckNetwork(fixture);
        try { CheckDefaultWifi(fixture); CheckSharedAdb(); }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.GetType().Name + ": " + error.Message);
            return 1;
        }
        CheckGraphics(fixture);
        Console.WriteLine("PASS: Android 17 guest defaults, shared ADB registration, app recovery and observed Vulkan adapter.");
        return 0;
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static void Reject<T>(Action action, string message) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new Exception(message);
    }

    private static void CheckCarrier(string fixture)
    {
        string modem = Path.Combine(fixture, @"data\misc\modem_simulator");
        string map = Path.Combine(modem, @"etc\modem_simulator\files\numeric_operator.xml");
        Directory.CreateDirectory(Path.GetDirectoryName(map));
        File.WriteAllText(map, "<resources><string-array name='numeric_to_operator'><item numeric='310260'>T-Mobile</item></string-array></resources>");
        string template = Path.Combine(modem, "iccprofile_for_sim0.xml");
        File.WriteAllText(template, "<IccProfile><EF name='EF_IMSI'><CIMI>310260123456789</CIMI></EF>" +
            "<EF name='EF_AD'><SIMIO cmd='B0'>144,0,00000003</SIMIO></EF></IccProfile>");
        string[] carriers = { "mobile", "unicom", "telecom" };
        string[] ids = { "46000", "46001", "46003" };
        for (int i = 0; i < carriers.Length; i++)
        {
            string profile = PreviewGuest.PrepareCarrier(fixture, Path.Combine(fixture, "state"), carriers[i]);
            var xml = new XmlDocument();
            xml.Load(profile);
            Check(xml.SelectSingleNode("//CIMI").InnerText == ids[i] + "0123456789", "Wrong SIM ICC identity");
            Check(xml.SelectSingleNode("//SIMIO").InnerText == "144,0,00000002", "Wrong MNC length");
        }
        var operatorTable = new XmlDocument();
        operatorTable.Load(map);
        foreach (string id in ids.Concat(new[] { "310260" }))
            Check(operatorTable.SelectNodes("//item[@numeric='" + id + "']").Count == 1, "Duplicate or missing operator");
        Check(File.ReadAllText(template).Contains("310260123456789"), "Modified original SIM profile");
    }

    private static void CheckGuest(string fixture)
    {
        Environment.SetEnvironmentVariable(AdbFixture, fixture);
        string adb = Process.GetCurrentProcess().MainModule.FileName;
        string avd = Directory.CreateDirectory(Path.Combine(fixture, "avd")).FullName;
        string marker = Path.Combine(avd, PreviewGuest.LocaleMarkerName);
        string state = Path.Combine(fixture, "managed-google-apps.txt");
        string guestState = Path.Combine(fixture, "fake-adb-disabled");
        string adbLog = Path.Combine(fixture, "fake-adb-log");
        File.WriteAllLines(guestState, new[] { ManuallyDisabled });
        Environment.SetEnvironmentVariable("ARTEMIS_PREVIEW210_BAD_TIMEZONE", "1");
        Reject<InvalidDataException>(() => PreviewGuest.Initialize(adb, "emulator-5584", avd, fixture, true), "Accepted unverified timezone");
        Check(!File.Exists(marker), "Marked unsuccessful locale setup");
        Environment.SetEnvironmentVariable("ARTEMIS_PREVIEW210_BAD_TIMEZONE", null);
        Environment.SetEnvironmentVariable("ARTEMIS_PREVIEW210_INTERRUPTED_DISABLE", "1");
        Reject<InvalidOperationException>(() => PreviewGuest.Initialize(adb, "emulator-5584", avd, fixture, true), "Ignored interrupted package disable");
        Check(File.Exists(marker) && File.ReadAllLines(state).SequenceEqual(new[] { Managed }), "Lost app state after interrupted ADB");
        Check(File.ReadAllLines(guestState).Contains(Managed), "Fixture did not change app before disconnect");
        Environment.SetEnvironmentVariable("ARTEMIS_PREVIEW210_INTERRUPTED_DISABLE", null);
        File.Delete(adbLog);
        PreviewGuest.Initialize(adb, "emulator-5584", avd, fixture, false);
        Check(File.ReadAllLines(state).Length == 0, "Restored app remains tracked");
        Check(File.ReadAllLines(guestState).SequenceEqual(new[] { ManuallyDisabled }), "Changed a manually disabled app");
        Check(!File.ReadAllText(adbLog).Contains("locale") && !File.ReadAllText(adbLog).Contains("timezone"),
            "Restart tried to reset device language or timezone");
    }

    private static void CheckNetwork(string fixture)
    {
        foreach (string scenario in new[] { "fresh", "upgrade", "custom", "interrupted" })
        {
            string data = Directory.CreateDirectory(Path.Combine(fixture, scenario)).FullName;
            string avd = Directory.CreateDirectory(Path.Combine(data, "avd")).FullName;
            string log = Path.Combine(data, "fake-adb-log");
            string adb = Process.GetCurrentProcess().MainModule.FileName;
            string http = Path.Combine(data, ProbeHttp);
            string https = Path.Combine(data, ProbeHttps);
            string fallback = Path.Combine(data, ProbeFallback);
            Environment.SetEnvironmentVariable(AdbFixture, data);
            File.WriteAllText(Path.Combine(data, "airplane_mode_on"), "0");
            File.WriteAllText(Path.Combine(data, "wifi_on"), scenario == "fresh" ? "1" : "0");
            if (scenario != "fresh") File.WriteAllText(Path.Combine(avd, PreviewGuest.LocaleMarkerName), "1");
            if (scenario == "upgrade") File.WriteAllText(https, "https://www.google.com/generate_204");
            if (scenario == "custom") File.WriteAllText(https, "https://example.com/check");
            if (scenario == "interrupted")
            {
                Environment.SetEnvironmentVariable("ARTEMIS_PREVIEW210_INTERRUPTED_PROBES", "1");
                try { PreviewGuest.Initialize(adb, "emulator-5584", avd, data, false); }
                finally { Environment.SetEnvironmentVariable("ARTEMIS_PREVIEW210_INTERRUPTED_PROBES", null); }
            }

            PreviewGuest.Initialize(adb, "emulator-5584", avd, data, false);
            if (scenario == "custom")
            {
                Check(File.ReadAllText(https) == "https://example.com/check" && !File.Exists(http) && !File.Exists(fallback),
                    "Overrode a custom probe set");
                continue;
            }

            Check(File.Exists(http) && File.ReadAllText(http) == "http://connectivitycheck.platform.hicloud.com/generate_204",
                "Missing Android HTTP probe on " + scenario);
            Check(File.ReadAllText(https) == "https://connectivitycheck.platform.hicloud.com/generate_204", "Missing Android HTTPS probe");
            Check(File.ReadAllText(fallback) == "http://connect.rom.miui.com/generate_204", "Missing Android fallback probe");
            string[] commands = File.ReadAllLines(log);
            var wifiChanges = commands.Where(command => command.StartsWith("cmd wifi set-wifi-enabled ")).ToArray();
            string[] expected = scenario == "fresh" ? new[] { "cmd wifi set-wifi-enabled disabled", "cmd wifi set-wifi-enabled enabled" } : new string[0];
            Check(wifiChanges.SequenceEqual(expected), "Wrong Wi-Fi refresh for " + scenario);
            if (scenario == "upgrade") Check(!commands.Any(command => command.Contains("locale") || command.Contains("timezone")), "Reset an upgraded guest's locale");

            File.Delete(https);
            PreviewGuest.Initialize(adb, "emulator-5584", avd, data, false);
            Check(!File.Exists(https), "Startup reset a subsequent Android network preference");
        }
    }

    private static void CheckDefaultWifi(string fixture)
    {
        string data = Directory.CreateDirectory(Path.Combine(fixture, "default-wifi")).FullName;
        string avd = Directory.CreateDirectory(Path.Combine(data, "avd")).FullName;
        string log = Path.Combine(data, "fake-adb-log");
        string adb = Process.GetCurrentProcess().MainModule.FileName;
        File.WriteAllText(Path.Combine(avd, PreviewGuest.LocaleMarkerName), "1");
        File.WriteAllText(Path.Combine(data, "wifi_on"), "1");
        File.WriteAllText(Path.Combine(data, "airplane_mode_on"), "0");
        File.WriteAllText(Path.Combine(data, "wifi-status"), "Wifi is not connected");
        Environment.SetEnvironmentVariable(AdbFixture, data);
        PreviewGuest.Initialize(adb, "emulator-5584", avd, data, false);
        const string connect = "cmd wifi connect-network AndroidWifi open";
        Check(File.ReadAllLines(log).Contains(connect), "The default Wi-Fi was not restored on an empty disconnected guest.");

        File.Delete(log);
        File.WriteAllText(Path.Combine(data, "wifi-networks"), "Network Id     SSID       Security type\n1    UserNetwork    WPA2");
        PreviewGuest.Initialize(adb, "emulator-5584", avd, data, false);
        Check(!File.ReadAllLines(log).Contains(connect), "Default Wi-Fi superseded the user's saved network.");

        File.Delete(log);
        File.Delete(Path.Combine(data, "wifi-networks"));
        File.WriteAllText(Path.Combine(data, "airplane_mode_on"), "1");
        PreviewGuest.Initialize(adb, "emulator-5584", avd, data, false);
        Check(!File.ReadAllLines(log).Contains(connect), "Default Wi-Fi connected in airplane mode.");
    }

    private static int FakeAdb(string[] args)
    {
        const string docs = "com.google.android.apps.docs";
        if (!args.Take(5).SequenceEqual(new[] { "-P", "5043", "-s", "127.0.0.1:5585", "shell" })) return 95;
        string fixture = Environment.GetEnvironmentVariable(AdbFixture);
        string command = String.Join(" ", args.Skip(5));
        File.AppendAllLines(Path.Combine(fixture, "fake-adb-log"), new[] { command });
        string guestState = Path.Combine(fixture, "fake-adb-disabled");
        switch (command)
        {
            case "cmd locale set-device-locale zh-Hans-CN":
            case "settings put global auto_time_zone 0":
            case "cmd alarm set-timezone Asia/Shanghai":
                return 0;
            case "cmd locale get-device-locale":
                Console.WriteLine("Device locale: zh-Hans-CN");
                return 0;
            case "getprop persist.sys.timezone":
                Console.WriteLine(Environment.GetEnvironmentVariable("ARTEMIS_PREVIEW210_BAD_TIMEZONE") == null ? "Asia/Shanghai" : "Etc/UTC");
                return 0;
            case "pm list packages --user 0":
                Console.WriteLine("package:" + Managed);
                Console.WriteLine("package:" + ManuallyDisabled);
                return 0;
            case "pm list packages -d --user 0":
                foreach (string app in File.ReadAllLines(guestState)) Console.WriteLine("package:" + app);
                return 0;
            case "pm disable-user --user 0 " + docs:
                File.AppendAllLines(guestState, new[] { Managed });
                Console.WriteLine("Package " + Managed + " new state: disabled-user");
                return Environment.GetEnvironmentVariable("ARTEMIS_PREVIEW210_INTERRUPTED_DISABLE") == null ? 0 : 1;
            case "pm enable --user 0 " + docs:
                File.WriteAllLines(guestState, new[] { ManuallyDisabled });
                Console.WriteLine("Package " + Managed + " new state: enabled");
                return 0;
            case "cmd wifi set-wifi-enabled enabled":
            case "cmd wifi set-wifi-enabled disabled":
                File.WriteAllText(Path.Combine(fixture, "wifi_on"), command.EndsWith("enabled") ? "1" : "0");
                return 0;
            case "cmd wifi status":
                string status = Path.Combine(fixture, "wifi-status");
                Console.WriteLine(File.Exists(status) ? File.ReadAllText(status) : "Wifi is connected to AndroidWifi");
                return 0;
            case "cmd wifi list-networks":
                string networks = Path.Combine(fixture, "wifi-networks");
                Console.WriteLine(File.Exists(networks) ? File.ReadAllText(networks) : "No networks");
                return 0;
            case "cmd wifi connect-network AndroidWifi open":
                Console.WriteLine("Connection initiated");
                return 0;
            default:
                if (command.StartsWith("settings get global "))
                {
                    string path = Path.Combine(fixture, args[8]);
                    Console.WriteLine(File.Exists(path) ? File.ReadAllText(path) : "null");
                    return 0;
                }
                if (command.StartsWith("settings put global "))
                {
                    if (args[8] == ProbeHttps && Environment.GetEnvironmentVariable("ARTEMIS_PREVIEW210_INTERRUPTED_PROBES") != null) return 1;
                    File.WriteAllText(Path.Combine(fixture, args[8]), args[9]);
                    return 0;
                }
                Console.Error.WriteLine("Unexpected fixture ADB command: " + command);
                return 96;
        }
    }

    private static void CheckSharedAdb()
    {
        const int consolePort = 5584;
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        listener = new TcpListener(IPAddress.Loopback, port);
        using (var registration = new PreviewAdbRegistration(consolePort, port))
        {
            // ARTEMIS can start after the emulator and can restart its ADB server.
            Thread.Sleep(250);
            listener.Start();
            try
            {
                ReplyToAdb(listener, "host:devices", "another-device\tdevice\n");
                ReplyToAdb(listener, "host:connect:127.0.0.1:5585", "connected to 127.0.0.1:5585");
                ReplyToAdb(listener, "host:devices", "emulator-5584\tdevice\n");
                ReplyToAdb(listener, "host:devices", "");
                ReplyToAdb(listener, "host:connect:127.0.0.1:5585", "connected to 127.0.0.1:5585");
            }
            finally { listener.Stop(); }
        }
    }

    private static void ReplyToAdb(TcpListener listener, string expected, string response)
    {
        Task<TcpClient> pending = listener.AcceptTcpClientAsync();
        Check(pending.Wait(8000), "Timed out waiting for " + expected);
        using (TcpClient client = pending.Result)
        using (NetworkStream stream = client.GetStream())
        using (var reader = new BinaryReader(stream))
        {
            stream.ReadTimeout = 2000;
            int length = Convert.ToInt32(Encoding.ASCII.GetString(reader.ReadBytes(4)), 16);
            string request = Encoding.ASCII.GetString(reader.ReadBytes(length));
            Check(request == expected, "Unexpected ADB request: " + request + " (expected " + expected + ")");
            byte[] payload = Encoding.ASCII.GetBytes("OKAY" + response.Length.ToString("X4") + response);
            stream.Write(payload, 0, 3);
            stream.Write(payload, 3, payload.Length - 3);
        }
    }

    private static void CheckGraphics(string fixture)
    {
        var intel = new PreviewGraphicsDevice("Intel(R) UHD Graphics 770", @"PCI\VEN_8086&DEV_A780\1");
        var amd = new PreviewGraphicsDevice("AMD Radeon RX 7900 XTX", @"PCI\VEN_1002&DEV_744C\2");
        var disabled = new PreviewGraphicsDevice("Intel(R) Arc A750", @"PCI\VEN_8086&DEV_56A1\3", false);
        var sameName = new PreviewGraphicsDevice(amd.Name, @"PCI\VEN_1002&DEV_744C\4");
        var devices = new[] { intel, amd, disabled };
        var host = PreviewGraphics.GetCandidates("auto", "");
        Check(host.Select(candidate => candidate.Mode).SequenceEqual(new[] { "host", "lavapipe" }), "Wrong automatic renderer order");
        Check(host[0].Environment["ANDROID_EMU_VK_SELECT_GPU"] == null, "Inherited a GPU override");
        var apu = new VulkanAdapter(0x1002, 1, "AMD Radeon(TM) Graphics");
        var radeon = new VulkanAdapter(0x1002, 2, "AMD Radeon RX 9070 XT");
        var integrated = new VulkanAdapter(0x8086, 1, "Intel Graphics");
        var discrete = new VulkanAdapter(0x10de, 2, "NVIDIA GeForce RTX 3080 Ti");
        var fake = new VulkanAdapter(0x1002, 4, "llvmpipe");
        var auto = PreviewGraphics.AutoHardware(new[] { apu, fake, radeon });
        Check(auto.Length==4 && auto[0].ExpectedAdapter==radeon.Name && auto[1].ExpectedAdapter==apu.Name &&
            auto[0].ExpectedVendor=="1002" && auto[2].ExpectedAdapter==null && auto[3].Mode=="lavapipe","AMD hybrid order or fallback");
        Check(PreviewGraphics.AutoHardware(new[] { integrated, radeon })[0].ExpectedAdapter==radeon.Name,"Intel CPU+Radeon");
        Check(PreviewGraphics.AutoHardware(new[] { apu, discrete })[0].ExpectedAdapter==discrete.Name,"Ryzen iGPU displaced discrete GPU");
        Check(PreviewGraphics.AutoHardware(new[] { apu })[0].Environment["ANDROID_EMU_VK_SELECT_GPU"]==apu.Name,"Generic AMD iGPU name");
        Check(PreviewGraphics.AutoHardware(new[] { apu,apu })[0].ExpectedAdapter==null,"Ambiguous name");
        Check(PreviewGraphics.AutoHardware(new[] { discrete,discrete,apu })[1].ExpectedAdapter==apu.Name,"Lost AMD fallback on duplicate adapter");
        Check(PreviewGraphics.AutoHardware(new[] { integrated, discrete, fake }).Length==2,"Unexpected non-AMD override");
        Check(PreviewGraphics.AutoHardware(new VulkanAdapter[0]).Length==2,"No-Vulkan fallback");
        Check(PreviewGraphics.GetCandidates("host", "")[0].Key == "vulkan", "Lost legacy host preference");
        Check(PreviewGraphics.GetCandidates("swiftshader", "")[0].Key == "lavapipe", "Lost legacy software preference");
        var target = PreviewGraphics.GetCandidates("vulkan_intel", "", devices)[0];
        Check(target.Environment["ANDROID_EMU_VK_SELECT_GPU"] == intel.Name, "Wrong WMI device environment");
        var explicitAmd = PreviewGraphics.GetCandidates("vulkan_amd", amd.Id.ToLowerInvariant(), devices)[0];
        Check(explicitAmd.Environment["ANDROID_EMU_VK_SELECT_GPU"] == amd.Name, "Wrong exact PCI selection");
        Reject<InvalidOperationException>(() => PreviewGraphics.GetCandidates("vulkan_amd", intel.Id, devices), "Accepted another vendor's PCI ID");
        Reject<InvalidOperationException>(() => PreviewGraphics.GetCandidates("vulkan_amd", amd.Id, new[] { amd, sameName }), "Accepted ambiguous Vulkan device name");

        string standardOutput = Path.Combine(fixture, "stdout.log");
        string standardError = Path.Combine(fixture, "stderr.log");
        File.WriteAllLines(standardOutput, new[] { "| Graphics Adapter Vendor Intel Corporation (Vendor 0x8086)",
            "| Graphics Adapter " + intel.Name, "| Graphics API Version Vulkan 1.4.344", "| Graphics Adapter Id 0xa780" });
        Check(PreviewGraphics.ParseActiveGraphics(target, standardOutput, standardError) == null, "Accepted an unfinished renderer");
        File.WriteAllText(standardError, "| Gfxstream initialized successfully!");
        Reject<InvalidDataException>(() => PreviewGraphics.ParseActiveGraphics(auto[0], standardOutput, standardError), "Wrong auto AMD vendor");
        string amdOutput=Path.Combine(fixture,"amd.log");
        File.WriteAllLines(amdOutput,new[] { "| Graphics Adapter Vendor Advanced Micro Devices, Inc. (Vendor 0x1002)",
            "| Graphics Adapter "+radeon.Name, "| Graphics API Version Vulkan 1.4.300" });
        Check(PreviewGraphics.ParseActiveGraphics(auto[0],amdOutput,standardError)==radeon.Name,"Correct AMD adapter rejected");
        Reject<InvalidDataException>(() => PreviewGraphics.ParseActiveGraphics(auto[1],amdOutput,standardError), "Wrong Radeon selected");
        Check(PreviewGraphics.ParseActiveGraphics(target, standardOutput, standardError) == intel.Name, "Wrong observed Intel adapter");
        Reject<InvalidDataException>(() => PreviewGraphics.ParseActiveGraphics(explicitAmd, standardOutput, standardError), "Accepted Intel log for AMD Vulkan");
        Reject<InvalidDataException>(() => PreviewGraphics.ParseActiveGraphics(host[1], standardOutput, standardError), "Accepted hardware device for Lavapipe");
        File.WriteAllLines(standardOutput, new[] { "| Graphics Adapter llvmpipe (LLVM 21.1.8, 256 bits)", "| Graphics API Version Vulkan 1.4.368" });
        Check(PreviewGraphics.ParseActiveGraphics(host[1], standardOutput, standardError).StartsWith("llvmpipe"), "Rejected Lavapipe");
        Reject<InvalidDataException>(() => PreviewGraphics.ParseActiveGraphics(host[0], standardOutput, standardError), "Accepted software fallback as hardware");
        File.WriteAllLines(standardOutput, new[] { "| Graphics Adapter " + intel.Name, "| Graphics API Version OpenGL 4.6" });
        Reject<InvalidDataException>(() => PreviewGraphics.ParseActiveGraphics(host[0], standardOutput, standardError), "Accepted OpenGL render API");
    }
}
