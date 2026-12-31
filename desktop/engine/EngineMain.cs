using System;
using System.Collections.Generic;
using System.IO;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Runtime.InteropServices;

namespace ArtemisOS.Frontend
{
    // No listener, port, or public command interpreter. Each window owns one
    // worker over inherited pipes. The Android owners outlive a workspace.
    internal sealed class EngineMain
    {
        private sealed class Request {
            public string cmd { get; set; }
            public int id { get; set; }
            public int generation { get; set; }
            public string field { get; set; }
            public string value { get; set; }
            public string adapter { get; set; }
            public int key { get; set; }
            public string[] files { get; set; }
            public string identity { get; set; }
        }
        private readonly FrontendOptions options;
        private string Root { get { return options.Root; } }
        private readonly object output = new object();
        private readonly Dictionary<int, FrontendSession> sessions = new Dictionary<int, FrontendSession>();
        private readonly Dictionary<int, Task> draining = new Dictionary<int, Task>();
        // A just-launched owner can still be starting the CLR, before its stop
        // endpoint or ADB serial exists. Keep that process handle until shutdown.
        private readonly Dictionary<int, Process> workspaceChildren = new Dictionary<int, Process>();
        private readonly Dictionary<int, int> generations = new Dictionary<int, int>();
        private readonly Dictionary<int, string> previous = new Dictionary<int, string>();
        private readonly HashSet<int> importing = new HashSet<int>();
        private bool single;
        private volatile bool finished;
        private InstanceHost host;
        private Mutex owner;
        private Task native;
        private readonly CancellationTokenSource nativeStop = new CancellationTokenSource();

        private EngineMain(FrontendOptions options) { this.options=options; }

        [DllImport("kernel32.dll")] private static extern IntPtr GetStdHandle(int index);
        [DllImport("kernel32.dll")] private static extern bool SetHandleInformation(IntPtr handle, uint mask, uint flags);
        private static void PrivatePipes()
        {
            // Keep workspace pipes local even when an Android owner outlives us.
            foreach(int index in new[]{-10,-11,-12}) {
                IntPtr h=GetStdHandle(index);
                if(h!=IntPtr.Zero && h!=new IntPtr(-1)) SetHandleInformation(h,1,0);
            }
        }

        [STAThread]
        private static int Main(string[] args)
        {
            if (args.Length==1 && args[0]=="--probe-vulkan") return HostHardware.Probe();
            Console.OutputEncoding = new UTF8Encoding(false);
            Console.InputEncoding = new UTF8Encoding(false);
            try {
                if(args.Length<1 || (args[0]!="--control" && args[0]!="--owner"))
                    throw new ArgumentException("请从 ArtemisOS 启动。");
                bool service=args[0]=="--control";
                PrivatePipes();
                var o=FrontendOptions.Parse(args.Skip(service ? 2 : 1).ToArray());
                Environment.SetEnvironmentVariable("ADB_SERVER_SOCKET","tcp:127.0.0.1:5043");
                Environment.SetEnvironmentVariable("ANDROID_ADB_SERVER_PORT","5043");
                if(!service) return Owner(o);
                o.WindowOwner=Int32.Parse(args[1]);
                using(var parent=Process.GetProcessById(o.WindowOwner)) {
                    if(!String.Equals(parent.MainModule.FileName,Path.Combine(o.Root,"ArtemisOS.exe"),StringComparison.OrdinalIgnoreCase))
                        throw new IOException("无法确认工作台进程。");
                }
                return new EngineMain(o).Serve();
            } catch(Exception ex) {
                Console.WriteLine(new JavaScriptSerializer().Serialize(new {kind="fatal", id=0, data=ex.GetBaseException().Message}));
                return 1;
            }
        }

        private static string Note(string home) { return Path.Combine(home,@"data\runtime\workspace-start.txt"); }
        private static int Owner(FrontendOptions o)
        {
            if(o.StopInstance) { InstanceHost.RequestStop(o.Home); return 0; }
            if(!o.Headless || o.Manager || o.Configure || o.AttachSerial!=null)
                throw new ArgumentException("无效的后台启动参数。");
            bool first;
            using(var guard=new Mutex(true, InstanceHost.OwnerName(o.Home),out first)) {
                if(!first) return 2;
                try {
                    InstanceHost.Ensure(o.Root,o.Instance);
                    using(o.Host=new InstanceHost(o)) {
                        o.PreviewDisplay=o.LaunchDisplay(PreviewSettings.Load(o.Home));
                        string note=Note(o.Home);
                        File.WriteAllText(note,"");
                        try {
                            using(var runtime=new PreviewRuntime(o,false,delegate {})) {
                                runtime.Start(o.Host.Token);
                                File.WriteAllText(note,"ready "+runtime.ActualRenderer);
                                runtime.WaitForExit();
                            }
                        } catch(OperationCanceledException) { if(!o.Host.Token.IsCancellationRequested) throw; }
                        catch(Exception ex) { File.WriteAllText(note,"error "+ex.Message); return 1; }
                    }
                } finally { guard.ReleaseMutex(); }
            }
            return 0;
        }

