using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Windows.Forms;

namespace ArtemisOS.Frontend
{
    internal sealed partial class InstanceManager
    {
        internal int SelectedId { get; private set; }
        private readonly DeskPanel inspector=new DeskPanel(DeskTheme.Panel) { Visible=false, AccessibleName="实例详情" };
        private readonly Dictionary<int,bool> individualQuality=new Dictionary<int,bool>();
        private bool explicitQuality;
        private WorkspaceTile Selected { get { return SelectedId==0 ? null : devices[SelectedId]; } }
        private PreviewSettings configuration;
        private string statusKey, configFile;
        private DateTime configTime;
        private DeskButton closeDetails,primary,secondary,endpoint,removeDevice;
        private static readonly string[] fieldTitles={"性能","启动画质","分辨率","帧率上限","图形渲染","运营商","单机前端","视频解码","谷歌应用"};
        private static readonly string[] symbols={"cpu","monitor","expand","fps","graphics","sim","open","video","apps"};
        private readonly DeskButton[] fields=new DeskButton[fieldTitles.Length];
        private readonly string[] fieldValues=new string[fieldTitles.Length];
        private int fieldTop,stepHeight;
        private bool dense;

        internal bool UseInstanceSettings(int id)
        {
            bool value;
            return individualQuality.TryGetValue(id,out value) ? value : FollowSettings;
        }

        private bool? CommonQuality()
        {
            bool? first=null;
            foreach(int id in devices.Keys) {
                bool custom=UseInstanceSettings(id);
                if(first.HasValue && first.Value!=custom) return null;
                first=custom;
            }
            return first ?? FollowSettings;
        }

        private string QualityTitle()
        {
            var common=CommonQuality();
            return !common.HasValue ? "分设备画质" : common.Value ? "跟随实例设置" : "720p · 20 FPS";
        }

        private static string QualityPath(WorkspaceTile tile)
        {
            return Path.Combine(tile.Home,"data","workspace-quality.txt");
        }

        private void ReadDeviceQuality(WorkspaceTile tile)
        {
            try {
                string path=QualityPath(tile);
                if (!File.Exists(path)) return;
                string mode=File.ReadAllText(path).Trim();
                if(mode=="instance" || mode=="default") individualQuality[tile.Id]=mode=="instance";
            } catch(IOException) { } catch(UnauthorizedAccessException) { }
        }

        private void SaveDeviceQuality(WorkspaceTile tile,bool custom)
        {
            string path=QualityPath(tile);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path,custom ? "instance" : "default");
            individualQuality[tile.Id]=custom;
            if(quality.Text.Length!=0) quality.Text=QualityTitle();
        }

        internal bool RestartWithSettings(int id,bool previous)
        {
            return explicitQuality || individualQuality.ContainsKey(id) ? UseInstanceSettings(id) : previous;
        }

        private bool NextUsesSettings(WorkspaceTile tile)
        {
            return tile.Ready ? tile.Single || tile.State.Mode=="后台" || RestartWithSettings(tile.Id,tile.State.Mode=="实例配置")
                              : UseInstanceSettings(tile.Id);
        }

        internal void SelectDevice(int id)
        {
            if(id!=0 && !devices.ContainsKey(id)) return;
            SelectedId=id;
            FocusedId=0;
            if (id!=0) {
                configFile=Path.Combine(Selected.Home,"data","preferences.ini");
                RefreshInspector(true);
            }
            Reflow();
            if(id!=0) list.ScrollControlIntoView(Selected.Sidebar);
        }

