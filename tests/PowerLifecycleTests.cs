using System;
using System.Diagnostics;
using System.Threading;
using System.Windows.Forms;
using DerrickBatteryDesk;

static class PowerLifecycleTests {
    public static void Run(Action<bool,string> check) {
        CheckLogo(check);
        double seconds=0; bool fail=false;
        var s=new BatteryState { Present=1,Discharging=1,Maximum=92000,Remaining=80000,Rate=0x80000000 };
        using(var form=new MainForm(true,delegate { if(fail) throw new InvalidOperationException("test transient read failure"); return s; },()=>seconds)) {
            form.Show(); Application.DoEvents();
            for(int i=1;i<=8;i++) {
                seconds=i*15; s.Remaining=(uint)(80000-i*75);
                form.DisplayStateForTesting(false); form.PollForTesting();
            }
            check(form.ReadingForTesting.Watts.HasValue,"Repeated display-on notifications preserve capacity history");
            double span=form.ReadingForTesting.SpanSeconds;
            form.ReturnToDesktop(); Application.DoEvents(); form.OpenPanel(); Application.DoEvents();
            check(form.ReadingForTesting!=null && form.ReadingForTesting.SpanSeconds>=span,
                "Native desktop/panel handle recreation preserves estimate");
            form.AuxiliaryFailureForTesting();
            seconds+=15; s.Remaining-=75; form.PollForTesting();
            check(form.ReadingForTesting.Watts.HasValue,"Auxiliary feature failure does not erase measurement window");
            fail=true; seconds+=15; form.PollForTesting();
            check(form.ReadingForTesting==null,"Failed battery read hides stale watts");
            check(((BatteryLogo)form.Controls.Find("AppIcon",true)[0]).Frame==0 &&
                !form.TrayTextForTesting.Contains("%"),"Unavailable data never leaves a stale percentage");
            fail=false; seconds+=15; s.Remaining-=150; form.PollForTesting();
            check(form.ReadingForTesting.Watts.HasValue,"One transient read failure preserves a valid short-gap history");
            form.DisplayStateForTesting(true);
            check(!form.SamplingEnabledForTesting,"Actual display-off stops sampling");
            form.DisplayStateForTesting(false); Application.DoEvents();
            check(form.ReadingForTesting!=null && !form.ReadingForTesting.Watts.HasValue,"Actual display-on starts a fresh bright-screen window");
            for(int i=1;i<=8;i++) { seconds+=15; s.Remaining-=75; form.PollForTesting(); }
            form.SuspendForTesting(false); form.SuspendForTesting(false); form.PollForTesting();
            check(form.ReadingForTesting.Watts.HasValue,"Duplicate resume messages do not reset active session");
            form.SuspendForTesting(true); check(!form.SamplingEnabledForTesting,"Suspend stops polling");
            form.SuspendForTesting(false); Application.DoEvents();
            check(form.ReadingForTesting!=null && !form.ReadingForTesting.Watts.HasValue,"Real resume clears pre-sleep measurements");
            form.EndTest();
        }
        seconds=0; s.Ac=1;
        using(var form=new MainForm(true,()=>s,()=>seconds)) {
            form.Show(); Application.DoEvents();
            seconds=0.5; s.Ac=0;
            form.NotifyPowerForTesting(); Application.DoEvents();
            check(form.ReadingForTesting.Ac,"Rapid power notification is initially coalesced");
            seconds=1.1; var wait=Stopwatch.StartNew();
            while(wait.ElapsedMilliseconds<1800 && form.ReadingForTesting.Ac) { Application.DoEvents(); Thread.Sleep(10); }
            check(!form.ReadingForTesting.Ac,"Coalesced unplug is read by trailing timer within two seconds");
            form.EndTest();
        }
    }

    static void CheckLogo(Action<bool,string> check) {
        check(BatteryLogo.Percent(null)==-1 && BatteryLogo.Percent(new PowerReading { Valid=true,FullWh=0 })==-1 &&
            BatteryLogo.Percent(new PowerReading { Valid=true,FullWh=100,RemainingWh=double.NaN })==-1 &&
            BatteryLogo.Percent(new PowerReading { Valid=true,FullWh=50,RemainingWh=51 })==-1,
            "Invalid capacities are never displayed as empty or full");
        var s=new BatteryState {Present=1,Maximum=80000,Remaining=40000,Discharging=1,Rate=unchecked((uint)-10500)};
        double time=0;
        using(var form=new MainForm(false,()=>s,()=>time)) {
            form.Show(); Application.DoEvents();
            var logo=(BatteryLogo)form.Controls.Find("AppIcon",true)[0];
            var half=form.TrayIconForTesting;
            check(logo.Frame==51 && logo.Small==half && form.TrayTextForTesting.Contains("50%") &&
                form.TrayTextForTesting.Contains(40.0.ToString("0.0")+"/"+80.0.ToString("0.0")+" Wh"),
                "The header, tray and tooltip use remaining capacity over actual full capacity");
            s.Remaining=39990; time++; form.PollForTesting();
            check(half==form.TrayIconForTesting,"Same rounded percent keeps the cached native icon");
            s.Ac=1; s.Charging=1; s.Discharging=0; s.Rate=0; time++; form.PollForTesting();
            check(logo.Frame==152 && half!=form.TrayIconForTesting && form.TrayTextForTesting.Contains("50%"),
                "Plugging in toggles the bolt without requiring a nonzero charge rate");
            s.Remaining=79990; time++; form.PollForTesting();
            check(logo.Frame==201 && form.TrayTextForTesting.Contains("99%") &&
                Budget.Duration(0.01)=="不足 1 分钟","Finite charge time under a minute does not imply a full battery");
            s.Remaining=80000; time++; form.PollForTesting();
            check(logo.Frame==202 && form.TrayTextForTesting.Contains("100%"),"Full charge reaches the final AC frame");
            s.Remaining=0; s.Ac=0; s.Charging=0; s.Discharging=1; time++; form.PollForTesting();
            check(logo.Frame==1 && form.TrayTextForTesting.Contains("0%"),"Measured zero has its own frame");
            form.EndTest();
        }
        bool ok=true;
        for(int i=0;i<=202;i++) {
            using(var large=BatteryLogo.Decode(i,false))
            using(var small=BatteryLogo.Decode(i,true))
            using(var ico=BatteryLogo.ToIcon(small,24)) {
                ok &= large.Width==96 && small.Width==48 && ico.Width==24 && large.GetPixel(0,0).A==0;
                if(i==26 || i==76 || i==152 || i==202) {
                    string file=System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"tray-"+i+".png");
                    using(var trayImage=ico.ToBitmap()) trayImage.Save(file,System.Drawing.Imaging.ImageFormat.Png);
                }
            }
        }
        check(ok,"All 406 SVG-derived logo frames decode and convert to tray icons");
    }
}