        private void Send(string kind, int id, object data, int generation=0)
        {
            if(finished) return;
            lock(output) {
                try {
                    Console.WriteLine(new JavaScriptSerializer().Serialize(new { kind, id, data, generation }));
                } catch(IOException) { finished=true; }
            }
        }
        private void Error(int id,Exception ex) { Send("error",id,ex.Message); }

        private int Serve()
        {
            try {
                single=!options.Manager && !options.Configure;
                if(single) {
                    if(options.AttachSerial==null) {
                        bool first;
                        owner=new Mutex(true,InstanceHost.OwnerName(options.Home),out first);
                        if(!first) {
                            owner.Dispose(); owner=null;
                            Send("existing",options.Instance,null);
                            return 0;
                        }
                        InstanceHost.Ensure(Root,options.Instance);
                        options.Host=host=new InstanceHost(options);
                        host.Token.Register(delegate { Send("shutdown",options.Instance,null); });
                        var settings=PreviewSettings.Load(options.Home);
                        options.PreviewDisplay=options.LaunchDisplay(settings);
                        if(settings.Frontend=="native") {
                            native=Task.Run((Action)RunNative);
                        }
                    }
                    if(native==null) StartSession(options,1);
                } else if(options.Configure) InstanceHost.Ensure(Root,options.Instance);
                Sync();
                string line;
                while(!finished && (line=Console.ReadLine())!=null) {
                    Request r=null;
                    try {
                        r=new JavaScriptSerializer().Deserialize<Request>(line);
                        if(r.cmd=="quit") {
                            if(options.Manager && r.value=="stop-workspace") {
                                foreach(int id in sessions.Keys.ToArray()) Detach(id);
                                try { StopWorkspace(); }
                                catch(Exception ex) { Send("close-error",0,ex.Message); return 1; }
                            }
                            break;
                        }
                        Handle(r);
                    } catch(Exception ex) { Error(r==null ? 0 : r.id,ex); }
                }
                return 0;
            } finally {
                finished=true;
                foreach(var child in workspaceChildren.Values) child.Dispose();
                nativeStop.Cancel();
                if(native!=null) {
                    InstanceHost.RequestStop(options.Home);
                    native.Wait();
                }
                foreach(int id in sessions.Keys.ToArray()) Detach(id);
                Task.WaitAll(draining.Values.ToArray());
                if(host!=null) host.Dispose();
                if(owner!=null) { owner.ReleaseMutex(); owner.Dispose(); }
                nativeStop.Dispose();
            }
        }

        private void StopWorkspace()
        {
            var watch=Stopwatch.StartNew();
            var pending=new HashSet<int>(Enumerable.Range(1,InstanceHost.Limit));
            while(pending.Count!=0) {
                foreach(int id in pending.ToArray()) {
                    // Signal all in parallel, including an instance carried over
                    // from a previous desk. Never signal an independent window.
                    bool signalled=InstanceHost.RequestWorkspaceStop(InstanceHost.Home(Root,id));
                    Process child;
                    if(!signalled && (!workspaceChildren.TryGetValue(id,out child) || child.HasExited))
                        pending.Remove(id);
                }
                if(pending.Count==0) return;
                if(watch.ElapsedMilliseconds>=30000)
                    throw new IOException("实例 "+String.Join("、",pending.Select(i=>i.ToString("00")))+" 尚未完成关机。请重新打开工作台检查状态。");
                Thread.Sleep(120);
            }
        }

        private void RunNative()
        {
            try {
                using(var runtime=new PreviewRuntime(options,false,delegate {},delegate { Send("shutdown",options.Instance,null); })) {
                    runtime.Start(nativeStop.Token);
                    Send("native",options.Instance,null);
                    runtime.WaitForExit();
                }
                Send("shutdown",options.Instance,null);
            } catch(OperationCanceledException) { }
            catch(Exception ex) { Send("failed",options.Instance,ex.Message,1); }
        }

