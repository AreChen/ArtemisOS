using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace ArtemisOS.Frontend
{
    internal sealed class InstanceState
    {
        internal int Port, EnginePid, Fps;
        internal long EngineTicks;
        internal IntPtr Window;
        internal string Mode;
        internal bool Standalone { get { return Mode == "运行中"; } }
        internal bool Matches(ProcessIdentity engine)
        {
            return engine != null && EnginePid == engine.Pid && EngineTicks == engine.StartTimeUtcTicks;
        }
    }

    // One owner per writable home. The install root stays the shared source of binaries and image files.
    internal sealed class InstanceHost : IDisposable
    {
        internal const int Limit = 16;
        private readonly FrontendOptions options;
        private readonly EventWaitHandle stop;
        private readonly CancellationTokenSource cancel = new CancellationTokenSource();
        private readonly RegisteredWaitHandle wait;
        private readonly string state;
        private CancellationTokenRegistration formStop;
        internal CancellationToken Token { get { return cancel.Token; } }

        internal static int Port(int number) { return CommandLine.PreviewDefaultPort + 2 * (number - 1); }
        internal static bool IsSidecar(string path)
        {
            string file = Path.GetFileName(path);
            return file.Equals("ArtemisOS.Multi.exe", StringComparison.OrdinalIgnoreCase) ||
                   file.Equals("ArtemisOS.Workspace.exe", StringComparison.OrdinalIgnoreCase);
        }

        internal static string Home(string root, int number)
        {
            if (number < 1 || number > Limit) throw new ArgumentOutOfRangeException("number");
            return number == 1 ? root : Path.Combine(root, "instances", number.ToString("00", CultureInfo.InvariantCulture));
        }

        internal static void Ensure(string root, int number)
        {
            if (number == 1) return;
            string home = Home(root, number);
            foreach (string dir in new[] { Path.GetDirectoryName(home), home, Path.Combine(home, "avd"), Path.Combine(home, "data") })
                if (Directory.Exists(dir) && (File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("实例目录不能是目录链接。");
            if (Directory.Exists(home)) return;
            // Publish a complete set of defaults, even when a second launcher races creation.
            string temp = home + "." + Guid.NewGuid().ToString("N") + ".new";
            var original = PreviewSettings.Load(root);
            new PreviewSettings { Graphics = original.Graphics, GraphicsDevice = original.GraphicsDevice,
                VideoCompat = original.VideoCompat, Carrier = original.Carrier, Cleanup = original.Cleanup,
                Profile = "low", Resolution = "720p", MaxFps = PreviewSettings.WorkspaceFps }.Save(temp);
            try { Directory.Move(temp, home); }
            catch (IOException) { if (!Directory.Exists(home)) throw; }
        }

        private static string StopName(string home) { return @"Local\ArtemisOS-17-Stop-" + Program.RootHash(home); }
        private static string StatusPath(string home) { return Path.Combine(home, "data", "runtime", "instance.txt"); }
        internal static string OwnerName(string home) { return @"Local\ArtemisOS-Frontend-" + Program.RootHash(home); }
        internal static string EditorName(string home) { return @"Local\ArtemisOS-InstanceEditor-" + Program.RootHash(home); }
        internal static bool Running(string home)
        {
            Mutex mutex;
            if (!Mutex.TryOpenExisting(OwnerName(home), out mutex)) return false;
            mutex.Dispose();
            return true;
        }

        // Only numbered secondary homes can be removed. The primary home is also
        // the install root, containing the shared runtime and all other instances.
        internal static void DeleteSecondary(string root, int number)
        {
            if (number < 2 || number > Limit) throw new ArgumentOutOfRangeException("number");
            string home=Home(Path.GetFullPath(root),number);
            bool freshOwner,freshEditor;
            using (var owner=new Mutex(false,OwnerName(home),out freshOwner))
            using (var editor=new Mutex(false,EditorName(home),out freshEditor)) {
                if (!freshOwner || !freshEditor)
                    throw new IOException("实例正在运行或修改配置，请先关闭后再删除。");
                RejectLink(Path.GetFullPath(root));
                RejectLink(Path.GetDirectoryName(home));
                RejectLink(home);
                foreach(string path in Directory.GetFileSystemEntries(home)) {
                    if ((RejectLink(path) & FileAttributes.Directory)==0)
                        throw new IOException("实例目录包含其他文件，请先移出后再删除。\n"+path);
                    switch(Path.GetFileName(path).ToLowerInvariant()) {
                        case "data": case "avd": case "android-user": case "logs": case "temp": break;
                        default: throw new IOException("实例目录包含其他文件，请先移出后再删除。\n"+path);
                    }
                }
                if (!File.Exists(Path.Combine(home,@"data\preferences.ini")) && !Directory.Exists(Path.Combine(home,"avd")))
                    throw new IOException("无法确认实例目录，请先检查其内容。");
                // Check the entire tree before removing anything, including files
                // still held by a backend whose launcher has already exited.
                CheckRemovable(home);
                Directory.Delete(home,true);
            }
        }

        private static FileAttributes RejectLink(string path)
        {
            var attributes=File.GetAttributes(path);
            if ((attributes & FileAttributes.ReparsePoint)!=0)
                throw new IOException("实例中有链接，已取消删除。\n"+path);
            return attributes;
        }

        private static void CheckRemovable(string folder)
        {
            foreach (string item in Directory.GetFileSystemEntries(folder)) {
                var attributes=RejectLink(item);
                if ((attributes & FileAttributes.Directory)!=0) CheckRemovable(item);
                else {
                    if ((attributes & FileAttributes.ReadOnly)!=0) throw new IOException("实例中有只读文件。\n"+item);
                    using (File.Open(item,FileMode.Open,FileAccess.Read,FileShare.None)) { }
                }
            }
        }

        private static bool Signal(string name)
        {
            EventWaitHandle signal;
            if (!EventWaitHandle.TryOpenExisting(name, out signal)) return false;
            using (signal) return signal.Set();
        }

        // The endpoint itself distinguishes workspace owners even before Ready()
        // and after ClearReady(). A single window can reuse the same instance ID.
        internal static bool RequestWorkspaceStop(string home)
        {
            return Signal(StopName(home)+"-Workspace");
        }

        internal static void RequestStop(string home)
        {
            if (!RequestWorkspaceStop(home) && !Signal(StopName(home)) && Running(home))
                throw new IOException("此实例由旧版启动或正在初始化，请从它的窗口关闭。");
        }

        internal static void Launch(string arguments)
        {
            using (Process.Start(new ProcessStartInfo(Application.ExecutablePath, arguments) {
                WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory, UseShellExecute = false
            })) { }
        }

        internal InstanceHost(FrontendOptions options)
        {
            this.options = options;
            state = StatusPath(options.Home);
            Directory.CreateDirectory(Path.GetDirectoryName(state));
            ClearReady();
            string endpoint = StopName(options.Home);
#if ARTEMIS_ENGINE
            if (options.Workspace) endpoint += "-Workspace";
#endif
            stop = new EventWaitHandle(false, EventResetMode.ManualReset, endpoint);
            wait = ThreadPool.RegisterWaitForSingleObject(stop, delegate { cancel.Cancel(); }, null, -1, true);
        }

        internal void Bind(Form form)
        {
            formStop = Token.Register(delegate {
                try { form.BeginInvoke((Action)form.Close); }
                catch (InvalidOperationException) { }
            });
        }

        internal void Ready(ProcessIdentity engine)
        {
            using (var current = Process.GetCurrentProcess()) {
                string temp = state + ".tmp";
                File.WriteAllLines(temp, new[] { current.Id.ToString(), current.StartTime.ToUniversalTime().Ticks.ToString(),
                    engine.Pid.ToString(), engine.StartTimeUtcTicks.ToString(), options.Port.ToString(),
                    options.Workspace ? (options.FollowSettings ? "实例配置" : "工作台") : options.Headless ? "后台" : "运行中" });
                if (File.Exists(state)) File.Replace(temp, state, null);
                else File.Move(temp, state);
            }
        }

        internal static InstanceState ReadReady(string root, int number)
        {
            string home = Home(root, number);
            try {
                if (!Running(home)) return null;
                string[] lines = File.ReadAllLines(StatusPath(home));
                if (lines.Length != 6) return null;
                using (var owner = Process.GetProcessById(Int32.Parse(lines[0])))
                using (var backend = Process.GetProcessById(Int32.Parse(lines[2]))) {
                    string path = owner.MainModule.FileName;
                    bool known = String.Equals(Path.GetDirectoryName(path), root, StringComparison.OrdinalIgnoreCase) &&
                        (IsSidecar(path) || String.Equals(Path.GetFileName(path), "ArtemisOS.exe", StringComparison.OrdinalIgnoreCase));
#if ARTEMIS_ENGINE
                    known |= String.Equals(path, Path.Combine(root, @"update\frontend\ArtemisFrontend.exe"), StringComparison.OrdinalIgnoreCase);
#endif
                    if (owner.StartTime.ToUniversalTime().Ticks != Int64.Parse(lines[1]) ||
                        backend.StartTime.ToUniversalTime().Ticks != Int64.Parse(lines[3]) ||
                        !known)
                        return null;
                    return new InstanceState {
                        Port = CommandLine.ConsolePort("emulator-" + lines[4], true),
                        EnginePid = backend.Id, EngineTicks = backend.StartTime.ToUniversalTime().Ticks,
                        Window = lines[5] == "运行中" ? owner.MainWindowHandle : IntPtr.Zero, Mode = lines[5],
                        Fps = lines[5] == "实例配置" ? ViewerArguments.ReadMaxFps(home) : PreviewSettings.WorkspaceFps
                    };
                }
            } catch (Exception) { return null; } // Starting, exiting or an earlier version without a record.
        }

        internal void ClearReady()
        {
            try { File.Delete(state); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        public void Dispose()
        {
            formStop.Dispose();
            wait.Unregister(null);
            stop.Dispose();
            ClearReady();
        }
    }
}
