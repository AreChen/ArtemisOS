using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

namespace ArtemisOS.Frontend
{
    internal struct PreviewDisplay
    {
        public readonly int Width, Height, Density;

        public PreviewDisplay(int width, int height, int density)
        {
            Width = width;
            Height = height;
            Density = density;
        }
    }

    internal sealed class PreviewSettings
    {
        internal const int WorkspaceFps = 20;
        internal static readonly PreviewDisplay WorkspaceDisplay = new PreviewDisplay(720, 1600, 320);
        private static readonly string[] Resolutions = { "auto", "720x1280", "1080x1920", "1280x720", "1920x1080", "720p", "900p", "1080p" };
        internal static string[] ResolutionChoices { get { return (string[])Resolutions.Clone(); } }
        private static readonly string[] StableGraphics = { "auto", "host", "vulkan", "vulkan_intel", "vulkan_amd", "swangle", "lavapipe", "software", "swiftshader" };
        private static readonly Regex PreferenceLine = new Regex(@"^([a-z_][a-z0-9_.-]*)=(.*)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private Dictionary<string, string> loadedValues;
        public string Profile = "low", Graphics = "auto", GraphicsDevice = "", Resolution = "auto", Frontend = "artemis", Carrier = "mobile";
        public bool Cleanup = true, VideoCompat = true;
        public int MaxFps = 60;
        internal int CpuCount { get { return Profile == "high" ? 6 : Profile == "medium" ? 4 : 2; } }
        // This API 37 runtime raises smaller values to 4096 MiB at launch.
        internal int MemoryMiB { get { return Profile == "high" ? 8192 : 4096; } }
        internal string ResourceLabel { get { return CpuCount + " 核 / " + MemoryMiB / 1024 + " GB"; } }

        public static PreviewSettings Load(string root, bool preview = true)
        {
            var values = ReadValues(SettingsPath(root));
            var settings = new PreviewSettings {
                Profile = ReadChoice(values, "profile", "low", "low", "medium", "high"),
                Graphics = preview ? PreviewGraphics.NormalizeMode(ReadValue(values, "graphics")) : ReadChoice(values, "graphics", "auto", StableGraphics),
                Resolution = ReadChoice(values, "resolution", preview ? "auto" : "720p", SupportedResolutions(preview)),
                Frontend = ReadChoice(values, "frontend", "artemis", "artemis", "native"),
                Carrier = ReadChoice(values, "carrier", "mobile", "mobile", "telecom", "unicom"),
                Cleanup = ReadValue(values, "cleanup") != "0",
                VideoCompat = ReadValue(values, "video_compat") != "0"
            };
            string device = ReadValue(values, "graphics_device");
            if (UsesDevice(settings.Graphics) && PreviewGraphics.IsDeviceId(device)) settings.GraphicsDevice = device;
            string frameLimit = ReadValue(values, "max_fps");
            int limit;
            if (Regex.IsMatch(frameLimit, @"\A[1-9][0-9]{0,2}\z") && Int32.TryParse(frameLimit, out limit) && limit <= 240)
                settings.MaxFps = limit;
            settings.loadedValues = settings.ToValues();
            return settings;
        }

        public void Save(string root)
        {
            string path = SettingsPath(root);
            var requested = ToValues();
            string lockName;
            using (var hash = SHA256.Create()) {
                var identity = hash.ComputeHash(Encoding.UTF8.GetBytes(path.ToLowerInvariant()));
                lockName = "Local\\ArtemisOS-Preview-Settings-" + BitConverter.ToString(identity).Replace("-", "");
            }
            using (var mutex = new Mutex(false, lockName)) {
                bool locked;
                try { locked = mutex.WaitOne(10000); }
                catch (AbandonedMutexException) { locked = true; }
                if (!locked) throw new IOException("配置正在保存，请稍后重试。");
                string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try {
                    var values = ReadValues(path);
                    bool graphicsChanged = loadedValues == null || loadedValues["graphics"] != requested["graphics"] ||
                        loadedValues["graphics_device"] != requested["graphics_device"];
                    foreach (var pair in requested) {
                        string original;
                        if ((graphicsChanged && (pair.Key == "graphics" || pair.Key == "graphics_device")) ||
                                !values.ContainsKey(pair.Key) || loadedValues == null ||
                                !loadedValues.TryGetValue(pair.Key, out original) || original != pair.Value)
                            values[pair.Key] = pair.Value;
                    }
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    using (var writer = new StreamWriter(temp, false, new UTF8Encoding(false))) {
                        writer.NewLine = "\n";
                        foreach (var pair in values) writer.WriteLine(pair.Key + "=" + pair.Value);
                    }
                    if (File.Exists(path)) ReplacePreferences(temp,path);
                    else File.Move(temp, path);
                    loadedValues = requested;
                } finally {
                    try { if (File.Exists(temp)) File.Delete(temp); }
                    finally { mutex.ReleaseMutex(); }
                }
            }
        }

        private static void ReplacePreferences(string temp,string path)
        {
            // A reader can briefly hold the previous file without FILE_SHARE_DELETE.
            // Keep the atomic replacement; never delete the old file to make room.
            for(int attempt=0;;attempt++) {
                try { File.Replace(temp,path,null); return; }
                catch(IOException ex) {
                    int code=ex.HResult & 0xffff;
                    if(attempt>=4 || (code!=32 && code!=33 && code!=1175) ||
                       !File.Exists(temp) || !File.Exists(path)) throw;
                    Thread.Sleep(15 << attempt);
                }
            }
        }

        private Dictionary<string, string> ToValues()
        {
            if (MaxFps < 1 || MaxFps > 240) throw new ArgumentOutOfRangeException("MaxFps", "帧率上限必须是 1–240 之间的整数。");
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
                { "profile", Profile }, { "cleanup", Cleanup ? "1" : "0" }, { "video_compat", VideoCompat ? "1" : "0" },
                { "carrier", Carrier }, { "graphics", Graphics }, { "graphics_device", UsesDevice(Graphics) ? GraphicsDevice : "" },
                { "resolution", Resolution }, { "frontend", Frontend }, { "max_fps", MaxFps.ToString(CultureInfo.InvariantCulture) }
            };
        }

