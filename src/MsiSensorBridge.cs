using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace DerrickBatteryDesk {
    public sealed class SensorSnapshot {
        public int Version=1;
        public string TimestampUtc;
        public bool Valid;
        public double DischargeWatts;
        public int VoltageMillivolt, CurrentMilliamp;
        public uint RemainingMilliwattHours, FullMilliwattHours;
        public string Error;
    }

    // Reads the protected helper output only. This process never opens EC/WMI
    // interfaces, starts commands, changes permissions, or writes sensor files.
    public static class MsiSensorBridge {
        const int MaximumFileBytes=16384;
        static readonly Lazy<bool> supportedHardware=new Lazy<bool>(ReadSupportedHardware);
        internal static bool IsSupportedHardware { get { return supportedHardware.Value; } }
        static readonly object gate=new object();
        static string lastNote;
        static DateTime? lastTimestamp;
        public static string LastNote { get { lock(gate) return lastNote; } }
        public static DateTime? LastTimestampUtc { get { lock(gate) return lastTimestamp; } }
        public static string SnapshotPath { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),"DerrickBatteryDeskSensor","sensor.json"); } }

        internal static bool MatchesHardware(string manufacturer,string product,string board,string bios) {
            return Same(manufacturer,"Micro-Star International Co., Ltd.") && Same(product,"Raider 16 Max HX B2WJ") && Same(board,"MS-2651") && Same(bios,"E2651IMS.113");
        }
        static bool Same(string value,string expected) { return string.Equals((value??"").Trim(),expected,StringComparison.OrdinalIgnoreCase); }
        static bool ReadSupportedHardware() {
            try {
                using(var key=Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS")) {
                    return key!=null && MatchesHardware(Convert.ToString(key.GetValue("SystemManufacturer")),Convert.ToString(key.GetValue("SystemProductName")),Convert.ToString(key.GetValue("BaseBoardProduct")),Convert.ToString(key.GetValue("BIOSVersion")));
                }
            } catch { return false; }
        }
        static bool NeedsSnapshot(BatteryState s) {
            return s.Present!=0 && s.Ac==0 && s.Discharging!=0 && s.Charging==0 &&
                (s.Rate==0x80000000 || s.Rate==0 || s.Rate==uint.MaxValue);
        }
        static bool Timestamp(string value,out DateTime utc) {
            utc=default(DateTime);
            if(string.IsNullOrEmpty(value) || value.Length<20 || value.Length>40 || value[10]!='T') return false;
            // Require an explicit zone so a malformed local time is never assumed UTC.
            bool zone=value.EndsWith("Z",StringComparison.Ordinal) ||
                (value.Length>=6 && (value[value.Length-6]=='+' || value[value.Length-6]=='-') && value[value.Length-3]==':');
            DateTimeOffset parsed;
            if(!zone || !DateTimeOffset.TryParse(value,CultureInfo.InvariantCulture,DateTimeStyles.None,out parsed)) return false;
            utc=parsed.UtcDateTime; return true;
        }
        static bool Validate(SensorSnapshot snapshot,BatteryState native,DateTime now,out uint rate,out DateTime stamp,out string reason) {
            rate=0x80000000; stamp=default(DateTime); reason="MSI 传感器快照验证失败";
            if(!NeedsSnapshot(native)) { reason="当前电源状态无需传感器补充"; return false; }
            if(snapshot==null || snapshot.Version!=1 || !snapshot.Valid || !string.IsNullOrEmpty(snapshot.Error)) { reason="MSI 传感器未提供有效快照"; return false; }
            if(!Timestamp(snapshot.TimestampUtc,out stamp)) { reason="MSI 传感器时间戳无效"; return false; }
            double age=(now.ToUniversalTime()-stamp).TotalSeconds;
            if(age>35 || age< -2) { reason="MSI 传感器快照已过期或时间异常"; return false; }
            if(native.Maximum==0 || native.Maximum>=2000000 || native.Remaining>native.Maximum ||
                snapshot.FullMilliwattHours!=native.Maximum || snapshot.RemainingMilliwattHours>snapshot.FullMilliwattHours ||
                Math.Abs((long)snapshot.RemainingMilliwattHours-native.Remaining)>1000) {
                reason="MSI 传感器与当前电池容量不匹配"; return false;
            }
            if(snapshot.CurrentMilliamp>=0 || snapshot.CurrentMilliamp< -32768 || snapshot.VoltageMillivolt<4000 || snapshot.VoltageMillivolt>30000 ||
                double.IsNaN(snapshot.DischargeWatts) || double.IsInfinity(snapshot.DischargeWatts) || snapshot.DischargeWatts<.1 || snapshot.DischargeWatts>300) {
                reason="MSI 电流、电压或功率超出有效范围"; return false;
            }
            double calculated=-(double)snapshot.CurrentMilliamp*snapshot.VoltageMillivolt/1000000;
            if(Math.Abs(calculated-snapshot.DischargeWatts)>.010000001) { reason="MSI 快照功率与电流、电压不一致"; return false; }
            rate=unchecked((uint)-(int)Math.Round(snapshot.DischargeWatts*1000));
            reason="MSI EC 电流 × 电压 · 已验证的只读传感器快照";
            return true;
        }
        public static bool TryValidate(SensorSnapshot snapshot,BatteryState native,DateTime now,out uint rate) {
            DateTime stamp; string reason; return Validate(snapshot,native,now,out rate,out stamp,out reason);
        }
        public static bool TryApply(ref BatteryState state) {
            lock(gate) {
                lastTimestamp=null;
                if(!NeedsSnapshot(state)) { lastNote="系统速率有效或当前未放电；无需 MSI 补充读数"; return false; }
                if(!supportedHardware.Value) { lastNote="机型或 BIOS 与已验证 MSI 读取方案不匹配"; return false; }
                try {
                    byte[] data=new byte[MaximumFileBytes]; int length=0;
                    using(var input=new FileStream(SnapshotPath,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete)) {
                        if(input.Length<=0 || input.Length>=MaximumFileBytes) { lastNote="MSI 传感器快照大小无效"; return false; }
                        int n; while(length<data.Length && (n=input.Read(data,length,data.Length-length))>0) length+=n;
                    }
                    if(length==0 || length>=MaximumFileBytes) { lastNote="MSI 传感器快照大小无效"; return false; }
                    string json=new UTF8Encoding(false,true).GetString(data,0,length).TrimStart('\uFEFF');
                    var serializer=new JavaScriptSerializer { MaxJsonLength=MaximumFileBytes,RecursionLimit=16 };
                    var snapshot=serializer.Deserialize<SensorSnapshot>(json);
                    uint rate; DateTime stamp; string reason;
                    if(!Validate(snapshot,state,DateTime.UtcNow,out rate,out stamp,out reason)) { lastNote=reason; return false; }
                    state.Rate=rate; lastTimestamp=stamp; lastNote=reason; return true;
                } catch(FileNotFoundException) { lastNote="等待 MSI 只读传感器提供快照"; }
                catch(DirectoryNotFoundException) { lastNote="等待 MSI 只读传感器提供快照"; }
                catch(Exception ex) { lastNote="MSI 传感器快照暂不可用 · "+ex.GetType().Name; }
                return false;
            }
        }
    }
}
