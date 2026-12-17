using System;
using System.Linq;
using System.Windows.Forms;
using DerrickBatteryDesk;

static class LanguageTests {
    static void Click(MainForm form,string name) {
        ((Button)form.Controls.Find(name,true)[0]).PerformClick();
        Application.DoEvents();
    }
    static string FindHan(Control parent) {
        foreach(Control c in parent.Controls) {
            if(!c.Visible || c.Name=="LanguageToggle") continue;
            if(c.Text.Any(ch=>ch>='一' && ch<='鿿')) return c.Text;
            string bad=FindHan(c);
            if(bad!=null) return bad;
        }
        return null;
    }
    internal static void Run(MainForm form,Action<bool,string> check) {
        check(form.Controls.Find("OpenPack",true).Length==0,"No redundant model button");
        var sample=SelfUsage.Calculate(60,10000000,14400000000L,13400000000L,5,157286400);
        check(sample!=null && Math.Abs(sample.EstimatedCpuWatts.Value-.05)<.00001 &&
            Math.Abs(sample.CpuPercent-100.0/1440)<.00001 && sample.WorkingSetMiB==150,
            "App CPU time uses total system time, watts use non-idle share");
        check(!SelfUsage.Calculate(60,100,20000,16000,null,0).EstimatedCpuWatts.HasValue &&
              !SelfUsage.Calculate(60,0,20000,16000,5,0).EstimatedCpuWatts.HasValue &&
              !SelfUsage.Calculate(60,100,20000,16000,double.NaN,0).EstimatedCpuWatts.HasValue &&
              SelfUsage.Calculate(300,100,20000,16000,5,0)==null,"No invented watts on missing sensor, timer resolution or sleep gap");
        var plot=(EnergyChart)form.Controls.Find("PowerPlot",true)[0];
        int range=plot.Minutes;
        Click(form,"Section3");
        Click(form,"LanguageToggle");
        check(Ui.English && EnergyChart.Tick(60,3600)=="-1 h" && Budget.Duration(1.5)=="1h 30m","English graph and duration");
        check(Budget.Duration(0.01)=="< 1 min","Short nonzero estimates remain visible in English");
        var charging=new PowerMeter().Add(new BatteryState{Present=1,Ac=1,Charging=1,Maximum=98000,Remaining=87000,Rate=23000},1);
        check(charging.DisplayBatteryFlow=="Charging "+23.0.ToString("0.0")+" W" && charging.DisplayChargeState=="Charging",
            "Charging flow localized on demand");
        var gap=new PowerMeter().Add(new BatteryState{Present=1,Ac=1,Charging=1,Maximum=99900,Remaining=96940,Rate=0},1);
        check(gap.DisplayChargeState=="Charging" && gap.DisplayBatteryFlow=="Charging · — W",
            "Missing charge wattage keeps the English headline and omits the number");
        check(SystemEstimate.DescribeState(4,true)=="dGPU D3 low power","English GPU label");
        foreach(int page in new[]{3,1,2,0}) {
            Click(form,"Section"+page);
            string untranslated=FindHan(form);
            check(untranslated==null,"Localized visible page "+page+" "+untranslated);
            if(page!=2) EnergyViewTests.Render(form,"en-"+page);
        }
        Click(form,"ChartSwitch");
        check(FindHan(form)==null && plot.Minutes==range,"Power history keeps range across language switch");
        EnergyViewTests.Render(form,"en-power");
        Click(form,"ChartSwitch");
        // A shareable sample uses a solid background and fictional battery data.
        var glass=(CheckBox)form.Controls.Find("FrostToggle",true)[0];
        var header=(HardwareToggle)form.Controls.Find("HardwareToggle",true)[0];
        string model=header.Model;
        bool wasFrosted=glass.Checked;
        try {
            glass.Checked=false;
            header.Model="Notebook";
            header.Invalidate();
            Application.DoEvents();
            EnergyViewTests.Render(form,"example");
        } finally {
            header.Model=model;
            header.Invalidate();
            glass.Checked=wasFrosted;
        }
        using(var viewer=new PackWindow(form.Icon)) {
            check(viewer.Controls.Find("ResetOrbit",true)[0].Text=="Reset view","English 3D controls");
            Click(form,"Section3");
            Click(form,"LanguageToggle");
            viewer.RefreshLanguage();
            check(!Ui.English && viewer.Controls.Find("ResetOrbit",true)[0].Text=="复位视角","Restore Chinese without restarting");
        }
        Click(form,"Section0");
        check(gap.DisplayChargeState=="充电中" && gap.DisplayBatteryFlow=="充电功率待更新",
            "Missing charge wattage relocalizes without resampling");
        check(form.Controls.Find("Section0",true)[0].Text=="能耗" && form.DesktopAttachedForTesting,
            "Language round trip stays attached to desktop");
    }
}