        private static string SettingsPath(string root)
        {
            return Path.GetFullPath(Path.Combine(root, "data", "preferences.ini"));
        }

        private static Dictionary<string, string> ReadValues(string path)
        {
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try {
                using (var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                using (var reader = new StreamReader(stream)) {
                    string line;
                    while ((line = reader.ReadLine()) != null) {
                        var match = PreferenceLine.Match(line);
                        if (match.Success) values[match.Groups[1].Value] = match.Groups[2].Value;
                    }
                }
            } catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
            return values;
        }

        private static string ReadValue(Dictionary<string, string> values, string key)
        {
            string value;
            return values.TryGetValue(key, out value) ? value : "";
        }

        private static string ReadChoice(Dictionary<string, string> values, string key, string fallback, params string[] choices)
        {
            string value = ReadValue(values, key).ToLowerInvariant();
            return Array.IndexOf(choices, value) >= 0 ? value : fallback;
        }

        internal static bool UsesDevice(string graphics)
        {
            return graphics == "vulkan_intel" || graphics == "vulkan_amd";
        }

        private static string[] SupportedResolutions(bool preview)
        {
            return preview ? Resolutions : Array.FindAll(Resolutions, value => value != "auto");
        }

        public PreviewDisplay DisplayFor(Size workArea, double dpiScale)
        {
            switch (Resolution) {
                case "720x1280": return new PreviewDisplay(720, 1280, 320);
                case "1080x1920": return new PreviewDisplay(1080, 1920, 480);
                case "1280x720": return new PreviewDisplay(1280, 720, 320);
                case "1920x1080": return new PreviewDisplay(1920, 1080, 480);
                case "720p": return WorkspaceDisplay;
                case "900p": return new PreviewDisplay(900, 2000, 400);
                case "1080p": return new PreviewDisplay(1080, 2400, 480);
            }
            // Equal pixel/density steps keep Android at 360 x 800 dp and yield even pixel dimensions.
            int widthSteps = (int)((workArea.Width - 96 * dpiScale) / 18);
            int heightSteps = (int)((workArea.Height - 48 * dpiScale) / 40);
            int steps = Math.Max(16, Math.Min(60, Math.Min(widthSteps, heightSteps)));
            return new PreviewDisplay(steps * 18, steps * 40, steps * 8);
        }

        public static PreviewDisplay ActiveDisplay(PreviewSettings settings)
        {
            Rectangle area;
            double dpi;
            DesktopArea(Cursor.Position, out area, out dpi);
            return settings.DisplayFor(area.Size, dpi);
        }

        private static void DesktopArea(Point point, out Rectangle area, out double dpi)
        {
            area = Screen.FromPoint(point).WorkingArea;
            // Query the target monitor through a non-visible HWND using the frontend's DPI awareness.
            var probe = new NativeWindow();
            probe.CreateHandle(new CreateParams { X = point.X, Y = point.Y, Width = 1, Height = 1, Style = unchecked((int)0x80000000) });
            try { dpi = NativeDisplay.Scale(probe.Handle); }
            finally { probe.DestroyHandle(); }
        }

#if !ARTEMIS_ENGINE
        public static DialogResult ShowDialog(string root, IWin32Window owner, bool preview = true)
        {
            var settings = Load(root, preview);
            Rectangle area;
            double dpi;
            if (owner != null) {
                area = Screen.FromHandle(owner.Handle).WorkingArea;
                dpi = NativeDisplay.Scale(owner.Handle);
            } else DesktopArea(Cursor.Position, out area, out dpi);
            using (var form = new SettingsDialog(root, settings, area, dpi, preview))
                return owner == null ? form.ShowDialog() : form.ShowDialog(owner);
        }

        private sealed class SettingsDialog : Form
        {
            private static readonly Color Surface = Color.FromArgb(20, 25, 34);
            private static readonly Color PanelColor = Color.FromArgb(28, 35, 47);
            private static readonly Color Ink = Color.FromArgb(233, 239, 248);
            private static readonly Color Muted = Color.FromArgb(144, 160, 181);
            private static readonly Color Accent = Color.FromArgb(126, 179, 255);
            private readonly PreviewSettings settings;
            private readonly TableLayoutPanel fields;
            private readonly ComboBox profile, carrier, graphics, device, resolution, frontend;
            private readonly CheckBox cleanup, videoCompat;
            private readonly NumericUpDown maxFps;
            private readonly int spacing;

            public SettingsDialog(string root, PreviewSettings settings, Rectangle area, double dpi, bool preview)
            {
                this.settings = settings;
                string product = preview ? "ArtemisOS 17" : "ArtemisOS 15";
                Text = product + " · 设置";
                Font = new Font("Microsoft YaHei UI", 9.5f);
                BackColor = Surface;
                ForeColor = Ink;
                AutoScaleMode = AutoScaleMode.None;
                FormBorderStyle = FormBorderStyle.FixedDialog;
                MaximizeBox = false;
                MinimizeBox = false;
                ShowInTaskbar = false;
                StartPosition = FormStartPosition.Manual;
                int width = Math.Min((int)Math.Round(600 * dpi), area.Width - 16);
                int height = Math.Min((int)Math.Round(590 * dpi), area.Height - 16);
                Size = new Size(width, height);
                Location = new Point(area.Left + (area.Width - Width) / 2, area.Top + (area.Height - Height) / 2);
                string icon = Path.Combine(root, "ArtemisOS15.ico");
                if (!preview && File.Exists(icon)) using (var image = new Icon(icon)) Icon = (Icon)image.Clone();
                else Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                Shown += delegate { NativeDisplay.StyleShell(Handle); };

                spacing = (int)Math.Round(12 * dpi);
                var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
                fields = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                    ColumnCount = 2, Dock = DockStyle.Top, GrowStyle = TableLayoutPanelGrowStyle.AddRows,
                    Padding = new Padding(spacing, spacing, spacing, spacing) };
                fields.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                scroll.Controls.Add(fields);
                Controls.Add(scroll);

                AddSection("运行");
                profile = AddChoice("虚拟 CPU 和内存", settings.Profile,
                    new Choice("low", preview ? "低 · 2 核 / 4 GB" : "低 · 2 核 / 2.5 GB"),
                    new Choice("medium", "中 · 4 核 / 4 GB"), new Choice("high", "高 · 6 核 / 8 GB"));
                var modeKeys = preview ? PreviewGraphics.GraphicsModes : Array.FindAll(StableGraphics,
                    mode => (mode != "software" && mode != "swiftshader") || mode == settings.Graphics);
                var modes = Array.ConvertAll(modeKeys, mode => new Choice(mode, ModeLabel(mode)));
                graphics = AddChoice("图形渲染", settings.Graphics, modes);
                device = AddChoice("渲染设备", "");
                AddSection("显示");
                var auto = new PreviewSettings().DisplayFor(area.Size, dpi);
                var labels = new[] { "自动适应当前显示器（" + auto.Width + " × " + auto.Height + "）", "720 × 1280（竖屏 9:16）",
                    "1080 × 1920（竖屏 9:16）", "1280 × 720（横屏 16:9）", "1920 × 1080（横屏 16:9）", "720 × 1600（竖屏 9:20）",
                    "900 × 2000（竖屏 9:20）", "1080 × 2400（竖屏 9:20）" };
                string[] resolutionsForVersion = SupportedResolutions(preview);
                var resolutions = Array.ConvertAll(resolutionsForVersion, value => new Choice(value, labels[Array.IndexOf(Resolutions, value)]));
                resolution = AddChoice("屏幕分辨率", settings.Resolution, resolutions);
                frontend = AddChoice("显示前端", settings.Frontend,
                    new Choice("artemis", "ArtemisOS 自定义窗口"), new Choice("native", "Android Emulator 原生窗口"));
                maxFps = new NumericUpDown { Minimum = 1, Maximum = 240, Value = settings.MaxFps,
                    BackColor = PanelColor, ForeColor = Ink, AccessibleName = "显示帧率上限（1–240 FPS）" };
                AddField("显示帧率上限", maxFps);
                AddSection("Android");
                carrier = AddChoice("模拟运营商", settings.Carrier, new Choice("mobile", "中国移动（LTE）"),
                    new Choice("telecom", "中国电信（LTE）"), new Choice("unicom", "中国联通（LTE）"));
                cleanup = AddCheck("停用可选的 Google 预装应用", settings.Cleanup);
                videoCompat = AddCheck("视频软件解码（推荐）", settings.VideoCompat);
                var commands = new TableLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true,
                    ColumnCount = 3, BackColor = PanelColor, Padding = new Padding(spacing) };
                commands.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                commands.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                commands.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                var note = new Label { AutoSize = true, ForeColor = Muted, Anchor = AnchorStyles.Left, Text = "更改将在下次启动时生效" };
                var cancel = CommandButton("取消", false);
                cancel.DialogResult = DialogResult.Cancel;
                var save = CommandButton("保存配置", true);
                commands.Controls.Add(note, 0, 0);
                commands.Controls.Add(cancel, 1, 0);
                commands.Controls.Add(save, 2, 0);
                Controls.Add(commands);
                AcceptButton = save;
                CancelButton = cancel;
                graphics.SelectedIndexChanged += delegate { UpdateDevices(); };
                frontend.SelectedIndexChanged += delegate { maxFps.Enabled = Selected(frontend) == "artemis"; };
                maxFps.Enabled = settings.Frontend == "artemis";
                UpdateDevices();
                save.Click += delegate {
                    try { SaveSettings(root); DialogResult = DialogResult.OK; }
                    catch (Exception ex) { MessageBox.Show(this, ex.Message, "保存配置失败", MessageBoxButtons.OK, MessageBoxIcon.Error); }
                };
            }

