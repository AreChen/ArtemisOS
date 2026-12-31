using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Management;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using ArtemisOS.Preview;

namespace ArtemisOS.Frontend
{
    internal sealed class PreviewRuntime : IDisposable
    {
        private const string AvdName = "ArtemisOS_20_GoogleApis_Lab";
        private const string AdbPort = "5043";
        private readonly FrontendOptions options;
        private readonly FrontendPaths paths;
        private readonly bool externalDisplay;
        private readonly Action<string> log;
        private readonly Action onUpdateShutdown;
        private string Serial { get { return "emulator-" + options.Port.ToString(CultureInfo.InvariantCulture); } }
        private string Transport { get { return DeviceClient.TransportSerial(Serial, true); } }
        private PreviewAdbRegistration adbRegistration;
        private PreviewUpdateChannel updateChannel;
#if ARTEMIS_ENGINE
        private InstanceHealth health;
#endif
        private NativeProcess wrapper;
        private long wrapperStarted;
        private bool classic;
        public ProcessIdentity Engine { get; private set; }
        public string ActualRenderer { get; private set; }

        public PreviewRuntime(FrontendOptions options, bool externalDisplay, Action<string> log, Action onUpdateShutdown = null)
        {
            this.options = options;
            this.externalDisplay = externalDisplay;
            this.log = log;
            this.onUpdateShutdown = onUpdateShutdown;
            // From 37.1.11 on, the next-gen runtime no longer includes the standalone Qt UI.
            paths = new FrontendPaths(options.Root, true, null, externalDisplay || options.Headless);
        }

