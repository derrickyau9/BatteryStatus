using System;

namespace DerrickBatteryDesk {
    // One continuous battery session. All input comes from the existing meter and UI clock.
    internal sealed class EnergyTrip {
        internal struct Sample {
            internal readonly double Hours, Percent;
            internal Sample(double hours,double percent) { Hours=hours; Percent=percent; }
        }

        // Keep the first point and the live endpoint as the chart is progressively thinned.
        readonly Sample[] points=new Sample[241];
        internal int Count { get; private set; }
        internal Sample this[int i] {
            get {
                if(i<0 || i>=Count) throw new ArgumentOutOfRangeException("i");
                return points[i];
            }
        }
        internal bool Active { get { return Count>0; } }
        internal bool Expired { get { return Active && RemainingHours<=0; } }
        internal DateTime Start { get; private set; }
        internal DateTime Target { get; private set; }
        internal double StartPercent { get { return Active ? points[0].Percent : 0; } }
        internal double ActualPercent { get { return Active ? points[Count-1].Percent : 0; } }
        internal double ReservePercent { get; private set; }
        internal double DurationHours { get; private set; }
        internal double ElapsedHours { get; private set; }
        internal double RemainingHours { get; private set; }
        internal double PlanPercent {
            get {
                if(!Active) return 0;
                if(Expired) return ReservePercent;
                return ReservePercent+(StartPercent-ReservePercent)*(RemainingHours/DurationHours);
            }
        }
        internal double DeltaPercent { get { return ActualPercent-PlanPercent; } }
        internal double? ShortWatts { get; private set; }
        internal double? LongWatts { get; private set; }
        internal double? ForecastWatts { get { return (ShortWatts+LongWatts)*.5; } }
        internal double? ForecastPercent {
            get {
                if(Expired || !ForecastWatts.HasValue) return null;
                return Math.Max(0,ActualPercent-ForecastWatts.Value*RemainingHours*100/fullWh);
            }
        }
        internal double? ForecastDeltaPercent { get { return ForecastPercent-ReservePercent; } }
        internal double? HoursToReserve { get { return Budget.Hours(Budget.Available(lastWh,fullWh,ReservePercent),ForecastWatts); } }
        internal double? HoursToEmpty { get { return Budget.Hours(lastWh,ForecastWatts); } }

        bool deadlineMode;
        double fullWh, lastWh, startTime, lastTime, changedTime, pointInterval;
        double previousWatts, shortWeight, longWeight;

        internal void Reset() {
            Count=0;
            Start=Target=DateTime.MinValue;
            ReservePercent=DurationHours=ElapsedHours=RemainingHours=0;
            fullWh=lastWh=0;
            ClearRates();
        }
        void ClearRates() {
            ShortWatts=LongWatts=null;
            previousWatts=shortWeight=longWeight=0;
        }

        // Time-weighted exponential means with 60 s and 600 s time constants. Normalizing
        // by observed weight prevents the initial sample from dominating a new session.
        static double Average(double current,double intervalMean,double dt,double scale,ref double weight) {
            double alpha=1-Math.Exp(-dt/scale);
            weight+=alpha*(1-weight);
            return current+(intervalMean-current)*(alpha/weight);
        }
        void UpdateRates(PowerReading reading,double dt) {
            double watts=reading.Watts.GetValueOrDefault();
            if(!(watts>.1 && watts<500) ||
               (reading.Kind!=PowerReadingKind.Sensor && reading.Kind!=PowerReadingKind.CapacityEstimate)) {
                ClearRates();
                return;
            }
            if(!ShortWatts.HasValue) ShortWatts=LongWatts=watts;
            else if(dt>0) {
                double mean=(watts+previousWatts)*.5;
                ShortWatts=Average(ShortWatts.Value,mean,dt,60,ref shortWeight);
                LongWatts=Average(LongWatts.Value,mean,dt,600,ref longWeight);
            }
            previousWatts=watts;
        }
        void Record(double percent) {
            var point=new Sample(ElapsedHours,percent);
            if(Count>=2 && points[Count-1].Hours-points[Count-2].Hours<pointInterval) {
                points[Count-1]=point;
                return;
            }
            if(Count==points.Length) {
                for(int i=1;i<=Count/2;i++) points[i]=points[2*i];
                Count=Count/2+1;
                pointInterval*=2;
            }
            points[Count++]=point;
        }
        internal void Observe(PowerReading reading,double seconds,DateTime localNow,Settings settings) {
            if(reading==null || !reading.Valid || reading.Ac ||
               reading.Kind==PowerReadingKind.NoData || reading.Kind==PowerReadingKind.ExternalPower ||
               !(reading.FullWh>0 && reading.FullWh<2000 && reading.RemainingWh>=0 && reading.RemainingWh<=reading.FullWh) ||
               !(seconds>=0 && seconds<TimeSpan.MaxValue.TotalSeconds) || settings==null ||
               !(settings.Reserve>=0 && settings.Reserve<=100) ||
               (!settings.DeadlineMode && !(settings.TargetHours>0 && settings.TargetHours<=48))) {
                Reset();
                return;
            }

            double dt=seconds-lastTime;
            bool restart=!Active || dt<0 || dt>90 || fullWh!=reading.FullWh ||
                deadlineMode!=settings.DeadlineMode || settings.Reserve!=ReservePercent ||
                (settings.DeadlineMode ? Target!=settings.Deadline : DurationHours!=settings.TargetHours);
            // The panel can render a sample repeatedly. Edits still take effect immediately.
            if(!restart && dt==0) return;
            if(!restart) {
                double drop=lastWh-reading.RemainingWh;
                restart=drop<-.03 || drop*3600>500*Math.Max(1,seconds-changedTime);
                if(deadlineMode) {
                    double elapsed=(localNow-Start).TotalSeconds;
                    if(elapsed<=ElapsedHours*3600 || Math.Abs(elapsed-(seconds-startTime))>90) restart=true;
                }
            }
            if(restart) {
                Reset();
                Start=localNow;
                startTime=changedTime=seconds;
                fullWh=reading.FullWh;
                ReservePercent=settings.Reserve;
                deadlineMode=settings.DeadlineMode;
                DurationHours=deadlineMode ? Math.Max(0,(settings.Deadline-localNow).TotalHours) : settings.TargetHours;
                Target=deadlineMode ? settings.Deadline : Start.AddHours(DurationHours);
                pointInterval=15.0/3600;
                dt=0;
            }
            if(Math.Abs(reading.RemainingWh-lastWh)>=.0005) changedTime=seconds;
            lastTime=seconds;
            lastWh=reading.RemainingWh;
            ElapsedHours=deadlineMode ? (localNow-Start).TotalHours : (seconds-startTime)/3600;
            RemainingHours=Math.Max(0,DurationHours-ElapsedHours);
            Record(lastWh*100/fullWh);
            UpdateRates(reading,dt);
        }
    }
}