            private static string ModeLabel(string mode)
            {
                switch (mode) {
                    case "host": return "硬件 OpenGL";
                    case "software": case "swiftshader": case "swangle": return "软件 ANGLE + SwiftShader";
                    default: return PreviewGraphics.GetModeLabel(mode);
                }
            }

            private Button CommandButton(string title, bool primary)
            {
                var button = new Button { Text = title, AutoSize = true, FlatStyle = FlatStyle.Flat,
                    BackColor = primary ? Accent : Surface, ForeColor = primary ? Surface : Ink,
                    Padding = new Padding(spacing, spacing / 3, spacing, spacing / 3),
                    Margin = new Padding(spacing / 2, 0, 0, 0), UseVisualStyleBackColor = false };
                button.FlatAppearance.BorderColor = primary ? Accent : Muted;
                return button;
            }

            private void AddSection(string title)
            {
                var label = new Label { Text = title, AutoSize = true, ForeColor = Accent,
                    Margin = new Padding(3, spacing, 3, spacing / 3) };
                fields.Controls.Add(label, 0, fields.RowCount++);
                fields.SetColumnSpan(label, 2);
            }

            private ComboBox AddChoice(string label, string selected, params Choice[] choices)
            {
                var list = new ComboBox { AccessibleName = label, DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill,
                    BackColor = PanelColor, ForeColor = Ink, FlatStyle = FlatStyle.Flat };
                SetChoices(list, selected, choices);
                AddField(label, list);
                return list;
            }