        public void Start(CancellationToken cancellation)
        {
            string updateHash;
            using (var sha = SHA256.Create())
                updateHash = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(paths.Root.ToLowerInvariant())))
                    .Replace("-", "").Substring(0, 24);
            // Keep a common lock while choosing and binding a pair, including
            // when another installed copy still uses the original default port.
            using (var startup = new Mutex(false, @"Local\ArtemisOS-2-Startup-" + CommandLine.PreviewDefaultPort))
            using (var update = new Mutex(false, @"Local\ArtemisOS-Update-" + updateHash)) {
                bool globalHeld = false, updateHeld = false;
                Action release = delegate {
                    if (updateHeld) { update.ReleaseMutex(); updateHeld = false; }
                    if (globalHeld) { startup.ReleaseMutex(); globalHeld = false; }
                };
                try {
                    EnterMutex(startup, cancellation);
                    globalHeld = true;
                    EnterMutex(update, cancellation);
                    updateHeld = true;
                    try { StartLocked(cancellation, release); }
                    catch {
                        try { Stop(); }
                        catch (Exception error) { log("Startup cleanup: " + error.Message); }
                        throw;
                    }
                }
                finally { release(); }
            }
        }

        private static void EnterMutex(Mutex mutex, CancellationToken cancellation)
        {
            var deadline = DateTime.UtcNow.AddMinutes(3);
            while (DateTime.UtcNow < deadline) {
                cancellation.ThrowIfCancellationRequested();
                try { if (mutex.WaitOne(250)) return; }
                catch (AbandonedMutexException) { return; }
            }
            throw new IOException("安装或更新正在进行，请稍后再启动 ArtemisOS。");
        }

        private void StartLocked(CancellationToken cancellation, Action release)
        {
            var settings = PreviewSettings.Load(options.Home);
            var display = options.PreviewDisplay.Width > 0 ? options.PreviewDisplay : PreviewSettings.ActiveDisplay(settings);
            string data = Directory.CreateDirectory(Path.Combine(options.Home, "data")).FullName;
            if (File.Exists(Path.Combine(paths.Root, "data", "update", "pending", "applying.flag")))
                throw new IOException("有一项 Windows 更新尚未完成，请从原安装目录先运行更新恢复。");
            string sdk = Path.Combine(paths.Root, "sdk");
            string image = Path.Combine(sdk, @"system-images\android-37.0\google_apis\x86_64");
            string properties = Path.Combine(paths.EmulatorDir, "source.properties");
            foreach (string path in new[] { paths.Adb, paths.EmulatorExe, properties,
                Path.Combine(image, "source.properties"),
                Path.Combine(image, "kernel-ranchu"), Path.Combine(image, "ramdisk.img"),
                Path.Combine(image, "system.img"), Path.Combine(image, "vendor.img") })
                if (!File.Exists(path)) throw new FileNotFoundException("ArtemisOS 安装不完整：" + path);
            string[] runtimeVersion = File.ReadAllLines(properties);
            classic = Array.IndexOf(runtimeVersion, "Pkg.Path=emulator") >= 0 &&
                Array.IndexOf(runtimeVersion, "Pkg.Revision=37.3.10") >= 0 &&
                Array.IndexOf(runtimeVersion, "Pkg.BuildId=16970787") >= 0;
            bool embedded = Path.GetFileName(paths.EmulatorDir)=="engine";
            bool supported = embedded
                ? Array.IndexOf(runtimeVersion, "Pkg.Path=emulators;17269585") >= 0 && Array.IndexOf(runtimeVersion, "Pkg.Revision=37.1.12") >= 0
                : classic || (Array.IndexOf(runtimeVersion, "Pkg.Path=emulators;16969890") >= 0 && Array.IndexOf(runtimeVersion, "Pkg.Revision=37.1.10") >= 0);
            if (!supported)
                throw new InvalidDataException("ArtemisOS 的 Windows 模拟器运行时版本不匹配。");
            string engineFile = Path.Combine(paths.EmulatorDir, classic ? @"qemu\windows-x86_64\qemu-system-x86_64.exe" : @"bin\qemu-system-x86_64.exe");
            if (!File.Exists(engineFile)) throw new FileNotFoundException("ArtemisOS 安装不完整：" + engineFile);
            if (classic) PreviewGraphics.ValidateClassicProvider(paths.EmulatorDir);
            log(embedded ? "Runtime: next-generation 37.1.12 (17269585)" : classic ? "Runtime: classic 37.3.10 (16970787)" : "Runtime: next-generation 37.1.10 (16969890)");
            if (!classic) HostHardware.CheckAmdVirtualization(log);
            var failedPorts = new HashSet<int>();
            SelectPorts(failedPorts);
            var environment = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
                { "ANDROID_SDK_ROOT", sdk }, { "ANDROID_HOME", sdk },
                { "ANDROID_AVD_HOME", Directory.CreateDirectory(Path.Combine(options.Home, "avd")).FullName },
                { "ANDROID_USER_HOME", Directory.CreateDirectory(Path.Combine(options.Home, "android-user")).FullName },
                { "TEMP", Directory.CreateDirectory(Path.Combine(options.Home, "temp")).FullName },
                { "VK_LOADER_LAYERS_DISABLE", "~implicit~" }
            };
            environment["ANDROID_EMULATOR_HOME"] = environment["ANDROID_USER_HOME"];
            environment["TMP"] = environment["TEMP"];
            string nameId = options.Instance == 1 ? AvdName : "ArtemisOS17_" + options.Instance.ToString("00");
            string avd = ConfigureAvd(environment["ANDROID_AVD_HOME"], settings, display, nameId);
            string carrier = PreviewGuest.PrepareCarrier(image, data, settings.Carrier);
            string logs = Directory.CreateDirectory(Path.Combine(options.Home, "logs")).FullName;
            string graphics = options.Graphics == "auto" ? settings.Graphics : options.Graphics;
            var candidates = PreviewGraphics.GetCandidates(graphics, settings.GraphicsDevice);
            if (!classic && PreviewGraphics.NormalizeMode(graphics)=="auto" && options.PreviewNative)
                candidates=PreviewGraphics.AutoHardware(HostHardware.ReadAdapters(log));
            if (classic) candidates = PreviewGraphics.ForClassic(candidates);
            cancellation.ThrowIfCancellationRequested();
            if (!Adb(15000, "start-server").Success) throw new IOException("无法启动 ArtemisOS ADB 服务。");

            Exception lastFailure = null;
            for (int graphicsIndex = 0; graphicsIndex < candidates.Length;) {
                var candidate = candidates[graphicsIndex];
                cancellation.ThrowIfCancellationRequested();
                SelectPorts(failedPorts);
                Adb(5000, "disconnect", Transport);
                string name = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture) + "-" + candidate.Key;
                string output = Path.Combine(logs, name + ".stdout.log"), error = Path.Combine(logs, name + ".stderr.log");
                var args = new List<string> { "-avd", nameId, "-gpu", candidate.Mode,
                    "-no-boot-anim", "-no-snapshot", "-no-metrics", "-icc-profile", carrier, "-verbose", "-accel", "on" };
                if (options.Port == CommandLine.PreviewDefaultPort) args.AddRange(new[] { "-port", options.Port.ToString(CultureInfo.InvariantCulture) });
                else args.AddRange(new[] { "-ports", String.Format(CultureInfo.InvariantCulture, "{0},{1}", options.Port, options.Port + 1) });
                if (classic) {
                    args.AddRange(new[] { "-feature", "-Vulkan" });
                    // Next-generation QEMU uses userdata.img(.qcow2); classic defaults
                    // to userdata-qemu.img(.qcow2). Select the existing family explicitly.
                    args.AddRange(new[] { "-data", ClassicDataPath(avd) });
                }
                if (!File.Exists(Path.Combine(avd, PreviewGuest.LocaleMarkerName))) args.AddRange(new[] { "-timezone", "Asia/Shanghai" });
                if (settings.VideoCompat) args.AddRange(new[] { "-feature", "-HardwareDecoder" });
                if (options.Headless || externalDisplay) args.Add("-no-window");
                if (options.Headless) args.Add("-no-audio");
                if (classic) args.Add("-qemu");
                args.AddRange(new[] { "-append", "androidboot.serialconsole=0 androidboot.artemis_test_console=1" });
                foreach (var entry in candidate.Environment) environment[entry.Key] = entry.Value;
                log("Starting " + candidate.Label + (candidate.ExpectedAdapter==null ? "" : " / "+candidate.ExpectedAdapter) + " / " + display.Width + "x" + display.Height + " / " + Serial + ": " + output);
                bool rendererReady = false;
                try {
                    StartEngine(environment, args, output, error);
                    string adapter = WaitForRenderer(candidate, output, error, cancellation);
                    ActualRenderer = candidate.Label + " · " + adapter;
                    rendererReady = true;
                    // The verified child now owns its port pair and blocks in-place updates.
                    // Android's cold boot and initial provisioning can overlap across guests.
                    release();
                    WaitForAndroid(cancellation);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) {
                    string stdout = ReadStartupLogTail(output), stderr = ReadStartupLogTail(error);
                    var whpx = Regex.Match(stdout + "\n" + stderr, @"\bWHPX: Unexpected VP exit code [0-9]+\b",
                        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
                    bool portFailed = !rendererReady && (stdout.Contains("Failed to set ports:") || stderr.Contains("Failed to set ports:"));
                    string reason = whpx.Success ? "Windows 虚拟 CPU 执行异常。\n" + whpx.Value :
                        portFailed ? "Windows 无法绑定 Android 端口 " + options.Port + "/" + (options.Port + 1) + "。" : ex.Message;
                    lastFailure = new IOException(reason + "\n启动日志：" + output + "\n" + error, ex);
                    log("Startup failed: " + lastFailure.Message);
                    if (whpx.Success || rendererReady) throw lastFailure;
                    Stop();
                    if (portFailed) {
                        if (options.FixedPort || failedPorts.Count >= 2) throw lastFailure;
                        failedPorts.Add(options.Port);
                    } else {
                        graphicsIndex++;
                    }
                    continue;
                }
                PreviewGuest.Initialize(paths.Adb, Serial, avd, data, settings.Cleanup, log);
                cancellation.ThrowIfCancellationRequested();
                PreviewGuest.EnsureGallery(paths.Adb, Serial, avd, paths.Root, log);
                cancellation.ThrowIfCancellationRequested();
                if (!NativeDisplay.Matches(Engine)) throw new IOException("Android 后台已退出。");
                adbRegistration = new PreviewAdbRegistration(options.Port);
                if (options.Host != null) options.Host.Ready(Engine);
#if ARTEMIS_ENGINE
                // Only the VM owner samples. Reopening the workspace or attaching
                // another display must never start a second sampler.
                if (options.Host != null) {
                    string target = Transport;
                    health = new InstanceHealth(options.Home, Engine.Pid, Engine.StartTimeUtcTicks,
                        delegate(string command) {
                            var result = Adb(3500, "-s", target, "shell", command);
                            return result.Success ? result.Output : null;
                        });
                }
#endif
                if (options.Instance == 1 && !options.Sidecar && !options.Headless && !options.KeepBackend) {
                    try { updateChannel = new PreviewUpdateChannel(options, Engine, onUpdateShutdown); }
                    catch (Exception ex) { log("Android 更新入口未启动：" + ex.Message); }
                }
                log("Android ready: " + ActualRenderer);
                return;
            }
            throw lastFailure ?? new IOException("没有可用的模拟器渲染配置。");
        }

        private static string ReadStartupLogTail(string path)
        {
            // Read just the end of this attempt, even if the writer is still closing it.
            try {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) {
                    stream.Position = Math.Max(0, stream.Length - 65536);
                    using (var reader = new StreamReader(stream)) return reader.ReadToEnd();
                }
            }
            catch (IOException) { return String.Empty; }
            catch (UnauthorizedAccessException) { return String.Empty; }
        }

        private static string ConfigureAvd(string home, PreviewSettings settings, PreviewDisplay display, string nameId)
        {
            string path = Directory.CreateDirectory(Path.Combine(home, nameId + ".avd")).FullName;
            WriteLines(Path.Combine(home, nameId + ".ini"), new[] { "avd.ini.encoding=UTF-8", "path=" + path, "target=android-37.0" });
            string config = Path.Combine(path, "config.ini");
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
                { "AvdId", nameId }, { "PlayStore.enabled", "false" }, { "abi.type", "x86_64" },
                { "avd.ini.displayname", "ArtemisOS" }, { "avd.ini.encoding", "UTF-8" },
                { "disk.dataPartition.size", "8G" }, { "fastboot.forceColdBoot", "yes" },
                { "hw.audioInput", "no" }, { "hw.camera.back", "none" }, { "hw.camera.front", "none" },
                { "hw.cpu.arch", "x86_64" }, { "hw.device.manufacturer", "Google" }, { "hw.device.name", "pixel_8" },
                { "hw.gpu.enabled", "yes" }, { "hw.gpu.mode", "auto" }, { "hw.keyboard", "yes" }, { "hw.mainKeys", "no" },
                { "image.sysdir.1", "system-images/android-37.0/google_apis/x86_64/" }, { "runtime.network.latency", "none" },
                { "runtime.network.speed", "full" }, { "showDeviceFrame", "no" }, { "sdcard.size", "1024M" },
                { "skin.dynamic", "yes" }, { "tag.id", "google_apis" }, { "target", "android-37.0" }, { "vm.heapSize", "256" }
            };
            if (File.Exists(config))
                foreach (string line in File.ReadLines(config)) {
                    int separator = line.IndexOf('=');
                    if (separator > 0) values[line.Substring(0, separator).Trim()] = line.Substring(separator + 1).Trim();
                }
            values["image.sysdir.1"] = "system-images/android-37.0/google_apis/x86_64/";
            values["avd.ini.displayname"] = "ArtemisOS";
            values["hw.cpu.ncore"] = settings.CpuCount.ToString(CultureInfo.InvariantCulture);
            values["hw.ramSize"] = settings.MemoryMiB.ToString(CultureInfo.InvariantCulture);
            values["hw.lcd.width"] = display.Width.ToString(CultureInfo.InvariantCulture);
            values["hw.lcd.height"] = display.Height.ToString(CultureInfo.InvariantCulture);
            values["hw.lcd.density"] = display.Density.ToString(CultureInfo.InvariantCulture);
            values["skin.name"] = values["hw.lcd.width"] + "x" + values["hw.lcd.height"];
            values["hw.sdCard"] = "yes";
            values["hw.lcd.vsync"] = "60";
            var lines = new List<string>(values.Count);
            foreach (var entry in values) lines.Add(entry.Key + "=" + entry.Value);
            WriteLines(config, lines);
            return path;
        }

        private static void WriteLines(string path, IEnumerable<string> lines)
        {
            string temporary = path + ".tmp";
            try {
                File.WriteAllLines(temporary, lines, new UTF8Encoding(false));
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }

        private void StartEngine(Dictionary<string, string> environment, List<string> arguments, string output, string error)
        {
            var previous = new Dictionary<string, string>();
            try {
                foreach (var entry in environment) {
                    previous[entry.Key] = Environment.GetEnvironmentVariable(entry.Key);
                    Environment.SetEnvironmentVariable(entry.Key, entry.Value);
                }
                wrapper = NativeProcess.Start(paths.EmulatorExe, CommandLine.Join(arguments), paths.EmulatorDir, output, error);
                wrapperStarted = wrapper.StartTime.ToUniversalTime().Ticks;
            }
            finally {
                foreach (var entry in previous) Environment.SetEnvironmentVariable(entry.Key, entry.Value);
            }
        }

        private string WaitForRenderer(PreviewGraphicsCandidate candidate, string output, string error, CancellationToken cancellation)
        {
            var deadline = DateTime.UtcNow.AddMinutes(3);
            string active = null;
            while (!wrapper.HasExited && DateTime.UtcNow < deadline) {
                cancellation.ThrowIfCancellationRequested();
                if (active == null) active = classic ? PreviewGraphics.ParseClassicGraphics(candidate, output, error) : PreviewGraphics.ParseActiveGraphics(candidate, output, error);
                if (active != null) {
                    Engine = FindEngine();
                    if (Engine != null) return active;
                }
                cancellation.WaitHandle.WaitOne(1000);
            }
            cancellation.ThrowIfCancellationRequested();
            throw new IOException(wrapper.HasExited ? "模拟器在启动期间退出，Windows 进程退出码 " + wrapper.ExitCode + "。" : "Vulkan 初始化超时。");
        }

        private void WaitForAndroid(CancellationToken cancellation)
        {
            var deadline = DateTime.UtcNow.AddMinutes(12);
            string transport = Transport;
            while (NativeDisplay.Matches(Engine) && DateTime.UtcNow < deadline) {
                cancellation.ThrowIfCancellationRequested();
                var boot = Adb(5000, "-s", transport, "shell", "getprop", "sys.boot_completed");
                if (boot.Success && boot.Output.Trim() == "1") return;
                if (!boot.Success) Adb(5000, "connect", transport);
                cancellation.WaitHandle.WaitOne(1000);
            }
            cancellation.ThrowIfCancellationRequested();
            throw new IOException(NativeDisplay.Matches(Engine) ? "Android 启动超时。" : "Android 后台在启动期间退出。");
        }

        private CommandResult Adb(int timeout, params string[] args)
        {
            var scoped = new List<string> { "-P", AdbPort };
            scoped.AddRange(args);
            return ProcessRunner.Run(paths.Adb, scoped, timeout);
        }

        private void SelectPorts(HashSet<int> failedPorts)
        {
            int preferred = options.Port;
            if (!failedPorts.Contains(preferred) && CanBindPair(preferred)) return;
            if (options.FixedPort)
                throw new IOException("Windows 已占用或保留指定的 Android 端口 " + preferred + "/" + (preferred + 1) + "。");
            // Keep the other instances' default pairs free, including guests that are stopped.
            for (int port = InstanceHost.Port(InstanceHost.Limit) + 2; port <= CommandLine.PreviewLastPort; port += 2) {
                if (port == preferred || failedPorts.Contains(port) || !CanBindPair(port)) continue;
                options.Port = port;
                log("Windows 端口 " + preferred + "/" + (preferred + 1) + " 无法使用，改用 " + port + "/" + (port + 1) + "。");
                return;
            }
            throw new IOException("Windows 没有可用的 Android 本地端口对（5584–6499）。");
        }

        private static bool CanBindPair(int port)
        {
            // A TCP listener list omits Windows excluded ports. Use the same
            // IPv4 loopback endpoints used by the console and ADB transport.
            return CanListen(port) && CanListen(port + 1);
        }

        private static bool CanListen(int port)
        {
            using (var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp)) {
                try {
                    socket.ExclusiveAddressUse = true;
                    socket.Bind(new IPEndPoint(IPAddress.Loopback, port));
                    socket.Listen(1);
                    return true;
                }
                catch (SocketException) { return false; }
            }
        }

        private ProcessIdentity FindEngine()
        {
            if (wrapper == null || wrapperStarted == 0) return null;
            string executable = Path.Combine(paths.EmulatorDir, classic ? @"qemu\windows-x86_64\qemu-system-x86_64" : @"bin\qemu-system-x86_64");
            using (var query = new ManagementObjectSearcher("SELECT ProcessId FROM Win32_Process WHERE ParentProcessId=" + wrapper.Id))
            using (var results = query.Get()) foreach (ManagementObject row in results) using (row) {
                try {
                    var identity = ProcessIdentity.Capture(Convert.ToInt32(row["ProcessId"]));
                    if (identity.ParentPid == wrapper.Id && identity.StartTimeUtcTicks >= wrapperStarted &&
                        (identity.Path.Equals(executable + ".exe", StringComparison.OrdinalIgnoreCase) ||
                         (classic && identity.Path.Equals(executable + "-headless.exe", StringComparison.OrdinalIgnoreCase))) &&
                        MatchesInstance(identity.CommandLine, options.Port, classic)) return identity;
                }
                catch (ArgumentException) { }
                catch (InvalidOperationException) { }
            }
            return null;
        }

        internal static bool MatchesInstance(string commandLine, int port, bool classic)
        {
            string pattern = classic ? @"(?:^|\s|\x22)(?:-port(?:\x22)?\s+(?:\x22)?" + port +
                @"|(?:-ports|-android-ports)(?:\x22)?\s+(?:\x22)?" + port + "," + (port + 1) + @")(?:\x22)?(?:\s|$)"
                : @"(?:\s|\x22)avdstart,serial_number=" + port + ",adb_port=" + (port + 1) + ",";
            return Regex.IsMatch(commandLine ?? "", pattern, RegexOptions.CultureInvariant);
        }

        internal static string ClassicDataPath(string avd)
        {
            string versionFile = Path.Combine(avd, "qemu-version.txt");
            if (File.Exists(versionFile)) {
                int version;
                if (!Int32.TryParse(File.ReadAllText(versionFile).Trim(), out version) || version > 2)
                    throw new IOException("此 Android 实例由新一代引擎创建，尚不能直接切换经典引擎。已保留原数据；请先完成经过验证的数据迁移，或在独立目录测试全新实例。");
            }
            bool nextData = File.Exists(Path.Combine(avd, "userdata.img.qcow2"));
            bool classicData = File.Exists(Path.Combine(avd, "userdata-qemu.img.qcow2"));
            if (nextData && classicData)
                throw new IOException("检测到两组 Android 用户数据，请先备份并确认数据来源，已停止启动以避免加载错误的数据。");
            string path = Path.Combine(avd, classicData ? "userdata-qemu.img" : "userdata.img");
            if ((nextData || classicData) && !File.Exists(path))
                throw new FileNotFoundException("Android 用户数据的基础镜像缺失，请先恢复数据备份：" + path);
            return path;
        }

        public void WaitForExit()
        {
            while (NativeDisplay.Matches(Engine) && (options.Host == null || !options.Host.Token.IsCancellationRequested)) {
                if (updateChannel == null) Thread.Sleep(500);
                else if (updateChannel.WaitForShutdown(500)) return;
            }
        }

        public void Stop()
        {
#if ARTEMIS_ENGINE
            if (health != null) { health.Dispose(); health = null; }
#endif
            if (options.Host != null) options.Host.ClearReady();
            if (updateChannel != null) {
                updateChannel.Dispose();
                updateChannel = null;
            }
            if (adbRegistration != null) {
                if (NativeDisplay.Matches(Engine)) adbRegistration.DisconnectTarget();
                else adbRegistration.Dispose();
                adbRegistration = null;
            }
            if (wrapper == null) return;
            var engine = Engine ?? FindEngine();
            if (NativeDisplay.Matches(engine)) {
                Adb(5000, "-s", Transport, "shell", "reboot", "-p");
                var deadline = DateTime.UtcNow.AddSeconds(8);
                while (NativeDisplay.Matches(engine) && DateTime.UtcNow < deadline) Thread.Sleep(100);
                NativeDisplay.StopIdentity(engine);
            }
            if (!wrapper.WaitForExit(2000)) {
                wrapper.Kill();
                if (!wrapper.WaitForExit(3000)) throw new IOException("无法关闭本次启动的 Android 进程。");
            }
            NativeDisplay.StopIdentity(FindEngine());
            wrapper.Dispose();
            wrapper = null;
            wrapperStarted = 0;
            Engine = null;
        }

        public void Dispose() { Stop(); }
    }
}
