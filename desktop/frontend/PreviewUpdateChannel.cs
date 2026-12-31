using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;

namespace ArtemisOS.Frontend
{
    internal sealed class PreviewUpdateChannel : IDisposable
    {
        private readonly EventWaitHandle shutdown;
        private readonly RegisteredWaitHandle callback;

        public PreviewUpdateChannel(FrontendOptions options, ProcessIdentity engine, Action onShutdown)
        {
            string script = Path.Combine(options.Root, "update", "bridge.ps1");
            if (!File.Exists(script)) throw new FileNotFoundException("缺少 Android 更新桥接组件。", script);
            string ticket = Guid.NewGuid().ToString("N");
            var security = new EventWaitHandleSecurity();
            security.SetAccessRuleProtection(true, false);
            using (var current = WindowsIdentity.GetCurrent()) {
                security.AddAccessRule(new EventWaitHandleAccessRule(current.User, EventWaitHandleRights.FullControl, AccessControlType.Allow));
            }
            security.AddAccessRule(new EventWaitHandleAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                EventWaitHandleRights.FullControl, AccessControlType.Allow));
            bool created;
            shutdown = new EventWaitHandle(false, EventResetMode.ManualReset, @"Local\ArtemisOS-Preview-Ota-" + ticket, out created, security);
            try {
                if (!created) throw new IOException("无法创建本次启动的更新交接。");
                if (onShutdown != null)
                    callback = ThreadPool.RegisterWaitForSingleObject(shutdown, (state, timedOut) => onShutdown(), null, -1, true);
                string powershell = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
                    @"WindowsPowerShell\v1.0\powershell.exe");
#if ARTEMIS_ENGINE
                using (var launcher = Process.GetProcessById(options.WindowOwner)) {
                    if (!String.Equals(launcher.MainModule.FileName, Path.Combine(options.Root,"ArtemisOS.exe"), StringComparison.OrdinalIgnoreCase))
                        throw new IOException("无法确认更新窗口所属进程。");
#else
                using (var launcher = Process.GetCurrentProcess()) {
#endif
                    string[] arguments = { "-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass",
                        "-File", script, "-Product", "ArtemisOS-20-Preview", "-Serial", "emulator-" + options.Port,
                        "-Graphics", options.Graphics, "-EmulatorPid", engine.Pid.ToString(CultureInfo.InvariantCulture),
                        "-EngineTicks", engine.StartTimeUtcTicks.ToString(CultureInfo.InvariantCulture),
                        "-FrontendPid", launcher.Id.ToString(CultureInfo.InvariantCulture),
                        "-FrontendTicks", launcher.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture),
                        "-Handoff", ticket };
                    var info = new ProcessStartInfo(powershell, CommandLine.Join(arguments)) {
                        UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = options.Root
                    };
                    using (var bridge = Process.Start(info)) {
                        if (bridge == null) throw new IOException("无法启动 Android 更新桥接。");
                    }
                }
            } catch {
                Dispose();
                throw;
            }
        }

        public bool WaitForShutdown(int milliseconds) { return shutdown.WaitOne(milliseconds); }

        public void Dispose()
        {
            if (callback != null) callback.Unregister(null);
            shutdown.Dispose();
        }
    }
}
