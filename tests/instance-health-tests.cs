using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using ArtemisOS.Frontend;

internal static class InstanceHealthTests
{
    static void Check(bool value,string message)
    {
        if (!value) throw new Exception(message);
        Console.WriteLine("PASS "+message);
    }
    static string Input(int step,int work,int idle)
    {
        return "now="+(1798730700+step)+"\ncpu  "+work+" 0 0 "+idle+" 0 0 0 0 0 0\ncores=2\nload=2.1\n"+
            "MemTotal: 4194304 kB\nMemAvailable: 1048576 kB\n";
    }
    static void Main(string[] args)
    {
        var t=new InstanceHealth.Tracker();
        var logs=new List<string>();
        const string events=
            "         1798730695.262   639  4406 I am_anr  : [0,3529,com.example.test:app\n"+
            " 1798730691.001  10  20 E MediaCodec: [c2.android.hevc.decoder] failed SECRET\n"+
            " 1798730691.002  10  20 E CCodec: [c2.android.avc.encoder] failed SECRET\n"+
            " 1798730691.003  10  20 E ACodec: [OMX.google.aac.decoder] failed SECRET\n"+
            " 1798730691.004  10  20 E MediaCodec: error without component SECRET\n"+
            " 1798730600.001  10  20 E MediaCodec: [c2.android.avc.decoder] failed SECRET\n";
        var s=t.Update(Input(0,100,100)+events,logs);
        Check(s.cpu==-1 && s.total==4096 && s.available==1024,"first poll has no invented CPU reading");
        Check(s.anrs==1 && s.decoderErrors==1 && logs.Count==2 && s.last.Contains("应用无响应"),"only current ANR and video decoder errors count, ordered by time");
        Check(logs[0].Contains("com.example.test:app") && !String.Join("",logs).Contains("SECRET"),"no raw event body");
        s=t.Update(Input(10,190,110)+events,logs);
        Check(s.cpu==90 && !s.busy && logs.Count==2,"deduplication and one spike");
        s=t.Update(Input(20,280,120)+events,logs);
        Check(s.busy && logs.Count==3,"sustained pressure");
        s=t.Update(Input(30,380,120),logs);
        Check(s.busy && logs.Count==3,"one warning per episode");
        s=t.Update(Input(40,400,200),logs);
        Check(!s.busy && s.cpu==20 && logs.Count==4,"pressure recovery");
        Check(t.Update("offline",logs)==null && t.Update(Input(80,700,200),logs).cpu==-1,"missing or stale samples never become zero");
        var second=new InstanceHealth.Tracker();
        Check(second.Update(Input(0,0,0),logs).anrs==0,"instance independence");

        var root=args[0];
        Directory.CreateDirectory(Path.Combine(root,@"data\runtime"));
        if (args.Length==1) {
            Directory.CreateDirectory(Path.Combine(root,@"data\logs\health"));
            File.WriteAllBytes(Path.Combine(root,@"data\logs\health\events.log"),new byte[512*1024]);
        }
        using(var monitor=new InstanceHealth(root,42,123,delegate(string query) {
            if (args.Length==1) return Input(0,5,5)+events;
            var p=ProcessRunner.Run(args[1],new[]{"-P",args[2],"-s",args[3],"shell",query},3500);
            return p.Success ? p.Output : null;
        })) {
            var until=DateTime.UtcNow.AddSeconds(20);
            do {
                Thread.Sleep(150);
                s=InstanceHealth.Read(root,42,123);
            } while ((s==null || (args.Length>1 && s.cpu<0)) && DateTime.UtcNow<until);
            Check(s!=null && s.total>0 && (args.Length==1 || s.cpu>=0),"worker publishes a readable snapshot");
            Console.WriteLine(new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(s));
            Check(InstanceHealth.Read(root,42,124)==null,"PID reuse cannot attach another run");
            if(args.Length==1) {
                string file=Path.Combine(root,@"data\logs\health\events.log");
                Check(File.Exists(file) && !File.ReadAllText(file).Contains("SECRET"),"sanitized disk log");
                Check(new FileInfo(file+".1").Length==512*1024 && new FileInfo(file).Length<4096,"bounded log rotation");
            }
            File.SetLastWriteTimeUtc(Path.Combine(root,@"data\runtime\health-42-123.json"),DateTime.UtcNow.AddSeconds(-45));
            Check(InstanceHealth.Read(root,42,123)==null,"stale reading expires");
        }
        Check(!File.Exists(Path.Combine(root,@"data\runtime\health-42-123.json")),"stop removes status");
        if (args.Length==1) {
            using (var started=new ManualResetEvent(false))
            using (var release=new ManualResetEvent(false))
            using (var returned=new ManualResetEvent(false)) {
                var probe=new InstanceHealth(root,88,200,delegate(string query) {
                    started.Set();
                    release.WaitOne(6000);
                    returned.Set();
                    return Input(0,5,5)+events;
                });
                Check(started.WaitOne(5000),"delayed probe active");
                probe.Dispose();
                release.Set();
                Check(returned.WaitOne(3000),"delayed probe returns after shutdown");
                Thread.Sleep(250);
                Check(InstanceHealth.Read(root,88,200)==null,"late completion cannot restore a stopped monitor");
            }
        }
    }
}