        private void CreateInspector()
        {
            Controls.Add(inspector);
            inspector.Paint+=PaintInspector;
            closeDetails=ButtonAt(inspector,"cross","","关闭实例详情",delegate { SelectDevice(0); });
            closeDetails.Subtle=true;
            primary=ButtonAt(inspector,"run","启动","启动实例",delegate {
                var t=Selected;
                if(t==null) return;
                if (t.InGrid) {
                    if(t.Ready) FocusTile(t.Id);
                } else t.Launch(false);
            });
            primary.Accent=true;
            secondary=ButtonAt(inspector,"monitor","单独启动","以独立窗口启动",delegate {
                var t=Selected;
                if(t==null) return;
                if(t.InGrid) t.ConfirmRestart();
                else t.Launch(true);
            });
            stopDevice=ButtonAt(inspector,"stop","停止","停止实例",delegate { if(Selected!=null) Selected.ConfirmStop(); });
            stopDevice.Danger=true;
            endpoint=ButtonAt(inspector,"","","复制 ADB 地址",delegate {
                if(Selected==null || !Selected.Ready) return;
                string address="127.0.0.1:"+(Selected.State.Port+1);
                Clipboard.SetText(address);
                Notify("已复制 "+address);
            });
            endpoint.Content=PaintEndpoint;
            for(int i=0;i<fields.Length;i++) {
                int row=i;
                var b=fields[i]=ButtonAt(inspector,"","",fieldTitles[i],delegate { EditField(row); });
                b.Subtle=true;
                b.Content=delegate(Graphics g) { PaintField(g,row); };
            }
            removeDevice=ButtonAt(inspector,"trash","删除实例","删除此实例及其数据",delegate {
                if(Selected!=null) ConfirmRemoval(Selected);
            });
            removeDevice.Danger=true;
        }

        private DeskButton stopDevice;

        private int LayoutInspector(int w,int h)
        {
            inspector.Visible=SelectedId!=0;
            if(SelectedId==0) return 0;
            int width=Math.Min(D(352),Math.Max(D(306),(int)((w-side)*.32)));
            int height=h-top-foot, edge=D(6);
            inspector.SetBounds(w-width,top,width-edge,height);
            int inset=D(18), space=inspector.Width-2*inset, gap=D(8);
            dense=height<D(620);
            closeDetails.SetBounds(inspector.Width-inset-D(25),D(14),D(29),D(29));
            int y=D(dense ? 70 : 94);
            int rowHeight=D(dense ? 33 : 37);
            bool running=Selected.InGrid;
            int first=running ? (space-gap*2)/3 : (space-gap)/2;
            primary.SetBounds(inset,y,first,rowHeight);
            secondary.SetBounds(primary.Right+gap,y,first,rowHeight);
            stopDevice.SetBounds(secondary.Right+gap,y,Math.Max(1,inspector.Width-inset-secondary.Right-gap),rowHeight);
            stopDevice.Visible=running;
            y+=rowHeight+D(dense ? 10 : 16);
            endpoint.SetBounds(inset,y,space,D(dense ? 34 : 40));
            fieldTop=endpoint.Bottom+D(dense ? 37 : 52);
            int maxStep=D(49);
            int rest=height-fieldTop-D(dense ? 54 : 76);
            stepHeight=Math.Min(maxStep,Math.Max(1,rest/fields.Length));
            for(int i=0;i<fields.Length;i++) {
                fields[i].SetBounds(inset-D(6),fieldTop+stepHeight*i,space+D(12),Math.Max(1,stepHeight-1));
            }
            int bottom=fieldTop+stepHeight*fields.Length;
            removeDevice.Visible=SelectedId!=1;
            removeDevice.SetBounds(inset,bottom+D(dense ? 8 : 16),space,rowHeight);
            inspector.Invalidate(true);
            return width;
        }

        private static string DeviceStatus(WorkspaceTile tile)
        {
            if (tile.Restarting) return "重启中";
            if (tile.Stopping) return "停止中";
            if (tile.Ready) return tile.Single ? "独立窗口" : "运行中";
            return tile.InGrid ? "启动中" : "已停止";
        }

