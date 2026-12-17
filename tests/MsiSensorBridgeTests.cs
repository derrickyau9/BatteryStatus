using System;
using DerrickBatteryDesk;

static class MsiSensorBridgeTests {
    static readonly DateTime Now=new DateTime(2026,10,9,20,0,0,DateTimeKind.Utc);
    static BatteryState Native() { return new BatteryState { Present=1,Discharging=1,Maximum=90994,Remaining=66517,Rate=0x80000000 }; }
    static SensorSnapshot Snapshot() { return new SensorSnapshot { Version=1,Valid=true,TimestampUtc=Now.ToString("O"),DischargeWatts=41.420655,CurrentMilliamp=-2655,VoltageMillivolt=15601,RemainingMilliwattHours=66517,FullMilliwattHours=90994 }; }
    public static void Run(Action<bool,string> check) {
        uint rate; var s=Snapshot(); var native=Native();
        check(MsiSensorBridge.TryValidate(s,native,Now,out rate) && unchecked((int)rate)==-41421,"MSI live F5A1 current fixture yields 41.421 W sensor rate");
        s.CurrentMilliamp=-2204; s.VoltageMillivolt=15639; s.DischargeWatts=34.468356;
        check(MsiSensorBridge.TryValidate(s,native,Now,out rate) && unchecked((int)rate)==-34468,"MSI live F764 current fixture yields 34.468 W sensor rate");
        s.CurrentMilliamp=-2319; s.VoltageMillivolt=15569; s.DischargeWatts=36.104511;
        check(MsiSensorBridge.TryValidate(s,native,Now,out rate) && unchecked((int)rate)==-36105,"MSI live F6F1 current fixture yields 36.105 W sensor rate");
        s=Snapshot();
        check(MsiSensorBridge.TryValidate(s,native,Now.AddSeconds(35),out rate) && !MsiSensorBridge.TryValidate(s,native,Now.AddSeconds(35.001),out rate),"MSI snapshot expiry is bounded to 35 seconds");
        check(MsiSensorBridge.TryValidate(s,native,Now.AddSeconds(-2),out rate) && !MsiSensorBridge.TryValidate(s,native,Now.AddSeconds(-2.001),out rate),"MSI snapshot rejects future timestamp beyond two seconds");
        native.Ac=1; check(!MsiSensorBridge.TryValidate(s,native,Now,out rate),"MSI bridge never applies discharge power on AC");
        native=Native(); native.Charging=1; check(!MsiSensorBridge.TryValidate(s,native,Now,out rate),"MSI bridge rejects contradictory charging state");
        native=Native(); native.Discharging=0; check(!MsiSensorBridge.TryValidate(s,native,Now,out rate),"MSI bridge requires native discharging flag");
        native=Native(); native.Present=0; check(!MsiSensorBridge.TryValidate(s,native,Now,out rate),"MSI bridge requires a present battery");
        native=Native(); native.Rate=unchecked((uint)-20000); check(!MsiSensorBridge.TryValidate(s,native,Now,out rate),"MSI bridge preserves valid native power rate");
        native=Native(); native.Rate=0; check(MsiSensorBridge.TryValidate(s,native,Now,out rate),"MSI bridge can fill missing zero native rate while discharging");
        native=Native(); native.Rate=uint.MaxValue; check(MsiSensorBridge.TryValidate(s,native,Now,out rate),"MSI bridge can fill unknown minus-one native rate");
        native=Native(); s.DischargeWatts+=.02; check(!MsiSensorBridge.TryValidate(s,native,Now,out rate),"MSI snapshot inconsistent watts cannot replace native rate");
        s=Snapshot(); s.FullMilliwattHours++; check(!MsiSensorBridge.TryValidate(s,native,Now,out rate),"MSI snapshot full capacity must match this battery exactly");
        s=Snapshot(); s.RemainingMilliwattHours+=1001; check(!MsiSensorBridge.TryValidate(s,native,Now,out rate),"MSI snapshot differing remaining capacity rejected");
        s=Snapshot(); s.RemainingMilliwattHours+=1000; check(MsiSensorBridge.TryValidate(s,native,Now,out rate),"MSI snapshot allows bounded capacity reporting delay");
        s=Snapshot(); s.Valid=false; check(!MsiSensorBridge.TryValidate(s,native,Now,out rate),"MSI helper invalid snapshot cannot produce watts");
        s=Snapshot(); s.Version=2; check(!MsiSensorBridge.TryValidate(s,native,Now,out rate),"MSI bridge rejects unsupported snapshot schema");
        s=Snapshot(); s.Error="EC read failed"; check(!MsiSensorBridge.TryValidate(s,native,Now,out rate),"MSI helper error cannot be mistaken for valid measurement");
        s=Snapshot(); s.TimestampUtc="2026-10-09T20:00:00"; check(!MsiSensorBridge.TryValidate(s,native,Now,out rate),"MSI timestamp requires explicit timezone");
        s=Snapshot(); s.TimestampUtc="2026-10-09T13:00:00-07:00"; check(MsiSensorBridge.TryValidate(s,native,Now,out rate),"MSI ISO timestamp offset resolves to correct UTC instant");
        s=Snapshot(); s.CurrentMilliamp=2655; check(!MsiSensorBridge.TryValidate(s,native,Now,out rate),"MSI bridge rejects positive charging current");
        s=Snapshot(); s.VoltageMillivolt=0; check(!MsiSensorBridge.TryValidate(s,native,Now,out rate),"MSI bridge rejects unavailable voltage");
        s=Snapshot(); s.DischargeWatts=double.NaN; check(!MsiSensorBridge.TryValidate(s,native,Now,out rate),"MSI bridge rejects nonfinite watts");
        s=Snapshot(); s.CurrentMilliamp=-30000; s.DischargeWatts=468.03; check(!MsiSensorBridge.TryValidate(s,native,Now,out rate),"MSI bridge rejects implausible power above 300 W");
        check(MsiSensorBridge.MatchesHardware("Micro-Star International Co., Ltd.","Raider 16 Max HX B2WJ","MS-2651","E2651IMS.113"),"MSI bridge recognizes validated model and BIOS");
        check(!MsiSensorBridge.MatchesHardware("Micro-Star International Co., Ltd.","Raider 16 Max HX B2WJ","MS-2651","E2651IMS.114") && !MsiSensorBridge.MatchesHardware("LENOVO","ThinkPad P1 Gen 6","21FV","N3Z"),"MSI bridge refuses different BIOS or migrated ThinkPad hardware");
    }
}