        private static string Identity(InstanceState state)
        {
            return state==null ? "" : state.EnginePid.ToString()+"-"+state.EngineTicks;
        }
        private static string QualityPath(string home) { return Path.Combine(home,@"data\workspace-quality.txt"); }
        private static string SafeRead(string file)
        {
            try { return File.Exists(file) ? File.ReadAllText(file).Trim() : ""; }
            catch(IOException) {return "";}
            catch(UnauthorizedAccessException) {return "";}
        }

        // Only changed snapshots travel across the pipe. The UI is not woken by
        // idle device polls or video frames.
        private void Sync()
        {
            int first=options.Manager ? 1 : options.Instance;
            int last=options.Manager ? InstanceHost.Limit : options.Instance;
            for(int id=first;id<=last;id++) {
                var home=InstanceHost.Home(Root,id);
                if(id!=1 && !Directory.Exists(home)) {
                    if(previous.Remove(id)) Send("removed",id,null);
                    continue;
                }
                try {
                    InstanceHost.Ensure(Root,id);
                    var running=InstanceHost.Running(home);
                    var state=running ? InstanceHost.ReadReady(Root,id) : null;
                    var s=PreviewSettings.Load(home);
                    var note=SafeRead(Note(home));
                    var snapshot=new {
                        running, ready=state!=null, identity=Identity(state), mode=state==null ? "" : state.Mode,
                        port=state==null ? 0 : state.Port, fps=state==null ? 0 : state.Fps,
                        renderer=state!=null && !state.Standalone && note.StartsWith("ready ") ? note.Substring(6) : "",
                        failure=!running && note.StartsWith("error ") ? note.Substring(6) : "",
                        quality=SafeRead(QualityPath(home))=="instance", profile=s.Profile, resolution=s.Resolution, max_fps=s.MaxFps,
                        graphics=s.Graphics, adapter=s.GraphicsDevice, carrier=s.Carrier, frontend=s.Frontend,
                        video=s.VideoCompat, cleanup=s.Cleanup,
                        health=state==null ? null : InstanceHealth.Read(home,state.EnginePid,state.EngineTicks)
                    };
                    var text=new JavaScriptSerializer().Serialize(snapshot);
                    string old;
                    if(!previous.TryGetValue(id,out old) || old!=text) {
                        previous[id]=text;
                        Send("state",id,snapshot);
                    }
                } catch(Exception e) {
                    if(!previous.ContainsKey(id) || previous[id]!=e.Message) Error(id,e);
                    previous[id]=e.Message;
                }
            }
            Send("synced",0,null);
        }