        private void RefreshInspector(bool reload)
        {
            var t=Selected;
            if(t==null || closing) return;
            string state=DeviceStatus(t)+(t.Ready ? t.State.Mode+t.State.Port+"/"+t.State.Fps : "")+
                "/"+t.HasPicture+"/"+t.Video+"/"+CanRemove(t);
            try {
                var time=File.GetLastWriteTimeUtc(configFile);
                if (reload || configTime!=time || configuration==null) {
                    configuration=PreviewSettings.Load(t.Home);
                    configTime=time;
                    reload=true;
                }
            } catch(Exception ex) {
                if(configuration!=null || reload) Notify("无法读取实例配置，"+ex.Message);
                configuration=null;
            }
            if(!reload && state==statusKey && configuration!=null) return;
            statusKey=state;
            primary.Text=t.InGrid ? "放大" : "启动";
            primary.Symbol=t.InGrid ? "expand" : "run";
            primary.Enabled=t.Ready || (!t.InGrid && !t.Stopping);
            secondary.Text=t.InGrid ? "重启" : "单独启动";
            secondary.Symbol=t.InGrid ? "restart" : "monitor";
            secondary.Enabled=t.Ready || (!t.InGrid && !t.Stopping);
            stopDevice.Enabled=t.Running && !t.Stopping;
            stopDevice.Visible=t.InGrid;
            removeDevice.Enabled=CanRemove(t);
            SetHint(removeDevice,removeDevice.Enabled ? "删除实例 "+t.Number+" 及其数据" : "请在实例停止且批量启动结束后删除");
            endpoint.Enabled=t.Ready;
            SetHint(primary,primary.Text+"实例 "+t.Number);
            SetHint(secondary,secondary.Text+"实例 "+t.Number);
            SetHint(stopDevice,"停止实例 "+t.Number);
            SetHint(endpoint,t.Ready ? "复制 ADB 地址 127.0.0.1:"+(t.State.Port+1) : "启动后显示 ADB 地址");
            var s=configuration;
            bool custom=NextUsesSettings(t);
            if(s!=null) {
                fieldValues[0]=s.ResourceLabel;
                fieldValues[1]=custom ? "跟随实例设置" : "多开默认";
                fieldValues[2]=custom ? DisplayLabel(s.Resolution) : "720 × 1600";
                fieldValues[3]=(custom ? s.MaxFps : PreviewSettings.WorkspaceFps)+" FPS";
                fieldValues[4]=s.Graphics=="auto" ? "自动 · 优先 Vulkan" : s.Graphics=="lavapipe" ?
                    "软件 Lavapipe" : PreviewGraphics.GetModeLabel(s.Graphics);
                fieldValues[5]=s.Carrier=="telecom" ? "中国电信" : s.Carrier=="unicom" ? "中国联通" : "中国移动";
                fieldValues[6]=s.Frontend=="native" ? "Android 原生窗口" : "ArtemisOS";
                fieldValues[7]=s.VideoCompat ? "软件解码（推荐）" : "系统默认";
                fieldValues[8]=s.Cleanup ? "停用可选应用" : "保留可选应用";
            }
            for(int i=0;i<fields.Length;i++) {
                if(s==null) fieldValues[i]="无法读取";
                fields[i].Enabled=s!=null && !t.Stopping && (i!=1 || !t.Ready || !(t.Single || t.State.Mode=="后台"));
                SetHint(fields[i],fieldTitles[i]+"  "+fieldValues[i]);
            }
            inspector.Invalidate(true);
        }

        private void SetHint(DeskButton b,string text)
        {
            b.AccessibleName=text;
            Hint(b,text);
        }

        private void EditField(int row)
        {
            var t=Selected;
            if(t==null || t.Stopping || configuration==null) return;
            var menu=CreateFieldMenu(t,row);
            menu.Show(fields[row],new Point(fields[row].Width,fields[row].Height),ToolStripDropDownDirection.BelowLeft);
        }

