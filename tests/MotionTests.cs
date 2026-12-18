using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using DerrickBatteryDesk;

static class MotionTests {
    static T Find<T>(MainForm f,string name) where T:Control {
        return (T)f.Controls.Find(name,true)[0];
    }
    static void Press(MainForm f,string key) { Find<Button>(f,key).PerformClick(); }
    static void PumpUntil(Func<bool> ready) {
        var watch=Stopwatch.StartNew();
        while(!ready() && watch.ElapsedMilliseconds<3500) {
            Application.DoEvents();
            Thread.Sleep(5);
        }
        if(!ready()) throw new TimeoutException("UI did not settle");
    }
    static BatteryState Sample() {
        return new BatteryState {Present=1,Discharging=1,Maximum=80000,Remaining=52800,Rate=unchecked((uint)-11200)};
    }
    static HardwareSnapshot Example() {
        return new HardwareSnapshot { Model="Notebook", Cpu="Example CPU", Cores=8, Threads=16, Memory="32 GB",
            Drives=new[]{"SSD · 1 TB"} };
    }

    internal static void Run(Action<bool,string> check) {
        long ms=0;
        using(var m=new MotionClock(()=>ms)) {
            object a=new object(),b=new object();
            double x=-1,y=-1;
            m.Start(a,300,t=>x=t);
            check(x==1 && !m.Active,"Reduced motion settles synchronously");
            m.Enabled=true;
            m.Start(a,200,t=>x=t); m.Start(b,100,t=>y=t);
            ms=50; m.Advance();
            check(x>0 && x<y && y<1 && m.Active,"A shared clock advances independent transitions");
            double prev=x;
            m.Start(a,100,t=>x=prev*(1-t)); ms=100; m.Advance();
            check(x>0 && x<prev && y==1 && !m.Running(b),"Interrupted transitions replace the previous callback");
            m.Enabled=false;
            check(x==0 && !m.Active && !m.Running(a),"Disabling motion stops the timer and commits endpoints");
            m.Enabled=true;
            m.Start(a,100,delegate(double t){ if(t==1) m.Start(b,80,p=>y=1-p); });
            m.Start(b,200,t=>y=t);
            ms+=100; m.Advance();
            check(y==1 && m.Running(b),"A replaced track cannot overwrite a completion callback");
            ms+=100; m.Advance();
            check(y==0 && !m.Active,"A chained transition stops after the final frame");
        }
        var raw=Sample();
        double seconds=0;
        using(var f=new MainForm(false,()=>raw,()=>seconds)) {
            f.ReadHardware=Example;
            f.Show(); Application.DoEvents();
            f.AllowMotionForTesting();
            var m=f.MotionForTesting;
            m.SetTimeSource(()=>ms);
            Action<int> step=delta=>{ms+=delta; m.Advance();};
            var page=Find<Panel>(f,"Page1");
            var toggle=Find<CheckBox>(f,"MotionToggle");
            var chart=Find<EnergyChart>(f,"PowerPlot");
            var bar=Find<LevelBar>(f,"ChargeBar");
            var battery=Find<StatusButton>(f,"Section1");
            int anchor=page.Left, builds=f.GlassBuilds, polls=f.SampleCountForTesting;
            Press(f,"Section1"); step(50);
            check(m.Active && page.Left>anchor && battery.SelectionProgress>0 && battery.SelectionProgress<1 &&
                bar.DisplayLevel>0 && bar.DisplayLevel<.66,"Entering Battery slides the page, selects its tab and fills the charge bar");
            Press(f,"Section3"); step(20); Press(f,"Section1"); step(300);
            check(page.Left==anchor && page.Visible && battery.Selected && bar.DisplayLevel==.66 &&
                !m.Active && f.GlassBuilds==builds && polls==f.SampleCountForTesting,
                "Rapid tab switching preserves geometry, readings and wallpaper");
            Press(f,"Section0"); step(300);
            Press(f,"ChartSwitch"); step(35);
            check(chart.Reveal>0 && chart.Reveal<1 && m.Running(chart),"The chart reveals on demand");
            int samples=chart.HistoryCount;
            Press(f,"Minutes15"); step(25); Press(f,"BatteryPower"); step(280);
            check(chart.Reveal==1 && chart.HistoryCount==samples && chart.Battery && !m.Active,
                "Range and channel changes preserve samples and finish at the latest selection");
            Press(f,"HardwareToggle"); PumpUntil(()=>!f.HardwarePending);
            builds=f.GlassBuilds;
            step(45);
            int partial=f.HardwareVisibleHeight;
            check(partial>0 && partial<f.HardwareFullHeight,"Hardware rows reveal progressively");
            Press(f,"HardwareToggle"); step(40);
            check(f.HardwareVisibleHeight<partial && f.HardwareVisibleHeight>0 && builds==f.GlassBuilds,
                "Midway collapse reverses without a wallpaper rebuild");
            step(300);
            check(f.HardwareVisibleHeight==0 && f.Controls[0].Height==f.CollapsedHeight && !m.Active,
                "Collapse restores the original height and stops the clock");
            Press(f,"Section3"); step(10);
            toggle.Checked=false;
            check(!m.Active && Find<Panel>(f,"Page3").Left==anchor,"Animation switch finishes an in-flight page");
            Press(f,"Section0");
            check(!m.Active && Find<Panel>(f,"Page0").Left==anchor,"Disabled transitions never arm a timer");
            toggle.Checked=true;
            var icon=Find<BatteryLogo>(f,"AppIcon");
            raw.Ac=1; raw.Charging=1; raw.Discharging=0; raw.Rate=8000;
            seconds++; f.PollForTesting(); step(55);
            check(icon.Inset>0 && icon.Frame==168,"AC change acknowledges the new icon without delaying its reading");
            step(500);
            seconds++; f.PollForTesting();
            check(icon.Inset==0 && !m.Active,"Repeated power samples leave the animation timer stopped");
            Press(f,"Section1"); f.DisplayStateForTesting(true);
            check(!m.Active && !m.Enabled && page.Left==anchor,"Display off settles outstanding motion");
            f.DisplayStateForTesting(false);
            Press(f,"Section0"); f.SuspendForTesting(true);
            check(!m.Active && !m.Enabled,"Suspend leaves no motion timer");
            f.SuspendForTesting(false);
            m.SetTimeSource(RealTime());
            Press(f,"Section3");
            bool began=m.Active;
            PumpUntil(()=>!m.Active);
            check(began && !m.Active && Find<Panel>(f,"Page3").Left==anchor,"A real Windows timer settles without manual ticks");
            f.EndTest();
        }
    }
    static Func<long> RealTime() {
        var watch=Stopwatch.StartNew();
        return ()=>watch.ElapsedMilliseconds;
    }

