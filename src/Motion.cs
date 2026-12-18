using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace DerrickBatteryDesk {
    // All transitions run on the UI thread. The timer exists only to service
    // pending frames, independently of the battery and hardware samplers.
    internal sealed class MotionClock : IDisposable {
        sealed class Track {
            internal object Key;
            internal long Start;
            internal int Duration;
            internal Action<double> Paint;
        }
        readonly List<Track> tracks=new List<Track>(8);
        readonly List<Track> pending=new List<Track>(8);
        readonly Timer timer=new Timer { Interval=15 };
        Func<long> now;
        bool enabled,disposed,finishing;
        internal MotionClock(Func<long> milliseconds=null) {
            var watch=Stopwatch.StartNew();
            now=milliseconds??delegate { return watch.ElapsedMilliseconds; };
            timer.Tick+=delegate { Advance(); };
        }
        internal bool Enabled {
            get { return enabled && !disposed && !finishing; }
            set {
                enabled=value;
                if(!value) FinishAll();
            }
        }
        internal bool Active { get { return timer.Enabled; } }
        internal void SetTimeSource(Func<long> milliseconds) {
            FinishAll();
            now=milliseconds;
        }
        int Index(object key) {
            for(int i=0;i<tracks.Count;i++) if(ReferenceEquals(tracks[i].Key,key)) return i;
            return -1;
        }
        internal bool Running(object key) { return Index(key)>=0; }
        internal void Cancel(object key) {
            int index=Index(key);
            if(index<0) return;
            tracks.RemoveAt(index);
            if(tracks.Count==0) timer.Stop();
        }
        internal void Start(object key,int milliseconds,Action<double> update) {
            if(disposed) return;
            int index=Index(key);
            if(!Enabled || milliseconds<=0) {
                if(index>=0) Cancel(key);
                update(1);
                return;
            }
            var item=new Track { Key=key, Start=now(), Duration=milliseconds, Paint=update };
            if(index>=0) tracks[index]=item;
            else tracks.Add(item);
            if(!timer.Enabled) timer.Start();
            update(0);
        }
        internal void Advance() {
            long time=now();
            // A completion may synchronously hide a control or start another
            // transition. Never deliver a stale frame to a replaced track.
            if(pending.Count>0) return;
            pending.AddRange(tracks);
            try {
                foreach(var item in pending) {
                    int index=tracks.IndexOf(item);
                    if(index<0) continue;
                    double x=Math.Max(0,(time-item.Start)/(double)item.Duration);
                    if(x>=1) tracks.RemoveAt(index);
                    item.Paint(x>=1 ? 1 : 1-(1-x)*(1-x)*(1-x));
                }
            } finally { pending.Clear(); }
            if(!disposed && tracks.Count==0) timer.Stop();
        }
        internal void Finish(object key) {
            int index=Index(key);
            if(index<0) return;
            var item=tracks[index];
            Cancel(key);
            item.Paint(1);
        }
        internal void FinishAll() {
            if(finishing || disposed || tracks.Count==0) return;
            finishing=true;
            timer.Stop();
            try {
                while(tracks.Count>0) Finish(tracks[tracks.Count-1].Key);
            } finally { finishing=false; }
        }
        public void Dispose() {
            if(disposed) return;
            disposed=true;
            tracks.Clear();
            timer.Dispose();
        }
    }

    public sealed partial class MainForm {
        readonly MotionClock motion=new MotionClock();
        readonly object pageTransition=new object();
        bool allowMotion;
        [DllImport("user32.dll",SetLastError=true)]
        static extern bool SystemParametersInfo(uint action,uint unused,out int value,uint flags);
        void ReadMotionPreference() {
            int animate;
            // SPI_GETCLIENTAREAANIMATION follows Windows Accessibility > Visual effects.
            allowMotion=!testSource && !snapshotOnly && !SystemInformation.HighContrast &&
                SystemParametersInfo(0x1042,0,out animate,0) && animate!=0;
            SyncMotion();
        }
        void SyncMotion() {
            motion.Enabled=allowMotion && settings.Animations && !displayOff && !suspended &&
                Visible && WindowState!=FormWindowState.Minimized && !Disposing && !IsDisposed;
        }
        internal MotionClock MotionForTesting { get { return motion; } }
        internal void AllowMotionForTesting() {
            if(!testSource) throw new InvalidOperationException();
            allowMotion=true;
            SyncMotion();
        }
        void AnimatePage(int old,int next) {
            if(!motion.Enabled || old==next) return;
            var page=pages[next];
            int anchor=page.Left;
            int delta=ScaleUnits(17)*(next>old?1:-1);
            // Slide the live page in the existing gutter. Native controls keep
            // their focus and hit targets. No copies of the desktop are made.
            motion.Start(pageTransition,195,delegate(double t) {
                int left=anchor+(int)Math.Round(delta*(1-t));
                if(page.Left!=left) page.Left=left;
                if(t==1) page.Invalidate(true);
            });
        }
        void RevealChart() {
            if(!motion.Enabled || !chart.Visible) return;
            motion.Start(chart,235,delegate(double t) {
                chart.Reveal=t;
                chart.Invalidate();
            });
        }
    }
}