        private ContextMenuStrip CreateFieldMenu(WorkspaceTile t,int row)
        {
            var s=configuration;
            string[] choices;
            string current;
            bool custom=NextUsesSettings(t);
            switch(row) {
                case 0: choices=new[]{"低   ·   2 核 / 4 GB","中   ·   4 核 / 4 GB","高   ·   6 核 / 8 GB"};
                    current=choices[s.Profile=="high" ? 2 : s.Profile=="medium" ? 1 : 0]; break;
                case 1: choices=new[]{"多开默认    720p · 20 FPS","跟随实例设置"}; current=choices[custom ? 1 : 0]; break;
                case 2: choices=Array.ConvertAll(PreviewSettings.ResolutionChoices,DisplayLabel);
                    current=DisplayLabel(custom ? s.Resolution : "720p"); break;
                case 3: choices=new[]{"20 FPS","30 FPS","45 FPS","60 FPS","90 FPS","120 FPS"};
                    current=(custom ? s.MaxFps : PreviewSettings.WorkspaceFps)+" FPS"; break;
                case 4: return GraphicsMenu(t,s);
                case 5: choices=new[]{"中国移动","中国电信","中国联通"}; current=fieldValues[row]; break;
                case 6: choices=new[]{"ArtemisOS","Android 原生窗口"}; current=fieldValues[row]; break;
                case 7: choices=new[]{"软件解码（推荐）","系统默认"}; current=fieldValues[row]; break;
                case 8: choices=new[]{"停用可选应用","保留可选应用"}; current=fieldValues[row]; break;
                default: throw new ArgumentOutOfRangeException("row");
            }
            var menu=NewMenu(true);
            if(row==1 || row>=6 || (!custom && (row==2 || row==3))) {
                string note=row==1 ? "仅修改此实例" : row==6 ? "仅影响单独启动的窗口" :
                    row==7 ? "软件解码可改善视频兼容性" : row==8 ? "只处理可选的 Google 预装应用" : "保存后将使用此实例的显示设置";
                menu.Items.Add(note).Enabled=false;
                menu.Items.Add(new ToolStripSeparator());
            }
            for(int j=0;j<choices.Length;j++) {
                int index=j;
                var item=new ToolStripMenuItem(choices[j]) { Checked=choices[j]==current };
                item.Click+=delegate { Guard(delegate {
                    if(Selected!=t || t.Stopping) return;
                    SetDetailValue(t,row,index,choices[index]);
                }); };
                menu.Items.Add(item);
            }
            if(row==3) AddCustomFps(menu,t,custom ? s.MaxFps : PreviewSettings.WorkspaceFps);
            return menu;
        }

        private void AddCustomFps(ContextMenuStrip menu,WorkspaceTile tile,int value)
        {
            var input=new NumericUpDown { Minimum=1, Maximum=240, Value=value, Width=D(142),
                BackColor=DeskTheme.Panel, ForeColor=DeskTheme.Ink, Font=menu.Font,
                AccessibleName="自定义帧率，1 至 240 FPS" };
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("自定义帧率  ·  1–240 FPS").Enabled=false;
            menu.Items.Add(new ToolStripControlHost(input));
            Action save=delegate {
                if(Selected==tile && !tile.Stopping)
                    SetDetailValue(tile,3,-1,((int)input.Value)+" FPS");
            };
            menu.Items.Add("应用自定义帧率",null,delegate { Guard(save); });
            input.KeyDown+=delegate(object sender,KeyEventArgs e) {
                if(e.KeyCode!=Keys.Enter) return;
                e.SuppressKeyPress=true;
                Guard(save);
                menu.Close();
            };
        }

        private ContextMenuStrip GraphicsMenu(WorkspaceTile tile,PreviewSettings settings)
        {
            var menu=NewMenu(true);
            foreach(string mode in PreviewGraphics.GraphicsModes) {
                string title=PreviewGraphics.GetModeLabel(mode);
                if(!PreviewSettings.UsesDevice(mode)) {
                    AddRenderer(menu,tile,settings,title,mode,"");
                    continue;
                }
                // Select mode and adapter together, so multiple GPUs never leave an ambiguous preference.
                try {
                    var adapters=PreviewGraphics.GetDevices(mode);
                    if(adapters.Length==0) menu.Items.Add(title+"（未检测到）").Enabled=false;
                    if(adapters.Length==1) AddRenderer(menu,tile,settings,title+" · 自动",mode,"");
                    foreach(var adapter in adapters)
                        AddRenderer(menu,tile,settings,"Vulkan · "+adapter.Name,mode,adapter.Id);
                } catch(InvalidOperationException) {
                    menu.Items.Add(title+"（无法读取设备）").Enabled=false;
                }
            }
            return menu;
        }

