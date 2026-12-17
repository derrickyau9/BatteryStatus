using System;
using DerrickBatteryDesk;

static class EnergyTripTests {
    static PowerReading Reading(double wh, double? watts) {
        return new PowerReading {
            Valid=true, Ac=false, RemainingWh=wh, FullWh=100, Watts=watts,
            Kind=watts.HasValue ? PowerReadingKind.Sensor : PowerReadingKind.Sampling
        };
    }
    static bool Near(double? value,double expected) {
        return value.HasValue && Math.Abs(value.Value-expected)<.00001;
    }
    public static void Run(Action<bool,string> check) {
        var trip=new EnergyTrip();
        var time=new DateTime(2026,6,1,14,0,0);
        var settings=new Settings { TargetHours=4, Reserve=10, DeadlineMode=false };
        var sample=Reading(90,20);
        trip.Observe(sample,120,time,settings);
        check(trip.Active && !trip.Expired && trip.Count==1 && trip.Start==time && trip.Target==time.AddHours(4) &&
            Near(trip.StartPercent,90) && Near(trip.DeltaPercent,0),"A battery trip starts at the measured charge");
        check(Near(trip.ForecastPercent,10) && Near(trip.ForecastDeltaPercent,0) &&
            Near(trip.HoursToReserve,4) && Near(trip.HoursToEmpty,4.5),"Forecast and runtime account for reserve exactly once");
        trip.Observe(sample,120,time.AddSeconds(1),settings);
        check(trip.Count==1 && trip.ElapsedHours==0,"Repainting a sample does not move the trip clock");
        for(int i=1;i<=60;i++) trip.Observe(Reading(90-i*.25,15),120+60*i,time.AddMinutes(i),settings);
        check(Near(trip.RemainingHours,3) && Near(trip.PlanPercent,70) && Near(trip.ActualPercent,75) &&
            Near(trip.DeltaPercent,5) && trip.Target==time.AddHours(4),"A duration goal counts down and reports charge above the original plan");
        check(trip.ShortWatts<trip.LongWatts && Near(trip.ShortWatts,15) && Math.Abs(trip.ForecastPercent.Value-30)<.01,
            "Recent and longer time scales track sustained load changes");
        settings.Reserve=15;
        trip.Observe(Reading(75,20),3720,time.AddHours(1),settings);
        check(trip.Count==1 && Near(trip.ReservePercent,15) && Near(trip.ForecastPercent,0) && Near(trip.ForecastDeltaPercent,-15),
            "A reserve edit replans immediately and cannot project negative charge");
        settings.DeadlineMode=true;
        settings.Deadline=time.AddMinutes(61);
        trip.Observe(Reading(75,20),3720,time.AddHours(1),settings);
        check(trip.Target==settings.Deadline && Near(trip.RemainingHours,1.0/60),"A fixed deadline uses wall time");
        trip.Observe(Reading(74.7,20),3780,settings.Deadline,settings);
        check(trip.Expired && trip.RemainingHours==0 && !trip.ForecastPercent.HasValue && Near(trip.PlanPercent,15),
            "The deadline expires without extrapolating past it");
        settings.Deadline=time;
        trip.Observe(Reading(74.7,20),3780,time.AddHours(1),settings);
        check(trip.Expired && trip.DurationHours==0 && Near(trip.PlanPercent,15),"An elapsed deadline does not divide by zero");
        settings.Deadline=time.AddDays(1);
        trip.Observe(Reading(74.7,20),3780,time.AddHours(1),settings);
        check(!trip.Expired && trip.Count==1 && Near(trip.DurationHours,23),"A new daily deadline clears the previous plan");

        settings.DeadlineMode=false;
        trip.Observe(Reading(70,null),3900,time.AddMinutes(63),settings);
        check(trip.Count==1 && !trip.ForecastWatts.HasValue && !trip.HoursToReserve.HasValue,
            "Unknown rates still record real capacity without a fabricated forecast");
        var estimate=Reading(69.9,12);
        estimate.Kind=PowerReadingKind.CapacityEstimate;
        trip.Observe(estimate,3915,time.AddMinutes(63).AddSeconds(15),settings);
        check(Near(trip.ForecastWatts,12) && estimate.Kind==PowerReadingKind.CapacityEstimate && estimate.Watts==12,
            "An existing capacity estimate is usable without mutating the reading");
        trip.Observe(Reading(69.9,null),3930,time.AddMinutes(63).AddSeconds(30),settings);
        check(!trip.ForecastWatts.HasValue && !trip.ForecastPercent.HasValue && trip.Count>1,
            "A missing rate hides stale forecasts while keeping charge history");
        trip.Observe(Reading(69.6,34),4050,time.AddMinutes(65),settings);
        check(trip.Count==1 && Near(trip.ShortWatts,34),"Sampling gaps beyond 90 seconds restart the trip");
        trip.Observe(Reading(69.5,28),1,time.AddMinutes(66),settings);
        check(trip.Count==1 && Near(trip.LongWatts,28),"A backwards clock starts a new session");
        trip.Observe(Reading(52,24),2,time.AddMinutes(66).AddSeconds(1),settings);
        check(trip.Count==1 && Near(trip.StartPercent,52),"A large capacity discontinuity discards the previous baseline");
        var ac=Reading(52,24);
        ac.Ac=true; ac.AssistWatts=24;
        trip.Observe(ac,3,time,settings);
        check(!trip.Active && trip.Count==0 && !trip.HoursToEmpty.HasValue && !trip.ForecastPercent.HasValue,
            "AC battery assistance cannot enter a discharge forecast");
        trip.Observe(Reading(5,16),4,time,settings);
        check(Near(trip.HoursToReserve,0) && trip.HoursToEmpty>0,"A battery below reserve has no usable margin");
        trip.Reset();
        check(!trip.Active && !trip.ForecastWatts.HasValue && trip.Count==0,"Screen-off or suspend can clear trip state");
        trip.Observe(Reading(30,double.NaN),10,time,settings);
        check(!trip.ForecastWatts.HasValue && trip.Active,"A nonfinite rate cannot poison the power mean");
        trip.Observe(Reading(30,15),double.NaN,time,settings);
        check(!trip.Active,"Nonfinite times clear the current trip");

        var meter=new PowerMeter();
        var pack=new BatteryState { Maximum=80000, Remaining=50000, Present=1, Discharging=1, Rate=unchecked((uint)-10000) };
        settings.TargetHours=2; settings.Reserve=10;
        trip.Observe(meter.Add(pack,0),0,time,settings);
        check(Near(trip.StartPercent,62.5) && Near(trip.ForecastPercent,37.5) && Near(trip.HoursToReserve,4.2),
            "Meter samples scale percentages and the reserve by actual full capacity");
        pack.Maximum=79000;
        trip.Observe(meter.Add(pack,1),1,time.AddSeconds(1),settings);
        check(trip.Count==1 && Near(trip.ActualPercent,5000.0/79),"A change in full capacity replans the trip");
        pack.Charging=1;
        trip.Observe(meter.Add(pack,2),2,time.AddSeconds(2),settings);
        check(!trip.Active,"An inconsistent charging signal excludes even a negative rate");

        // A 1 s and a 15 s source must give the same steady-load estimate.
        var slower=new EnergyTrip();
        for(int i=0;i<=300;i++) {
            var steady=Reading(90-i*.005,18);
            trip.Observe(steady,i,time.AddSeconds(i),settings);
            if(i%15==0) slower.Observe(steady,i,time.AddSeconds(i),settings);
        }
        check(Near(trip.ForecastWatts,18) && Near(slower.ForecastWatts,18) &&
            Near(slower.ForecastPercent,trip.ForecastPercent.Value),"Sensor cadence does not bias a steady-load estimate");
        trip.Observe(Reading(88.49,198),301,time.AddSeconds(301),settings);
        check(trip.ShortWatts>trip.LongWatts && trip.ForecastWatts<20,
            "A one-second spike only contributes its elapsed time");
        trip.Reset();

        for(int i=0;i<=30000;i++) trip.Observe(Reading(95-i*.002,7.2),10+i,time.AddSeconds(i),settings);
        bool ordered=true;
        for(int i=1;i<trip.Count;i++)
            ordered &= trip[i].Hours>trip[i-1].Hours && trip[i].Percent<trip[i-1].Percent;
        check(trip.Count>2 && trip.Count<=241 && ordered && Near(trip[0].Hours,0) && Near(trip[0].Percent,95) &&
            Near(trip[trip.Count-1].Hours,30000.0/3600) && Near(trip[trip.Count-1].Percent,35),
            "A long discharge keeps bounded chronological history and both endpoints");
    }
}
