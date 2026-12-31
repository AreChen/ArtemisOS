using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace ArtemisOS.Frontend
{
    // A Vulkan device belongs to its graphics driver, independently of the host CPU.
    internal sealed class VulkanAdapter
    {
        internal readonly uint Vendor, Kind;
        internal readonly string Name;
        internal VulkanAdapter(uint vendor, uint kind, string name)
        { Vendor=vendor; Kind=kind; Name=name; }
    }

    internal sealed class PreviewGraphicsCandidate
    {
        internal readonly string Key, Mode, Label, ExpectedAdapter, ExpectedVendor;
        internal readonly Dictionary<string, string> Environment;

        internal PreviewGraphicsCandidate(string key, string mode, string adapter, string vendor)
        {
            Key = key;
            Mode = mode;
            Label = PreviewGraphics.GetModeLabel(key);
            ExpectedAdapter = adapter;
            ExpectedVendor = vendor;
            Environment = new Dictionary<string, string> { { "ANDROID_EMU_VK_SELECT_GPU", adapter } };
        }
    }

    internal sealed class PreviewGraphicsDevice
    {
        internal readonly string Name, Id;
        internal readonly bool Available;

        internal PreviewGraphicsDevice(string name, string id, bool available = true)
        {
            Name = name;
            Id = id;
            Available = available;
        }
    }

    internal static class PreviewGraphics
    {
        internal static readonly string[] GraphicsModes = { "auto", "vulkan", "vulkan_intel", "vulkan_amd", "lavapipe" };

        private const RegexOptions IgnoreCase = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        private static readonly Regex PciDeviceId = new Regex(@"\APCI\\VEN_(?:1002|8086)(?:&[a-z0-9_\\&.+-]*|)\z", IgnoreCase);
        private static readonly Regex InvalidDeviceName = new Regex("[\x00-\x1f\x7f\"]");
        private static readonly Regex LogField = new Regex(@"\|\s+Graphics (?<field>Adapter Vendor|API Version|Adapter(?!\s+(?:Vendor|Id)(?:\s|$)))\s+(?<value>.+)$");
        private static readonly Regex CpuRenderer = new Regex(@"SwiftShader|Subzero|llvmpipe|lavapipe|Microsoft Basic Render|\bCPU\b|software", IgnoreCase);
        private static readonly Regex LavapipeRenderer = new Regex(@"\b(?:llvmpipe|lavapipe)\b", IgnoreCase);

        internal static string NormalizeMode(string preference)
        {
            switch ((preference ?? String.Empty).ToLowerInvariant())
            {
                case "hardware": case "host": case "vulkan": return "vulkan";
                case "software": case "swiftshader": case "swangle": case "lavapipe": return "lavapipe";
                case "vulkan_intel": return "vulkan_intel";
                case "vulkan_amd": return "vulkan_amd";
                default: return "auto";
            }
        }

        internal static string GetModeLabel(string mode)
        {
            switch (NormalizeMode(mode))
            {
                case "vulkan": return "硬件 Vulkan";
                case "vulkan_intel": return "Intel 显卡 Vulkan";
                case "vulkan_amd": return "AMD 显卡 Vulkan";
                case "lavapipe": return "软件 Lavapipe（CPU 渲染）";
                default: return "自动选择（优先硬件 Vulkan）";
            }
        }

        internal static bool IsDeviceId(string id)
        {
            return id != null && id.Length <= 512 && PciDeviceId.IsMatch(id);
        }

        internal static PreviewGraphicsCandidate[] GetCandidates(string mode, string deviceId,
            IEnumerable<PreviewGraphicsDevice> controllers = null)
        {
            switch (NormalizeMode(mode))
            {
                case "auto":
                    return new[] { new PreviewGraphicsCandidate("vulkan", "host", null, null),
                        new PreviewGraphicsCandidate("lavapipe", "lavapipe", null, null) };
                case "lavapipe": return new[] { new PreviewGraphicsCandidate("lavapipe", "lavapipe", null, null) };
                case "vulkan": return new[] { new PreviewGraphicsCandidate("vulkan", "host", null, null) };
                default:
                    string key = NormalizeMode(mode);
                    string vendor = VendorId(key);
                    string device = SelectDevice(key, deviceId, controllers);
                    return new[] { new PreviewGraphicsCandidate(key, "host", device, vendor) };
            }
        }

        internal static PreviewGraphicsCandidate[] AutoHardware(VulkanAdapter[] adapters)
        {
            var defaults=GetCandidates("auto","");
            // VkPhysicalDeviceType: 2 discrete, 1 integrated. Prefer a discrete GPU on
            // hybrid laptops, even where the CPU and iGPU are both AMD.
            var hardware=adapters.Where(a=>(a.Kind==1 || a.Kind==2) &&
                (a.Vendor==0x1002 || a.Vendor==0x8086 || a.Vendor==0x10de) &&
                !String.IsNullOrWhiteSpace(a.Name) && a.Name.Length<=255 &&
                !InvalidDeviceName.IsMatch(a.Name) && !CpuRenderer.IsMatch(a.Name)).ToArray();
            if (!hardware.Any(a=>a.Vendor==0x1002)) return defaults;
            var result=new List<PreviewGraphicsCandidate>();
            bool ambiguous=false;
            foreach(var a in hardware.OrderByDescending(x=>x.Kind)) {
                // The emulator accepts a name only. Do not claim a specific adapter if
                // the name is ambiguous, e.g. on systems with identical Radeon boards.
                if(adapters.Count(x=>String.Equals(x.Name,a.Name,StringComparison.OrdinalIgnoreCase))!=1)
                { ambiguous=true; continue; }
                string key=a.Vendor==0x1002 ? "vulkan_amd" : a.Vendor==0x8086 ? "vulkan_intel" : "vulkan";
                result.Add(new PreviewGraphicsCandidate(key,"host",a.Name,a.Vendor.ToString("x4")));
                if(result.Count==3) break;
            }
            if(ambiguous) result.Insert(0,defaults[0]);
            else result.Add(defaults[0]);
            result.Add(defaults[1]);
            return result.ToArray();
        }

        internal static PreviewGraphicsDevice[] GetDevices(string mode, IEnumerable<PreviewGraphicsDevice> controllers = null)
        {
            string prefix = @"PCI\VEN_" + VendorId(mode);
            return (controllers ?? ReadVideoControllers())
                .Where(device => device.Available && IsDeviceId(device.Id) &&
                    (device.Id.Equals(prefix, StringComparison.OrdinalIgnoreCase) ||
                     device.Id.StartsWith(prefix + "&", StringComparison.OrdinalIgnoreCase)) &&
                    !String.IsNullOrWhiteSpace(device.Name) && device.Name.Length <= 255 && !InvalidDeviceName.IsMatch(device.Name))
                .OrderBy(device => device.Id, StringComparer.OrdinalIgnoreCase)
                .ThenBy(device => device.Name, StringComparer.OrdinalIgnoreCase)
                .GroupBy(device => device.Id + "\0" + device.Name, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.First()).ToArray();
        }

        private static string VendorId(string mode)
        {
            switch (NormalizeMode(mode))
            {
                case "vulkan_intel": return "8086";
                case "vulkan_amd": return "1002";
                default: throw new ArgumentException("此渲染模式不支持指定显卡。", "mode");
            }
        }

        private static IEnumerable<PreviewGraphicsDevice> ReadVideoControllers()
        {
            try
            {
                const string query = "SELECT Name, PNPDeviceID, ConfigManagerErrorCode FROM Win32_VideoController";
                var devices = new List<PreviewGraphicsDevice>();
                using (var search = new ManagementObjectSearcher(query))
                {
                    search.Options.Timeout = TimeSpan.FromSeconds(10);
                    using (ManagementObjectCollection results = search.Get())
                        foreach (ManagementObject device in results)
                            using (device)
                            {
                                object status = device["ConfigManagerErrorCode"];
                                devices.Add(new PreviewGraphicsDevice(device["Name"] as string, device["PNPDeviceID"] as string,
                                    status != null && Convert.ToUInt32(status) == 0));
                            }
                }
                return devices;
            }
            catch (Exception ex)
            {
                if (!(ex is ManagementException || ex is COMException || ex is UnauthorizedAccessException)) throw;
                throw new InvalidOperationException("无法读取电脑显卡信息。请检查显卡驱动，或选择其他渲染模式。", ex);
            }
        }

        private static string SelectDevice(string mode, string id, IEnumerable<PreviewGraphicsDevice> controllers)
        {
            bool hasId = !String.IsNullOrEmpty(id);
            if (hasId && !IsDeviceId(id)) throw new ArgumentException("已选显卡标识无效。请重新选择显卡。", "id");
            PreviewGraphicsDevice[] devices = GetDevices(mode, controllers);
            PreviewGraphicsDevice[] selected = hasId
                ? devices.Where(device => device.Id.Equals(id, StringComparison.OrdinalIgnoreCase)).ToArray()
                : devices;
            string vendor = mode == "vulkan_amd" ? "AMD" : "Intel";
            if (selected.Length == 0)
                throw new InvalidOperationException("未找到已选或可用的 " + vendor + " PCI 显卡。请检查驱动、启用设备或重新选择显卡。");
            if (selected.Length != 1)
                throw new InvalidOperationException("检测到多个 " + vendor + " 显卡。请在配置的“渲染设备”中选择具体显卡。");
            string name = selected[0].Name;
            // The emulator only accepts a name, even when Windows identifies a PCI instance.
            if (devices.Count(device => device.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) != 1)
                throw new InvalidOperationException("存在名称相同的多个显卡。请选择通用硬件 Vulkan 或其他渲染模式。");
            return name;
        }

        internal static string ParseActiveGraphics(PreviewGraphicsCandidate candidate, params string[] paths)
        {
            var report = new Dictionary<string, string>(StringComparer.Ordinal);
            bool initialized = false;
            foreach (string path in paths)
            {
                if (!File.Exists(path)) continue;
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(stream))
                {
                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        Match match = LogField.Match(line);
                        if (match.Success) report[match.Groups["field"].Value] = match.Groups["value"].Value.Trim();
                        if (line.IndexOf("Gfxstream initialized successfully", StringComparison.OrdinalIgnoreCase) >= 0)
                            initialized = true;
                    }
                }
            }

            string adapter, api, vendor = null;
            if (!report.TryGetValue("Adapter", out adapter) || !report.TryGetValue("API Version", out api) ||
                (candidate.ExpectedVendor != null && !report.TryGetValue("Adapter Vendor", out vendor)))
                return null;
            if (!Regex.IsMatch(api, @"\AVulkan\s", IgnoreCase))
                throw new InvalidDataException("Vulkan 图形初始化报告了其他 API：" + api);
            if (candidate.Mode == "lavapipe")
            {
                if (!LavapipeRenderer.IsMatch(adapter))
                    throw new InvalidDataException("Lavapipe 未生效。当前渲染设备为 " + adapter + "。");
            }
            else if (CpuRenderer.IsMatch(adapter))
                throw new InvalidDataException("硬件 Vulkan 未生效。当前渲染设备为 " + adapter + "。");

            if (candidate.ExpectedVendor != null &&
                (!vendor.EndsWith("(Vendor 0x" + candidate.ExpectedVendor + ")", StringComparison.OrdinalIgnoreCase) ||
                 !adapter.Equals(candidate.ExpectedAdapter, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("指定显卡 Vulkan 未生效。已选 " + candidate.ExpectedAdapter +
                    "，当前渲染设备为 " + adapter + "（" + vendor + "）。");
            return initialized ? adapter : null;
        }

        internal static void ValidateClassicProvider(string root)
        {
            // These are the matched ANGLE/SwiftShader files prepared from the official
            // classic 16970787 archive by Prepare-ModernVulkanRuntime.ps1, not old GLES DLLs.
            var files = new Dictionary<string, string> {
                { @"gles_swiftshader\libEGL.dll", "c7ca24fc72443fe36a3ec9a9a1edc4bd0e1b3d3b37226569eddae0a6dc9759c9" },
                { @"gles_swiftshader\libGLESv2.dll", "90075b2cd9d71bdb549fad778a86896aa28209a6ef3b2f394e52983e7a1c9f35" },
                { @"gles_swiftshader\d3dcompiler_47.dll", "b31f2026e1baa0597697bf2135b75d031db0a6eceb149168d340975e6d1b2992" },
                { @"gles_swiftshader\vulkan-1.dll", "260a71ff28db61029b9fe40c5143392992f77f1ecd813a0c913f9e81e5c84229" },
                { @"gles_swiftshader\vk_swiftshader.dll", "66b5358830c3de31d847048b882d7a238dae6d693bd8b2610acd10ef551d4f98" },
                { @"gles_swiftshader\vk_swiftshader_icd.json", "32d83ff113fef532a9f97e0d2831f8656628ab1c99e9060f0332b1532839afd9" },
                { @"vulkan\vk_swiftshader.dll", "66b5358830c3de31d847048b882d7a238dae6d693bd8b2610acd10ef551d4f98" },
                { @"vulkan\vk_swiftshader_icd.json", "32d83ff113fef532a9f97e0d2831f8656628ab1c99e9060f0332b1532839afd9" }
            };
            foreach (var file in files) {
                string path = Path.Combine(root, "lib64", file.Key);
                if (!File.Exists(path)) throw new FileNotFoundException("经典引擎的 ANGLE/Vulkan 组件不完整：" + path);
                using (var sha = SHA256.Create())
                using (var stream = File.OpenRead(path))
                    if (!BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").Equals(file.Value, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("经典引擎的 ANGLE/Vulkan 组件版本不匹配：" + path);
            }
        }

        internal static PreviewGraphicsCandidate[] ForClassic(PreviewGraphicsCandidate[] candidates)
        {
            return candidates.Select(candidate => {
                bool software = candidate.Key == "lavapipe";
                var result = new PreviewGraphicsCandidate(candidate.Key, software ? "lavapipe" : "swiftshader", candidate.ExpectedAdapter, candidate.ExpectedVendor);
                // The ES profile name selects the loader; ANGLE chooses the actual device.
                // Guest Vulkan is disabled by PreviewRuntime, as in the 1.x runtime.
                result.Environment["ANDROID_EMU_VK_SELECT_GPU"] = null;
                result.Environment["ANGLE_DEFAULT_PLATFORM"] = software ? "swiftshader" : "vulkan";
                result.Environment["ANGLE_PREFERRED_DEVICE"] = software ? null : candidate.ExpectedAdapter;
                result.Environment["ANDROID_EGL_ON_EGL"] = software ? null : "1";
                foreach (string key in new[] { "ANDROID_EMU_VK_ICD", "VK_ICD_FILENAMES", "VK_DRIVER_FILES", "VK_ADD_DRIVER_FILES",
                    "VK_LOADER_DRIVERS_SELECT", "VK_LOADER_DRIVERS_DISABLE", "VK_INSTANCE_LAYERS", "VK_LOADER_LAYERS_ENABLE",
                    "VK_LOADER_LAYERS_ALLOW", "ANGLE_FEATURE_OVERRIDES_ENABLED", "ANGLE_FEATURE_OVERRIDES_DISABLED" })
                    result.Environment[key] = null;
                return result;
            }).ToArray();
        }

        internal static string ParseClassicGraphics(PreviewGraphicsCandidate candidate, params string[] paths)
        {
            string adapter = null, api = null;
            foreach (string path in paths) {
                if (!File.Exists(path)) continue;
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(stream)) {
                    string line;
                    while ((line = reader.ReadLine()) != null) {
                        Match field = LogField.Match(line);
                        if (!field.Success) continue;
                        if (field.Groups["field"].Value == "Adapter") adapter = field.Groups["value"].Value.Trim();
                        if (field.Groups["field"].Value == "API Version") api = field.Groups["value"].Value.Trim();
                    }
                }
            }
            if (adapter == null || api == null) return null;
            if (candidate.Key == "lavapipe") {
                if (!LavapipeRenderer.IsMatch(adapter)) throw new InvalidDataException("Lavapipe 未生效：" + adapter);
            } else {
                if (!Regex.IsMatch(adapter, @"ANGLE.*Vulkan", IgnoreCase) || CpuRenderer.IsMatch(adapter))
                    throw new InvalidDataException("经典引擎未使用硬件 Vulkan：" + adapter);
                if (candidate.ExpectedAdapter != null && !Regex.IsMatch(adapter,
                    @"Vulkan\s+[^()]*\(" + Regex.Escape(candidate.ExpectedAdapter) + @"(?:\s+\(0x[0-9a-f]+\))?\)", IgnoreCase))
                    throw new InvalidDataException("指定显卡 Vulkan 未生效：" + adapter);
            }
            return adapter;
        }
    }
}