        private void AddRenderer(ContextMenuStrip menu,WorkspaceTile tile,PreviewSettings settings,
                                 string title,string mode,string device)
        {
            var item=new ToolStripMenuItem(title.Replace("&","&&")) { Checked=settings.Graphics==mode &&
                String.Equals(settings.GraphicsDevice,device,StringComparison.OrdinalIgnoreCase) };
            item.Click+=delegate { Guard(delegate {
                if(Selected!=tile || tile.Stopping) return;
                PreviewGraphics.GetCandidates(mode,device);
                InstanceHost.Ensure(Root,tile.Id);
                var updated=PreviewSettings.Load(tile.Home);
                updated.Graphics=mode;
                updated.GraphicsDevice=device;
                updated.Save(tile.Home);
                RefreshInspector(true);
                Notify("实例 "+tile.Number+" 的图形渲染已保存，下次启动生效。");
            }); };
            menu.Items.Add(item);
        }

        private void SetDetailValue(WorkspaceTile t,int row,int index,string value)
        {
            if(row==1) {
                SaveDeviceQuality(t,index==1);
                Notify("实例 "+t.Number+" 启动画质已保存，下次启动生效。");
            } else {
                InstanceHost.Ensure(Root,t.Id);
                var s=PreviewSettings.Load(t.Home);
                switch(row) {
                    case 0: s.Profile=(new[]{"low","medium","high"})[index]; break;
                    case 2: s.Resolution=PreviewSettings.ResolutionChoices[index]; break;
                    case 3: s.MaxFps=Int32.Parse(value.Split(' ')[0]); break;
                    case 5: s.Carrier=(new[]{"mobile","telecom","unicom"})[index]; break;
                    case 6: s.Frontend=index==0 ? "artemis" : "native"; break;
                    case 7: s.VideoCompat=index==0; break;
                    case 8: s.Cleanup=index==0; break;
                    default: return;
                }
                s.Save(t.Home);
                if(row==2 || row==3) SaveDeviceQuality(t,true);
                Notify("实例 "+t.Number+" 的"+fieldTitles[row]+"已保存，下次启动生效。");
            }
            RefreshInspector(true);
        }

        private static string DisplayLabel(string value)
        {
            switch(value) {
                case "auto": return "自动适应屏幕";
                case "720p": return "720 × 1600";
                case "900p": return "900 × 2000";
                case "1080p": return "1080 × 2400";
                default: return value.Replace("x"," × ");
            }
        }

        private void PaintEndpoint(Graphics g)
        {
            var t=Selected;
            if(t==null) return;
            int h=endpoint.Height, width=endpoint.Width;
            DeskTheme.TextAt(g,"ADB",new Rectangle(D(12),0,D(39),h),DeskTheme.Muted,12*Zoom,true,false,"Segoe UI");
            DeskTheme.TextAt(g,t.Ready ? "127.0.0.1:"+(t.State.Port+1) : "启动后分配地址",
                new Rectangle(D(54),0,width-D(91),h),t.Ready ? DeskTheme.Ink : DeskTheme.Muted,
                (t.Ready ? 13.5 : 12)*Zoom,false,false,t.Ready ? "Consolas" : "Microsoft YaHei UI");
            if(t.Ready) DeskTheme.Icon(g,"copy",width-D(19),h/2,Zoom,DeskTheme.Blue);
        }