        private void Handle(Request r)
        {
            if(r.cmd=="sync") { Sync();return; }
            if(r.cmd=="adapters") {
                Task.Run(delegate {
                    try {
                        var result=new List<object>();
                        foreach(string mode in new[]{"vulkan_intel","vulkan_amd"}) {
                            foreach(var d in PreviewGraphics.GetDevices(mode))
                                result.Add(new { mode, name=d.Name, id=d.Id, available=d.Available });
                        }
                        Send("adapters",0,result);
                    } catch(Exception e) { Error(0,e); }
                });
                return;
            }
            if(options.Manager && r.cmd=="create") {
                for(int n=2;n<=InstanceHost.Limit;n++) {
                    string newHome=InstanceHost.Home(Root,n);
                    if(Directory.Exists(newHome) || InstanceHost.Running(newHome)) continue;
                    InstanceHost.Ensure(Root,n);
                    Sync();
                    Send("created",n,null);
                    return;
                }
                throw new IOException("已达到 16 台实例上限。");
            }
            int id=r.id;
            if(!options.Manager && id!=options.Instance) throw new IOException("实例编号不符。");
            string home=InstanceHost.Home(Root,id);
            if(!Directory.Exists(home)) throw new IOException("实例不存在，请重新选择设备。");
            if(r.cmd=="set") { Save(home,r); Sync(); Send("saved",id,r.field);return; }
            if(options.Manager) {
                Task retiring;
                bool busy=draining.TryGetValue(id,out retiring) && !retiring.IsCompleted;
                switch(r.cmd) {
                    case "delete":
                        if(busy || sessions.ContainsKey(id)) throw new IOException("请等待显示连接关闭。");
                        lock(importing) if(importing.Contains(id)) throw new IOException("请等待文件传输完成。");
                        InstanceHost.DeleteSecondary(Root,id);
                        Sync();
                        return;
                    case "launch":
                        if(InstanceHost.Running(home) || busy) throw new IOException("实例仍在运行或关闭中。");
                        if(r.value!="custom" && r.value!="default" && r.value!="single") throw new ArgumentException("未知启动模式。");
                        bool separate=r.value=="single";
                        string args="--instance "+id;
                        if(!separate) args="--owner "+args+(r.value=="custom" ? " --workspace-custom" : " --workspace");
                        var info=new ProcessStartInfo(separate ? Path.Combine(Root,"ArtemisOS.exe") :
                            Path.Combine(Root,@"update\frontend\ArtemisFrontend.exe"),args) {
                            WorkingDirectory=Root, UseShellExecute=false,CreateNoWindow=true
                        };
                        var child=Process.Start(info);
                        if(child==null) throw new IOException("启动进程失败。");
                        if(separate) child.Dispose();
                        else {
                            Process previousOwner;
                            if(workspaceChildren.TryGetValue(id,out previousOwner)) previousOwner.Dispose();
                            workspaceChildren[id]=child;
                        }
                        return;
                    case "stop":
                        if(!String.IsNullOrEmpty(r.identity) && Identity(InstanceHost.ReadReady(Root,id))!=r.identity)
                            throw new IOException("设备已切换，请重新选择。");
                        Detach(id);
                        InstanceHost.RequestStop(home);
                        return;
                    case "attach":
                        var state=InstanceHost.ReadReady(Root,id);
                        if(state==null || Identity(state)!=r.identity) {
                            Send("failed",id,"设备已切换，请重新连接。",r.generation); return;
                        }
                        Detach(id);
                        StartSession(new FrontendOptions { Root=Root, Preview=true, PreviewNative=true,
                            Instance=id, Port=state.Port, AttachedInstance=state, AttachSerial="emulator-"+state.Port,
                            FixedPort=true, KeepBackend=true },r.generation);
                        return;
                    case "detach":
                        int attached;
                        if(!generations.TryGetValue(id,out attached) || attached!=r.generation) {
                            // No viewer was created when the identity changed during attach.
                            // A stale detach must never tear down a newer connection.
                            Send("detached",id,null,r.generation);
                        } else Detach(id);
                        return;
                }
            }
            FrontendSession session;
            if(!sessions.TryGetValue(id,out session) || generations[id]!=r.generation)
                throw new IOException("请等待画面连接后再试。");
            RunDevice(session,r);
        }
        private static void Save(string home,Request r)
        {
            bool first;
            using(var editor=new Mutex(false,InstanceHost.EditorName(home),out first)) {
                if(!first || !Directory.Exists(home)) throw new IOException("实例正在编辑或删除，请稍后重试。");
                var s=PreviewSettings.Load(home);
                string value=r.value ?? "";
                bool yes=value=="1";
                switch(r.field) {
                    case "profile": s.Profile=Choice(value,"low","medium","high");break;
                    case "resolution": s.Resolution=Choice(value,PreviewSettings.ResolutionChoices);break;
                    case "fps": s.MaxFps=Int32.Parse(value);break;
                    case "graphics":
                        s.Graphics=Choice(value,PreviewGraphics.GraphicsModes);
                        s.GraphicsDevice=PreviewSettings.UsesDevice(value) ? r.adapter ?? "" : "";
                        PreviewGraphics.GetCandidates(s.Graphics,s.GraphicsDevice);
                        break;
                    case "frontend": s.Frontend=Choice(value,"artemis","native");break;
                    case "carrier": s.Carrier=Choice(value,"mobile","telecom","unicom");break;
                    case "cleanup": Choice(value,"0","1");s.Cleanup=yes;break;
                    case "video": Choice(value,"0","1");s.VideoCompat=yes;break;
                    case "quality": Choice(value,"0","1");break;
                    default: throw new ArgumentException("不支持的配置项。");
                }
                if(r.field!="quality") s.Save(home);
                if(r.field=="quality" || r.field=="resolution" || r.field=="fps") {
                    string dest=QualityPath(home);
                    Directory.CreateDirectory(Path.GetDirectoryName(dest));
                    string temp=dest+"."+Guid.NewGuid().ToString("N")+".tmp";
                    try {
                        File.WriteAllText(temp,r.field=="quality" && !yes ? "default" : "instance");
                        if(File.Exists(dest)) File.Replace(temp,dest,null); else File.Move(temp,dest);
                    } finally { if(File.Exists(temp)) File.Delete(temp); }
                }
            }
        }
        private static string Choice(string value,params string[] values)
        {
            if(!values.Contains(value)) throw new ArgumentException("不支持的配置值。");
            return value;
        }

