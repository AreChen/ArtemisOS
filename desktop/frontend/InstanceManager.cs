using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ArtemisOS.Frontend
{
    internal sealed partial class InstanceManager : Form
    {
        private readonly FrontendOptions options;
        private readonly DeskPanel rail=new DeskPanel(DeskTheme.Panel), stage=new DeskPanel(DeskTheme.Base);
        private readonly DeskPanel list=new DeskPanel(DeskTheme.Panel) { AutoScroll=true };
        private readonly Dictionary<int,WorkspaceTile> devices=new Dictionary<int,WorkspaceTile>();
        private readonly Timer timer=new Timer { Interval=1200 };
        private readonly System.ComponentModel.Container popups=new System.ComponentModel.Container();
        private bool resourcesReleased;
        private readonly ToolTip hints=new ToolTip { ShowAlways=true };
        private readonly DeskButton start, stop, create, all, view, quality, fold, launchMain, updates;
        private readonly List<DeskButton> buttons=new List<DeskButton>();
        private readonly Icon brand;
        private readonly Bitmap logo;
        private Bitmap scaledLogo,hero;
        private readonly string version;
        private int? railPreference;
        private int expandedWidth=208;
        private bool displayChanged;
        private int side,top,foot;
        internal bool Compact { get; private set; }
        private bool closing,closed,batching,arranging;
        private int generation,active,ready;
        private string notice;
        private DateTime deadline;
        private System.Threading.EventWaitHandle activate;
        internal int FocusedId { get; private set; }
        internal bool BackgroundOnly { get; private set; }
        internal bool FollowSettings { get; private set; }
        internal double Zoom { get; private set; }
        internal string Root { get { return options.Root; } }
        internal int D(int n) { return DeskTheme.Px(n,Zoom); }

        internal static void RunManager(FrontendOptions options)
        {
            string name=@"Local\ArtemisOS-17-Workspace-"+Program.RootHash(options.Root);
            bool created;
            using(var wake=new System.Threading.EventWaitHandle(false,System.Threading.EventResetMode.AutoReset,name,out created)) {
                if (!created) { wake.Set(); return; }
                using(var desk=new InstanceManager(options)) {
                    desk.activate=wake;
                    Application.Run(desk);
                }
            }
        }

        internal InstanceManager(FrontendOptions options)
        {
            this.options=options;
            InitializeChrome();
            Zoom=1;
            BackgroundOnly=options.Headless;
            Text="ArtemisOS 17   ·   多开工作台";
            Icon=brand=Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            var paths=new FrontendPaths(Root,true);
            version=paths.Version;
            string asset=Path.Combine(paths.AssetsDir,"scrcpy.png");
            if (File.Exists(asset)) using (var source=Image.FromFile(asset)) logo=new Bitmap(source);
            BackColor=DeskTheme.Base; ForeColor=DeskTheme.Ink;
            Font=new Font("Microsoft YaHei UI",9);
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint |
                ControlStyles.AllPaintingInWmPaint,true);
            AutoScaleMode=AutoScaleMode.None;
            StartPosition=FormStartPosition.Manual;
            KeyPreview=true;
            var screen=Screen.FromPoint(Cursor.Position).WorkingArea;
            Location=new Point(screen.X+20,screen.Y+20);
            double scale=NativeDisplay.Scale(Handle);
            MinimumSize=new Size(Math.Min(780,screen.Width),Math.Min(480,screen.Height));
            Size=new Size(Math.Min(screen.Width,(int)Math.Min(screen.Width*.94,1540*scale)),
                          Math.Min(screen.Height,(int)Math.Min(screen.Height*.93,962*scale)));
            Center(screen);
            Controls.Add(rail); Controls.Add(stage); rail.Controls.Add(list);
            fold=ButtonAt(this,"close","","收起设备栏",delegate {
                SetRailWidth(Compact ? expandedWidth : 66); SaveRailWidth();
            });
            fold.Subtle=true;
            updates=ButtonAt(this,"restart","检查更新","检查 ArtemisOS 更新",CheckWorkspaceUpdate);
            updates.Subtle=true;
            start=ButtonAt(this,"run","全部启动","错峰启动未运行的实例",StartAll);
            start.Accent=true;
            stop=ButtonAt(this,"stop","全部停止","停止全部实例",StopAll);
            stop.Danger=true;
            quality=ButtonAt(this,"down","720p · 20 FPS","多开启动画质，仅影响下次从工作台启动的实例",ChooseQuality);
            view=ButtonAt(this,"hide","","切换实时画面与后台模式",delegate { SetBackground(!BackgroundOnly); });
            all=ButtonAt(rail,"grid","全部画面","返回总览",delegate { FocusTile(0); });
            create=ButtonAt(rail,"add","新建实例","添加一个独立的 Android 实例",CreateInstance);
            create.Accent=true;
            launchMain=ButtonAt(stage,"run","启动主实例","启动主实例",delegate { devices[1].Launch(false); });
            launchMain.Accent=true;
            CreateDivider();
            CreateInspector();
            CreateWindowButtons();
            rail.Paint+=PaintRail;
            stage.Paint+=PaintStage;
            stage.DoubleClick+=delegate { if (FocusedId!=0) FocusTile(0); };
            Discover();
            Shown+=delegate {
                if (closing) return;
                UpdateDevices(); timer.Start();
                if (options.StartAll) StartAll();
            };
            timer.Tick+=delegate {
                if (closing || Disposing || IsDisposed) return;
                if (activate!=null && activate.WaitOne(0)) {
                    if (WindowState==FormWindowState.Minimized) WindowState=FormWindowState.Normal;
                    Activate();
                }
                if (displayChanged) {
                    displayChanged=false;
                    var area=Screen.FromRectangle(Bounds).WorkingArea;
                    if (WindowState==FormWindowState.Normal && !area.IntersectsWith(Bounds)) Center(area);
                    Reflow();
                }
                UpdateDevices();
            };
            Resize+=delegate { if (WindowState!=FormWindowState.Minimized) Reflow(); };
            FormClosing+=CloseManager;
            Reflow();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !resourcesReleased) {
                // RunManager can unwind without FormClosed. Stop polling before
                // it releases the activation event, even on that exit path.
                resourcesReleased=true;
                closing=true;
                timer.Stop();
                activate=null;
                timer.Dispose();
                popups.Dispose();
                hints.Dispose();
                if (brand!=null) brand.Dispose();
                if (logo!=null) logo.Dispose();
                if (scaledLogo!=null) scaledLogo.Dispose();
                if (hero!=null) hero.Dispose();
            }
            base.Dispose(disposing);
        }

        internal ContextMenuStrip NewMenu(bool checks=false)
        {
            var menu=DeskTheme.Menu(Zoom,checks);
            // WinForms still reparents the popup after Closed (notably on Esc).
            // Keep ownership here in case the window closes before the callback.
            popups.Add(menu);
            menu.Closed+=delegate {
                if (closing || Disposing || IsDisposed || !IsHandleCreated) return;
                BeginInvoke((Action)delegate {
                    if (!menu.IsDisposed && !menu.Visible) menu.Dispose();
                });
            };
            return menu;
        }

        private void Center(Rectangle area)
        {
            Location=new Point(area.X+(area.Width-Width)/2,area.Y+(area.Height-Height)/2);
        }

        internal DeskButton ButtonAt(Control parent,string symbol,string text,string name,Action click)
        {
            var b=new DeskButton(symbol,text,name,delegate { Guard(click); });
            parent.Controls.Add(b);
            buttons.Add(b);
            Hint(b,name);
            return b;
        }

        internal void Hint(Control target,string text)
        {
            if (hints.GetToolTip(target)!=text) hints.SetToolTip(target,text);
        }

        internal void Guard(Action action)
        {
            if (closing) return;
            try { action(); }
            catch(Exception ex) { MessageBox.Show(this,ex.Message,Text,MessageBoxButtons.OK,MessageBoxIcon.Information); }
        }

        internal void Notify(string text)
        {
            notice=text; deadline=DateTime.UtcNow.AddSeconds(6); Invalidate();
        }

        private void ChooseQuality()
        {
            var menu=NewMenu(true);
            menu.Items.Add("统一设置本次工作台的启动画质").Enabled=false;
            menu.Items.Add(new ToolStripSeparator());
            foreach(bool follow in new[] { false,true }) {
                bool custom=follow;
                var item=new ToolStripMenuItem(custom ? "跟随各实例设置" : "多开默认    720p · 20 FPS");
                item.Checked=CommonQuality()==custom;
                item.Click+=delegate {
                    FollowSettings=custom;
                    individualQuality.Clear();
                    explicitQuality=true;
                    if (quality.Text.Length!=0) quality.Text=QualityTitle();
                    RefreshInspector(true);
                    Notify("下次从工作台启动时生效，不修改单机设置。");
                };
                menu.Items.Add(item);
            }
            menu.Show(quality,0,quality.Height);
        }

        internal void SetBackground(bool hidden)
        {
            BackgroundOnly=hidden;
            foreach(var tile in devices.Values) tile.ResetViewOverride();
            UpdateDevices();
            Notify(hidden ? "已关闭投屏，Android 和 ADB 继续运行。" : "正在连接运行中的设备。");
        }

        private void Discover()
        {
            for (int i=1;i<=InstanceHost.Limit;i++)
                if (!devices.ContainsKey(i) && (i==1 || Directory.Exists(InstanceHost.Home(Root,i)))) {
                    var device=new WorkspaceTile(this,i);
                    if(!explicitQuality) ReadDeviceQuality(device);
                    devices.Add(i,device);
                    list.Controls.Add(device.Sidebar);
                    stage.Controls.Add(device.Card);
                }
        }

        private void CreateInstance()
        {
            for (int i=2;i<=InstanceHost.Limit;i++) {
                if (devices.ContainsKey(i)) continue;
                InstanceHost.Ensure(Root,i);
                UpdateDevices();
                SelectDevice(i);
                Notify("已创建实例 "+i.ToString("00")+"，确认配置后可单独启动。");
                return;
            }
            Notify("已达到实例数量上限。");
        }

        internal bool CanRemove(WorkspaceTile tile)
        {
            WorkspaceTile current;
            return !closing && !batching && tile.Id>1 && tile.Id!=FocusedId && tile.Id<=InstanceHost.Limit &&
                devices.TryGetValue(tile.Id,out current) && current==tile && tile.Idle;
        }

        internal void ConfirmRemoval(WorkspaceTile tile)
        {
            if(!CanRemove(tile)) return;
            string label="实例 "+tile.Number;
            if(MessageBox.Show(this,"永久删除"+label+"？\n\n此实例的应用、账号、照片、虚拟 SD 卡及所有配置将被清除，无法撤销。其他实例不受影响。\n\n"+tile.Home,
                "删除"+label,MessageBoxButtons.OKCancel,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)==DialogResult.OK)
                RemoveConfirmed(tile);
        }

        private void RemoveConfirmed(WorkspaceTile tile)
        {
            if(!CanRemove(tile)) throw new IOException("实例状态已变化，请在停止后重新确认。");
            InstanceHost.DeleteSecondary(Root,tile.Id);
            if(Selected==tile) {
                SelectedId=0;
                configuration=null;
                statusKey=configFile=null;
            }
            devices.Remove(tile.Id);
            individualQuality.Remove(tile.Id);
            tile.CloseDisplay();
            buttons.RemoveAll(delegate(DeskButton b) {
                if(!tile.Sidebar.Contains(b) && !tile.Card.Contains(b)) return false;
                hints.SetToolTip(b,null);
                return true;
            });
            tile.Sidebar.Dispose();
            tile.Card.Dispose();
            UpdateDevices();
            Reflow();
            Notify("已删除实例 "+tile.Number+" 及其数据。");
        }

        internal void UpdateDevices()
        {
            if (closing) return;
            int count=devices.Count, oldReady=ready, oldActive=active;
            Discover();
            bool layout=count!=devices.Count;
            active=ready=0;
            foreach(var tile in devices.Values) {
                bool wasVisible=tile.InGrid;
                tile.Refresh();
                if (tile.InGrid!=wasVisible) layout=true;
                if (tile.InGrid) active++;
                if (tile.Ready) ready++;
                if (!tile.InGrid && FocusedId==tile.Id) FocusedId=0;
            }
            start.Enabled=!batching && active<devices.Count;
            stop.Enabled=active>0 || batching;
            view.Symbol=BackgroundOnly ? "eye" : "hide";
            view.Active=!BackgroundOnly;
            Hint(view,BackgroundOnly ? "恢复画面，保持设备运行" : "关闭投屏，仅保留后台和 ADB");
            if (layout || active!=oldActive || displayMode!=BackgroundOnly) Reflow();
            RefreshInspector(false);
            if (notice!=null && DateTime.UtcNow>=deadline) { notice=null; Invalidate(); }
            if (ready!=oldReady) { Invalidate(); rail.Invalidate(); }
        }

        private async void StartAll()
        {
            if (batching || closing) return;
            int batch=++generation;
            batching=true; start.Enabled=false;
            FocusTile(0);
            try {
                foreach (var tile in new List<WorkspaceTile>(devices.Values)) {
                    if (closing || generation!=batch) return;
                    if (tile.InGrid) continue;
                    tile.Launch(false);
                    await Task.Delay(3200);
                }
            } catch(Exception ex) { if (!closing) Notify(ex.Message); }
            finally { batching=false; if (!closing) UpdateDevices(); }
        }

        private void StopAll()
        {
            if (MessageBox.Show(this,"停止全部运行中的实例？正在执行的自动化任务将中断。",Text,
                MessageBoxButtons.OKCancel,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.OK) return;
            generation++;
            foreach(var tile in devices.Values) {
                tile.CancelRestart();
                Guard(tile.Stop);
            }
            UpdateDevices();
        }

        internal void FocusTile(int id)
        {
            SelectedId=0;
            FocusedId=id;
            Reflow();
            if (id!=0) list.ScrollControlIntoView(devices[id].Sidebar);
        }

        protected override void WndProc(ref Message m)
        {
            if (ChromeMessage(ref m)) return;
            if (m.Msg==0x02E0 || m.Msg==0x007E) displayChanged=true;
            base.WndProc(ref m);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData==Keys.Escape && (FocusedId!=0 || SelectedId!=0)) { FocusTile(0); return true; }
            return base.ProcessCmdKey(ref msg,keyData);
        }

        private bool displayMode;

        internal void Reflow()
        {
            if (closing || arranging || WindowState==FormWindowState.Minimized || ClientSize.Height<120) return;
            arranging=true;
            try {
                int w=ClientSize.Width,h=ClientSize.Height;
                Zoom=Math.Max(.8,Math.Min(NativeDisplay.Scale(Handle),Math.Min(w/930.0,h/570.0)));
                displayMode=BackgroundOnly;
                top=D(60); foot=D(28);
                LayoutRailWidth(w,h);
                int gap=D(12);
                foreach (var b in buttons) b.ScaleFactor=Zoom;
                updates.SetBounds(w-D(110),h-foot+D(2),D(100),foot-D(4));
                fold.Symbol=Compact ? "open" : "close";
                fold.AccessibleName=Compact ? "展开设备栏" : "收起设备栏";
                Hint(fold,fold.AccessibleName);
                fold.SetBounds(side+D(12),D(13),D(34),D(34));
                // Keep the destructive action separate from the frequently used display toggle.
                int right=LayoutWindowButtons(w,top);
                int room=right-side;
                start.Visible=active<devices.Count;
                stop.Visible=active>0;
                if(active<devices.Count) {
                    start.Text=active==0 ? "全部启动" : "启动剩余";
                    start.SetBounds(right-D(108),D(13),D(108),D(34));
                    right=start.Left-D(10);
                }
                if(active>0) {
                    stop.Text=active<devices.Count || room<D(493) ? "" : "全部停止";
                    int width=D(stop.Text.Length==0 ? 36 : 108);
                    stop.SetBounds(right-width,D(13),width,D(34));
                    right=stop.Left-D(10);
                }
                bool labels=right-side>D(447);
                view.Text=labels ? (BackgroundOnly ? "显示画面" : "隐藏画面") : "";
                int viewWidth=D(labels ? 108 : 36);
                view.SetBounds(right-viewWidth,D(13),viewWidth,D(34));
                view.Invalidate();
                bool fullQuality=view.Left-side>=D(326);
                quality.Symbol=fullQuality ? "down" : "tune";
                quality.Text=fullQuality ? QualityTitle() : "";
                int qw=D(fullQuality ? 140 : 36);
                quality.SetBounds(view.Left-qw-D(10),D(13),qw,D(34));
                rail.SetBounds(0,top,side,h-top-foot);
                divider.SetBounds(side-1,top,D(9),h-top-foot);
                all.Active=FocusedId==0 && SelectedId==0;
                all.AlignStart=!Compact;
                all.Text=Compact ? "" : all.Active ? "全部画面" : "返回总览";
                all.SetBounds(D(11),D(14),side-D(22),D(38));
                all.Invalidate();
                create.Text=Compact ? "" : "新建实例";
                create.SetBounds(D(11),rail.Height-D(52),side-D(22),D(38));
                int listTop=D(Compact ? 65 : 95);
                list.SetBounds(0,listTop,side-1,Math.Max(1,create.Top-listTop-D(10)));
                int stride=D(Compact ? 48 : 59);
                list.AutoScrollMinSize=new Size(0,stride*devices.Count);
                bool scrollable=list.AutoScrollMinSize.Height>list.Height;
                int inset=D(Compact ? 4 : 9);
                int itemWidth=side-2*inset-(scrollable ? SystemInformation.VerticalScrollBarWidth : 0);
                int row=0,scroll=list.AutoScrollPosition.Y;
                int reserved=LayoutInspector(w,h);
                stage.SetBounds(side+gap,top+gap,Math.Max(1,w-side-reserved-2*gap),Math.Max(1,h-top-foot-2*gap));
                launchMain.Visible=active==0 && SelectedId==0;
                launchMain.SetBounds((stage.Width-D(154))/2,stage.Height/2+D(72),D(154),D(40));
                var visible=new List<WorkspaceTile>();
                var sizes=new List<Size>();
                foreach(var t in devices.Values) {
                    t.SidebarBounds(new Rectangle(inset,row++*stride+scroll,itemWidth,stride-D(4)));
                    if (t.InGrid && (FocusedId==0 || t.Id==FocusedId)) {
                        visible.Add(t); sizes.Add(t.Video);
                    } else t.Card.Visible=false;
                }
                WorkspaceSlot[] slots=FocusedId!=0 && sizes.Count==1 ?
                    new[]{WorkspaceLayout.Focus(stage.ClientRectangle,sizes[0],Zoom)} :
                    WorkspaceLayout.Fit(stage.ClientRectangle,sizes,Zoom);
                for(int i=0;i<slots.Length;i++) visible[i].Place(slots[i]);
                Invalidate(); stage.Invalidate(); rail.Invalidate();
            } finally { arranging=false; }
        }

        private void PaintRail(object sender,PaintEventArgs e)
        {
            using(var p=new Pen(DeskTheme.Rule)) e.Graphics.DrawLine(p,side-1,0,side-1,rail.Height);
            if (Compact) return;
            DeskTheme.TextAt(e.Graphics,"设备列表",new Rectangle(D(20),D(60),D(103),D(34)),DeskTheme.Muted,12*Zoom,false,false);
            DeskTheme.TextAt(e.Graphics,devices.Count+" 台",new Rectangle(side-D(60),D(60),D(48),D(34)),DeskTheme.Muted,12*Zoom,false,true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (start==null || top==0) return;
            var g=e.Graphics;
            g.SmoothingMode=SmoothingMode.AntiAlias;
            int w=ClientSize.Width,h=ClientSize.Height;
            using(var b=new SolidBrush(DeskTheme.Panel)) {
                g.FillRectangle(b,0,0,w,top);
                g.FillRectangle(b,0,h-foot,w,foot);
                if(SelectedId!=0) g.FillRectangle(b,w-D(7),top,D(7),h-top-foot);
            }
            using(var p=new Pen(DeskTheme.Rule)) {
                g.DrawLine(p,0,top-1,w,top-1);
                g.DrawLine(p,side-1,0,side-1,top);
                g.DrawLine(p,0,h-foot,w,h-foot);
            }
            if (logo!=null) {
                if (scaledLogo==null || scaledLogo.Width!=D(34)) {
                    if (scaledLogo!=null) scaledLogo.Dispose();
                    scaledLogo=ShellForm.ResizeLogo(logo,D(34));
                }
                g.DrawImageUnscaled(scaledLogo,D(16),D(13));
            } else if (brand!=null) g.DrawIcon(brand,new Rectangle(D(16),D(13),D(34),D(34)));
            if (!Compact) {
                DeskTheme.TextAt(g,"ArtemisOS",new Rectangle(D(59),0,D(99),top),DeskTheme.Ink,18*Zoom,true,false,"Segoe UI");
                if(side>=D(194)) {
                    var tag=new Rectangle(D(157),D(20),D(29),D(21));
                    DeskTheme.Round(g,DeskTheme.Active,tag,D(6));
                    DeskTheme.TextAt(g,"17",tag,DeskTheme.Blue,13*Zoom,true,true,"Segoe UI");
                }
            }
            int x=side+D(54);
            string title=FocusedId==0 ? "多开工作台" : "实例 "+FocusedId.ToString("00");
            DeskTheme.TextAt(g,title,new Rectangle(x,0,Math.Min(D(100),quality.Left-x-D(6)),top),DeskTheme.Ink,17*Zoom,true,false);
            if (quality.Left-x>D(190)) {
                int left=x+D(FocusedId==0 ? 102 : 78);
                DeskTheme.Dot(g,ready>0 ? DeskTheme.Mint : DeskTheme.Dim,left,top/2,Zoom);
                var selected=FocusedId!=0 ? devices[FocusedId] : null;
                string summary=selected!=null && selected.Ready ? "ADB  "+(selected.State.Port+1) : ready+" 台就绪";
                DeskTheme.TextAt(g,summary,new Rectangle(left+D(10),0,D(80),top),
                    ready>0 ? DeskTheme.Mint : DeskTheme.Muted,12*Zoom,false,false);
            }
            int y=h-foot;
            string info=DateTime.UtcNow<deadline ? notice : "关闭工作台后，运行中的实例将留在后台";
            DeskTheme.Icon(g,"info",D(20),y+foot/2,Zoom*.92,DeskTheme.Muted);
            DeskTheme.TextAt(g,info,new Rectangle(D(34),y,w-D(325),foot),DeskTheme.Muted,11.5*Zoom,false,false);
            DeskTheme.TextAt(g,"Android 17     /     v"+version,new Rectangle(w-D(282),y,D(170),foot),
                DeskTheme.Muted,12*Zoom,false,true,"Segoe UI");
        }

        private void PaintStage(object sender,PaintEventArgs e)
        {
            if (active!=0) return;
            var g=e.Graphics;
            int x=stage.Width/2, y=stage.Height/2;
            int r=Math.Min(D(320),Math.Min(x,y));
            if (r>0) using (var path=new GraphicsPath()) {
                path.AddEllipse(x-r,y-r-D(32),2*r,2*r);
                using(var glow=new PathGradientBrush(path)) {
                    glow.CenterColor=Color.FromArgb(41,54,95);
                    glow.SurroundColors=new[]{DeskTheme.Base};
                    g.FillPath(glow,path);
                }
            }
            int size=D(80);
            if (logo!=null) {
                if (hero==null || hero.Width!=size) {
                    if (hero!=null) hero.Dispose();
                    hero=ShellForm.ResizeLogo(logo,size);
                }
                g.DrawImageUnscaled(hero,x-size/2,y-D(120));
            } else if(brand!=null) g.DrawIcon(brand,new Rectangle(x-size/2,y-D(120),size,size));
            DeskTheme.TextAt(g,SelectedId!=0 ? "实例 "+SelectedId.ToString("00")+" 已停止" : "选择设备开始使用",
                new Rectangle(0,y-D(18),stage.Width,D(33)),DeskTheme.Ink,21*Zoom,true,true);
            DeskTheme.TextAt(g,SelectedId!=0 ? "在右侧调整配置，启动后在这里查看画面" :
                devices.Count>1 ? "选择左侧设备查看配置，或点击「全部启动」并排查看" : "已有主实例，可通过「新建实例」添加更多设备",
                new Rectangle(0,y+D(22),stage.Width,D(27)),DeskTheme.Muted,13*Zoom,false,true);
        }

        private async void CloseManager(object sender,FormClosingEventArgs e)
        {
            if (closed) return;
            e.Cancel=true;
            if (closing) return;
            closing=true; generation++; timer.Stop();
            Enabled=false;
            var pending=new List<Task>();
            foreach(var tile in devices.Values) pending.Add(tile.CloseDisplay());
            await Task.WhenAll(pending);
            if (Disposing || IsDisposed || !IsHandleCreated) return;
            closed=true;
            BeginInvoke((Action)Close);
        }
    }
}
