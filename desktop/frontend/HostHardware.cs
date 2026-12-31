using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace ArtemisOS.Frontend
{
    internal static class HostHardware
    {
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("WinHvPlatform.dll")]
        private static extern int WHvGetCapability(int code,out int value,int size,out int written);

        internal static void CheckAmdVirtualization(Action<string> log)
        {
            string vendor;
            try {
                vendor=Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0","VendorIdentifier","") as string;
            } catch (Exception e) { log("CPU vendor unavailable: "+e.Message); return; }
            if (!String.Equals(vendor,"AuthenticAMD",StringComparison.OrdinalIgnoreCase)) return;
            // Avoid treating masked SVM flags under VBS as evidence that SVM is disabled.
            int present, bytes, hr;
            try { hr=WHvGetCapability(0,out present,4,out bytes); }
            catch (DllNotFoundException) { log("AMD CPU: WHP API unavailable, using emulator check."); return; }
            catch (EntryPointNotFoundException) { return; }
            log("AMD CPU / WHP HypervisorPresent: "+(hr==0 && bytes==4 ? present.ToString() : "unknown"));
            if(hr==0 && bytes==4 && present==0)
                throw new InvalidOperationException("Windows 未检测到正在运行的虚拟机监控程序。请检查 AMD-V（SVM）、Windows 虚拟机监控程序平台和重启状态。");
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct InstanceInfo {
            internal uint type;
            internal IntPtr next;
            internal uint flags;
            internal IntPtr app;
            internal uint layers;
            internal IntPtr layerNames;
            internal uint extensions;
            internal IntPtr extensionNames;
        }
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("vulkan-1.dll")]
        private static extern int vkCreateInstance(ref InstanceInfo info,IntPtr allocator,out IntPtr instance);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("vulkan-1.dll")]
        private static extern void vkDestroyInstance(IntPtr instance,IntPtr allocator);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("vulkan-1.dll")]
        private static extern int vkEnumeratePhysicalDevices(IntPtr instance,ref uint count,[Out] IntPtr[] devices);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("vulkan-1.dll")]
        private static extern void vkGetPhysicalDeviceProperties(IntPtr device,IntPtr properties);

        // Loaded only by a short-lived child. A faulty vendor ICD must not take the UI down.
        internal static int Probe()
        {
            try {
                var info=new InstanceInfo { type=1 }; // VK_STRUCTURE_TYPE_INSTANCE_CREATE_INFO
                IntPtr instance;
                if(vkCreateInstance(ref info,IntPtr.Zero,out instance)!=0) return 1;
                try {
                    uint count=0;
                    if(vkEnumeratePhysicalDevices(instance,ref count,null)!=0 || count==0 || count>32) return 1;
                    var devices=new IntPtr[count];
                    if(vkEnumeratePhysicalDevices(instance,ref count,devices)!=0) return 1;
                    // VkPhysicalDeviceProperties starts with five uint32_t fields, then char deviceName[256].
                    IntPtr p=Marshal.AllocHGlobal(4096);
                    try {
                        using(var writer=new StreamWriter(Console.OpenStandardOutput(),new UTF8Encoding(false))) {
                            for(int i=0;i<count;i++) {
                                vkGetPhysicalDeviceProperties(devices[i],p);
                                byte[] name=new byte[256];
                                Marshal.Copy(IntPtr.Add(p,20),name,0,name.Length);
                                int length=Array.IndexOf(name,(byte)0);
                                if(length<=0) continue;
                                writer.WriteLine("{0}\t{1}\t{2}",Marshal.ReadInt32(p,8),Marshal.ReadInt32(p,16),
                                    Convert.ToBase64String(name,0,length));
                            }
                        }
                    } finally { Marshal.FreeHGlobal(p); }
                } finally { vkDestroyInstance(instance,IntPtr.Zero); }
                return 0;
            } catch(Exception) { return 1; }
        }

        internal static VulkanAdapter[] ReadAdapters(Action<string> log)
        {
            var empty=new VulkanAdapter[0];
            string path=System.Windows.Forms.Application.ExecutablePath;
#if ARTEMIS_ENGINE
            if(!String.Equals(Path.GetFileName(path),"ArtemisFrontend.exe",StringComparison.OrdinalIgnoreCase)) return empty;
#else
            if(!String.Equals(Path.GetFileName(path),"ArtemisOS.exe",StringComparison.OrdinalIgnoreCase)) return empty;
#endif
            try {
                var info=new ProcessStartInfo(path,"--probe-vulkan") {
                    UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true
                };
                info.EnvironmentVariables["VK_LOADER_LAYERS_DISABLE"]="~implicit~";
                using(var p=Process.Start(info)) {
                    var output=p.StandardOutput.ReadToEndAsync();
                    if(!p.WaitForExit(4500)) { p.Kill(); log("Vulkan probe timed out"); return empty; }
                    if(p.ExitCode!=0 || !output.Wait(500)) { log("Vulkan probe unavailable"); return empty; }
                    var list=new List<VulkanAdapter>();
                    foreach(string line in output.Result.Split('\n')) {
                        string[] row=line.TrimEnd('\r').Split('\t');
                        uint vendor,kind;
                        if(row.Length!=3 || !UInt32.TryParse(row[0],out vendor) || !UInt32.TryParse(row[1],out kind)) continue;
                        var name=Encoding.UTF8.GetString(Convert.FromBase64String(row[2]));
                        list.Add(new VulkanAdapter(vendor,kind,name));
                    }
                    return list.ToArray();
                }
            } catch(Exception e) { log("Vulkan probe: "+e.Message); return empty; }
        }
    }
}