        private void PaintField(Graphics g,int row)
        {
            int w=fields[row].Width,h=fields[row].Height;
            var muted=fields[row].Enabled ? DeskTheme.Muted : DeskTheme.Dim;
            DeskTheme.Icon(g,symbols[row],D(15),h/2,Zoom,muted);
            DeskTheme.TextAt(g,fieldTitles[row],new Rectangle(D(32),0,D(63),h),muted,12.5*Zoom,false,false);
            int right=w-D(24);
            using (var font=new Font("Microsoft YaHei UI",(float)(13*Zoom),FontStyle.Regular,GraphicsUnit.Pixel))
                TextRenderer.DrawText(g,fieldValues[row] ?? "",font,new Rectangle(D(94),0,right-D(94),h),
                    fields[row].Enabled ? DeskTheme.Ink : DeskTheme.Muted,
                    TextFormatFlags.Right|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPrefix|TextFormatFlags.SingleLine|
                    TextFormatFlags.VerticalCenter|TextFormatFlags.NoPadding);
            if(fields[row].Enabled) DeskTheme.Icon(g,"next",w-D(10),h/2,.72*Zoom,DeskTheme.Dim);
        }

        private void PaintInspector(object sender,PaintEventArgs e)
        {
            var t=Selected;
            if(t==null) return;
            var g=e.Graphics;
            g.SmoothingMode=SmoothingMode.AntiAlias;
            var accent=DeskTheme.Marker(t.Id);
            int inset=D(18),w=inspector.Width;
            int cy=D(dense ? 38 : 48);
            int span=Math.Max(1,closeDetails.Left);
            using(var tint=new LinearGradientBrush(new Rectangle(0,0,span,cy*2),Color.FromArgb(24,accent),Color.FromArgb(0,accent),0f))
                g.FillRectangle(tint,0,0,span,cy*2);
            using(var pen=new Pen(DeskTheme.Rule)) {
                g.DrawLine(pen,0,0,0,inspector.Height);
                for(int i=0;i<=fields.Length;i++) g.DrawLine(pen,inset,fieldTop+i*stepHeight-1,w-inset,fieldTop+i*stepHeight-1);
            }
            int size=D(44);
            var badge=new Rectangle(inset,cy-size/2,size,size);
            DeskTheme.Round(g,Color.FromArgb(33,accent),badge,D(13),Color.FromArgb(65,accent));
            DeskTheme.TextAt(g,t.Number,badge,accent,19*Zoom,true,true,"Segoe UI");
            int x=badge.Right+D(12);
            DeskTheme.TextAt(g,t.Id==1 ? "主实例" : "实例 "+t.Number,new Rectangle(x,cy-D(23),D(86),D(24)),
                DeskTheme.Ink,16.5*Zoom,true,false);
            int sx=x+D(76);
            var color=t.Ready ? DeskTheme.Mint : t.InGrid ? DeskTheme.Blue : DeskTheme.Muted;
            DeskTheme.Dot(g,color,sx,cy-D(10),Zoom);
            DeskTheme.TextAt(g,DeviceStatus(t),new Rectangle(sx+D(9),cy-D(21),D(62),D(22)),color,12*Zoom,false,false);
            string caption="Android 17   ·   API 37";
            if(t.HasPicture && t.Ready) caption=t.Video.Width+" × "+t.Video.Height+"   ·   "+t.State.Fps+" FPS";
            DeskTheme.TextAt(g,caption,new Rectangle(x,cy+D(3),w-x-inset,D(21)),DeskTheme.Muted,12*Zoom,false,false,"Segoe UI");
            int heading=fieldTop-D(dense ? 32 : 39);
            DeskTheme.TextAt(g,"实例设置",new Rectangle(inset,heading,D(70),D(28)),DeskTheme.Ink,13*Zoom,true,false);
            DeskTheme.TextAt(g,"自动保存 · 下次启动生效",new Rectangle(w-inset-D(138),heading,D(145),D(28)),
                DeskTheme.Muted,11.5*Zoom,false,false);
        }
    }
}
