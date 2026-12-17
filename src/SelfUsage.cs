using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace DerrickBatteryDesk {
    internal static class EnergyMeter {
        // Only use one unambiguous package. Mixing counters from different
        // sockets would undercount total power and distort the CPU share.
        internal static string Select(string[] names,string domain) {
            const string prefix="RAPL_Package";
            string suffix="_"+domain;
            string selected=null;
            foreach(string name in names) {
                if(!name.StartsWith(prefix,StringComparison.OrdinalIgnoreCase) ||
                   !name.EndsWith(suffix,StringComparison.OrdinalIgnoreCase)) continue;
                int length=name.Length-prefix.Length-suffix.Length;
                int socket;
                if(length<1 || !int.TryParse(name.Substring(prefix.Length,length),out socket) || socket<0) continue;
                if(selected!=null) return null;
                selected=name;
            }
            return selected;
        }
        internal static PerformanceCounter Open(string domain) {
            var category=new PerformanceCounterCategory("Energy Meter");
            string instance=Select(category.GetInstanceNames(),domain);
            if(instance==null) throw new InvalidOperationException("No unique CPU energy counter");
            return new PerformanceCounter(category.CategoryName,"Power",instance,true);
        }
    }

    // Take just two snapshots per window, on the existing battery timer. PP0 is
    // shared core power. Busy time apportions it approximately, not by process energy.
    internal sealed class SelfUsage : IDisposable {
        [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out long idle,out long kernel,out long user);
        [DllImport("kernel32.dll")] static extern bool GetProcessTimes(IntPtr h,out long start,out long end,out long kernel,out long user);
        [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();

        internal sealed class Sample {
            public double Seconds, CpuPercent, WorkingSetMiB;
            public double? EstimatedCpuWatts;
        }
        internal Sample Latest { get; private set; }
        PerformanceCounter cores;
        bool primed;
        double previousTime=-1, retryAt;
        long previousCpu,previousTotal,previousIdle;

        internal static Sample Calculate(double seconds,long cpu,long total,long idle,double? coreWatts,long bytes) {
            if(seconds<1 || seconds>95 || total<=0 || idle<0 || idle>total || cpu<0 || cpu>total) return null;
            var sample=new Sample {Seconds=seconds,CpuPercent=100.0*cpu/total,WorkingSetMiB=bytes/1048576.0};
            long busy=total-idle;
            if(cpu>0 && cpu<=busy && coreWatts.HasValue && coreWatts>0 && coreWatts<500)
                sample.EstimatedCpuWatts=coreWatts.Value*cpu/busy;
            return sample;
        }
        double? ReadCores(double now) {
            if(now<retryAt) return null;
            try {
                if(cores==null) cores=EnergyMeter.Open("PP0");
                double watts=cores.NextValue()/1000.0;
                if(primed) return watts;
                primed=true;
            } catch(Exception) {
                if(cores!=null) cores.Dispose();
                cores=null; primed=false; retryAt=now+600;
            }
            return null;
        }
        internal void Observe(double now) {
            if(previousTime>=0 && now>=previousTime && now-previousTime<59.5) return;
            double? watts=ReadCores(now);
            long idle,kernel,user,start,end,k,u;
            if(!GetSystemTimes(out idle,out kernel,out user) ||
               !GetProcessTimes(GetCurrentProcess(),out start,out end,out k,out u)) {
                Reset(); return;
            }
            if(previousTime>=0) {
                long bytes;
                using(var app=Process.GetCurrentProcess()) bytes=app.WorkingSet64;
                Latest=Calculate(now-previousTime,k+u-previousCpu,kernel+user-previousTotal,
                    idle-previousIdle,watts,bytes);
            }
            previousTime=now; previousCpu=k+u; previousIdle=idle; previousTotal=kernel+user;
        }
        internal void Reset() { previousTime=-1; Latest=null; primed=false; }
        public void Dispose() { if(cores!=null) cores.Dispose(); cores=null; }
    }
}
