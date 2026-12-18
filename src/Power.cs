using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace DerrickBatteryDesk {
    [StructLayout(LayoutKind.Sequential)]
    public struct BatteryState {
        public byte Ac, Present, Charging, Discharging, Spare0, Spare1, Spare2, Tag;
        public uint Maximum, Remaining, Rate, EstimatedSeconds, Alert1, Alert2;
    }
    public static class PowerNative {
        public static bool LastReadingUsedMsi { get; private set; }
        public static uint LastUncorrectedRate { get; private set; }
        [DllImport("powrprof.dll")] static extern uint CallNtPowerInformation(int level, IntPtr input, uint inputSize, out BatteryState output, uint outputSize);
        public static BatteryState ReadSystem() {
            BatteryState s;
            if (CallNtPowerInformation(5, IntPtr.Zero, 0, out s, (uint)Marshal.SizeOf(typeof(BatteryState))) != 0) throw new InvalidOperationException("电池传感器暂不可用");
            return s;
        }
        internal static bool PreferDevice(BatteryState s) {
            // TryRead validates a single, absolute-capacity battery. On AC a missing
            // rate doesn't invalidate its direction. The Windows aggregate can lag
            // and report both flags during a brief 0 mW charging interval.
            if(s.Ac!=0) return true;
            int rate=unchecked((int)s.Rate);
            return s.Discharging!=0 && rate < -100 && rate > -500000;
        }
        public static BatteryState ReadLive() {
            BatteryState s;
            if(BatteryDevice.TryRead(out s) && PreferDevice(s)) {
                int rate=unchecked((int)s.Rate);
                if(s.Ac!=0 && s.Discharging!=0 && s.Charging==0 && (rate>=-1 || rate<=-500000)) {
                    // Only borrow a rate when both sources agree on direction and AC.
                    try {
                        var aggregate=ReadSystem();
                        int fallback=unchecked((int)aggregate.Rate);
                        if(aggregate.Ac!=0 && aggregate.Present!=0 && aggregate.Discharging!=0 &&
                           aggregate.Maximum==s.Maximum && aggregate.Remaining==s.Remaining &&
                           aggregate.Charging==0 && fallback < -1 && fallback > -500000)
                            s.Rate=aggregate.Rate;
                    } catch(InvalidOperationException) { }
                }
                LastReadingUsedMsi=false; LastUncorrectedRate=s.Rate;
                return s;
            }
            return Read();
        }
        public static BatteryState Read() {
            LastReadingUsedMsi=false;
            BatteryState s;
            try { s=ReadSystem(); }
            catch { if(!BatteryDevice.TryRead(out s)) throw; }
            BatteryState fresh;
            bool invalid=s.Present==0 || s.Maximum==0 || s.Maximum>=2000000 || s.Remaining>s.Maximum;
            if((invalid || (s.Ac==0 && (s.Rate==0x80000000 || s.Rate==0 || s.Rate==uint.MaxValue))) && BatteryDevice.TryRead(out fresh)) s=fresh;
            LastUncorrectedRate=s.Rate;
            LastReadingUsedMsi=MsiSensorBridge.TryApply(ref s);
            return s;
        }
    }
    public enum PowerReadingKind { NoData, ExternalPower, Sampling, Sensor, CapacityEstimate, StaleCapacity }
    public sealed class PowerReading {
        public double? Watts, CpuPackageWatts, ChargeWatts, GpuWatts, EstimatedSystemWatts;
        public double? SystemBaselineWatts, ComponentWatts;
        public bool ProvisionalSystemEstimate;
        public double? AssistWatts, RecentDrainWatts;
        public double PeakAssistWatts, NetDropWh;
        public string BatteryFlow, GpuState;
        public double RemainingWh, FullWh, SpanSeconds, LastChangeAgeSeconds;
        public bool Ac, Valid;
        internal bool Standby;
        internal double? SystemWatts { get { return Valid ? (Ac ? EstimatedSystemWatts : Watts) : null; } }
        // Positive power leaves the battery. A missing rate is not standby.
        internal double? BatteryWatts {
            get {
                if(!Valid) return null;
                if(!Ac) return Watts;
                if(Standby) return 0;
                return AssistWatts ?? -ChargeWatts;
            }
        }
        public bool IsEstimated { get { return Kind==PowerReadingKind.CapacityEstimate; } }
        public int SampleCount;
        public PowerReadingKind Kind;
        public string Source, ResetReason;

        // Keep the public diagnostic fields stable. The controls can switch
        // languages on the last valid reading without polling the sensors again.
        internal bool MsiSource { get; set; }
        internal string EnglishGpuState { get; set; }
        internal string DisplayGpuState { get { return Ui.T(GpuState,EnglishGpuState); } }
        string flowLabel, flowRate, stateZh, stateEn;
        internal void SetFlow(string chinese,string english,string compactZh,string compactEn,double? watts=null) {
            flowRate=watts.HasValue ? " "+watts.Value.ToString("0.0")+" W" : "";
            BatteryFlow=chinese+flowRate;
            flowLabel=english;
            stateZh=compactZh;
            stateEn=compactEn;
        }
        internal string DisplayBatteryFlow { get { return Ui.English && flowLabel!=null ? flowLabel+flowRate : BatteryFlow; } }
        internal string DisplayChargeState { get { return Ui.T(stateZh,stateEn); } }
        internal string DisplaySource {
            get {
                if(!Ui.English) return Source;
                if(MsiSource) return "MSI battery current × voltage · 15 s updates";
                switch(Kind) {
                    case PowerReadingKind.Sensor: return "Battery sensor · 1 s updates";
                    case PowerReadingKind.StaleCapacity:
                        return "Last capacity update "+(int)LastChangeAgeSeconds+" s ago · Waiting for data";
                    case PowerReadingKind.CapacityEstimate:
                        return (SpanSeconds<120 ? "Preliminary estimate" : "Capacity estimate")+" · "+
                            (SpanSeconds/60).ToString("0.0")+" min average";
                    case PowerReadingKind.Sampling:
                        return SpanSeconds<60 ? "Estimating from capacity · "+(int)SpanSeconds+"/60 s" :
                            "Waiting for a measurable change in battery charge";
                    case PowerReadingKind.ExternalPower: return "Plugged in";
                    default: return "Battery data unavailable";
                }
            }
        }
    }
    public sealed class PowerMeter {
        sealed class Point { public double Time, Energy; }
        readonly Queue<Point> plugged = new Queue<Point>();
        double firstWh, peak, previousTime;
        uint pluggedFull;
        void TrackExternal(BatteryState s,PowerReading r,double seconds) {
            if(plugged.Count==0 || pluggedFull!=s.Maximum || seconds<previousTime || seconds-previousTime>10) {
                plugged.Clear(); peak=0; firstWh=r.RemainingWh; pluggedFull=s.Maximum;
            }
            if(plugged.Count==0 || seconds-previousTime>=0.5) {
                plugged.Enqueue(new Point { Time=seconds, Energy=r.RemainingWh });
                previousTime=seconds;
            }
            while(plugged.Count>1 && seconds-plugged.Peek().Time>61) plugged.Dequeue();
            Point oldest=plugged.Peek();
            double span=seconds-oldest.Time, drop=oldest.Energy-r.RemainingWh;
            if(span>=59 && drop>=.05 && drop*3600/span<500) r.RecentDrainWatts=drop*3600/span;
            r.NetDropWh=firstWh-r.RemainingWh;
            int signed=unchecked((int)s.Rate);
            if(s.Discharging!=0 && s.Charging==0 && signed < -1 && signed > -500000) {
                r.AssistWatts=-signed/1000.0;
                peak=Math.Max(peak,r.AssistWatts.Value);
                r.SetFlow("电池辅助供电","Battery assist","辅助供电","Assisting",r.AssistWatts);
            } else if(r.ChargeWatts.HasValue) r.SetFlow("电池充电","Charging","充电中","Charging",r.ChargeWatts);
            else if(s.Charging!=0 && s.Discharging==0) r.SetFlow("充电功率待更新","Charging · — W","充电中","Charging");
            else if(s.Discharging!=0 && s.Charging==0) r.SetFlow("放电功率待更新","Discharging · — W","放电中","Discharging");
            else if(s.Charging==0 && s.Discharging==0 && signed==0) {
                r.Standby=true; r.SetFlow("电池待机 0 W","Standby 0 W","待机","Standby");
            } else r.SetFlow("电池功率待更新","Battery power unavailable","已接电","Plugged in");
            r.PeakAssistWatts=peak;
        }
        readonly List<Point> points = new List<Point>();
        double lastChangeSeconds;
        uint fullCapacity;
        string resetReason;
        public void Reset() { Reset("采样已重置"); }
        void Reset(string reason) { plugged.Clear(); ResetDischarge(reason); }
        void ResetDischarge(string reason) { points.Clear(); fullCapacity=0; lastChangeSeconds=0; resetReason=reason; }
        public PowerReading Add(BatteryState s, double seconds) {
            var r = new PowerReading { Ac = s.Ac != 0, Valid = s.Present != 0 && s.Maximum > 0 && s.Maximum < 2000000 && s.Remaining <= s.Maximum,
                RemainingWh = s.Remaining / 1000.0, FullWh = s.Maximum / 1000.0, Source = "容量估算采样中", Kind=PowerReadingKind.Sampling };
            if(double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds<0) {
                Reset("采样时间无效"); r.Valid=false; r.Kind=PowerReadingKind.NoData; r.Source=resetReason; r.ResetReason=resetReason; return r;
            }
            if (!r.Valid || r.Ac || s.Charging != 0) {
                if(!r.Valid || !r.Ac) plugged.Clear();
                ResetDischarge(r.Ac ? "电源已接通" : "电池数据无效或正在充电"); r.Kind=r.Ac?PowerReadingKind.ExternalPower:PowerReadingKind.NoData;
                if(r.Ac && r.Valid && s.Charging!=0 && s.Discharging==0 && s.Rate>0 && s.Rate<500000)
                    r.ChargeWatts=s.Rate/1000.0;
                if(r.Ac && r.Valid) TrackExternal(s,r,seconds);
                r.Source = r.Ac ? "外接电源" : "电池数据不可用"; r.ResetReason=resetReason; return r;
            }
            plugged.Clear();
            if (points.Count > 0) {
                var last = points[points.Count - 1];
                double dt = seconds - last.Time, drop = last.Energy - r.RemainingWh;
                if(s.Maximum!=fullCapacity) Reset("满充容量变化，重新采样");
                else if(dt<0) Reset("采样时钟回退");
                else if(dt>90) Reset("采样中断超过 90 秒");
                // Repeated power notifications can arrive milliseconds apart. Do not let
                // those notifications erase history or turn one capacity step into a spike.
                else if(dt>=1) {
                    if(drop < -0.03) Reset("剩余容量回升，重新采样");
                    else if(drop>0 && drop*3600/Math.Max(1,seconds-lastChangeSeconds)>500) Reset("容量跳变超出合理范围");
                }
            }
            if(points.Count==0) {
                lastChangeSeconds=seconds; fullCapacity=s.Maximum;
                points.Add(new Point { Time=seconds,Energy=r.RemainingWh });
            } else if(seconds-points[points.Count-1].Time>=1) {
                if(Math.Abs(points[points.Count-1].Energy-r.RemainingWh)>=0.0005) lastChangeSeconds=seconds;
                points.Add(new Point { Time=seconds,Energy=r.RemainingWh });
            }
            points.RemoveAll(p => seconds - p.Time > 300);
            r.ResetReason=resetReason; r.SampleCount=points.Count;
            r.LastChangeAgeSeconds=Math.Max(0,seconds-lastChangeSeconds);
            r.SpanSeconds=points[points.Count-1].Time-points[0].Time;
            int rate = unchecked((int)s.Rate);
            if (rate < -100 && rate > -500000 && s.Discharging != 0) {
                r.Watts = -rate / 1000.0; r.Kind=PowerReadingKind.Sensor; r.Source = "整机放电 · 电池传感器"; return r;
            }
            if(r.LastChangeAgeSeconds>120) {
                r.Kind=PowerReadingKind.StaleCapacity;
                r.Source="电池容量已 "+((int)r.LastChangeAgeSeconds)+" 秒未更新 · 等待新读数"; return r;
            }
            double dropWh=points[0].Energy-points[points.Count-1].Energy;
            if (r.SpanSeconds < 60 || points.Count < 3 || dropWh < 0.1) {
                r.Source=r.SpanSeconds<60 ? "功耗速率缺失 · 容量估算采样 "+Math.Min(60,(int)r.SpanSeconds)+"/60 秒" : "等待足够电量变化 · 不显示虚假 0 W";
                return r;
            }
            double meanT = points.Average(p => p.Time - seconds), meanE = points.Average(p => p.Energy);
            double denominator = points.Sum(p => Math.Pow(p.Time - seconds - meanT, 2));
            double watts = -3600 * points.Sum(p => (p.Time - seconds - meanT) * (p.Energy - meanE)) / denominator;
            if (!double.IsNaN(watts) && !double.IsInfinity(watts) && watts > 0.1 && watts < 500) {
                r.Watts = watts; r.Kind=PowerReadingKind.CapacityEstimate;
                r.Source = (r.SpanSeconds<120?"初步容量估算 · ":"容量变化估算 · ")+"近 " + (r.SpanSeconds / 60).ToString("0.0") + " 分钟均值";
            } else r.Source = "等待足够电量变化 · 不显示虚假 0 W";
            return r;
        }
    }
    public static class Budget {
        public static double Available(double remaining, double full, double reservePercent) { return Math.Max(0, remaining - full * reservePercent / 100); }
        public static double? Watts(double energy, double hours) { return hours > 0 ? (double?)(energy / hours) : null; }
        public static double? Hours(double energy, double? watts) { return watts.HasValue && watts.Value > 0 ? (double?)(energy / watts.Value) : null; }
        public static string Duration(double? hours) {
            if (!hours.HasValue) return Ui.T("等待采样","Sampling…");
            if (hours.Value>0 && hours.Value*60<1) return Ui.T("不足 1 分钟","< 1 min");
            int minutes = (int)Math.Min(999 * 60, Math.Max(0, hours.Value * 60));
            if(Ui.English) return minutes<60 ? minutes+" min" : (minutes/60)+"h "+(minutes%60)+"m";
            return (minutes / 60) + " 小时 " + (minutes % 60) + " 分";
        }
    }
}
