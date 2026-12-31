using System;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Windows.Forms;
using ArtemisOS.Frontend;

internal static class PreviewSettingsTests
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    [STAThread]
    private static int Main(string[] args)
    {
        try { Run(args[0]); return 0; }
        catch (Exception ex) { Console.Error.WriteLine(ex.GetBaseException().Message); return 1; }
    }

    private static void CheckInstances(string root)
    {
        var primary = new FrontendOptions { Root = root, Instance = 1 };
        var secondary = new FrontendOptions { Root = root, Instance = 2 };
        Check(primary.Home == root && secondary.Home == Path.Combine(root, "instances", "02"), "Stable instance homes.");
        foreach (int invalid in new[] { -1, 0, InstanceHost.Limit + 1 }) {
            try { InstanceHost.Home(root, invalid); throw new InvalidOperationException("Invalid instance accepted."); }
            catch (ArgumentOutOfRangeException) { }
        }
        try { FrontendOptions.Parse(new[] { "--stop-instance" }); throw new InvalidOperationException("Implicit stop accepted."); }
        catch (ArgumentException) { }
        var first = new FrontendPaths(root, true, primary.Home);
        var second = new FrontendPaths(root, true, secondary.Home);
        Check(first.Adb == second.Adb && first.EmulatorDir == second.EmulatorDir &&
              first.RuntimeDir != second.RuntimeDir && first.LogsDir != second.LogsDir, "Share binaries, isolate runtime state.");
        new PreviewSettings { Profile = "high", Resolution = "900p", MaxFps = 55, Carrier = "unicom" }.Save(root);
        InstanceHost.Ensure(root, 2);
        var other = PreviewSettings.Load(secondary.Home);
        Check(other.VideoCompat && PreviewSettings.Load(root).VideoCompat, "Software video decoding defaults on for both homes.");
        other.VideoCompat = false;
        var renderer = other.Graphics;
        other.Save(secondary.Home);
        var reloaded = PreviewSettings.Load(secondary.Home);
        Check(!reloaded.VideoCompat && reloaded.Graphics == renderer && PreviewSettings.Load(root).VideoCompat,
              "System default decoding preserves the renderer and other instances.");
        Check(other.CpuCount == 2 && other.MemoryMiB == 4096 && other.Resolution == "720p" &&
              other.MaxFps == 20 && other.Carrier == "unicom", "New secondary defaults and API 37 RAM floor.");
        var multi = new FrontendOptions { Root = root, Workspace = true };
        var view = multi.LaunchDisplay(PreviewSettings.Load(root));
        Check(view.Width == 720 && view.Height == 1600 && view.Density == 320 && PreviewSettings.WorkspaceFps == 20,
              "The workspace preset must also apply to 01 without overwriting single-device preferences.");
        var stream = ViewerArguments.Build("emulator-5584", "desk", PreviewSettings.WorkspaceFps, true, true);
        Check(Array.IndexOf(stream, "--no-clipboard-autosync") >= 0 &&
            Array.IndexOf(ViewerArguments.Build("emulator-5584", "single", 60, true), "--no-clipboard-autosync") >= 0 &&
            Array.IndexOf(ViewerArguments.Build("emulator-5554", "legacy", 60, false), "--no-clipboard-autosync") < 0, "Android 17 clipboard isolation");
        Check(Array.IndexOf(stream, "--max-fps=20")>=0 && Array.IndexOf(stream, "--max-size=1600")>=0 &&
              Array.IndexOf(stream, "127.0.0.1:5585")>=0, "Workspace mirrors use a serial-scoped 20 FPS stream.");
        multi.FollowSettings = true;
        Check(multi.LaunchDisplay(PreviewSettings.Load(root)).Width==900 &&
              primary.LaunchDisplay(PreviewSettings.Load(root)).Width==900, "Saved single-device and custom resolutions must survive.");
        var state=new InstanceState { EnginePid=2, EngineTicks=456 };
        Check(state.Matches(new ProcessIdentity { Pid=2, StartTimeUtcTicks=456 }) &&
              !state.Matches(new ProcessIdentity { Pid=2, StartTimeUtcTicks=457 }) &&
              !state.Matches(new ProcessIdentity { Pid=3, StartTimeUtcTicks=456 }), "Reject stale or reused backend identities.");
        other.MaxFps = 42;
        other.Save(secondary.Home);
        InstanceHost.Ensure(root, 2);
        Check(PreviewSettings.Load(root).MaxFps == 55 && PreviewSettings.Load(secondary.Home).MaxFps == 42,
              "Reopening a guest must preserve both settings files.");
        for (int id = 1; id <= InstanceHost.Limit; id++)
            Check(InstanceHost.Port(id) == 5584 + 2 * (id - 1), "Distinct console and ADB pairs.");
        using (var one = new InstanceHost(primary))
        using (var two = new InstanceHost(secondary)) {
            InstanceHost.RequestStop(secondary.Home);
            Check(two.Token.WaitHandle.WaitOne(2000) && !one.Token.IsCancellationRequested, "Stop is scoped to one home.");
        }
    }

    private static void Run(string root)
    {
        Application.EnableVisualStyles();
        CheckInstances(Path.Combine(root, "multi"));
        CheckWorkspace();
        var workArea = new Size(1920, 1040);
        var settings = PreviewSettings.Load(root);
        Check(settings.Resolution == "auto" && settings.Profile == "low" && settings.MaxFps == 60, "New installs use the preview defaults.");
        var display = settings.DisplayFor(workArea, 1);
        Check(display.Width >= 432 && display.Width <= 540 && display.Height <= workArea.Height, "A 1080p display fits a compact portrait guest before boot.");
        Check(display.Width * 160 == 360 * display.Density && display.Height * 160 == 800 * display.Density, "Auto preserves the logical 360 by 800 Android display.");
        Check(settings.DisplayFor(new Size(3840, 2120), 1.5).Height > display.Height, "A larger work area can use a larger guest framebuffer.");
        Check(settings.DisplayFor(workArea, 2).Height <= display.Height, "Higher DPI leaves room for desktop window chrome.");

        string path = Path.Combine(root, "data", "preferences.ini");
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllText(path, "profile=high\r\nresolution=1920x1080\r\nfrontend=native\r\ncleanup=0\r\nvideo_compat=0\r\ncarrier=telecom\r\ngraphics=swiftshader\r\nmax_fps=47\r\nfuture_key=value\r\n");
        settings = PreviewSettings.Load(root);
        Check(settings.Profile == "high" && settings.Frontend == "native" && settings.Carrier == "telecom", "Existing resource, carrier and frontend choices survive migration.");
        Check(!settings.Cleanup && !settings.VideoCompat && settings.MaxFps == 47, "Existing guest switches and frame limit survive migration.");
        Check(settings.Graphics == "lavapipe", "The SwiftShader alias keeps its software rendering behavior.");
        display = settings.DisplayFor(new Size(1024, 700), 1.5);
        Check(display.Width == 1920 && display.Height == 1080 && display.Density == 480, "A saved guest resolution always wins over monitor measurements.");
        settings.Resolution = "auto";
        settings.Save(root);
        Check(PreviewSettings.Load(root).Resolution == "auto" && File.ReadAllText(path).Contains("future_key=value"), "Saving auto preserves unrelated keys.");

        File.WriteAllText(path, "graphics=vulkan_intel\ngraphics_device=PCI\\VEN_8086&DEV_1234\\1&2\nresolution=unknown\nmax_fps=241\n");
        settings = PreviewSettings.Load(root);
        Check(settings.Resolution == "auto" && settings.MaxFps == 60, "Invalid settings use preview defaults.");
        Check(settings.GraphicsDevice == "PCI\\VEN_8086&DEV_1234\\1&2", "A previously selected PCI adapter is kept even when unavailable.");
        settings.Save(root);
        Check(PreviewSettings.Load(root).GraphicsDevice == settings.GraphicsDevice, "A saved adapter round-trips.");
        var secondWriter = PreviewSettings.Load(root);
        secondWriter.Carrier = "unicom";
        secondWriter.Save(root);
        settings.MaxFps = 30;
        settings.Save(root);
        Check(PreviewSettings.Load(root).Carrier == "unicom", "A stale settings dialog does not overwrite an independent change.");
        // Simulate a reader that did not opt into FILE_SHARE_DELETE.
        settings.MaxFps = 47;
        var originalText = File.ReadAllText(path);
        bool busy = false;
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read)) {
            try { settings.Save(root); }
            catch (IOException) { busy = true; }
        }
        Check(busy && File.ReadAllText(path) == originalText, "Failed save overwrote existing preferences.");
        using (var held = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read)) {
            var release = new System.Threading.Thread(new System.Threading.ThreadStart(delegate {
                System.Threading.Thread.Sleep(45);
                held.Close();
            }));
            release.Start();
            try { settings.Save(root); }
            finally { release.Join(); }
        }
        Check(PreviewSettings.Load(root).MaxFps == 47 && PreviewSettings.Load(root).Carrier == "unicom",
            "Transient lock retry lost the edited setting or a concurrent change.");
        Console.WriteLine("PASS: atomic preference writes after transient locks; persistent locks leave the old file intact.");

        foreach (double dpi in new[] { 1.0, 1.25, 1.5, 2.0, 2.5 }) {
            foreach (var area in new[] { workArea, new Size(1280, 680), new Size(800, 560), new Size(620, 970) }) {
                foreach (var video in new[] { new Size(720, 1600), new Size(1920, 1080) }) {
                    double chrome = FrontendLayout.PreviewChromeScale(area, dpi);
                    var bounds = FrontendLayout.PreviewWindowForVideo(video, area, chrome, (int)(800 * chrome));
                    var layout = FrontendLayout.Calculate(bounds, chrome, video);
                    Check(bounds.Width < area.Width && bounds.Height < area.Height, "The desktop window stays inside the taskbar-adjusted work area.");
                    Check(layout.Video.Right < layout.Toolbar.Left, "The video leaves the toolbar visible.");
                    Check(Math.Abs(layout.Video.Width / (double)layout.Video.Height - video.Width / (double)video.Height) < .012,
                        "The preview preserves the guest aspect ratio while fitting to the host work area.");
                    var tools = FrontendLayout.PreviewToolBounds(layout.Toolbar, chrome, 12);
                    for (int i = 0; i < tools.Length; i++) {
                        Check(layout.Toolbar.Contains(tools[i]) && tools[i].Height >= 12, "All twelve toolbar buttons fit and remain selectable.");
                        if (i > 0) Check(tools[i - 1].Bottom <= tools[i].Top, "Toolbar buttons stay separate.");
                    }
                }
            }
        }

        var freshRoot = Path.Combine(root, "fresh");
        var options = new FrontendOptions { Root = freshRoot, Preview = true, PreviewNative = true, Port = 5584 };
        using (var shell = new ShellForm(options)) {
            var monitor = Screen.FromHandle(shell.Handle).WorkingArea;
            Check(monitor.Contains(shell.Bounds), "The first visible shell bounds already fit the launch monitor.");
            Check(options.PreviewDisplay.Height == PreviewSettings.Load(freshRoot).DisplayFor(monitor.Size, NativeDisplay.Scale(shell.Handle)).Height,
                "The shell passes the automatic display size to the runtime before launch.");
        }

        var dialogType = typeof(PreviewSettings).GetNestedType("SettingsDialog", BindingFlags.NonPublic);
        var dialogArea = new Rectangle(new Point(100, 40), workArea);
        foreach (bool preview in new[] { false, true }) {
            using (var dialog = (Form)Activator.CreateInstance(dialogType, freshRoot, PreviewSettings.Load(freshRoot, preview), dialogArea, 1.25, preview)) {
                IntPtr handle = dialog.Handle;
                dialog.PerformLayout();
                Check(dialogArea.Contains(dialog.Bounds), "The Windows settings dialog fits 1080p with 125% scaling.");
                var scroll = (Panel)dialog.Controls[0];
                var fields = (TableLayoutPanel)scroll.Controls[0];
                Check(fields.RowCount == 12 && fields.GetControlFromPosition(0, 1).Text == "虚拟 CPU 和内存",
                    "The dialog includes the shared configuration fields and displays Chinese labels correctly.");
                var profile = (ComboBox)fields.GetControlFromPosition(1, 1);
                Check(profile.Items[0].ToString().Contains(preview ? "/ 4 GB" : "/ 2.5 GB"), "Low profile reports the correct memory for this edition.");
                Check(scroll.AutoScroll && scroll.Bottom <= dialog.Controls[1].Top, "The settings fields scroll while the save and cancel buttons remain visible.");
            }
        }
        Console.WriteLine("PASS: preview settings migration, automatic display selection, manual display, first launch bounds and DPI-aware controls.");
    }

    private static void CheckWorkspace()
    {
        foreach (var area in new[] { new Rectangle(0,0,556,308), new Rectangle(0,0,1092,668),
            new Rectangle(11,12,660,1420), new Rectangle(20,40,2160,1280) })
        foreach (double scale in new[] { .8, 1, 1.5, 2 })
        for (int count=1;count<=16;count++) {
            var devices=new Size[count];
            for (int i=0;i<count;i++) devices[i]=i%3==1 ? new Size(1600,720) : new Size(720,1600);
            var cells=WorkspaceLayout.Fit(area,devices,scale);
            for (int i=0;i<count;i++) {
                var cell=cells[i];
                Check(cell.Video.Width>0 && cell.Video.Height>0 && area.Contains(cell.Card), "Tile exceeds the work area.");
                Check(new Rectangle(Point.Empty,cell.Card.Size).Contains(cell.Video), "Screen outside its tile.");
                Check(Math.Abs(cell.Video.Width - cell.Video.Height * (devices[i].Width/(double)devices[i].Height))<3,
                    "Mixed orientation must preserve aspect ratios.");
                for(int j=0;j<i;j++) Check(!cell.Card.IntersectsWith(cells[j].Card), "Overlapping devices.");
            }
        }
        var portrait=new Size(720,1600);
        var four=new[] { portrait,portrait,portrait,portrait };
        var wide=WorkspaceLayout.Fit(new Rectangle(0,0,1550,845),four,1);
        var narrow=WorkspaceLayout.Fit(new Rectangle(0,0,600,1350),four,1);
        Check(wide[0].Card.Y==wide[3].Card.Y && narrow[0].Card.Y<narrow[3].Card.Y,
            "Wide and portrait monitors should adapt automatically.");
        var work=new Rectangle(0,0,1160,650);
        var enlarged=WorkspaceLayout.Focus(work,portrait,1.25);
        Check(work.Contains(enlarged.Card) && !enlarged.Tools.IsEmpty &&
            !enlarged.Tools.IntersectsWith(enlarged.Video) &&
            enlarged.Video.Height>WorkspaceLayout.Fit(work,four,1.25)[0].Video.Height,
            "Focused phones should gain height and keep their controls outside the picture.");
        var landscape=WorkspaceLayout.Focus(work,new Size(1600,720),1.25);
        Check(work.Contains(landscape.Card) && landscape.Video.Width>landscape.Video.Height,
            "Landscape focus must stay inside the stage.");
        var mixed=WorkspaceLayout.Fit(work,new[]{portrait,new Size(1600,720),portrait,portrait},1.25);
        Check(mixed[1].Video.Width>mixed[0].Video.Width, "A rotated phone should get extra horizontal space.");
        Console.WriteLine("PASS: workspace layout, mixed rotations, DPI and device isolation.");
    }
}
