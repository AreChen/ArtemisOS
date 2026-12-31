using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ArtemisOS.Frontend
{
    // A viewer is a detachable client of a specific, already booted engine.
    // Stopping/closing this view must never take ownership of that engine.
    internal sealed partial class WorkspaceTile
    {
        private readonly InstanceManager desk;
        internal readonly int Id;
        internal readonly string Number, Home;
        internal readonly DeskPanel Sidebar = new DeskPanel(DeskTheme.Panel), Card = new DeskPanel(DeskTheme.Raised);
        private readonly DeskButton select, power, more, zoom, retry;
        private readonly DeskButton[] nav;
        private readonly Panel screen = new Panel { BackColor = Color.FromArgb(5,8,13) };
        private readonly Label message = new Label { TextAlign = ContentAlignment.MiddleCenter, ForeColor = DeskTheme.Muted, AutoEllipsis = true };
        private FrontendSession session;
        private IntPtr viewer;
        private int viewerPid;
        private Task disconnect = Task.FromResult(false);
        private WorkspaceSlot slot;
        private bool error, requested, disabled, stopping, stopSent, closed, sending, showInBackground;
        private DateTime pending;
        private System.Diagnostics.Process retiring;
        private DateTime restartDeadline;
        private string restartMode;
        private bool ownerReleased;
        private string failure, previousStatus;
        internal Size Video = new Size(720,1600);
        internal InstanceState State;
        internal bool Running, Pending;
        internal bool Stopping { get { return stopping; } }
        internal bool Restarting { get { return retiring!=null; } }
        internal bool InGrid { get { return Running || Pending || Restarting; } }
        internal bool Idle { get { return !closed && !InGrid && !stopping && !sending && session==null && disconnect.IsCompleted; } }
        internal bool HasPicture { get { return viewer != IntPtr.Zero && session != null && session.Ready; } }
        internal bool Ready { get { return State != null && !stopping; } }
        internal bool Single { get { return Ready && State.Standalone; } }
        private int D(int n) { return desk.D(n); }
        private double S { get { return desk.Zoom; } }
        private bool Focused { get { return desk.FocusedId == Id; } }
        private string Label { get { return "实例 " + Number; } }

        internal WorkspaceTile(InstanceManager manager, int id)
        {
            desk=manager; Id=id; Number=id.ToString("00");
            Home=InstanceHost.Home(desk.Root,Id);
            select=desk.ButtonAt(Sidebar,"","","查看"+Label+"详情",delegate { desk.SelectDevice(Id); });
            select.Content=PaintRow;
            select.Subtle=true;
            select.MouseUp+=delegate(object sender,MouseEventArgs e) { if(e.Button==MouseButtons.Right) desk.Guard(ShowMenu); };
            power=desk.ButtonAt(Sidebar,"run","","启动"+Label,TogglePower);
            power.Subtle=true;
            more=desk.ButtonAt(Sidebar,"more","","管理"+Label,ShowMenu);
            more.Subtle=true;
            Card.Paint+=delegate(object o,PaintEventArgs e) { PaintCard(e.Graphics); };
            Card.MouseClick+=delegate(object o,MouseEventArgs e) {
                if (e.Button==MouseButtons.Right) desk.Guard(ShowMenu);
                else if (e.Y<slot.Header) desk.FocusTile(Focused ? 0 : Id);
            };
            screen.Resize+=delegate { Fit(); };
            Card.Controls.Add(screen); screen.Controls.Add(message);
            retry=desk.ButtonAt(screen,"","重新连接","连接"+Label,Reconnect);
            retry.Accent=true;
            zoom=desk.ButtonAt(Card,"expand","","放大"+Label,delegate { desk.FocusTile(Focused ? 0 : Id); });
            zoom.Subtle=true;
            nav=new[] {
                desk.ButtonAt(Card,"back","","返回",delegate { Key(4); }),
                desk.ButtonAt(Card,"home","","主屏幕",delegate { Key(3); }),
                desk.ButtonAt(Card,"recent","","最近任务",delegate { Key(187); }),
                desk.ButtonAt(Card,"rotate","","旋转屏幕",delegate { Key(-1); })
            };
            foreach (var button in nav) { button.Subtle=true; button.AccessibleName=Label+" "+button.AccessibleName; }
            Refresh();
        }

        private void TogglePower()
        {
            if (Running) ConfirmStop();
            else Launch(false);
        }

        internal void ConfirmStop() { ConfirmShutdown(false); }
        internal void ConfirmRestart() { ConfirmShutdown(true); }

        private void ConfirmShutdown(bool restart)
        {
            if (closed || stopping || !Running || (restart && !Ready)) return;
            var target=State;
            string action=(restart ? "重启" : "停止")+Label;
            if (MessageBox.Show(desk,action+"？此设备上的自动化任务将中断。",action,
                MessageBoxButtons.OKCancel,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.OK) return;
            ShutdownConfirmed(target,restart);
        }

        private void ShutdownConfirmed(InstanceState target,bool restart)
        {
            if (closed || stopping || !Running || (restart && target==null)) return;
            // The confirmation dialog pumps the timer. Keep the current home mutex alive just
            // through the identity check and stop request, so the named signal cannot be reused.
            System.Threading.Mutex homeGuard;
            if (!System.Threading.Mutex.TryOpenExisting(@"Local\ArtemisOS-Frontend-"+Program.RootHash(Home),out homeGuard)) return;
            using (homeGuard) {
                var current=InstanceHost.ReadReady(desk.Root,Id);
                if (target==null ? current!=null : current==null || current.EnginePid!=target.EnginePid ||
                    current.EngineTicks!=target.EngineTicks || current.Port!=target.Port) {
                    desk.Notify(Label+" 的运行状态已变化，请重新确认。");
                    return;
                }
                if (!restart) { Stop(); return; }
                try {
                    retiring=System.Diagnostics.Process.GetProcessById(current.EnginePid);
                    // Bind the original process before comparing its start time and waiting for exit.
                    IntPtr handle=retiring.Handle;
                    if (retiring.HasExited || retiring.StartTime.ToUniversalTime().Ticks!=current.EngineTicks)
                        throw new IOException(Label+" 的进程已变化，请重新确认。");
                    restartMode=current.Standalone ? "" : current.Mode=="后台" ? " --headless" :
                        desk.RestartWithSettings(Id,current.Mode=="实例配置") ? " --workspace-custom" : " --workspace";
                    restartDeadline=DateTime.UtcNow.AddSeconds(45);
                    Stop();
                } catch { CancelRestart(); throw; }
            }
        }

        internal void ResetViewOverride() { showInBackground=false; }

        private void Reconnect()
        {
            requested=true; disabled=error=false; failure=null;
            showInBackground=desk.BackgroundOnly;
            Detach(); Refresh();
        }

        internal void SidebarBounds(Rectangle rect)
        {
            Sidebar.Bounds=rect;
            bool small=desk.Compact;
            int button=D(29);
            bool expanded=!small && rect.Width>=D(171);
            power.Visible=expanded;
            more.Visible=!small;
            int tools=small ? 0 : D(expanded ? 60 : 30);
            select.SetBounds(0,0,Math.Max(1,rect.Width-tools),rect.Height);
            power.SetBounds(rect.Width-D(60),(rect.Height-button)/2,button,button);
            more.SetBounds(rect.Width-D(30),(rect.Height-button)/2,button,button);
            power.ScaleFactor=select.ScaleFactor=S;
            more.ScaleFactor=small ? .82*S : S;
            select.Active=Focused || desk.SelectedId==Id;
            select.Invalidate();
        }

        private void PaintRow(Graphics g)
        {
            int y=select.Height/2;
            string status=Restarting ? "正在重启" : stopping ? "正在停止" : Ready ? error ? "画面中断" : HasPicture ? "已连接" :
                Single ? "独立窗口" : "后台运行" : InGrid ? "正在启动" : "已停止";
            var color=error ? DeskTheme.Red : Ready ? DeskTheme.Mint : InGrid ? DeskTheme.Blue : DeskTheme.Dim;
            int n=Math.Min(select.Width-D(4),D(32));
            var index=new Rectangle(desk.Compact ? (select.Width-n)/2 : D(8),y-n/2,n,n);
            Color accent=DeskTheme.Marker(Id);
            DeskTheme.Round(g,Color.FromArgb(select.Active ? 55 : 27,accent),index,D(9),Color.FromArgb(39,accent));
            DeskTheme.TextAt(g,Number,index,accent,14*S,true,true,"Segoe UI");
            if (desk.Compact) {
                DeskTheme.Dot(g,DeskTheme.Panel,index.Right-D(2),index.Bottom-D(2),S*1.65);
                DeskTheme.Dot(g,color,index.Right-D(2),index.Bottom-D(2),S*1.12);
                return;
            }
            int w=select.Width-D(50);
            if (Ready && w>D(146)) status+="   ·   ADB "+(State.Port+1);
            DeskTheme.TextAt(g,Id==1 ? "主实例" : Label,new Rectangle(D(49),y-D(20),w,D(20)),DeskTheme.Ink,13*S,true,false);
            DeskTheme.Dot(g,color,D(53),y+D(11),S*.9);
            DeskTheme.TextAt(g,status,new Rectangle(D(62),y+D(1),w-D(13),D(19)),DeskTheme.Muted,11.5*S,false,false);
        }

        private void PaintCard(Graphics g)
        {
            g.SmoothingMode=SmoothingMode.AntiAlias;
            g.Clear(DeskTheme.Base);
            if (!slot.Tools.IsEmpty) {
                DeskTheme.Round(g,DeskTheme.Raised,slot.Tools,D(12),DeskTheme.Edge);
                var frame=Rectangle.Inflate(slot.Video,2,2);
                using (var pen=new Pen(DeskTheme.Edge))
                    g.DrawRectangle(pen,frame.X,frame.Y,frame.Width-1,frame.Height-1);
                return;
            }
            if(slot.Header<=0) return;
            int top=slot.Header;
            DeskTheme.Round(g,DeskTheme.Raised,Card.ClientRectangle,D(12),
                Focused || desk.SelectedId==Id ? DeskTheme.Marker(Id) : DeskTheme.Edge);
            int height=Math.Min(D(21),top-2);
            var index=new Rectangle(D(9),(top-height)/2+1,D(28),height);
            var accent=DeskTheme.Marker(Id);
            DeskTheme.Round(g,Color.FromArgb(32,accent),index,D(6));
            DeskTheme.TextAt(g,Number,index,accent,13*S,true,true,"Segoe UI");
            if (Card.Width>D(106)) {
                var color=error ? DeskTheme.Red : HasPicture ? DeskTheme.Mint : DeskTheme.Dim;
                string text=Ready ? (Card.Width>D(153) ? "ADB  " : "")+(State.Port+1) :
                    Restarting ? "重启中" : stopping ? "停止中" : "启动中";
                if (HasPicture && Ready && Card.Width>D(228)) text+="    ·    "+State.Fps+" FPS";
                DeskTheme.Dot(g,color,D(48),top/2+1,S*.93);
                DeskTheme.TextAt(g,text,new Rectangle(D(57),1,Card.Width-D(90),top),
                    Ready ? DeskTheme.Ink : DeskTheme.Muted,12*S,false,false,Ready ? "Segoe UI" : "Microsoft YaHei UI");
            }
        }

        internal void Place(WorkspaceSlot next)
        {
            slot=next;
            Card.Bounds=next.Card;
            screen.Bounds=next.Video;
            zoom.Visible=Card.Width>D(86);
            zoom.Symbol=Focused ? "shrink" : "expand";
            zoom.AccessibleName=Focused ? "返回总览" : "放大"+Label;
            desk.Hint(zoom,zoom.AccessibleName);
            zoom.ScaleFactor=S;
            bool vertical=!slot.Tools.IsEmpty;
            int unit=slot.Tools.Height/5;
            if (vertical) zoom.SetBounds(slot.Tools.Left+D(5),slot.Tools.Top+D(6),slot.Tools.Width-D(10),unit-D(8));
            else zoom.SetBounds(Card.Width-D(36),D(4),D(29),Math.Max(1,slot.Header-D(6)));
            int count=Card.Width<D(148) ? 3 : 4;
            int step=Math.Min(D(54),Card.Width/count);
            for(int i=0;i<nav.Length;i++) {
                var button=nav[i];
                button.ScaleFactor=S;
                button.Visible=vertical || (i<count && slot.Footer>0);
                if (vertical) button.SetBounds(slot.Tools.Left+D(5),slot.Tools.Top+unit*(i+1)+D(4),slot.Tools.Width-D(10),unit-D(8));
                else button.SetBounds((Card.Width-step*count)/2+step*i+D(4),Card.Height-slot.Footer,
                    Math.Max(1,step-D(8)),Math.Max(1,slot.Footer-D(6)));
                button.Enabled=HasPicture;
            }
            int w=screen.Width, h=screen.Height;
            retry.ScaleFactor=S;
            retry.SetBounds(Math.Max(0,(w-D(104))/2),h/2+D(5),Math.Min(w,D(104)),D(31));
            message.SetBounds(0,0,w,Math.Max(1,h-(retry.Visible ? D(56) : 0)));
            Card.Visible=true;
            Card.Invalidate(true);
            Fit();
        }

        private void Fit()
        {
            if (viewer!=IntPtr.Zero && screen.IsHandleCreated && !screen.IsDisposed)
                NativeDisplay.FitEmbedded(viewer,viewerPid,screen.Handle,screen.ClientSize);
        }

        internal void Launch(bool separate)
        {
            if (closed || stopping || InGrid || InstanceHost.Running(Home)) return;
            StartOwner(separate ? "" : desk.UseInstanceSettings(Id) ? " --workspace-custom" : " --workspace");
            if (!separate && desk.FocusedId!=0) desk.FocusTile(0);
            desk.UpdateDevices();
        }

        private void StartOwner(string mode)
        {
            InstanceHost.Launch("--instance "+Id+mode);
            pending=DateTime.UtcNow.AddSeconds(7);
        }

        internal void CancelRestart()
        {
            if (retiring!=null) retiring.Dispose();
            retiring=null;
            restartMode=null;
            ownerReleased=false;
        }

        // Called by the desk timer. Never block the other streams and never launch from a
        // delayed callback after the desk has closed or the user has stopped all devices.
        private void AdvanceRestart(bool running,InstanceState next)
        {
            try {
                if (DateTime.UtcNow>=restartDeadline)
                    throw new IOException("等待旧实例退出超时，已取消重启。");
                if (running) {
                    if (ownerReleased || (next!=null && (next.EnginePid!=retiring.Id ||
                        next.EngineTicks!=retiring.StartTime.ToUniversalTime().Ticks)))
                        throw new IOException("已有新实例接管，已取消重启。");
                    return;
                }
                ownerReleased=true;
                if (!retiring.HasExited || !disconnect.IsCompleted) return;
                string mode=restartMode;
                CancelRestart(); // Consume the request once, even if the new launch fails.
                stopping=stopSent=false;
                if (InstanceHost.Running(Home)) throw new IOException("已有新实例接管，已取消重启。");
                StartOwner(mode);
            } catch (Exception ex) {
                CancelRestart();
                stopping=stopSent=false;
                desk.Notify(Label+"  "+ex.Message);
            }
        }

        internal void Stop()
        {
            if (closed || !InGrid || stopping) return;
            if (Running) { InstanceHost.RequestStop(Home); stopSent=true; }
            stopping=true;
            Detach();
            Refresh();
        }

        private void ShowMenu()
        {
            var settings=PreviewSettings.Load(Home);
            var menu=desk.NewMenu();
            menu.Items.Add("单机设置   "+settings.ResourceLabel+"  ·  "+(settings.Resolution=="auto" ? "自动" : settings.Resolution)+"  ·  "+settings.MaxFps+" FPS").Enabled=false;
            if (Ready) {
                string endpoint="127.0.0.1:"+(State.Port+1);
                menu.Items.Add("复制 ADB 地址    "+endpoint,null,delegate { desk.Guard(delegate {
                    Clipboard.SetText(endpoint); desk.Notify("已复制 "+endpoint);
                }); });
            }
            menu.Items.Add(new ToolStripSeparator());
            if (!InGrid) menu.Items.Add("单独启动窗口",null,delegate { desk.Guard(delegate { Launch(true); }); });
            if (Single && State.Window!=IntPtr.Zero) menu.Items.Add("前往单机窗口",null,delegate {
                if (State!=null && State.Window!=IntPtr.Zero) NativeDisplay.RestoreAndActivate(State.Window);
            });
            if (Ready) {
                menu.Items.Add(HasPicture ? "重新连接画面" : "连接画面",null,delegate { desk.Guard(Reconnect); });
                if (HasPicture) menu.Items.Add("隐藏此画面，保留运行",null,delegate {
                    disabled=true; requested=showInBackground=false; Detach();
                    Refresh();
                });
            }
            menu.Items.Add("实例设置",null,delegate { if(!closed) desk.Guard(delegate { desk.SelectDevice(Id); }); });
            menu.Items.Add("打开实例目录",null,delegate { desk.Guard(delegate {
                System.Diagnostics.Process.Start("explorer.exe",CommandLine.Quote(Home));
            }); });
            if (Running && !stopping) {
                menu.Items.Add(new ToolStripSeparator());
                if (Ready) menu.Items.Add("重启"+Label,null,delegate { desk.Guard(ConfirmRestart); });
                menu.Items.Add("停止"+Label,null,delegate { desk.Guard(ConfirmStop); });
            }
            if (Id!=1) {
                menu.Items.Add(new ToolStripSeparator());
                menu.Items.Add("删除实例…",null,delegate { desk.Guard(delegate { desk.ConfirmRemoval(this); }); }).Enabled=desk.CanRemove(this);
            }
            menu.Show(Sidebar,Sidebar.Width,0);
        }

        internal void Refresh()
        {
            if (closed) return;
            bool running=InstanceHost.Running(Home);
            if (running) pending=DateTime.MinValue;
            var next=running ? InstanceHost.ReadReady(desk.Root,Id) : null;
            if (Restarting) AdvanceRestart(running,next);
            Pending=!running && pending>DateTime.UtcNow;
            if (!running && !Pending && !Restarting) stopping=stopSent=false;
            if (running && stopping && !stopSent) {
                try { InstanceHost.RequestStop(Home); stopSent=true; }
                catch (IOException ex) { stopping=false; desk.Notify(ex.Message); }
            }
            if (State!=null && (next==null || State.EnginePid!=next.EnginePid || State.EngineTicks!=next.EngineTicks || State.Port!=next.Port)) {
                Detach(); error=requested=disabled=showInBackground=false; failure=null;
                Video=new Size(720,1600);
            }
            if (session!=null && State!=null && next!=null) next.Fps=State.Fps;
            Running=running; State=next;
            if (Ready && (!desk.BackgroundOnly || showInBackground) && !disabled && (!Single || requested)) {
                if (session==null && disconnect.IsCompleted && !error) Attach();
            } else if (session!=null) Detach();
            power.Symbol=running ? "power" : "run";
            power.Danger=running;
            power.Enabled=!Pending && !stopping;
            power.AccessibleName=(running ? "停止" : "启动")+Label;
            desk.Hint(power,power.AccessibleName);
            UpdateStatus();
        }

        private void UpdateStatus()
        {
            if (closed) return;
            bool manual=disabled || (desk.BackgroundOnly && !showInBackground) || (Single && !requested);
            string status=(Ready ? State.Mode+State.Port+"/"+State.Fps : Running ? "starting" : Pending ? "pending" : "off")
                +"/"+HasPicture+"/"+manual+"/"+stopping+"/"+Restarting+"/"+error+"/"+failure;
            if (status==previousStatus) return;
            previousStatus=status;
            select.AccessibleName="查看"+Label+" 详情";
            desk.Hint(select,select.AccessibleName+"，右键管理");
            power.Invalidate(); select.Invalidate();
            message.Visible=!HasPicture;
            message.Text=Restarting ? "正在重启…" : stopping ? "正在停止…" : !Ready ? "正在启动 Android…" :
                error ? "画面连接中断" : manual ? Single ? "已在单机窗口运行" : "正在后台运行" : "正在连接画面…";
            retry.Visible=!HasPicture && Ready && (manual || error);
            retry.Text=error ? "重新连接" : "查看画面";
            desk.Hint(message,failure ?? message.Text);
            if (slot.Video.Height>0) message.Height=Math.Max(1,screen.Height-(retry.Visible ? D(56) : 0));
            foreach (var button in nav) button.Enabled=HasPicture;
            Card.Invalidate();
        }

        private async void Attach()
        {
            if (closed || !Ready || session!=null) return;
            var config=new FrontendOptions {
                Root=desk.Root, Preview=true, PreviewNative=true, Instance=Id, Port=State.Port, AttachedInstance=State,
                AttachSerial="emulator-"+State.Port, FixedPort=true, KeepBackend=true
            };
            FrontendSession connection=null;
            try {
                connection=new FrontendSession(config);
                session=connection;
                connection.VideoSizeChanged+=size=>Post(connection,delegate {
                    if (Video!=size) { Video=size; desk.Reflow(); }
                });
                connection.ViewerReady+=(hwnd,pid)=>Post(connection,delegate {
                    try {
                        NativeDisplay.Embed(hwnd,pid,screen.Handle);
                        viewer=hwnd; viewerPid=pid;
                        error=false; failure=null;
                        UpdateStatus(); desk.Reflow();
                    } catch(Exception ex) { Failed(ex.Message); Detach(); }
                });
                connection.ViewerDisconnected+=reason=>Post(connection,delegate { Failed(reason); });
                connection.ApkDropStatus+=(text,done)=>Post(connection,delegate { desk.Notify(Label+"  "+text); });
                await connection.StartAsync();
            } catch (Exception ex) { if (!closed && session==connection) Failed(ex.Message); }
        }

        private void Failed(string reason)
        {
            NativeDisplay.HideEmbedded(viewer,viewerPid);
            viewer=IntPtr.Zero;
            error=true; failure=reason;
            UpdateStatus();
        }

        private void Post(FrontendSession source,Action action)
        {
            if (closed) return;
            try { desk.BeginInvoke((Action)delegate { if (!closed && session==source) action(); }); }
            catch(InvalidOperationException) { }
        }

        private async void Key(int key)
        {
            var current=session;
            if (!HasPicture || sending) return;
            try {
                sending=true;
                var result=key<0 ? await current.Device.RotateAsync() : await current.Device.KeyAsync(key);
                if (!result.Success && !closed && current==session) desk.Notify(Label+"  操作失败");
            } catch(Exception ex) { if (!closed && current==session) desk.Notify(ex.Message); }
            finally { sending=false; }
        }

        private void Detach()
        {
            if (session==null) return;
            var old=session; session=null;
            NativeDisplay.HideEmbedded(viewer,viewerPid);
            viewer=IntPtr.Zero;
            disconnect=StopDisplay(old);
        }

        private static async Task StopDisplay(FrontendSession old)
        {
            try { await old.StopAsync(); }
            catch(Exception ex) { old.Log("Display shutdown: "+ex.Message); }
            finally { old.Dispose(); }
        }

        internal Task CloseDisplay()
        {
            closed=true; CancelRestart(); Detach(); return disconnect;
        }
    }
}
