using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml;

namespace ArtemisOS.Frontend
{
    internal static class PreviewGuest
    {
        internal const string LocaleMarkerName = ".artemis-locale-initialized";
        private const string NetworkMarkerName = ".artemis-network-initialized";
        private const string Locale = "zh-Hans-CN";
        private const string TimeZone = "Asia/Shanghai";
        private const int AdbTimeout = 15000;
        private static readonly string[][] NetworkProbes = {
            new[] { "captive_portal_http_url", "http://connectivitycheck.platform.hicloud.com/generate_204",
                "http://connectivitycheck.gstatic.com/generate_204", "http://connectivitycheck.gstatic.cn/generate_204" },
            new[] { "captive_portal_https_url", "https://connectivitycheck.platform.hicloud.com/generate_204",
                "https://www.google.com/generate_204", "https://connectivitycheck.gstatic.cn/generate_204" },
            new[] { "captive_portal_fallback_url", "http://connect.rom.miui.com/generate_204", "http://www.google.com/gen_204" }
        };
        private static readonly string[] OptionalApps = {
            "com.google.android.apps.docs", "com.google.android.gm", "com.google.android.apps.maps",
            "com.google.android.youtube", "com.google.android.apps.youtube.music", "com.google.android.apps.photos"
        };

        internal static string PrepareCarrier(string image, string data, string carrier)
        {
            string numeric;
            carrier = (carrier ?? String.Empty).ToLowerInvariant();
            switch (carrier)
            {
                case "mobile": numeric = "46000"; break;
                case "unicom": numeric = "46001"; break;
                case "telecom": numeric = "46003"; break;
                default: throw new ArgumentException("无效的模拟运营商。", "carrier");
            }

            string modem = Path.Combine(image, @"data\misc\modem_simulator");
            string mapPath = Path.Combine(modem, @"etc\modem_simulator\files\numeric_operator.xml");
            string templatePath = Path.Combine(modem, "iccprofile_for_sim0.xml");
            if (!File.Exists(mapPath) || !File.Exists(templatePath))
                throw new FileNotFoundException("模拟 SIM 配置文件不完整，请重新安装或更新 ArtemisOS。");

            XmlDocument map = ReadXml(mapPath);
            XmlNode operators = map.SelectSingleNode("/resources/string-array[@name='numeric_to_operator']");
            if (operators == null) throw new InvalidDataException("Android 17 模拟运营商配置表格式不受支持。");
            bool changed = AddOperator(map, operators, "46000", "China Mobile=CMCC");
            changed |= AddOperator(map, operators, "46001", "China Unicom=UNICOM");
            changed |= AddOperator(map, operators, "46003", "China Telecom=CTCC");
            if (operators.SelectNodes("item[@numeric='" + numeric + "']").Count != 1)
                throw new InvalidDataException("Android 17 模拟运营商配置表包含重复选项。");

            XmlDocument profile = ReadXml(templatePath);
            XmlNodeList identities = profile.SelectNodes("//EF[@name='EF_IMSI']/CIMI");
            XmlNodeList adminData = profile.SelectNodes("//EF[@name='EF_AD']/SIMIO[@cmd='B0']");
            if (identities.Count != 1 || !Regex.IsMatch(identities[0].InnerText, @"\A[0-9]{15}\z") ||
                adminData.Count != 1 || adminData[0].InnerText != "144,0,00000003")
                throw new InvalidDataException("模拟 SIM 模板格式不受支持，请重新安装或更新 ArtemisOS。");

            // Preserve the test identity suffix and switch Android to the two-digit MNC.
            identities[0].InnerText = numeric + identities[0].InnerText.Substring(5);
            adminData[0].InnerText = "144,0,00000002";
            if (changed) WriteAtomically(mapPath, map.Save);
            string directory = Path.Combine(data, "sim-profiles");
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, carrier + ".xml");
            WriteAtomically(path, profile.Save);
            return path;
        }

        private static XmlDocument ReadXml(string path)
        {
            var document = new XmlDocument { PreserveWhitespace = true, XmlResolver = null };
            using (XmlReader reader = XmlReader.Create(path)) document.Load(reader);
            return document;
        }

        private static bool AddOperator(XmlDocument map, XmlNode operators, string numeric, string name)
        {
            if (operators.SelectSingleNode("item[@numeric='" + numeric + "']") != null) return false;
            XmlElement item = map.CreateElement("item");
            item.SetAttribute("numeric", numeric);
            item.InnerText = name;
            operators.AppendChild(item);
            return true;
        }

