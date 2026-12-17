using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace DerrickBatteryDesk {
    public sealed class AppActivity {
        public int Pid; public long Start; public string Name; public double Cpu; public bool Closable;
        public string Recommendation {
            get {
                if(double.IsNaN(Cpu)) return Ui.T("等待采样","Sampling…");
                if(Cpu>=1) return Ui.T("优先检查","Check first");
                if(Cpu>=0.1) return Ui.T("不用可关闭","Close if idle");
                return Ui.T("活动较低","Low usage");
            }
        }
    }
    public sealed class ProcessSampler {
        sealed class Snapshot { public double Cpu; public long Start; }
        Dictionary<int, Snapshot> previous = new Dictionary<int, Snapshot>();
        double lastTime;
        public void Reset() { previous.Clear(); lastTime = 0; }
        static readonly string[] Protected = { "explorer", "dwm", "sihost", "ctfmon", "taskhostw", "runtimebroker", "applicationframehost", "searchhost", "startmenuexperiencehost", "shellexperiencehost", "securityhealthsystray", "msmpeng", "msmpsvc", "nissrv", "smartscreen", "system", "registry", "winlogon", "csrss", "lsass", "services", "svchost", "fontdrvhost", "audiodg", "conhost", "openconsole", "derrickbatterydesk" };
        public static bool IsProtected(string name) { return Protected.Contains(name.ToLowerInvariant()) || name.Equals("TextInputHost", StringComparison.OrdinalIgnoreCase) || name.Equals("codex-computer-use", StringComparison.OrdinalIgnoreCase); }
        public List<AppActivity> Sample(double seconds) {
            var next = new Dictionary<int, Snapshot>(); var result = new List<AppActivity>();
            int session, ownPid; using (var own=Process.GetCurrentProcess()) { session=own.SessionId; ownPid=own.Id; }
            foreach (Process p in Process.GetProcesses()) {
                using (p) { try {
                    if (p.Id == ownPid || p.SessionId != session || IsProtected(p.ProcessName)) continue;
                    long start = p.StartTime.ToUniversalTime().Ticks; double cpu = p.TotalProcessorTime.TotalSeconds;
                    next[p.Id] = new Snapshot { Start = start, Cpu = cpu };
                    Snapshot old; double percent = double.NaN;
                    if (previous.TryGetValue(p.Id, out old) && old.Start == start && seconds > lastTime)
                        percent = Math.Max(0, (cpu - old.Cpu) / (seconds - lastTime) / Environment.ProcessorCount * 100);
                    bool window = p.MainWindowHandle != IntPtr.Zero;
                    result.Add(new AppActivity { Pid = p.Id, Start = start, Name = p.ProcessName, Cpu = percent, Closable = window });
                } catch (InvalidOperationException) {} catch (System.ComponentModel.Win32Exception) {} catch (NotSupportedException) {} }
            }
            previous = next; lastTime = seconds;
            return result.GroupBy(a => a.Name, StringComparer.OrdinalIgnoreCase).Select(g => {
                var main = g.FirstOrDefault(a=>a.Closable) ?? g.First();
                return new AppActivity { Pid=main.Pid, Start=main.Start, Name=main.Name, Closable=main.Closable,
                    Cpu=g.All(a=>double.IsNaN(a.Cpu)) ? double.NaN : g.Where(a=>!double.IsNaN(a.Cpu)).Sum(a=>a.Cpu) };
            }).Where(a=>a.Closable || a.Cpu>=0.05).OrderByDescending(a=>a.Cpu).Take(30).ToList();
        }
        public static bool RequestClose(AppActivity app) {
            if (!app.Closable || IsProtected(app.Name)) return false;
            try { using (var p = Process.GetProcessById(app.Pid)) {
                if (p.StartTime.ToUniversalTime().Ticks != app.Start || p.ProcessName != app.Name || p.SessionId != Process.GetCurrentProcess().SessionId) return false;
                return p.CloseMainWindow();
            }} catch { return false; }
        }
        public static bool IsAlive(AppActivity app) {
            try { using (var p = Process.GetProcessById(app.Pid)) return p.StartTime.ToUniversalTime().Ticks == app.Start; } catch { return false; }
        }
    }
}
