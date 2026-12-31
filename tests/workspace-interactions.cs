using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Threading;
using Timer = System.Windows.Forms.Timer;
using System.Windows.Forms;
using ArtemisOS.Frontend;

internal static class WorkspaceInteractionTests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly string Output = AppDomain.CurrentDomain.BaseDirectory;
    private static readonly string LaunchMarker = Path.Combine(Output, "unexpected-launch.txt");

    [STAThread]
    private static int Main(string[] args)
    {
        // InstanceHost.Launch starts Application.ExecutablePath. A regression therefore
        // reaches this guard instead of starting a real emulator or ADB client.
        if (args.Length != 0) {
            File.WriteAllText(LaunchMarker, String.Join(" ", args));
            return 2;
        }
        try {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            string root=Path.Combine(Output, "isolated-install");
            Run(root);
            CheckLifetime(root);
            CheckInlineAndRemove(Path.Combine(Output,"removal-fixture"));
            return 0;
        } catch (Exception ex) {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }

    private static void Check(bool success, string reason)
    {
        if (!success) throw new InvalidOperationException(reason);
    }

    private static void ExpectBlocked(Action action,string reason)
    {
        try { action(); }
        catch(ArgumentOutOfRangeException) { return; }
        catch(IOException) { return; }
        throw new InvalidOperationException(reason);
    }

    private static void CheckInlineAndRemove(string root)
    {
        new PreviewSettings().Save(root);
        InstanceHost.Ensure(root,2);
        InstanceHost.Ensure(root,3);
        using(var form=new InstanceManager(new FrontendOptions { Root=root, Preview=true, PreviewNative=true, Manager=true })) {
            form.ShowInTaskbar=false;
            form.Opacity=0;
            form.Location=new Point(SystemInformation.VirtualScreen.Left-4000,0);
            form.ClientSize=new Size(1280,800);
            form.Show();
            Application.DoEvents();
            Field<Timer>(form,"timer").Stop();
            var devices=Field<Dictionary<int,WorkspaceTile>>(form,"devices");
            var tile=devices[2];
            var remove=Field<DeskButton>(form,"removeDevice");
            form.SelectDevice(1);
            Check(!remove.Visible && !form.CanRemove(devices[1]),"Primary deletion is exposed.");
            ExpectBlocked(delegate { InstanceHost.DeleteSecondary(root,1); },"Primary deleted.");
            ExpectBlocked(delegate { InstanceHost.DeleteSecondary(root,17); },"Out of bounds.");
            form.SelectDevice(2);
            using(var menu=CreateMenu(form,tile,4)) Choice(menu,"软件 Lavapipe（CPU 渲染）").PerformClick();
            using(var menu=CreateMenu(form,tile,6)) Choice(menu,"Android 原生窗口").PerformClick();
            using(var menu=CreateMenu(form,tile,7)) Choice(menu,"系统默认").PerformClick();
            using(var menu=CreateMenu(form,tile,8)) Choice(menu,"保留可选应用").PerformClick();
            using(var menu=CreateMenu(form,tile,3)) {
                menu.Opacity=0;
                menu.Show(form,new Point(10,10));
                NumericUpDown editor=null;
                foreach(ToolStripItem item in menu.Items)
                    if(item is ToolStripControlHost) editor=((ToolStripControlHost)item).Control as NumericUpDown;
                Check(editor!=null && editor.Minimum==1 && editor.Maximum==240,"Missing FPS editor.");
                editor.Value=57;
                Choice(menu,"应用自定义帧率").PerformClick();
                Application.DoEvents();
            }
            var prefs=PreviewSettings.Load(tile.Home);
            Check(!prefs.Cleanup && !prefs.VideoCompat && prefs.Frontend=="native" && prefs.Graphics=="lavapipe" &&
                prefs.MaxFps==57 && form.UseInstanceSettings(2),"Inline options not persisted.");
            Check(PreviewSettings.Load(root).Cleanup && PreviewSettings.Load(devices[3].Home).VideoCompat,"Cross-instance write.");
            Check(remove.Visible && remove.Enabled && form.CanRemove(tile),"Missing delete control.");
            var inspector=Field<DeskPanel>(form,"inspector");
            foreach(var size in new[]{form.MinimumSize,new Size(1280,800)}) {
                form.ClientSize=size;
                form.Reflow();
                ButtonsFit(inspector);
                using(var bmp=new Bitmap(inspector.Width,inspector.Height)) {
                    inspector.DrawToBitmap(bmp,inspector.ClientRectangle);
                    bmp.Save(Path.Combine(Output,"inspector-"+size.Width+".png"));
                }
            }
            Console.WriteLine("PASS: inline graphics, frontend, software decoding, app cleanup and custom FPS.");
            tile.Pending=true;
            Check(!form.CanRemove(tile),"Pending deletion allowed.");
            tile.Pending=false;
            using(var held=new Mutex(false,InstanceHost.OwnerName(tile.Home)))
                ExpectBlocked(delegate { InstanceHost.DeleteSecondary(root,2); },"Running deletion allowed.");
            using(var held=new Mutex(false,InstanceHost.EditorName(tile.Home)))
                ExpectBlocked(delegate { InstanceHost.DeleteSecondary(root,2); },"Deletion while editing.");
            string avd=Path.Combine(tile.Home,"avd");
            Directory.CreateDirectory(avd);
            string disk=Path.Combine(avd,"userdata.img");
            using(File.Create(disk))
                ExpectBlocked(delegate { InstanceHost.DeleteSecondary(root,2); },"Open disk deleted.");
            Check(File.Exists(Path.Combine(tile.Home,"data","preferences.ini")),"Preflight partially deleted settings.");
            string foreign=Path.Combine(tile.Home,"outside.txt");
            File.WriteAllText(foreign,"unexpected");
            ExpectBlocked(delegate { InstanceHost.DeleteSecondary(root,2); },"Unrecognized folder was removed.");
            File.Delete(foreign);
            var removeConfirmed=typeof(InstanceManager).GetMethod("RemoveConfirmed",Private);
            var controls=Field<List<DeskButton>>(form,"buttons");
            int prior=controls.Count;
            using(var stale=CreateMenu(form,tile,6)) {
                removeConfirmed.Invoke(form,new object[]{tile});
                Check(form.SelectedId==0 && !devices.ContainsKey(2) && !Directory.Exists(tile.Home) &&
                    devices.ContainsKey(3) && tile.Card.IsDisposed && tile.Sidebar.IsDisposed,"Device still present.");
                Click(form,"create");
                Choice(stale,"Android 原生窗口").PerformClick();
                Check(controls.Count==prior && form.SelectedId==2 && !form.UseInstanceSettings(2) &&
                    !form.CanRemove(tile) && !File.Exists(disk) && PreviewSettings.Load(tile.Home).Frontend=="artemis",
                    "Stale state or controls reused with slot 02.");
            }
            Check(File.Exists(Path.Combine(root,"data","preferences.ini")) &&
                File.Exists(Path.Combine(devices[3].Home,"data","preferences.ini")),"Sibling damaged.");
            form.Close();
            Application.DoEvents();
        }
        Console.WriteLine("PASS: protected primary, running, editing, locked and unknown homes; stopped instance deletion and clean reuse.");
    }

    private static void CheckLifetime(string root)
    {
        var options=new FrontendOptions { Root=root, Preview=true, PreviewNative=true, Manager=true };
        var errors=new List<string>();
        using (var desk=new InstanceManager(options)) {
            desk.ShowInTaskbar=false; desk.Opacity=0;
            desk.Location=new Point(SystemInformation.VirtualScreen.Left-4000,0);
            var wake=new EventWaitHandle(false,EventResetMode.AutoReset);
            typeof(InstanceManager).GetField("activate",Private).SetValue(desk,wake);
            desk.Show();
            Application.DoEvents();
            var timer=Field<Timer>(desk,"timer");
            var tick=typeof(Timer).GetMethod("OnTick",Private);
            wake.Set();
            tick.Invoke(timer,new object[]{EventArgs.Empty});
            Check(!wake.WaitOne(0),"Activation no longer works.");
            desk.SelectDevice(2);
            var tile=Field<Dictionary<int,WorkspaceTile>>(desk,"devices")[2];
            var rows=new[]{0,1,2,3,5};
            for(int i=0;i<30;i++) {
                var menu=CreateMenu(desk,tile,rows[i%rows.Length]);
                menu.Opacity=0;
                bool releasedInsideClosed=false;
                menu.Closed+=delegate { releasedInsideClosed=menu.IsDisposed; };
                try {
                    menu.Show(desk,new Point(10,10));
                    ToolStripMenuItem entry=null;
                    foreach(ToolStripItem item in menu.Items) {
                        var choice=item as ToolStripMenuItem;
                        if(choice!=null && choice.Enabled && choice.Checked) { entry=choice; break; }
                    }
                    Check(entry!=null,"Missing current option.");
                    entry.Select();
                    if (i%3==2) menu.Close(ToolStripDropDownCloseReason.AppClicked);
                    else {
                        var key=i%3==0 ? Keys.Escape : Keys.Enter;
                        typeof(ContextMenuStrip).GetMethod("ProcessDialogKey",Private).Invoke(menu,new object[]{key});
                    }
                    Check(!menu.Visible,"Keyboard or click did not dismiss menu.");
                    Application.DoEvents();
                    if (releasedInsideClosed) errors.Add("Menu was disposed inside Closed.");
                    Check(menu.IsDisposed,"A closed popup survived the next UI turn.");
                } catch (Exception ex) {
                    errors.Add(ex.GetBaseException().ToString()); break;
                } finally { menu.Dispose(); }
                if(errors.Count>0) break;
            }
            var popups=Field<System.ComponentModel.Container>(desk,"popups");
            Check(popups.Components.Count==0,"Closed popup was retained.");
            var pending=CreateMenu(desk,tile,3);
            pending.Opacity=0;
            pending.Show(desk,new Point(10,10));
            pending.Close();
            // Application.Run may unwind without FormClosed. The outer using
            // releases the activation event before Program shows an error box.
            desk.Dispose();
            Check(pending.IsDisposed,"A pending menu was leaked during shutdown.");
            wake.Dispose();
            if(timer.Enabled) errors.Add("Timer still running after Dispose.");
            try { tick.Invoke(timer,new object[]{EventArgs.Empty}); }
            catch(Exception ex) { errors.Add(ex.GetBaseException().ToString()); }
        }
        Check(errors.Count==0,String.Join(Environment.NewLine,errors));
        Console.WriteLine("PASS: popup close, keyboard selection, activation and exceptional workspace disposal.");
    }

    private static T Field<T>(object value, string name)
    {
        return (T)value.GetType().GetField(name, Private).GetValue(value);
    }

    private static void Click(object owner, string name)
    {
        var button = Field<DeskButton>(owner, name);
        Check(button.CanSelect && button.Enabled, "Cannot select " + button.AccessibleName);
        button.PerformClick();
    }

    private static void CheckDivider(InstanceManager form, DeskPanel rail)
    {
        var divider=Field<DeskPanel>(form, "divider");
        Point p=divider.PointToScreen(new Point(2, divider.Height/2));
        int before=rail.Width;
        // Deliver a sequence of WinForms mouse events in screen coordinates. The divider
        // itself moves on each step, so accumulating client coordinates would overshoot.
        Action<string,int> send=delegate(string method, int dx) {
            Point local=divider.PointToClient(new Point(p.X+form.D(dx),p.Y));
            typeof(Control).GetMethod(method,Private).Invoke(divider,new object[]{
                new MouseEventArgs(MouseButtons.Left,1,local.X,local.Y,0)
            });
        };
        send("OnMouseDown",0);
        send("OnMouseMove",31);
        send("OnMouseMove",63);
        send("OnMouseUp",63);
        Check(Math.Abs(rail.Width-before-form.D(63))<=2 && !divider.Capture,"Moving the divider lost the drag or its origin.");
        var file=Path.Combine(form.Root,"data","workspace-width.txt");
        Check(Math.Abs(Int32.Parse(File.ReadAllText(file))-253)<=1, "Dragging did not save the new sidebar width.");
        typeof(Control).GetMethod("OnDoubleClick",Private).Invoke(divider,new object[]{ EventArgs.Empty });
        Check(rail.Width==form.D(208) && File.ReadAllText(file)=="0","Double click failed to restore automatic sizing.");
        Console.WriteLine("PASS: drag with moving origin, mouse release, width persistence and double click reset.");
    }

    private static void ButtonsFit(Control parent)
    {
        var visible = new List<Button>();
        foreach (Control control in parent.Controls) {
            var button = control as Button;
            if (button == null || !button.Visible) continue;
            Check(button.Width > 0 && button.Height > 0 && parent.ClientRectangle.Contains(button.Bounds),
                button.AccessibleName + " outside " + parent.ClientSize + " at " + button.Bounds);
            foreach (var other in visible)
                Check(!button.Bounds.IntersectsWith(other.Bounds),
                    button.AccessibleName + " overlaps " + other.AccessibleName + " at " + parent.ClientSize);
            visible.Add(button);
        }
    }

    private static void AssertLayout(InstanceManager form, Dictionary<int, WorkspaceTile> devices)
    {
        var rail = Field<DeskPanel>(form, "rail");
        var stage = Field<DeskPanel>(form, "stage");
        var inspector = Field<DeskPanel>(form, "inspector");
        Check(inspector.Visible == (form.SelectedId != 0), "Selected device and panel visibility disagree.");
        Check(rail.Visible && rail.Width > 0 && form.ClientRectangle.Contains(rail.Bounds), "Sidebar outside workspace.");
        Check(stage.Visible && stage.Width > 0 && form.ClientRectangle.Contains(stage.Bounds), "Stage outside workspace.");
        Check(rail.Right <= stage.Left, "Sidebar covers the stage.");
        if (inspector.Visible) {
            Check(inspector.Width > 0 && form.ClientRectangle.Contains(inspector.Bounds) && stage.Right <= inspector.Left,
                "Inspector covers the stage at " + form.ClientSize);
            ButtonsFit(inspector);
            var selected = devices[form.SelectedId];
            Check(Field<DeskButton>(selected, "select").Active, "Device not highlighted.");
            Check(Field<DeskButton>(form, "stopDevice").Visible == selected.InGrid &&
                Field<DeskButton>(form, "endpoint").Enabled == selected.Ready,
                "Inspector controls do not match the selected device.");
        }
        ButtonsFit(form);
        ButtonsFit(rail);
        var cards = new List<Rectangle>();
        foreach (var tile in devices.Values) {
            ButtonsFit(tile.Sidebar);
            if (!tile.Card.Visible) continue;
            Check(tile.Card.Width > 0 && tile.Card.Height > 0 && stage.ClientRectangle.Contains(tile.Card.Bounds),
                "Device " + tile.Id + " outside live area at " + stage.ClientSize);
            foreach (var card in cards)
                Check(!tile.Card.Bounds.IntersectsWith(card), "Two live devices overlap.");
            cards.Add(tile.Card.Bounds);
        }
    }

    private static void VerifyFiles(Dictionary<string, byte[]> expected, Dictionary<string, DateTime> timestamps)
    {
        Check(!File.Exists(LaunchMarker), "A workspace interaction launched an instance.");
        foreach (var pair in expected) {
            Check(File.Exists(pair.Key) == (pair.Value != null), "Preferences created or removed: " + pair.Key);
            if (pair.Value != null)
                Check(File.GetLastWriteTimeUtc(pair.Key) == timestamps[pair.Key] &&
                    System.Linq.Enumerable.SequenceEqual(pair.Value, File.ReadAllBytes(pair.Key)),
                    "Unexpected preferences rewrite: " + pair.Key);
        }
    }

    private static void SetDetail(InstanceManager form, WorkspaceTile tile, int row, int index, string value)
    {
        typeof(InstanceManager).GetMethod("SetDetailValue", Private)
            .Invoke(form, new object[] { tile, row, index, value });
    }

    private static void CheckPolicy(InstanceManager form, bool custom)
    {
        for (int id=1; id<=4; id++)
            Check(form.UseInstanceSettings(id) == (id == 2 && custom), "Wrong launch policy for device " + id);
        Check(form.RestartWithSettings(2, !custom) == custom, "Device 02 must restart with its chosen display policy.");
        Check(form.RestartWithSettings(1, true) && !form.RestartWithSettings(1, false),
            "Device 01 must retain its existing restart mode.");
    }

    private static ContextMenuStrip CreateMenu(InstanceManager form, WorkspaceTile tile, int row)
    {
        // Use production menu items and handlers without showing a desktop popup.
        return (ContextMenuStrip)typeof(InstanceManager).GetMethod("CreateFieldMenu", Private)
            .Invoke(form, new object[] { tile, row });
    }

    private static ToolStripMenuItem Choice(ContextMenuStrip menu, string text)
    {
        foreach (ToolStripItem item in menu.Items)
            if (item is ToolStripMenuItem && item.Text == text && item.Enabled) return (ToolStripMenuItem)item;
        throw new InvalidOperationException("Missing menu choice: " + text);
    }

    private static void CheckSettings(InstanceManager form, WorkspaceTile tile)
    {
        Click(tile, "select");
        Check(form.SelectedId == 2 && !form.UseInstanceSettings(2), "Expected the default workspace policy.");
        SetDetail(form, tile, 0, 1, "");
        var settings = PreviewSettings.Load(tile.Home);
        Check(settings.Profile == "medium" && settings.Resolution == "720p" && settings.MaxFps == 20 &&
            !form.UseInstanceSettings(2), "Changing the device profile also changed the display policy.");
        SetDetail(form, tile, 3, 2, "45 FPS");
        settings = PreviewSettings.Load(tile.Home);
        Check(settings.Profile == "medium" && settings.MaxFps == 45, "Device 02 did not retain profile and frame limit.");
        CheckPolicy(form, true);
        var file = Path.Combine(tile.Home, "data", "preferences.ini");
        var timestamp = File.GetLastWriteTimeUtc(file);
        SetDetail(form, tile, 1, 0, "");
        CheckPolicy(form, false);
        Check(Field<string[]>(form, "fieldValues")[3] == "20 FPS" && PreviewSettings.Load(tile.Home).MaxFps == 45,
            "The 20 FPS workspace policy must preserve the saved frame limit.");
        SetDetail(form, tile, 1, 1, "");
        CheckPolicy(form, true);
        Check(Field<string[]>(form, "fieldValues")[3] == "45 FPS" && File.GetLastWriteTimeUtc(file) == timestamp,
            "Switching the policy must restore the saved limit without rewriting it.");

        using (var menu = CreateMenu(form, tile, 2)) {
            Check(Choice(menu, "720 × 1600").Checked, "The saved resolution is not checked.");
            Choice(menu, "900 × 2000").PerformClick();
        }
        using (var menu = CreateMenu(form, tile, 5))
            Choice(menu, "中国电信").PerformClick();
        settings = PreviewSettings.Load(tile.Home);
        Check(settings.Profile == "medium" && settings.MaxFps == 45 &&
            settings.Resolution == "900p" && settings.Carrier == "telecom", "Menu choices did not persist.");
        using (var stale = CreateMenu(form, tile, 3)) {
            Check(Choice(stale, "45 FPS").Checked, "The saved frame limit is not checked.");
            form.SelectDevice(1);
            Choice(stale, "90 FPS").PerformClick();
            Check(PreviewSettings.Load(tile.Home).MaxFps == 45, "A stale menu changed the previous selection.");
        }
        Console.WriteLine("PASS: resolution and carrier menu clicks, stale menu ignored after a selection change.");
    }

    private static void CheckLiveControls(InstanceManager form, WorkspaceTile tile)
    {
        Click(tile, "select");
        Check(tile.Ready && form.SelectedId == tile.Id && form.FocusedId == 0, "Live selection also focused a card.");
        Click(form, "primary");
        Check(form.SelectedId == 0 && form.FocusedId == tile.Id && tile.Card.Visible, "Cannot focus a live card.");
        Click(form, "all");
        Check(form.FocusedId == 0 && form.SelectedId == 0, "Cannot return to the overview.");
        var stopping = typeof(WorkspaceTile).GetField("stopping", Private);
        stopping.SetValue(tile, true);
        Click(tile, "select");
        Check(!tile.Ready && !Field<DeskButton>(form, "secondary").Enabled &&
            !Field<DeskButton>(form, "primary").Enabled && !Field<DeskButton>(form, "stopDevice").Enabled,
            "A stopping device still presents active controls.");
        stopping.SetValue(tile, false);
        Click(form, "closeDetails");
    }

    private static void Run(string root)
    {
        var options = new FrontendOptions { Root=root, Preview=true, PreviewNative=true, Manager=true };
        new PreviewSettings { Profile="high", Resolution="900p", MaxFps=47 }.Save(root);
        InstanceHost.Ensure(root, 2);
        InstanceHost.Ensure(root, 3);
        Directory.CreateDirectory(InstanceHost.Home(root, 4)); // No saved preferences yet.
        var before = new Dictionary<string, byte[]>();
        var timestamps = new Dictionary<string, DateTime>();
        for (int i=1;i<=4;i++) {
            string file = Path.Combine(InstanceHost.Home(root, i), "data", "preferences.ini");
            before[file] = File.Exists(file) ? File.ReadAllBytes(file) : null;
            timestamps[file] = File.GetLastWriteTimeUtc(file);
        }

        using (var form = new InstanceManager(options)) {
            // An invisible offscreen window supports real WinForms PerformClick and layout.
            form.ShowInTaskbar = false;
            form.Opacity = 0;
            form.Location = new Point(SystemInformation.VirtualScreen.Left - 4000, 0);
            form.ClientSize = new Size(1920, 1080);
            form.Show();
            Application.DoEvents();
            Field<Timer>(form, "timer").Stop();
            var devices = Field<Dictionary<int, WorkspaceTile>>(form, "devices");
            Check(devices.Count == 4, "Unexpected number of devices.");
            form.SetRailWidth(221);
            foreach (int id in new[] { 4, 2, 1, 3, 4 }) {
                var tile = devices[id];
                Click(tile, "select");
                Check(form.SelectedId == id && !tile.InGrid && !InstanceHost.Running(tile.Home),
                    "Selecting stopped device " + id + " must only show its details.");
                AssertLayout(form, devices);
            }
            Click(form, "closeDetails");
            Check(form.SelectedId == 0, "Details did not close.");
            AssertLayout(form, devices);
            Console.WriteLine("PASS: stopped device names only show details, including a device with no preferences.");

            var rail = Field<DeskPanel>(form, "rail");
            var stage = Field<DeskPanel>(form, "stage");
            form.SetRailWidth(190);
            CheckDivider(form, rail);
            form.SetRailWidth(190);
            int narrowWidth = rail.Width, originalStage = stage.Width;
            form.SetRailWidth(310);
            Check(rail.Width > narrowWidth && stage.Width < originalStage, "Dragging the sidebar must resize the stage.");
            form.SetRailWidth(4096);
            Check(!form.Compact && rail.Width <= form.D(360) + 1, "Sidebar exceeds its maximum.");
            form.SetRailWidth(66);
            Check(form.Compact && rail.Width < narrowWidth, "Dragging to icon size must compact the sidebar.");
            Click(form, "fold");
            Check(!form.Compact && rail.Width >= form.D(178) - 1, "Expanding did not restore a usable list.");
            Click(form, "fold");
            Check(form.Compact, "The sidebar cannot be collapsed again.");
            Console.WriteLine("PASS: variable-width sidebar, bounds, collapse and expand.");

            // Only layout inputs are simulated. There are no viewers, engines or ADB sessions.
            for (int i=1;i<=3;i++) {
                devices[i].Running = true;
                devices[i].State = new InstanceState { Port=InstanceHost.Port(i), Mode="工作台", Fps=20 };
            }
            foreach (var field in new[] { "active", "ready" })
                typeof(InstanceManager).GetField(field, Private).SetValue(form, 3);
            foreach (var window in new[] { form.MinimumSize, new Size(1250,710), new Size(2292,1432) }) {
                form.ClientSize = window;
                foreach (int width in new[] { 66, 178, 220, 360 }) {
                    form.SetRailWidth(width);
                    foreach (int id in new[] { 0, 4, 2, 0 }) {
                        form.SelectDevice(id);
                        form.Reflow();
                        Check(form.SelectedId == id, "Selection changed on resize.");
                        Check(devices[1].Card.Visible && devices[2].Card.Visible && devices[3].Card.Visible &&
                            !devices[4].Card.Visible, "Selecting a name must not hide the other live devices.");
                        AssertLayout(form, devices);
                    }
                }
            }
            Console.WriteLine("PASS: mixed-state layouts fit the minimum, laptop and wide windows.");
            CheckLiveControls(form, devices[2]);
            VerifyFiles(before, timestamps);
            Console.WriteLine("PASS: focus, overview and stopping states, no launch requests or preference writes.");

            CheckSettings(form, devices[2]);
            string edited = Path.Combine(devices[2].Home, "data", "preferences.ini");
            before[edited] = File.ReadAllBytes(edited);
            timestamps[edited] = File.GetLastWriteTimeUtc(edited);
            Click(devices[1], "select");
            Click(devices[2], "select");
            CheckPolicy(form, true);
            Check(Field<string[]>(form, "fieldValues")[3] == "45 FPS", "Switching devices lost the chosen limit.");
            form.Close();
            Application.DoEvents();
        }
        using (var reopened = new InstanceManager(options)) {
            CheckPolicy(reopened, true);
            reopened.SelectDevice(2);
            var fields=Field<string[]>(reopened, "fieldValues");
            Check(fields[2]=="900 × 2000" && fields[3]=="45 FPS", "Reopening the workspace lost saved display settings.");
            Check(reopened.Compact, "Reopening the workspace lost the rail width.");
        }
        VerifyFiles(before, timestamps);
        Console.WriteLine("PASS: saved width, per-device profile, FPS and display policy after reopening. No writes to other devices.");
    }
}