            private void AddField(string label, Control control)
            {
                int row = fields.RowCount++;
                fields.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left,
                    Margin = new Padding(3, spacing / 3, spacing * 2, spacing / 3) }, 0, row);
                fields.Controls.Add(control, 1, row);
            }

            private CheckBox AddCheck(string label, bool enabled)
            {
                var option = new CheckBox { AutoSize = true, Text = label, Checked = enabled, Margin = new Padding(3, spacing / 3, 3, spacing / 3) };
                fields.Controls.Add(option, 0, fields.RowCount++);
                fields.SetColumnSpan(option, 2);
                return option;
            }

            private static void SetChoices(ComboBox list, string current, IList<Choice> choices)
            {
                list.Items.Clear();
                int selected = 0;
                foreach (var choice in choices) {
                    int index = list.Items.Add(choice);
                    if (String.Equals(choice.Key, current, StringComparison.OrdinalIgnoreCase)) selected = index;
                }
                if (list.Items.Count > 0) list.SelectedIndex = selected;
            }

            private static string Selected(ComboBox choices)
            {
                var selected = choices.SelectedItem as Choice;
                return selected == null ? "" : selected.Key;
            }

            private void UpdateDevices()
            {
                string mode = Selected(graphics);
                device.Enabled = UsesDevice(mode);
                var choices = new List<Choice>();
                string existing = device.Enabled && mode == settings.Graphics ? settings.GraphicsDevice : "";
                if (device.Enabled) {
                    choices.Add(new Choice("", "仅有一张对应厂商显卡时自动选择"));
                    try {
                        foreach (var adapter in PreviewGraphics.GetDevices(mode)) choices.Add(new Choice(adapter.Id, adapter.Name));
                    } catch (InvalidOperationException) {
                        choices[0] = new Choice("", "无法读取显卡，请检查驱动或选择其他模式");
                    }
                    if (existing.Length > 0 && !choices.Exists(choice => String.Equals(choice.Key, existing, StringComparison.OrdinalIgnoreCase)))
                        choices.Add(new Choice(existing, "已保存的渲染设备当前不可用"));
                } else choices.Add(new Choice("", "由当前渲染模式选择设备"));
                SetChoices(device, existing, choices);
            }

            private void SaveSettings(string root)
            {
                string mode = Selected(graphics), deviceId = Selected(device);
                if (UsesDevice(mode) && (mode != settings.Graphics || deviceId != settings.GraphicsDevice))
                    PreviewGraphics.GetCandidates(mode, deviceId);
                settings.Profile = Selected(profile);
                settings.Graphics = mode;
                settings.GraphicsDevice = deviceId;
                settings.Resolution = Selected(resolution);
                settings.Frontend = Selected(frontend);
                settings.Carrier = Selected(carrier);
                settings.Cleanup = cleanup.Checked;
                settings.VideoCompat = videoCompat.Checked;
                settings.MaxFps = (int)maxFps.Value;
                settings.Save(root);
            }
        }

        private sealed class Choice
        {
            public readonly string Key;
            private readonly string text;

            public Choice(string key, string text)
            {
                Key = key;
                this.text = text;
            }

            public override string ToString() { return text; }
        }
#endif
    }
}
