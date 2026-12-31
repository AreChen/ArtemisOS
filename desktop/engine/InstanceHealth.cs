using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace ArtemisOS.Frontend
{
    // One bounded shell call per VM, independent of scrcpy and the lifetime of the UI.
    internal sealed class InstanceHealth : IDisposable
    {
        internal sealed class Sample
        {
            public int cpu = -1, available, total, anrs, decoderErrors;
            public bool busy;
            public string last = "";
        }

        // Read only the selected tags. Limit line length and keep the two tails
        // separate so a noisy codec cannot evict the ANR records from this poll.
        internal const string Query =
            "now=$(date +%s); echo now=$now; head -1 /proc/stat; " +
            "echo cores=$(grep -c ^cpu[0-9] /proc/stat); echo load=$(cut -d' ' -f1 /proc/loadavg); " +
            "grep -E '^Mem(Total|Available):' /proc/meminfo; " +
            "logcat -b events -v epoch -t $((now-60)).000 -s am_anr:I | cut -d, -f1-3 | cut -c1-220 | tail -32; " +
            "logcat -b main -b system -v epoch -t $((now-60)).000 -s MediaCodec:E CCodec:E ACodec:E CCodecBufferChannel:E " +
            "| cut -c1-300 | tail -96";

        private readonly string folder, status;
        private readonly Func<string,string> probe;
        private readonly Timer timer;
        private readonly object gate = new object();
        private bool stopped;
        private readonly Tracker tracker = new Tracker();

        private static string Status(string home,int pid,long ticks)
        {
            return Path.Combine(home,@"data\runtime","health-"+pid+"-"+ticks+".json");
        }

        internal InstanceHealth(string home,int pid,long ticks,Func<string,string> probe)
        {
            folder = Path.Combine(home,@"data\logs\health");
            status = Status(home,pid,ticks);
            this.probe = probe;
            timer = new Timer(Tick,null,2000,Timeout.Infinite);
        }

        internal static Sample Read(string home,int pid,long ticks)
        {
            try {
                var file = new FileInfo(Status(home,pid,ticks));
                if (!file.Exists || file.Length > 4096 || DateTime.UtcNow-file.LastWriteTimeUtc > TimeSpan.FromSeconds(30))
                    return null;
                return new JavaScriptSerializer().Deserialize<Sample>(File.ReadAllText(file.FullName));
            } catch (Exception) { return null; } // Never let missing telemetry interrupt state delivery.
        }

        private void Tick(object unused)
        {
            try {
                lock(gate) { if (stopped) return; }
                string text = probe(Query);
                if (String.IsNullOrEmpty(text)) return;
                lock(gate) {
                    if (stopped) return;
                    var events = new List<string>();
                    Sample s = tracker.Update(text,events);
                    if (s == null) return;
                    File.WriteAllText(status+".tmp",new JavaScriptSerializer().Serialize(s));
                    if (File.Exists(status)) File.Replace(status+".tmp",status,null);
                    else File.Move(status+".tmp",status);
                    if (events.Count != 0) {
                        Directory.CreateDirectory(folder);
                        string log = Path.Combine(folder,"events.log");
                        if (File.Exists(log) && new FileInfo(log).Length >= 512*1024) {
                            File.Copy(log,log+".1",true);
                            File.WriteAllText(log,"");
                        }
                        File.AppendAllLines(log,events,Encoding.UTF8);
                    }
                }
            } catch (Exception) { /* Diagnostics must not terminate the VM. Expire stale readings. */ }
            finally { lock(gate) { if (!stopped) timer.Change(10000,Timeout.Infinite); } }
        }

        public void Dispose()
        {
            lock(gate) {
                stopped = true;
                timer.Dispose();
                try { File.Delete(status); File.Delete(status+".tmp"); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        internal sealed class Tracker
        {
            private readonly Sample sample = new Sample();
            private long ticks, idle, previous, lastEvent;
            private int hot;
            private readonly Dictionary<string,long> seen = new Dictionary<string,long>();
            private static readonly Regex Event = new Regex(
                @"^\s*(\d{9,11})\.(\d{3})\s+\d+\s+\d+\s+([IEWF])\s+(am_anr|MediaCodec|ACodec|CCodec|CCodecBufferChannel)\s*:\s*(.*)$");
            private static readonly Regex App = new Regex(@"^\[\d+,\d+,([a-zA-Z0-9_.:$-]{1,150})(?:,|\]|$)");
            private static readonly Regex Decoder = new Regex(
                @"\b(?:c2|omx)\.[a-z0-9_.-]*?(?:(?:avc|h264|hevc|h265|vp[89]|av1|mpeg[24])\.decoder|(?:video\.)?decoder\.(?:avc|h264|hevc|h265|vp[89]|av1|mpeg[24]))\b|\bvideo\s+decoder\b",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            private static readonly DateTime Epoch = new DateTime(1970,1,1,0,0,0,DateTimeKind.Utc);

            private static int Number(string text,string key)
            {
                int result;
                return Int32.TryParse(Regex.Match(text,@"(?m)^"+key+@"\s*(\d+)").Groups[1].Value,out result) ? result : 0;
            }

            internal Sample Update(string text,List<string> entries)
            {
                int now = Number(text,"now=");
                var cpu = Regex.Match(text,@"(?m)^cpu +((?:\d+ +){7}\d+)");
                int total = Number(text,"MemTotal:")/1024;
                if (now <= 0 || !cpu.Success || total == 0) return null;
                long[] values = Array.ConvertAll(cpu.Groups[1].Value.Split(new[]{' '},StringSplitOptions.RemoveEmptyEntries),Int64.Parse);
                long sum = 0;
                foreach (long v in values) sum += v;
                long waiting = values[3]+values[4]; // idle + iowait
                bool continuous = previous > 0 && now >= previous && now-previous <= 25;
                if (now<previous) { seen.Clear(); lastEvent=0; sample.last=""; }
                sample.cpu = continuous && sum > ticks && waiting >= idle
                    ? (int)Math.Max(0,Math.Round(100.0*(1-(double)(waiting-idle)/(sum-ticks)))) : -1;
                ticks = sum;
                idle = waiting;
                sample.total = total;
                sample.available = Number(text,"MemAvailable:")/1024;
                int cores = Number(text,"cores=");
                double load;
                Double.TryParse(Regex.Match(text,@"(?m)^load=([\d.]+)").Groups[1].Value,
                    NumberStyles.Float,CultureInfo.InvariantCulture,out load);
                // A utilization + runnable/load heuristic, not a PSI measurement.
                hot = sample.cpu >= 85 && cores > 0 && load >= cores ? hot+1 : 0;
                if (hot==2) Record(entries,now,"持续高负载","load="+load.ToString("F2",CultureInfo.InvariantCulture)+" vCPU="+cores);
                if (sample.busy && hot==0 && sample.cpu>=0) Record(entries,now,"负载回落","");
                sample.busy = hot>=2;
                previous = now;
                foreach (string key in new List<string>(seen.Keys)) if (seen[key]<now-60) seen.Remove(key);
                foreach (string line in text.Split('\n')) {
                    Match m = Event.Match(line.TrimEnd('\r'));
                    if (!m.Success) continue;
                    long when = Int64.Parse(m.Groups[1].Value);
                    if (when<now-60 || when>now+5) continue;
                    string body = m.Groups[5].Value;
                    bool anr = m.Groups[4].Value=="am_anr";
                    if (anr && !App.IsMatch(body)) continue;
                    if (!anr && (!Decoder.IsMatch(body) || m.Groups[3].Value!="E")) continue;
                    // Keep only package names or a fixed codec tag. Never store logcat bodies.
                    string detail = anr ? App.Match(body).Groups[1].Value : m.Groups[4].Value;
                    string token = line.Substring(0,line.Length-body.Length).Trim()+detail;
                    if (seen.ContainsKey(token)) continue;
                    seen[token]=when;
                    if (anr) sample.anrs++; else sample.decoderErrors++;
                    Record(entries,when,anr ? "应用无响应" : "视频解码错误",detail);
                }
                return sample;
            }

            private void Record(List<string> entries,long when,string label,string detail)
            {
                var time = Epoch.AddSeconds(when).ToLocalTime();
                if (when>=lastEvent) {
                    lastEvent=when;
                    sample.last = time.ToString("HH:mm:ss")+"  "+label;
                }
                entries.Add(time.ToString("yyyy-MM-dd HH:mm:ss zzz")+"  "+label+"  "+detail+
                    "  sample_cpu="+(sample.cpu<0 ? "n/a" : sample.cpu+"%")+" available_mib="+sample.available);
            }
        }
    }
}