        internal static void Initialize(string adb, string serial, string avd, string data, bool cleanup, Action<string> log = null)
        {
            string transport = DeviceClient.TransportSerial(serial, true);
            string marker = Path.Combine(avd, LocaleMarkerName);
            if (!File.Exists(marker))
            {
                Shell(adb, transport, "无法设置 Android 初始语言。", "cmd", "locale", "set-device-locale", Locale);
                Shell(adb, transport, "无法关闭 Android 自动时区。", "settings", "put", "global", "auto_time_zone", "0");
                Shell(adb, transport, "无法设置 Android 初始时区。", "cmd", "alarm", "set-timezone", TimeZone);
                string locale = Shell(adb, transport, "无法读取 Android 设备语言。", "cmd", "locale", "get-device-locale");
                string timezone = Shell(adb, transport, "无法读取 Android 设备时区。", "getprop", "persist.sys.timezone");
                if (locale.IndexOf(Locale, StringComparison.Ordinal) < 0 || timezone.Trim() != TimeZone)
                    throw new InvalidDataException("Android 报告的设备语言或时区与初始设置不一致。");
                WriteAtomically(marker, delegate(string temporary) { File.WriteAllText(temporary, "1"); });
            }
            try
            {
                InitializeNetwork(adb, transport, Path.Combine(avd, NetworkMarkerName));
                EnsureDefaultWifi(adb, transport);
            }
            catch (Exception ex)
            {
                if (!(ex is IOException) && !(ex is InvalidOperationException) && !(ex is UnauthorizedAccessException)) throw;
                if (log != null) log("Android network defaults will be retried on next launch: " + ex.Message);
            }
            UpdateApps(adb, transport, data, cleanup);
        }

        private static void InitializeNetwork(string adb, string transport, string marker)
        {
            if (File.Exists(marker)) return;

            var pending = new List<string[]>();
            foreach (string[] probe in NetworkProbes)
            {
                string current = ReadGlobal(adb, transport, probe[0]);
                // A user-defined endpoint takes precedence over the bundled set.
                if (current.Length > 0 && current != "null" && Array.IndexOf(probe, current, 1) < 0)
                {
                    WriteAtomically(marker, temporary => File.WriteAllText(temporary, "1"));
                    return;
                }
                if (current != probe[1]) pending.Add(probe);
            }

            foreach (string[] probe in pending)
            {
                Shell(adb, transport, "无法设置 Android 联网检测地址。", "settings", "put", "global", probe[0], probe[1]);
                if (ReadGlobal(adb, transport, probe[0]) != probe[1])
                    throw new InvalidOperationException("Android 联网检测地址写入后校验失败。");
            }

            // Android caches the HTTP and HTTPS addresses per network monitor.
            if (ReadGlobal(adb, transport, "airplane_mode_on") == "0" && ReadGlobal(adb, transport, "wifi_on") == "1")
            {
                try
                {
                    Shell(adb, transport, "无法刷新 Android Wi-Fi 联网检测。", "cmd", "wifi", "set-wifi-enabled", "disabled");
                    Thread.Sleep(1500);
                }
                finally
                {
                    Shell(adb, transport, "无法恢复 Android Wi-Fi，请在系统设置中开启 Wi-Fi。", "cmd", "wifi", "set-wifi-enabled", "enabled");
                }
            }
            WriteAtomically(marker, temporary => File.WriteAllText(temporary, "1"));
        }

        private static string ReadGlobal(string adb, string transport, string key)
        {
            return Shell(adb, transport, "无法读取 Android 网络配置。", "settings", "get", "global", key).Trim();
        }

        private static void EnsureDefaultWifi(string adb, string transport)
        {
            if (ReadGlobal(adb, transport, "airplane_mode_on") != "0" || ReadGlobal(adb, transport, "wifi_on") != "1") return;
            const string failure = "无法检查 Android 默认 Wi-Fi。";
            string status = Shell(adb, transport, failure, "cmd", "wifi", "status");
            if (status.IndexOf("Wifi is not connected", StringComparison.Ordinal) < 0) return;
            string networks = Shell(adb, transport, failure, "cmd", "wifi", "list-networks");
            if (!Regex.IsMatch(networks, @"^No networks\s*$", RegexOptions.Multiline)) return;
            Shell(adb, transport, "无法连接 AndroidWifi。", "cmd", "wifi", "connect-network", "AndroidWifi", "open");
        }

