using System;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace ArtemisOS.Frontend
{
    internal sealed class FrontendOptions
    {
        public string Root, Graphics = "auto", AttachSerial;
#if ARTEMIS_ENGINE
        internal int WindowOwner;
#endif
        public int Port = 5554;
        public int Instance = 1;
        public bool Manager, StartAll, StopInstance, Sidecar;
        public bool Workspace, FollowSettings;
        public InstanceState AttachedInstance;
        internal PreviewDisplay LaunchDisplay(PreviewSettings preferences)
        {
            if (Workspace && !FollowSettings) return PreviewSettings.WorkspaceDisplay;
            return PreviewSettings.ActiveDisplay(preferences);
        }
        public InstanceHost Host;
        public string Home { get { return InstanceHost.Home(Root, Instance); } }
        public bool KeepBackend, Preview, PreviewNative, Configure, Headless, FixedPort;
#if !ARTEMIS_ENGINE
        public bool Relaunch;
#endif
        public PreviewDisplay PreviewDisplay;

        public static FrontendOptions Parse(string[] args)
        {
            var options = new FrontendOptions();
            bool explicitInstance = false;
            for (int i = 0; i < args.Length; i++) {
                string key = args[i];
                if (key == "--manager") { options.Manager = true; continue; }
                if (key == "--start-all") { options.StartAll = options.Manager = true; continue; }
                if (key == "--stop-instance") { options.StopInstance = true; continue; }
                if (key == "--keep-backend") { options.KeepBackend = true; continue; }
                if (key == "--preview") { options.Preview = true; continue; }
                if (key == "--configure") { options.Configure = true; continue; }
                if (key == "--headless") { options.Headless = true; continue; }
                if (key == "--workspace" || key == "--workspace-custom") {
                    options.Workspace = options.Headless = true;
                    options.FollowSettings = key == "--workspace-custom";
                    continue;
                }
                if (i + 1 >= args.Length) throw new ArgumentException("缺少参数：" + key);
                string value = args[++i];
                switch (key) {
                    case "--instance":
                        explicitInstance = true;
                        if (!Int32.TryParse(value, out options.Instance) || options.Instance < 1 || options.Instance > InstanceHost.Limit)
                            throw new ArgumentException("实例编号超出范围。");
                        break;
                    case "--root": options.Root = Path.GetFullPath(value).TrimEnd('\\', '/'); break;
                    case "--graphics":
                        if (value != "auto" && value != "swiftshader") throw new ArgumentException("未知图形启动方式。");
                        options.Graphics = value; break;
                    case "--port":
                        options.FixedPort = true;
                        options.Port = Int32.Parse(value);
                        break;
                    case "--attach-serial":
                        options.FixedPort = true;
                        options.AttachSerial = value;
                        break;
                    default: throw new ArgumentException("未知参数：" + key);
                }
            }
            string baseDirectory = AppDomain.CurrentDomain.BaseDirectory;
#if ARTEMIS_ENGINE
            // The packaged worker lives in update/frontend; never take a different
            // installation root from a command or the current directory.
            baseDirectory = Path.GetFullPath(Path.Combine(baseDirectory, "..", ".."));
            if (options.Root != null && !String.Equals(options.Root, baseDirectory, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("安装目录与运行组件不匹配。");
            bool installedPreview = true;
#else
            bool installedPreview = Path.GetFileName(Application.ExecutablePath).Equals("ArtemisOS.exe", StringComparison.OrdinalIgnoreCase);
#endif
            options.Sidecar = InstanceHost.IsSidecar(Application.ExecutablePath);
            installedPreview |= options.Sidecar;
            if (options.Sidecar && args.Length == 0) options.Manager = true;
            if (String.IsNullOrEmpty(options.Root)) {
                options.Root = installedPreview ? Path.GetFullPath(baseDirectory).TrimEnd('\\', '/')
                    : Path.GetFullPath(Path.Combine(baseDirectory, "..", ".."));
            }
            options.PreviewNative = installedPreview && String.Equals(options.Root, Path.GetFullPath(baseDirectory).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
            options.Preview |= options.PreviewNative;
            if (options.Workspace && (!explicitInstance || options.Manager || options.StopInstance || options.Configure))
                throw new ArgumentException("工作台启动需要指定实例。");
            if (options.StopInstance && (!explicitInstance || options.Manager || options.Configure))
                throw new ArgumentException("停止实例时请通过 --instance 明确指定一个实例编号。");
            if ((options.Instance != 1 || options.Manager || options.StopInstance || options.Workspace) &&
                (!options.PreviewNative || options.AttachSerial != null || options.KeepBackend))
                throw new ArgumentException("多开只适用于 ArtemisOS 17 的独立实例。");
            if (options.Preview && !options.FixedPort) options.Port = InstanceHost.Port(options.Instance);
            options.Port = CommandLine.ConsolePort(options.AttachSerial ?? ("emulator-" + options.Port), options.PreviewNative);
            if (options.Preview && !options.PreviewNative && options.Port != CommandLine.PreviewDefaultPort)
                throw new ArgumentException("旧版 Android 17 启动脚本需要端口 5584。");
            var paths = new FrontendPaths(options.Root, options.Preview);
            if (options.PreviewNative ? !File.Exists(paths.EmulatorExe) : !File.Exists(paths.LaunchScript))
                throw new FileNotFoundException("请选择完整的 ArtemisOS 安装目录。");
            if (options.Headless && !options.PreviewNative)
                throw new ArgumentException("此选项需要 ArtemisOS 2.1 或更高版本。");
            return options;
        }
    }

    internal static class Program
    {
#if !ARTEMIS_ENGINE
        [STAThread]
        private static void Main(string[] args)
        {
            if (args.Length==1 && args[0]=="--probe-vulkan") {
                Environment.ExitCode=HostHardware.Probe();
                return;
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            try {
                var options = FrontendOptions.Parse(args);
                if (options.Preview) {
                    Environment.SetEnvironmentVariable("ADB_SERVER_SOCKET", "tcp:127.0.0.1:5043");
                    Environment.SetEnvironmentVariable("ANDROID_ADB_SERVER_PORT", "5043");
                }
                if (options.Manager) {
                    InstanceManager.RunManager(options);
                    return;
                }
                if (options.StopInstance) {
                    InstanceHost.RequestStop(options.Home);
                    return;
                }
                if (options.Configure) {
                    if (options.Instance <= 1) {
                        PreviewSettings.ShowDialog(options.Home, null, options.Preview);
                        return;
                    }
                    bool created;
                    using (var editor=new Mutex(false,InstanceHost.EditorName(options.Home),out created)) {
                        if (!created) throw new IOException("实例正在修改或删除，请稍后重试。");
                        InstanceHost.Ensure(options.Root, options.Instance);
                        PreviewSettings.ShowDialog(options.Home, null, options.Preview);
                    }
                    return;
                }
                bool first;
                using (var mutex = new Mutex(true, InstanceHost.OwnerName(options.Home), out first)) {
                    if (!first) {
                        if (options.PreviewNative && !options.Headless && options.AttachSerial==null) {
                            // Do not keep the owner mutex alive after the original instance exits.
                            mutex.Dispose();
                            var state=InstanceHost.ReadReady(options.Root,options.Instance);
                            if (state!=null && !state.Standalone) {
                                InstanceManager.RunManager(options);
                                return;
                            }
                            if (state!=null && state.Window!=IntPtr.Zero) {
                                NativeDisplay.RestoreAndActivate(state.Window);
                                return;
                            }
                        }
                        MessageBox.Show(options.PreviewNative ? "此实例正在启动或已在运行。请从多开工作台查看，若正在更新请等待安装完成。" :
                            "这个安装目录的 ArtemisOS 窗口已经打开，请从任务栏切换。", "ArtemisOS", MessageBoxButtons.OK, MessageBoxIcon.Information);
                        return;
                    }
                    try {
                        if (options.Instance > 1) InstanceHost.Ensure(options.Root, options.Instance);
                        using (options.Host = options.PreviewNative && options.AttachSerial == null ? new InstanceHost(options) : null) {
                            var preferences = options.PreviewNative ? PreviewSettings.Load(options.Home) : null;
                            if (options.PreviewNative && options.AttachSerial == null && (options.Headless || preferences.Frontend == "native")) {
                                options.PreviewDisplay = options.LaunchDisplay(preferences);
                                using (var runtime = new PreviewRuntime(options, false, delegate { })) {
                                    try {
                                        runtime.Start(options.Host.Token);
                                        runtime.WaitForExit();
                                    } catch (OperationCanceledException) { if (!options.Host.Token.IsCancellationRequested) throw; }
                                }
                            } else {
                                using (var form = new ShellForm(options)) {
                                    if (options.Host != null) form.Shown += delegate { options.Host.Bind(form); };
                                    Application.Run(form);
                                }
                            }
                        }
                    }
                    finally { mutex.ReleaseMutex(); }
                }
                if (options.Relaunch) {
                    var info = new ProcessStartInfo(Application.ExecutablePath, CommandLine.Join(new[] { "--root", options.Root, "--graphics", options.Graphics, "--instance", options.Instance.ToString() }));
                    info.UseShellExecute = false;
                    Process.Start(info);
                }
            } catch (Exception ex) {
                MessageBox.Show(ex.Message, "ArtemisOS 启动失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
                Environment.ExitCode = 1;
            }
        }

        internal static void RestartPreview(FrontendOptions options) { options.Relaunch = true; }
#endif

        internal static string RootHash(string root)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(Path.GetFullPath(root).TrimEnd('\\', '/').ToUpperInvariant()))).Replace("-", "").ToLowerInvariant();
        }
    }
}