        private void StartSession(FrontendOptions config,int gen)
        {
            int id=config.Instance;
            var session=new FrontendSession(config);
            sessions.Add(id,session);
            generations[id]=gen;
            session.StatusChanged+=(title,detail)=>Send("status",id,new { title,detail },gen);
            session.VideoSizeChanged+=size=>Send("size",id,new[]{size.Width,size.Height},gen);
            session.ViewerReady+=(hwnd,pid)=>Send("surface",id,new { hwnd=hwnd.ToInt64(),pid },gen);
            session.ViewerDisconnected+=msg=>Send("failed",id,msg,gen);
            session.ApkDropStatus+=(msg,done)=>Send("notice",id,msg,gen);
            session.CloseRequested+=()=>Send("shutdown",id,null);
            Task old;
            if(!draining.TryGetValue(id,out old)) old=Task.FromResult(false);
            var start=Task.Run(async delegate {
                try { await old;
                    if(!finished) await session.StartAsync();
                } catch(Exception e) {Send("failed",id,e.Message,gen);}
            });
            draining[id]=start;
        }
        private void Detach(int id)
        {
            FrontendSession session;
            if(!sessions.TryGetValue(id,out session)) return;
            int gen=generations[id];
            sessions.Remove(id);
            generations.Remove(id);
            var start=draining[id];
            draining[id]=Task.Run(async delegate {
                try {
                    await session.StopAsync();
                    await start;
                } catch(Exception e) {Error(id,e);}
                finally { session.Dispose(); Send("detached",id,null,gen); }
            });
        }
        private void RunDevice(FrontendSession session, Request r)
        {
            int id=r.id, gen=r.generation;
            bool transfer=r.cmd=="install" || r.cmd=="import";
            if(transfer) lock(importing) if(!importing.Add(id)) throw new IOException("当前设备正在传输文件。");
            Task.Run(async delegate {
                try {
                    if(r.cmd=="reconnect") { await session.ReconnectAsync();return; }
                    if(r.cmd=="recover") { await session.RecoverDisplayAsync("Windows display change");return; }
                    if(!session.Ready) throw new IOException("请等待设备就绪。");
                    var d=session.Device;
                    switch(r.cmd) {
                        case "key":
                            if(!new[]{3,4,187,24,25,26}.Contains(r.key)) throw new IOException("未知按键。");
                            Check(await d.KeyAsync(r.key));break;
                        case "rotate": Check(await d.RotateAsync());break;
                        case "auto": Check(await d.RestoreRotationAsync());Send("notice",id,"已恢复应用方向控制",gen);break;
                        case "shot":
                            string dir=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),"ArtemisOS");
                            if(id!=1) dir=Path.Combine(dir,"Instance-"+id.ToString("00"));
                            Directory.CreateDirectory(dir);
                            Check(await d.ScreenshotAsync(Path.Combine(dir,"ArtemisOS-"+DateTime.Now.ToString("yyyyMMdd-HHmmss-fff")+".png")));
                            Send("notice",id,"已保存到图片中的 ArtemisOS 文件夹",gen);
                            break;
                        case "install": case "import":
                            if(r.files==null || r.files.Length<1 || r.files.Length>128)
                                throw new ArgumentException("每次请选择 1 到 128 个文件。");
                            int index=0;
                            foreach(var file in r.files) {
                                Send("notice",id,(r.cmd=="install"?"正在安装 ":"正在导入 ")+ (++index)+"/"+r.files.Length+"  "+Path.GetFileName(file),gen);
                                Check(r.cmd=="install" ? await d.InstallAsync(file) : await d.ImportAsync(file));
                            }
                            Send("notice",id,r.cmd=="install" ? "安装完成" : "已导入 Android 下载目录",gen);
                            break;
                        default: throw new ArgumentException("未知设备操作。");
                    }
                } catch(Exception e) {
                    Send(r.cmd=="reconnect" ? "failed" : "notice",id,e.Message,gen);
                }
                finally { if(transfer) lock(importing) importing.Remove(id); }
            });
        }
        private static void Check(CommandResult result)
        {
            if(!result.Success) throw new IOException("操作未完成。"+(String.IsNullOrWhiteSpace(result.Error) ? result.Output : result.Error).Trim());
        }
    }
}