        internal static void EnsureGallery(string adb, string serial, string avd, string root, Action<string> log)
        {
            string apk = Path.Combine(root, "update", "frontend", "guest", "Gallery.apk");
            if (!File.Exists(apk)) apk = Path.Combine(root, "update", "ArtemisGallery.apk");
            if (!File.Exists(apk)) return;
            try
            {
                string transport = DeviceClient.TransportSerial(serial, true);
                string marker = Path.Combine(avd, "artemis-gallery-sha256.txt");
                string hash;
                using (var content = File.OpenRead(apk))
                using (var sha256 = System.Security.Cryptography.SHA256.Create())
                    hash = BitConverter.ToString(sha256.ComputeHash(content)).Replace("-", "");
                if (File.Exists(marker) && File.ReadAllText(marker) == hash)
                {
                    string packages = Shell(adb, transport, "无法检查相册安装状态。", "pm", "list", "packages", "--user", "0", "com.artemisos.gallery");
                    if (ReadPackages(packages).Contains("com.artemisos.gallery")) return;
                }
                CommandResult result = ProcessRunner.Run(adb, new[] { "-P", "5043", "-s", transport, "install", "--no-streaming", "-r", "--user", "0", apk }, 60000);
                if (!result.Success || Array.IndexOf(result.Output.Replace("\r", "").Split('\n'), "Success") < 0)
                    throw new InvalidOperationException((result.Error + Environment.NewLine + result.Output).Trim());
                WriteAtomically(marker, temporary => File.WriteAllText(temporary, hash));
                log("已预装 Artemis 相册。");
            }
            catch (Exception ex) { log("相册安装未完成，下次启动将重试：" + ex.Message); }
        }

        private static string Shell(string adb, string transport, string failure, params string[] arguments)
        {
            var scoped = new List<string> { "-P", "5043", "-s", transport, "shell" };
            scoped.AddRange(arguments);
            CommandResult result = ProcessRunner.Run(adb, scoped, AdbTimeout);
            if (!result.Success)
            {
                string details = (result.Error + Environment.NewLine + result.Output).Trim();
                throw new InvalidOperationException(failure + (details.Length == 0 ? String.Empty : Environment.NewLine + details));
            }
            return result.Output;
        }

        private static HashSet<string> ReadPackages(string output)
        {
            var packages = new HashSet<string>(StringComparer.Ordinal);
            foreach (string line in output.Split('\n'))
                if (line.StartsWith("package:", StringComparison.Ordinal)) packages.Add(line.Substring(8).Trim());
            return packages;
        }

        private static void UpdateApps(string adb, string transport, string data, bool cleanup)
        {
            string state = Path.Combine(data, "managed-google-apps.txt");
            var managed = new HashSet<string>(StringComparer.Ordinal);
            if (File.Exists(state)) managed.UnionWith(File.ReadAllLines(state));
            managed.IntersectWith(OptionalApps);
            if (!cleanup && managed.Count == 0) return;

            var installed = ReadPackages(Shell(adb, transport, "无法读取 Android 应用列表。", "pm", "list", "packages", "--user", "0"));
            var disabled = ReadPackages(Shell(adb, transport, "无法读取 Android 停用应用列表。", "pm", "list", "packages", "-d", "--user", "0"));
            foreach (string app in OptionalApps)
            {
                if (cleanup && installed.Contains(app) && !disabled.Contains(app))
                {
                    // Save intent before changing Android so an interrupted ADB
                    // client does not leave an untracked disabled application.
                    if (managed.Add(app)) SaveManagedApps(state, managed);
                    SetAppEnabled(adb, transport, app, false);
                }
                else if (!cleanup && managed.Contains(app))
                {
                    if (disabled.Contains(app)) SetAppEnabled(adb, transport, app, true);
                    managed.Remove(app);
                    SaveManagedApps(state, managed);
                }
            }
        }

        private static void SetAppEnabled(string adb, string transport, string app, bool enabled)
        {
            string failure = String.Format(enabled ? "无法启用 Android 应用 {0}。" : "无法停用 Android 应用 {0}。", app);
            string response = Shell(adb, transport, failure, "pm", enabled ? "enable" : "disable-user", "--user", "0", app);
            string expected = "new state: " + (enabled ? "enabled" : "disabled-user");
            if (!response.TrimEnd().EndsWith(expected, StringComparison.Ordinal))
                throw new InvalidOperationException(failure + Environment.NewLine + response.Trim());
        }

        private static void SaveManagedApps(string path, HashSet<string> managed)
        {
            WriteAtomically(path, delegate(string temporary) { File.WriteAllLines(temporary, managed); });
        }

        private static void WriteAtomically(string path, Action<string> write)
        {
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                write(temporary);
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
            }
            finally { File.Delete(temporary); }
        }
    }
}
