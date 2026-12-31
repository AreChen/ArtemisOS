using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace ArtemisOS.Preview
{
    public sealed class NativeProcess : IDisposable
    {
        private readonly SafeProcessHandle handle;
        public int Id { get; private set; }

        private NativeProcess(IntPtr process, int id)
        {
            handle = new SafeProcessHandle(process, true);
            Id = id;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint WaitForSingleObject(SafeProcessHandle process, uint milliseconds);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetExitCodeProcess(SafeProcessHandle process, out int code);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetProcessTimes(SafeProcessHandle process, out long created, out long ended,
            out long kernel, out long user);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool TerminateProcess(SafeProcessHandle process, uint code);

        public bool HasExited { get { return WaitForExit(0); } }

        public bool WaitForExit(int milliseconds)
        {
            if (milliseconds < -1) throw new ArgumentOutOfRangeException("milliseconds");
            switch (WaitForSingleObject(handle, unchecked((uint)milliseconds))) {
                case 0: return true;
                case 258: return false; // WAIT_TIMEOUT
                default: throw new Win32Exception(Marshal.GetLastWin32Error());
            }
        }

        public int ExitCode
        {
            get {
                if (!HasExited) throw new InvalidOperationException("进程仍在运行。");
                int code;
                if (!GetExitCodeProcess(handle, out code)) throw new Win32Exception(Marshal.GetLastWin32Error());
                return code;
            }
        }

        public DateTime StartTime
        {
            get {
                long created, ended, kernel, user;
                if (!GetProcessTimes(handle, out created, out ended, out kernel, out user))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                return DateTime.FromFileTime(created);
            }
        }

        public void Kill()
        {
            if (TerminateProcess(handle, 1)) return;
            int error = Marshal.GetLastWin32Error();
            if (!HasExited) throw new Win32Exception(error);
        }

        public void Dispose() { handle.Dispose(); }

        [StructLayout(LayoutKind.Sequential)]
        private struct SecurityAttributes
        {
            public int Size;
            public IntPtr Descriptor;
            [MarshalAs(UnmanagedType.Bool)] public bool Inheritable;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct StartupInfo
        {
            public int Size;
            public IntPtr Reserved, Desktop, Title;
            public int X, Y, XSize, YSize, XCountChars, YCountChars, FillAttribute, Flags;
            public short ShowWindow, ReservedSize;
            public IntPtr ReservedBytes;
            public IntPtr StandardInput, StandardOutput, StandardError;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ProcessInfo
        {
            public IntPtr Process, Thread;
            public int ProcessId, ThreadId;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFile(string name, uint access, uint sharing,
            ref SecurityAttributes attributes, int disposition, int flags, IntPtr template);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CreateProcess(string executable, StringBuilder commandLine,
            IntPtr processAttributes, IntPtr threadAttributes, bool inheritHandles, uint flags,
            IntPtr environment, string workingDirectory, ref StartupInfo startup, out ProcessInfo process);

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr handle);

        private static SafeFileHandle Open(string path, uint access, int disposition)
        {
            var attributes = new SecurityAttributes { Size = Marshal.SizeOf(typeof(SecurityAttributes)), Inheritable = true };
            var handle = CreateFile(path, access, 7, ref attributes, disposition, 0x80, IntPtr.Zero);
            if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
            return handle;
        }

        // QEMU writes directly to disk throughout the life of the VM, including
        // after the readiness script exits. There is no inherited output pipe to fill.
        public static NativeProcess Start(string path, string arguments, string directory, string stdout, string stderr)
        {
            const uint genericRead = 0x80000000, genericWrite = 0x40000000;
            using (var input = Open("NUL", genericRead, 3))
            using (var output = Open(stdout, genericWrite, 2))
            using (var error = Open(stderr, genericWrite, 2)) {
                var startup = new StartupInfo {
                    Size = Marshal.SizeOf(typeof(StartupInfo)), Flags = 0x100,
                    StandardInput = input.DangerousGetHandle(), StandardOutput = output.DangerousGetHandle(),
                    StandardError = error.DangerousGetHandle()
                };
                var command = new StringBuilder("\"" + path + "\" " + arguments);
                ProcessInfo process;
                if (!CreateProcess(path, command, IntPtr.Zero, IntPtr.Zero, true, 0x08000000,
                    IntPtr.Zero, directory, ref startup, out process))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                CloseHandle(process.Thread);
                // Keep the kernel handle from CreateProcess so even a fast exit remains queryable.
                return new NativeProcess(process.Process, process.ProcessId);
            }
        }
    }
}
