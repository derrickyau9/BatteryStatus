using System;
using DerrickBatteryDesk;

static class PowerHistoryTests {
    static bool Near(double? actual,double target) {
        return actual.HasValue && Math.Abs(actual.Value-target)<.0001;
    }

    static PowerReading Dc(double watts) {
        return new PowerReading { Valid=true, FullWh=100, RemainingWh=75,
            Kind=PowerReadingKind.Sensor, Watts=watts };
    }

    static PowerReading Ac(double? system,int rate,byte charging,byte discharging) {
        var raw=new BatteryState { Present=1, Ac=1, Maximum=100000, Remaining=75000,
            Rate=unchecked((uint)rate), Charging=charging, Discharging=discharging };
        var sample=new PowerMeter().Add(raw,0);
        sample.EstimatedSystemWatts=system;
        return sample;
    }

    public static void Run(Action<bool,string> check) {
        var h=new PowerHistory();
        check(!h.Mean(false,5).HasValue && !h.Mean(true,5).HasValue,"Empty history has no average");
        var charge=Ac(42,20000,1,0);
        var assist=Ac(42,-8000,0,1);
        var idle=Ac(42,0,0,0);
        check(Near(charge.BatteryWatts,-20) && Near(assist.BatteryWatts,8) && Near(idle.BatteryWatts,0),
            "Battery history uses negative charging, positive assist and explicitly measured zero standby");
        check(!Ac(42,int.MinValue,0,1).BatteryWatts.HasValue && !Ac(42,-1,0,1).BatteryWatts.HasValue &&
            !Ac(42,20000,1,1).BatteryWatts.HasValue && !Ac(42,18000,0,0).BatteryWatts.HasValue &&
            !Ac(42,0,1,0).BatteryWatts.HasValue,"Sentinels, conflicting flags and ambiguous idle readings are gaps");
        h.Add(charge,0);
        h.Add(idle,10);
        h.Add(assist,30);
        check(Near(h.Mean(false,1),42) && Near(h.Mean(true,1),-20.0/30),
            "Irregular signed battery intervals are time weighted independently of system load");

        h.Clear();
        h.Add(Ac(null,0,0,0),10);
        check(Near(h.Mean(true,5),0) && !h.Mean(false,5).HasValue,
            "True battery standby survives an unavailable system estimate");
        h.Clear();
        h.Add(Ac(36,int.MinValue,1,0),20);
        check(!h.Mean(true,5).HasValue && Near(h.Mean(false,5),36),
            "Unknown battery rate does not erase a valid system estimate");
        h.Clear();
        var invalid=Dc(77);
        invalid.Valid=false;
        h.Add(invalid,0);
        check(!h.Mean(true,5).HasValue && !h.Mean(false,5).HasValue,"Invalid readings never enter averages");

        h.Clear();
        var estimate=Dc(16);
        estimate.Kind=PowerReadingKind.CapacityEstimate;
        estimate.EstimatedSystemWatts=90;
        h.Add(estimate,1);
        h.Add(estimate,1);
        check(h.Count==1 && Near(h.Mean(false,1),16) && Near(h.Mean(true,1),16),
            "A DC capacity estimate supplies both series and repainting does not duplicate samples");
        h.Add(Dc(20),11);
        h.Add(charge,21);
        h.Add(charge,41);
        check(Near(h.Mean(false,1),34) && Near(h.Mean(true,1),-220.0/30),
            "Power transitions retain both sides without integrating across the source change");

        h.Clear();
        h.Add(Dc(10),0);
        h.Add(Dc(30),20);
        h.Add(Dc(30),50);
        h.Add(Dc(30),70);
        check(Near(h.Mean(false,1),1750.0/60) && Near(h.Mean(true,5),1900.0/70),
            "A moving window interpolates the left edge and includes a 30-second sample interval");
        h.Add(null,72);
        h.Add(Dc(90),74);
        h.Add(Dc(90),84);
        h.Add(Dc(60),115);
        h.Add(Dc(60),125);
        check(Near(h.Mean(false,1),66) && Near(h.Mean(true,5),3400.0/90),
            "Explicit gaps and intervals longer than 30 seconds contribute neither watts nor duration");
        h.Add(null,180);
        check(Near(h.Mean(true,1),60),"A single short segment near the left edge remains available");
        h.Add(null,186);
        check(!h.Mean(false,1).HasValue && Near(h.Mean(false,5),3400.0/90),
            "A short window can be empty without losing earlier valid measurements");
        var plot=new PowerPlot();
        h.Read(false,5,plot);
        int strokes=0;
        for(int j=0;j<plot.Count;j++) if(plot.Points[j].Start) strokes++;
        check(strokes==3 && plot.Seconds==90,"Do not connect missing or long intervals on screen");
        h.Add(Dc(28),190);
        h.Add(null,193);
        check(Near(h.Mean(true,1),28),"With no valid interval the most recent in-range point is used");
        h.Add(Dc(22),5);
        check(h.Count==1 && Near(h.Mean(false,5),22),"Clock rollback discards samples from the future");
        var replacement=Dc(15);
        replacement.FullWh=90;
        h.Add(replacement,10);
        check(h.Count==1 && Near(h.Mean(true,5),15),"Changed full capacity starts a new history");

        h.Clear();
        // A linear ramp makes every window's exact time-weighted mean its midpoint.
        const int end=28*3600;
        var ramp=Dc(10);
        for(int t=0;t<=end;t++) {
            ramp.Watts=10+t/1000.0;
            h.Add(ramp,t);
        }
        int retained=h.Count;
        var watch=System.Diagnostics.Stopwatch.StartNew();
        for(int i=0;i<20;i++) h.Read(false,1440,plot);
        Console.WriteLine("Full day mean and plot preparation (ms per frame): "+(watch.Elapsed.TotalMilliseconds/20).ToString("0.00"));
        check(plot.Count<=1282 && plot.Points[0].X==0 && plot.Points[plot.Count-1].X==1 &&
            plot.Seconds==86400 && Near(plot.Min,0) && Near(plot.Max,ramp.Watts.Value),
            "Day view has bounded geometry with exact endpoints and peak");
        check(retained<=100000,"More than a day of one-second readings keeps bounded storage");
        foreach(int minutes in new[]{1440,1,480,5,180,15,60,30,1440}) {
            double midpoint=10+(end-minutes*30)/1000.0;
            check(Near(h.Mean(false,minutes),midpoint) && Near(h.Mean(true,minutes),midpoint) && h.Count==retained,
                "Both channels preserve the moving average after switching to "+minutes+" minutes");
        }
        h.Clear();
        check(h.Count==0 && !h.Mean(false,1440).HasValue && !h.Mean(true,1).HasValue,
            "Clearing a wrapped history removes both channels and their averages");
    }
}
