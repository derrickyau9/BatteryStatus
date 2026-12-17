using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Web.Script.Serialization;

namespace DerrickBatteryDesk {
    // On-demand raw diagnostics plus one small local status snapshot per minute.
    public static class Diagnostics {
        static readonly JavaScriptSerializer json = new JavaScriptSerializer();
        public static string StatusFile { get { return Path.Combine(Settings.Folder,"status.json"); } }
        static void Write(string path, object data) {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
            string temp=path+".tmp";
            File.WriteAllText(temp,json.Serialize(data));
            if(File.Exists(path)) File.Replace(temp,path,null); else File.Move(temp,path);
        }
        static object Raw(BatteryState s,uint? originalRate=null) {
            return new { Ac=s.Ac,Present=s.Present,Charging=s.Charging,Discharging=s.Discharging,
                Remaining_mWh=s.Remaining,Full_mWh=s.Maximum,Rate_mW=unchecked((int)(originalRate??s.Rate)) };
        }
        internal static void SaveStatus(BatteryState raw,PowerReading reading,int samples,bool displayOff,bool suspended,string error,EnergyTrip trip,SelfUsage.Sample usage) {
            var pack=BatteryInfo.Snapshot(reading,true);
            Write(StatusFile,new { Version=typeof(Diagnostics).Assembly.GetName().Version.ToString(3),TimestampUtc=DateTime.UtcNow.ToString("O"),Samples=samples,
                DisplayOff=displayOff,Suspended=suspended,Raw=Raw(raw,PowerNative.LastReadingUsedMsi?(uint?)PowerNative.LastUncorrectedRate:null),Reading=reading,
                BatteryQueryNote=BatteryDevice.LastError,AuxiliaryError=error,SelfUsage=usage,
                Pack=new { pack.DesignWh,pack.HealthPercent,pack.Cycles,pack.VoltageV,pack.HoursToFull },
                Forecast=trip.Active ? new { Target=trip.Target.ToString("s"),trip.ShortWatts,trip.LongWatts,
                    trip.ForecastPercent,trip.PlanPercent,trip.DeltaPercent,trip.HoursToReserve,trip.ReservePercent } : null,
                MsiSensorUsed=PowerNative.LastReadingUsedMsi,MsiSensorNote=MsiSensorBridge.LastNote,
                MsiSensorTimestampUtc=MsiSensorBridge.LastTimestampUtc });
        }
        public static int Diagnose() {
            try {
                BatteryState direct,aggregate=default(BatteryState); bool systemOk=false; string systemError=null;
                try { aggregate=PowerNative.ReadSystem(); systemOk=true; }
                catch(Exception ex) { systemError=ex.Message; }
                bool ok=BatteryDevice.TryRead(out direct);
                BatteryState effective=ok?direct:aggregate;
                bool msiAvailable=MsiSensorBridge.TryApply(ref effective);
                Write(Path.Combine(Settings.Folder,"diagnostic.json"),new {
                    Version=typeof(Diagnostics).Assembly.GetName().Version.ToString(3),TimestampUtc=DateTime.UtcNow.ToString("O"),SystemAvailable=systemOk,
                    System=systemOk?Raw(aggregate):null,SystemError=systemError,
                    DirectAvailable=ok,Direct=ok?Raw(direct):null,QueryNote=BatteryDevice.LastError,
                    Voltage_mV=BatteryDevice.LastVoltageMv,DeviceIdHash=BatteryDevice.Identity,
                    MsiSensorAvailable=msiAvailable,MsiSensorNote=MsiSensorBridge.LastNote,
                    RecoveredRate_mW=msiAvailable?(int?)unchecked((int)effective.Rate):null,
                    LiveStatusFile=StatusFile });
                return systemOk || ok ? 0 : 1;
            } catch(Exception ex) {
                Write(Path.Combine(Settings.Folder,"diagnostic.json"),new {Error=ex.Message}); return 1;
            } finally { BatteryDevice.Reset(); }
        }
        public static int Monitor(int seconds,string path) {
            try {
                var meter=new PowerMeter(); var watch=Stopwatch.StartNew();
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
                using(var output=new StreamWriter(path,false)) {
                    int intervals=(seconds+14)/15;
                    for(int i=0;i<=intervals;i++) {
                        double target=Math.Min(i*15,seconds),wait=target-watch.Elapsed.TotalSeconds;
                        if(wait>0) Thread.Sleep((int)(wait*1000)+1);
                        var query=Stopwatch.StartNew(); var s=PowerNative.ReadLive(); query.Stop();
                        var r=meter.Add(s,watch.Elapsed.TotalSeconds);
                        if(PowerNative.LastReadingUsedMsi && r.Watts.HasValue) r.Source="MSI 电池电流 × 电压 · 每 15 秒更新";
                        output.WriteLine(json.Serialize(new {TimestampUtc=DateTime.UtcNow.ToString("O"),Seconds=watch.Elapsed.TotalSeconds,
                            QueryMilliseconds=query.Elapsed.TotalMilliseconds,
                            Raw=Raw(s,PowerNative.LastReadingUsedMsi?(uint?)PowerNative.LastUncorrectedRate:null),
                            MsiSensorUsed=PowerNative.LastReadingUsedMsi,Reading=r})); output.Flush();
                    }
                }
                return 0;
            } catch { return 1; } finally { BatteryDevice.Reset(); }
        }
    }
}
