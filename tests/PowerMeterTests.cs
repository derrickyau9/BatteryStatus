using System;
using DerrickBatteryDesk;

static class PowerMeterTests {
    const uint Unknown=0x80000000;
    static BatteryState State(uint energy,uint rate=Unknown) { return new BatteryState { Present=1,Discharging=1,Maximum=92000,Remaining=energy,Rate=rate }; }
    static bool Near(double? actual,double expected,double tolerance) { return actual.HasValue && Math.Abs(actual.Value-expected)<=tolerance; }
    static void ChargingGaps(Action<bool,string> check) {
        // P16 trace: the battery reported charge only, Windows reported both
        // flags, and the same battery level spanned 2358 -> 0 -> 0 -> 493 mW.
        var direct=new BatteryState {Present=1,Ac=1,Charging=1,Maximum=99900,Remaining=96940};
        var aggregate=direct;
        aggregate.Discharging=1;
        var meter=new PowerMeter();
        int t=0;
        foreach(uint rate in new uint[]{2358,0,0,493,Unknown,uint.MaxValue,500000}) {
            direct.Rate=aggregate.Rate=rate;
            var chosen=PowerNative.PreferDevice(direct)?direct:aggregate;
            var r=meter.Add(chosen,t++);
            bool measured=rate==2358 || rate==493;
            check(r.DisplayChargeState=="充电中" && !r.AssistWatts.HasValue && r.PeakAssistWatts==0 &&
                (measured ? Near(r.BatteryWatts,-rate/1000.0,.0001) : !r.BatteryWatts.HasValue) &&
                BatteryInfo.Snapshot(r,false).HoursToFull.HasValue==measured,
                "AC charge-only sample survives a contradictory aggregate at "+rate+" mW");
        }
        aggregate.Rate=0;
        var ambiguous=meter.Add(aggregate,t++);
        check(ambiguous.DisplayChargeState=="已接电" && !ambiguous.BatteryWatts.HasValue &&
              !BatteryInfo.Snapshot(ambiguous,false).HoursToFull.HasValue && ambiguous.PeakAssistWatts==0,
              "Contradictory flags alone do not imply standby, charging, or assistance");
        direct.Charging=0; direct.Discharging=1; direct.Rate=unchecked((uint)-10800);
        check(PowerNative.PreferDevice(direct) && Near(meter.Add(direct,t++).AssistWatts,10.8,.001),
              "A real switch to battery assist is visible immediately");
        direct.Ac=0;
        check(PowerNative.PreferDevice(direct) && Near(meter.Add(direct,t++).Watts,10.8,.001),
              "Unplugging selects measured discharge without retaining charge state");
        direct.Rate=Unknown;
        check(!PowerNative.PreferDevice(direct),"Keep the discharge fallback when unplugged without a rate");
    }
    static void PortableEstimate(Action<bool,string> check) {
        check(SystemEstimate.MatchesP16("LENOVO",null,"ThinkPad P16 Gen 3","different SKU") &&
            SystemEstimate.MatchesP16(" Lenovo "," thinkpad p16 gen 3 ") &&
            !SystemEstimate.MatchesP16("LENOVO","ThinkPad P16s Gen 3","ThinkPad P16 Gen 2") &&
            !SystemEstimate.MatchesP16("Other","ThinkPad P16 Gen 3"),
            "P16 artwork follows the reported manufacturer and model, independent of SKU");
        const string igpu=@"PCI\VEN_8086&DEV_1234", nvidia=@"PCI\VEN_10DE&DEV_9876", other=@"PCI\VEN_1002&DEV_9876";
        string selected;
        check(SystemEstimate.SelectAdapter(new[]{@"ROOT\Virtual",igpu,nvidia},id=>id==igpu,out selected) && selected==nvidia,
            "Present display class accepts another NVIDIA device without selecting a virtual adapter");
        check(SystemEstimate.SelectAdapter(new[]{igpu},id=>true,out selected) && selected==null &&
            !SystemEstimate.SelectAdapter(new[]{igpu},id=>false,out selected),
            "Only root-bus Intel graphics qualify for iGPU-only calibration");
        check(!SystemEstimate.SelectAdapter(new[]{nvidia,nvidia+"2"},id=>true,out selected) && selected==null &&
            !SystemEstimate.SelectAdapter(new[]{nvidia,other},id=>true,out selected) && selected==null &&
            !SystemEstimate.SelectAdapter(new[]{@"ROOT\Virtual"},id=>true,out selected),
            "Multiple discrete, unknown PCI and virtual-only arrangements suppress the total");
        var first=new byte[16]; first[0]=1;
        var second=new byte[16]; second[0]=2;
        var displays=new[]{igpu,nvidia};
        string key=SystemEstimate.CalibrationKey(first,displays);
        check(key.Length==64 && key==SystemEstimate.CalibrationKey(first,new[]{nvidia.ToLowerInvariant(),@"ROOT\Virtual",igpu}) &&
            SystemEstimate.CalibrationKey(null,displays)==null && SystemEstimate.CalibrationKey(new byte[16],displays)==null,
            "Cache keys ignore enumeration order and virtual adapters, and require a hardware UUID");
        DateTime stamp,now=new DateTime(2026,1,12,13,0,0,DateTimeKind.Utc);
        string record=key+"|"+now.ToString("o",System.Globalization.CultureInfo.InvariantCulture)+"|12.5";
        check(Near(SystemEstimate.ParseCache(record,key,now.AddDays(6),out stamp),12.5,.001) && stamp==now &&
            !SystemEstimate.ParseCache(record,SystemEstimate.CalibrationKey(second,displays),now,out stamp).HasValue &&
            !SystemEstimate.ParseCache(record,SystemEstimate.CalibrationKey(first,new[]{igpu}),now,out stamp).HasValue,
            "A saved baseline can only be restored on the same physical machine and PCI adapters");
        check(!SystemEstimate.ParseCache(record,key,now.AddDays(31),out stamp).HasValue &&
            !SystemEstimate.ParseCache(record,key,now.AddMinutes(-1),out stamp).HasValue &&
            !SystemEstimate.ParseCache(record.Replace("12.5","NaN"),key,now,out stamp).HasValue &&
            !SystemEstimate.ParseCache(record.Replace("12.5","61"),key,now,out stamp).HasValue &&
            !SystemEstimate.ParseCache("partial",key,now,out stamp).HasValue,
            "Expired, future-dated, invalid, and incomplete calibrations are discarded");
        check(Near(SystemEstimate.ParseReference(key+"|17.25",key),17.25,.001) &&
            !SystemEstimate.ParseReference(key+"|17.25",SystemEstimate.CalibrationKey(second,displays)).HasValue &&
            !SystemEstimate.ParseReference(key+"|0",key).HasValue &&
            !SystemEstimate.ParseReference(key+"|NaN",key).HasValue &&
            !SystemEstimate.ParseReference(record,key).HasValue,
            "A provisional reference requires the same machine and cannot impersonate a measured cache");
        var engine=new SystemEstimate(null);
        var r=new PowerReading {Valid=true,Ac=true,CpuPackageWatts=8,GpuWatts=22,EstimatedSystemWatts=100};
        engine.Apply(r,0,false);
        check(!r.EstimatedSystemWatts.HasValue && Near(r.ComponentWatts,30,.001) && !r.SystemWatts.HasValue,
            "A cold start without a reference exposes the component sum separately from system power");
        r.Ac=false; r.GpuWatts=null; r.Kind=PowerReadingKind.Sensor; r.Watts=20;
        for(int i=0;i<=60;i++) engine.Apply(r,i,i!=30);
        r.Ac=true;
        engine.Apply(r,61,true);
        check(!r.EstimatedSystemWatts.HasValue,"A dGPU waking during calibration breaks the measurement window");
        r.Ac=false; r.Kind=PowerReadingKind.CapacityEstimate;
        for(int i=62;i<=122;i++) engine.Apply(r,i,true);
        r.Ac=true;
        engine.Apply(r,123,true);
        check(!r.EstimatedSystemWatts.HasValue,"Capacity-only estimates cannot calibrate an unknown model");
        r.Ac=false; r.Kind=PowerReadingKind.Sensor;
        for(int i=124;i<=184;i++) engine.Apply(r,i,true);
        r.Ac=true; r.CpuPackageWatts=11; r.GpuWatts=22;
        engine.Apply(r,185,false);
        check(Near(r.EstimatedSystemWatts,45,.001),"A measured battery minute establishes this machine's own 12 W baseline");
        r.GpuWatts=double.NaN;
        engine.Apply(r,186,false);
        check(!r.EstimatedSystemWatts.HasValue,"Invalid active GPU readings never become whole-system estimates");

        var local=new SystemEstimate(17.25);
        var h=new PowerHistory();
        r=new PowerReading {Ac=true, Valid=true, FullWh=80, RemainingWh=50, ChargeWatts=34, CpuPackageWatts=10, GpuWatts=15};
        local.Apply(r,0,false,now); h.Add(r,0);
        check(Near(r.SystemWatts,42.25,.001) && r.ProvisionalSystemEstimate && Near(r.BatteryWatts,-34,.001),
            "Plugged-in reference supplies a provisional total independent of charging");
        r.GpuWatts=19;
        local.Apply(r,1,false,now); h.Add(r,1);
        check(Near(r.SystemWatts,46.25,.001) && Near(h.Mean(false,480),44.25,.001) && Near(h.Mean(true,480),-34,.001),
            "Live dGPU changes reach the eight-hour system graph without changing battery flow");
        local.Apply(r,2,true,now);
        check(Near(r.SystemWatts,27.25,.001),"A sleeping dGPU adds no stale power");
        r.GpuWatts=null;
        local.Apply(r,3,false,now);
        check(!r.SystemWatts.HasValue && !r.ProvisionalSystemEstimate && !r.ComponentWatts.HasValue,
            "A missing active GPU reading suppresses both the subtotal and provisional estimate");
        r.Ac=false; r.Kind=PowerReadingKind.Sensor; r.Watts=22;
        for(int i=4;i<=64;i++) local.Apply(r,i,true,now);
        check(Near(r.SystemWatts,22,.001) && !r.EstimatedSystemWatts.HasValue,"Direct discharge always wins on battery");
        r.Ac=true; r.CpuPackageWatts=14;
        local.Apply(r,65,true,now.AddDays(7));
        check(Near(r.SystemWatts,26,.001) && !r.ProvisionalSystemEstimate,
            "A full discharge calibration replaces the reference instead of averaging with it");
        local.Apply(r,66,true,now.AddDays(8));
        check(Near(r.SystemWatts,26,.001) && r.ProvisionalSystemEstimate,"A week-old baseline is visibly preliminary");
        local.Apply(r,67,true,now.AddDays(31));
        check(Near(r.SystemWatts,31.25,.001) && r.ProvisionalSystemEstimate,"Expired measurements fall back to a matching local reference");
        r.CpuPackageWatts=null;
        local.Apply(r,68,true,now.AddDays(31));
        check(!r.SystemWatts.HasValue && !r.ComponentWatts.HasValue,"A reference never substitutes for a missing CPU reading");
    }
    public static void Run(Action<bool,string> check) {
        ChargingGaps(check);
        PortableEstimate(check);
        string msi=LearningStorage.ModelNamespace("Micro-Star International Co., Ltd.","Raider A18 HX AI A9WJG","MS-18L2");
        string lenovo=LearningStorage.ModelNamespace("LENOVO","21FVCTO1WW","21FVCTO1WW");
        check(msi!=lenovo,"Moved system disk separates MSI and ThinkPad learning data by hardware model");
        check(msi==LearningStorage.ModelNamespace("  micro-star international co., ltd. ","Raider  A18 HX AI A9WJG ","ms-18l2"),"Model namespace stays stable across case and whitespace differences");
        check(msi.Length==30 && msi.StartsWith("model-") && msi.Substring(6).Trim("0123456789abcdef".ToCharArray()).Length==0,"Learning directory stores a model hash instead of raw hardware identifiers");
        bool unidentified=false; try { LearningStorage.ModelNamespace("Vendor",null," "); } catch(InvalidOperationException) { unidentified=true; }
        check(unidentified,"Missing model identity cannot silently reuse shared learning data");
        var meter=new PowerMeter(); PowerReading r=null;
        var system=new SystemEstimate();
        check(SystemEstimate.DescribeState(1)=="独显 D0 工作态","D0 is a power state, not a utilization measurement");
        check(SystemEstimate.DescribeState(4)=="独显 D3 低功耗","D3 makes no claim about physical power removal");
        check(SystemEstimate.DescribeState(0)==null && SystemEstimate.DescribeState(2)==null &&
            SystemEstimate.DescribeState(3)==null && SystemEstimate.DescribeState(5)==null,"Unsupported or unknown GPU states stay blank");
        var sample=new PowerReading { Valid=true, CpuPackageWatts=10, Kind=PowerReadingKind.Sensor, Watts=22 };
        for(int i=0;i<=60;i++) system.Apply(sample,i,true);
        sample.Ac=true; sample.Watts=null; sample.ChargeWatts=90;
        system.Apply(sample,61,true);
        check(Near(sample.EstimatedSystemWatts,22,.01) && !sample.Watts.HasValue,"Whole system estimate excludes charging and discharge budget");
        sample.EstimatedSystemWatts=null;
        system.Apply(sample,62,false);
        check(!sample.EstimatedSystemWatts.HasValue,"No baseline applied to active or unknown GPU");
        sample.GpuWatts=110; system.Apply(sample,63,false);
        check(Near(sample.EstimatedSystemWatts,132,.01),"Active GPU measured watts included once, charging excluded");
        sample.GpuWatts=null; sample.EstimatedSystemWatts=null;
        sample.Ac=false; sample.Kind=PowerReadingKind.Sensor; sample.Watts=26;
        for(int i=64;i<=124;i++) system.Apply(sample,i,true);
        check(!sample.EstimatedSystemWatts.HasValue && sample.Watts==26,"Calibration preserves measured battery power");
        sample.Ac=true; sample.Watts=null; system.Apply(sample,125,true);
        check(Near(sample.EstimatedSystemWatts,24,.01),"Continuous battery minute adjusts baseline");
        var chargeState=new BatteryState { Ac=1, Present=1, Charging=1, Maximum=99900, Remaining=29110, Rate=68667 };
        r=meter.Add(chargeState,0);
        check(Near(r.ChargeWatts,68.667,.001) && !r.Watts.HasValue,"Charging is separate from discharge budget");
        chargeState.Rate=Unknown;
        check(!meter.Add(chargeState,1).ChargeWatts.HasValue,"Unknown charge rate stays blank");
        chargeState.Charging=0; chargeState.Rate=68667;
        check(!meter.Add(chargeState,2).ChargeWatts.HasValue,"Idle adapter ignores stale charge rate");
        var hybrid=State(80000,unchecked((uint)-10800)); hybrid.Ac=1;
        meter.Reset(); r=meter.Add(hybrid,0);
        check(Near(r.AssistWatts,10.8,.001) && !r.ChargeWatts.HasValue && !r.Watts.HasValue && r.BatteryFlow.Contains("辅助供电"),"AC assist visible and isolated from runtime");
        hybrid.Rate=Unknown;
        check(!meter.Add(hybrid,1).AssistWatts.HasValue,"No phantom assistance on unknown rate");
        hybrid.Rate=uint.MaxValue;
        check(!meter.Add(hybrid,2).AssistWatts.HasValue,"Reject sentinel rate");
        hybrid.Rate=0; hybrid.Discharging=0;
        for(int j=3;j<=60;j++){ hybrid.Remaining=(uint)(80000-j*3); r=meter.Add(hybrid,j); }
        check(Near(r.RecentDrainWatts,10.8,.01) && !r.AssistWatts.HasValue && Near(r.PeakAssistWatts,10.8,.01),"AC net capacity trend separate from live and peak power");
        check(r.BatteryFlow.Contains("待机") && Near(r.NetDropWh,.18,.001),"Idle with net capacity loss");
        hybrid.Charging=hybrid.Discharging=1; hybrid.Rate=unchecked((uint)-20000);
        r=meter.Add(hybrid,61);
        check(!r.AssistWatts.HasValue && !r.ChargeWatts.HasValue,"Reject contradictory flags");
        r=meter.Add(hybrid,90);
        check(!r.RecentDrainWatts.HasValue && r.PeakAssistWatts==0,"Gap restarts AC tracking");
        hybrid.Discharging=0;hybrid.Rate=40000;
        check(Near(meter.Add(hybrid,91).ChargeWatts,40,.01),"Return to charging");
        meter.Reset();
        for(int i=0;i<=4;i++) r=meter.Add(State((uint)(80000-75*i)),15*i);
        check(Near(r.Watts,18,.001) && r.IsEstimated && r.Source.Contains("初步"),"60-second capacity estimate is explicitly provisional");
        int count=r.SampleCount;
        for(int i=0;i<30;i++) r=meter.Add(State(79700),60+i*.001);
        check(r.SampleCount==count && r.SpanSeconds==60 && Near(r.Watts,18,.001),"Duplicate notification burst preserves estimator history");
        for(int i=5;i<=8;i++) r=meter.Add(State((uint)(80000-75*i)),15*i);
        check(r.IsEstimated && !r.Source.Contains("初步") && Near(r.Watts,18,.001),"120-second result uses standard capacity-average label");

        meter=new PowerMeter();
        for(int i=0;i<=3;i++) meter.Add(State(80000),15*i);
        meter.Add(State(80000),59.9);
        r=meter.Add(State(79400),60);
        check(r.SampleCount==5 && r.SpanSeconds>59,"Rapid capacity update is deferred without resetting history");
        r=meter.Add(State(79400),75);
        check(r.IsEstimated && r.SampleCount==6 && r.SpanSeconds==75,"Coarse capacity update uses time since prior capacity change");

        meter=new PowerMeter();
        for(int i=0;i<=20;i++) r=meter.Add(State((uint)(80000-(i/4)*600)),15*i);
        check(r.IsEstimated && Near(r.Watts,36,2) && r.SampleCount==21,"One-minute staircase capacity tracks mean discharge without fake spike resets");
        for(int i=21;i<=29;i++) r=meter.Add(State(77000),15*i);
        check(!r.Watts.HasValue && r.Kind==PowerReadingKind.StaleCapacity && r.LastChangeAgeSeconds>120,"Stale unchanged capacity stops claiming fresh wattage");
        r=meter.Add(State(76925,unchecked((uint)-18000)),450);
        check(!r.IsEstimated && r.Kind==PowerReadingKind.Sensor && Near(r.Watts,18,.001),"Valid sensor power remains distinct from estimated power");

        meter=new PowerMeter();
        for(int i=0;i<=8;i++) r=meter.Add(State((uint)(80000-75*i)),15*i);
        r=meter.Add(State(60000),135);
        check(!r.Watts.HasValue && r.SampleCount==1 && r.ResetReason.Contains("跳变"),"Physically implausible capacity jump resets estimate");
        var changed=State(59925); changed.Maximum=91000;
        r=meter.Add(changed,150);
        check(!r.Watts.HasValue && r.SampleCount==1 && r.ResetReason.Contains("满充"),"Full capacity change resets battery history");
        r=meter.Add(State(59925),double.NaN);
        check(!r.Valid && !r.Watts.HasValue && r.Kind==PowerReadingKind.NoData,"Nonfinite timestamps cannot poison estimation");
        r=meter.Add(State(59925),double.PositiveInfinity);
        check(!r.Valid && !r.Watts.HasValue,"Infinite timestamps rejected");

        meter=new PowerMeter();
        for(int i=0;i<=8;i++) r=meter.Add(State((uint)(80000-75*i)),15*i);
        var ac=State(79400); ac.Ac=1;
        r=meter.Add(ac,135);
        check(!r.Watts.HasValue && r.Kind==PowerReadingKind.ExternalPower && r.SampleCount==0,"AC transition clears discharge estimate");
        r=meter.Add(State(79325),150);
        check(!r.Watts.HasValue && r.SampleCount==1,"Unplug creates a clean capacity window");
        check(!new PowerMeter().Add(State(80000,Unknown),0).Watts.HasValue && !new PowerMeter().Add(State(80000,0xffffffff),0).Watts.HasValue,"Unknown rate sentinels never become watts");
        meter=new PowerMeter();
        for(int i=0;i<=4;i++) r=meter.Add(State((uint)(80000-i*15)),15*i);
        check(!r.Watts.HasValue,"Early estimate requires at least 0.1 Wh of observed energy loss");

        var window=new CapacityWindow();
        window.Add(State(80000),0); int epoch=window.Epoch;
        window.Add(State(80000),0);
        window.Add(State(80000),.01);
        check(window.Epoch==epoch,"Learning window survives duplicate notification timestamps");
        window.Add(State(80000),30); window.Add(State(80000),59.9); window.Add(State(79400),60); window.Add(State(79400),75);
        window.Add(State(79400),105); double? label=window.Add(State(78800),120);
        check(window.Epoch==epoch && Near(label,36,.001),"Learning window handles coarse capacity updates consistently");
    }
}