    // Render deterministic frames from the live controls. The fixture uses
    // synthetic data, no wallpaper and no process list or desktop captures.
    internal static void Preview() {
        var raw=Sample();
        double seconds=0;
        long ms=0;
        int frame=0;
        using(var f=new MainForm(false,()=>raw,()=>seconds)) {
            f.ReadHardware=Example;
            f.Show(); Application.DoEvents();
            Find<CheckBox>(f,"FrostToggle").Checked=false;
            Find<HardwareToggle>(f,"HardwareToggle").Model="Notebook";
            var m=f.MotionForTesting;
            f.AllowMotionForTesting(); m.SetTimeSource(()=>ms);
            string path=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"motion");
            Directory.CreateDirectory(path);
            Action<int> capture=duration=>{
                for(int n=0;n<duration;n+=40) {
                    m.Advance();
                    using(var bitmap=new Bitmap(f.ClientSize.Width,f.ClientSize.Height)) {
                        f.DrawToBitmap(bitmap,f.ClientRectangle);
                        bitmap.Save(Path.Combine(path,(frame++).ToString("D3")+".png"),ImageFormat.Png);
                    }
                    ms+=40;
                }
            };
            capture(80);
            Press(f,"Section1"); capture(320);
            Press(f,"HardwareToggle"); PumpUntil(()=>!f.HardwarePending); capture(320);
            Press(f,"HardwareToggle"); capture(240);
            Press(f,"Section3"); capture(280);
            Press(f,"Section0"); capture(280);
            Press(f,"ChartSwitch");
            for(int i=1;i<=60;i++) {
                seconds+=5;
                raw.Rate=unchecked((uint)-(int)(12300+2400*Math.Sin(i*.33)+900*Math.Cos(i*.7)+((i*11)%9)*320));
                raw.Remaining-=18;
                f.PollForTesting();
            }
            capture(320);
            Press(f,"Minutes15"); capture(280);
            Press(f,"ChartSwitch"); capture(280);
            f.EndTest();
            Console.WriteLine("Rendered "+frame+" frames");
        }
    }
}
