using System;
using DerrickBatteryDesk;

static class BatteryInfoTests {
    static bool NoDevice(BatteryInfo info) {
        return !info.DesignWh.HasValue && !info.HealthPercent.HasValue &&
               !info.Cycles.HasValue && !info.VoltageV.HasValue;
    }
    public static void Run(Action<bool,string> check) {
        DateTime now=new DateTime(2026,1,1,0,0,0,DateTimeKind.Utc);
        byte[] bytes=new byte[36];
        bytes[3]=0x80;
        BitConverter.GetBytes(100000u).CopyTo(bytes,12);
        BitConverter.GetBytes(95000u).CopyTo(bytes,16);
        BitConverter.GetBytes(48u).CopyTo(bytes,32);
        var sample=BatteryDevice.DeviceSample.FromInformation(bytes);
        sample.Utc=now; sample.Ac=true; sample.RemainingMWh=50000; sample.VoltageMv=15625;
        var state=new BatteryState { Present=1, Ac=1, Charging=1, Maximum=95000, Remaining=50000, Rate=30000 };
        var meter=new PowerMeter();
        var r=meter.Add(state,0);
        var result=BatteryInfo.FromSample(r,sample,now);
        check(result.DesignWh==100 && result.HealthPercent==95 && result.Cycles==48 && result.VoltageV==15.625,
              "Device sample decodes design capacity, full capacity, cycle count and voltage in native units");
        check(result.HoursToFull==1.5,"Charge projection uses unfilled Wh and battery charging watts");
        var aggregate=BatteryInfo.Snapshot(r,false);
        check(NoDevice(aggregate) && aggregate.HoursToFull==1.5,"Aggregate charge estimate does not require device metadata");
        check(NoDevice(BatteryInfo.FromSample(r,sample,now.AddSeconds(21))) &&
              NoDevice(BatteryInfo.FromSample(r,sample,now.AddSeconds(-1))),"Stale device samples and clock reversals hide health data");
        var changed=sample; changed.FullMWh++;
        check(NoDevice(BatteryInfo.FromSample(r,changed,now)),"Different full capacity rejects cached pack information");
        changed=sample; changed.RemainingMWh--;
        check(NoDevice(BatteryInfo.FromSample(r,changed,now)),"Different remaining energy rejects cached pack information");
        changed=sample; changed.Ac=false;
        check(NoDevice(BatteryInfo.FromSample(r,changed,now)),"AC transitions cannot mix unrelated readings");
        changed=sample; changed.Cycles=0; changed.DesignMWh=0; changed.VoltageMv=null;
        check(NoDevice(BatteryInfo.FromSample(r,changed,now)),"Zero or absent telemetry does not masquerade as a healthy new pack");
        changed.DesignMWh=changed.Cycles=uint.MaxValue; changed.VoltageMv=uint.MaxValue;
        check(NoDevice(BatteryInfo.FromSample(r,changed,now)),"Unknown telemetry sentinels remain unavailable");
        changed=sample; changed.DesignMWh=94000;
        check(BatteryInfo.FromSample(r,changed,now).HealthPercent>100,"Health keeps a genuine above-design capacity ratio");
        bytes[3]=0xc0;
        bool relative=false;
        try { BatteryDevice.DeviceSample.FromInformation(bytes); } catch(InvalidOperationException) { relative=true; }
        check(relative,"Relative capacity cannot be reported as Wh");
        state.Discharging=1;
        check(!BatteryInfo.Snapshot(meter.Add(state,1),false).HoursToFull.HasValue,"Ambiguous charge flags hide estimate");
        state.Discharging=0; state.Rate=0x80000000;
        check(!BatteryInfo.Snapshot(meter.Add(state,2),false).HoursToFull.HasValue,"Unknown power hides charge estimate");
        state.Rate=30000; state.Remaining=state.Maximum;
        check(!BatteryInfo.Snapshot(meter.Add(state,3),false).HoursToFull.HasValue,"Full battery hides charge estimate");
        r.Ac=false;
        check(!BatteryInfo.Snapshot(r,false).HoursToFull.HasValue,"DC rejects stale charging values");
        r.Ac=true; r.Valid=false;
        check(!BatteryInfo.FromSample(r,sample,now).HoursToFull.HasValue &&
              NoDevice(BatteryInfo.FromSample(r,sample,now)) && NoDevice(BatteryInfo.Snapshot(null,true)),
              "Missing and invalid readings clear charge and health values");
    }
}
