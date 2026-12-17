using System;

namespace DerrickBatteryDesk {
    // A single in-memory ring at the existing 0.9 s minimum poll interval. NaN
    // marks an unavailable channel; a measured 0 W is an ordinary sample.
    internal sealed class PowerHistory {
        struct Sample {
            public double Time,System,Battery;
            public bool Ac;
        }
        const double Retain=86400;
        readonly Sample[] ring=new Sample[96002];
        int head;
        double fullWh;
        internal int Count { get; private set; }
        internal double LastTime { get { return Count==0 ? -1 : At(Count-1).Time; } }
        Sample At(int i) { return ring[(head+i)%ring.Length]; }
        internal void Clear() { head=Count=0; fullWh=0; }
        internal void Add(PowerReading r,double seconds) {
            if(!(seconds>=0 && seconds<TimeSpan.MaxValue.TotalSeconds)) return;
            bool valid=r!=null && r.Valid;
            if(seconds<LastTime || (valid && fullWh>0 && r.FullWh!=fullWh)) Clear();
            if(seconds==LastTime) return;
            if(valid) fullWh=r.FullWh;
            double system=valid ? r.SystemWatts.GetValueOrDefault(double.NaN) : double.NaN;
            double battery=valid ? r.BatteryWatts.GetValueOrDefault(double.NaN) : double.NaN;
            // Keep the sample before the left edge to interpolate a partial interval.
            while(Count==ring.Length || (Count>1 && At(1).Time<=seconds-Retain)) {
                head=(head+1)%ring.Length;
                Count--;
            }
            ring[(head+Count)%ring.Length]=new Sample {
                Time=seconds, Ac=valid && r.Ac,
                System=system>0 && system<1000 ? system : double.NaN,
                Battery=battery>-500 && battery<500 && valid && (r.Ac || battery>0) ? battery : double.NaN
            };
            Count++;
        }

        internal double? Mean(bool battery,int minutes) { return Read(battery,minutes,null); }

        // The mean always uses the raw observations. The renderer keeps only the
        // extremes of each screen column, in chronological order.
        internal double? Read(bool battery,int minutes,PowerPlot plot) {
            if(plot!=null) plot.Clear();
            if(Count==0 || minutes<1 || minutes>1440) return null;
            double span=minutes*60.0, left=LastTime-span;
            int lo=0,hi=Count;
            while(lo<hi) {
                int mid=(lo+hi)/2;
                if(At(mid).Time<left) lo=mid+1; else hi=mid;
            }
            double energy=0,duration=0,latest=double.NaN;
            Sample prev=lo>0 ? At(lo-1) : default(Sample);
            double prior=lo>0 ? (battery ? prev.Battery : prev.System) : double.NaN;
            for(int i=lo;i<Count;i++) {
                Sample s=At(i);
                double watts=battery ? s.Battery : s.System;
                if(!double.IsNaN(watts)) {
                    double dt=s.Time-prev.Time;
                    bool link=!double.IsNaN(prior) && prev.Ac==s.Ac && dt>0 && dt<=30;
                    if(link && s.Time>left) {
                        if(prev.Time<left) {
                            prior+=(watts-prior)*((left-prev.Time)/dt);
                            dt=s.Time-left;
                            if(plot!=null) plot.Push(0,prior,true);
                        }
                        energy+=dt*(prior+watts)*.5;
                        duration+=dt;
                    }
                    latest=watts;
                    if(plot!=null) plot.Push((s.Time-left)/span,watts,!link || s.Time==left);
                }
                prev=s;
                prior=watts;
            }
            if(plot!=null) plot.Finish(duration);
            return duration>0 ? energy/duration : double.IsNaN(latest) ? (double?)null : latest;
        }
    }

    internal sealed class PowerPlot {
        internal struct Vertex {
            public double X,Watts;
            public bool Start;
        }
        const int Columns=640;
        internal readonly Vertex[] Points=new Vertex[Columns*2+2];
        internal int Count;
        internal double Min,Max,Seconds;
        int column;
        bool start;
        Vertex low,high;
        internal void Clear() { Count=0; column=-1; Min=Max=Seconds=0; }
        internal void Push(double x,double watts,bool gap) {
            int key=(int)(x*Columns);
            var v=new Vertex { X=x,Watts=watts };
            Min=Math.Min(Min,watts);
            Max=Math.Max(Max,watts);
            if(key!=column || gap) {
                // Sub-pixel gaps cannot be drawn; start a fresh stroke in this column.
                if(key!=column) Flush();
                column=key;
                low=high=v;
                start=gap || Count==0;
            } else {
                if(watts<low.Watts) low=v;
                if(watts>=high.Watts) high=v;
            }
        }
        void Flush() {
            if(column<0) return;
            bool firstLow=low.X<=high.X;
            Vertex first=firstLow ? low : high;
            first.Start=start;
            Points[Count++]=first;
            if(low.X!=high.X) Points[Count++]=firstLow ? high : low;
        }
        internal void Finish(double seconds) {
            Flush();
            Seconds=seconds;
        }
    }
}
