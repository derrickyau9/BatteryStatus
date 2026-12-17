using System;
using System.Collections.Generic;
using System.Drawing;
using System.Diagnostics;
using System.Windows.Forms;
using DerrickBatteryDesk;

static class HardwareTests {
    static void Press(MainForm form,string name) {
        ((Button)form.Controls.Find(name,true)[0]).PerformClick();
        Application.DoEvents();
    }
    static void WaitForHardware(MainForm form,Action<bool,string> check) {
        var sw=Stopwatch.StartNew();
        while(form.HardwarePending && sw.ElapsedMilliseconds<25000) {
            Application.DoEvents(); System.Threading.Thread.Sleep(15);
        }
        check(!form.HardwarePending,"Hardware read completed asynchronously");
    }
    internal static void Run(MainForm form,Action<bool,string> check) {
        check(HardwareSnapshot.SelectModel("Part Number","Example Laptop","Example Laptop")=="Example Laptop" &&
            HardwareSnapshot.SelectModel("Model X","Consumer","1.0")=="Model X" &&
            HardwareSnapshot.SelectModel("To Be Filled By O.E.M.","Default string","Unknown")=="",
            "Model uses the current firmware and discards placeholders");
        check(HardwareSnapshot.ClassifyGpu(@"PCI\VEN_8086&DEV_0000","Graphics",false)==HardwareSnapshot.GpuType.Unspecified &&
            HardwareSnapshot.ClassifyGpu(@"PCI\VEN_1002&DEV_0000","Radeon RX 6600M",false)==HardwareSnapshot.GpuType.Discrete &&
            HardwareSnapshot.ClassifyGpu(@"PCI\VEN_1002&DEV_0000","Radeon 780M",false)==HardwareSnapshot.GpuType.Integrated &&
            HardwareSnapshot.ClassifyGpu(@"PCI\VEN_1002&DEV_0000","Radeon 9999M",false)==HardwareSnapshot.GpuType.Unspecified &&
            HardwareSnapshot.ClassifyGpu(@"ACPI\X","Graphics",true)==HardwareSnapshot.GpuType.Unspecified,
            "Unknown adapters do not inherit another GPU's type");
        check(!HardwareSnapshot.IsNpu("General compute accelerator") && HardwareSnapshot.IsNpu("Example NPU"),
            "Compute class alone does not imply NPU");
        var button=(HardwareToggle)form.Controls.Find("HardwareToggle",true)[0];
        var body=(Panel)form.Controls.Find("HardwareSummary",true)[0];
        var credit=form.Controls.Find("Attribution",true)[0];
        var plot=(EnergyChart)form.Controls.Find("PowerPlot",true)[0];
        int minutes=plot.Minutes;
        var collapsed=form.ClientSize;
        int initialY=credit.Parent.Top;
        check(!button.Expanded && !body.Visible && form.HardwareReads==0,"Hardware stays unloaded until first open");
        check(button.Parent.Bottom<=credit.Parent.Top,"Summary starts above the attribution");
        button.PerformClick();
        button.PerformClick();
        check(!button.Expanded && !body.Visible && form.ClientSize==collapsed,"Closing while reading restores original geometry");
        WaitForHardware(form,check);
        check(form.Controls.Find("HardwareValue0",true).Length==1 && !body.Visible && form.HardwareReads==1,
            "Late hardware response does not reopen a collapsed summary");
        Press(form,"HardwareToggle");
        WaitForHardware(form,check);
        check(form.HardwareReads==2,"Reopening requests a fresh hardware snapshot");
        check(button.Expanded && body.Visible && body.Bottom<=credit.Parent.Top && body.Top>=button.Parent.Bottom &&
            credit.Parent.Bottom<=body.Parent.Height && initialY+body.Height==credit.Parent.Top,
            "Expanded hardware details clear the tab content and footer");
        check(form.DesktopAttachedForTesting && form.ClientSize.Height<=Screen.PrimaryScreen.WorkingArea.Height,
            "Summary stays on the desktop and inside working area");
        EnergyViewTests.Render(form,"spec-zh");
        Press(form,"Section3");
        Press(form,"LanguageToggle");
        check(button.Text=="Hardware specs" && button.Expanded && body.Visible &&
            form.Controls.Find("HardwareValue1",true)[0].Text.Length>0,"English hardware summary survives a tab change");
        Press(form,"Section1");
        EnergyViewTests.Render(form,"spec-en");
        int builds=form.GlassBuilds;
        form.PollForTesting();
        check(form.HardwareReads==2 && form.GlassBuilds==builds,"Polling and language changes reuse the same specs and wallpaper");
        Press(form,"HardwareToggle");
        check(!body.Visible && form.ClientSize==collapsed && credit.Parent.Top==initialY &&
            plot.Minutes==minutes && form.DesktopAttachedForTesting,"Collapsing restores the original window and time range");
        EnergyViewTests.Render(form,"spec-closed");
        var read=form.ReadHardware;
        form.ReadHardware=delegate {
            var sample=new HardwareSnapshot {Model="Example PC",Drives=new[]{"Disk A","Disk B"}};
            sample.Graphics.Add(new KeyValuePair<HardwareSnapshot.GpuType,string>(HardwareSnapshot.GpuType.Unspecified,"Adapter A"));
            sample.Graphics.Add(new KeyValuePair<HardwareSnapshot.GpuType,string>(HardwareSnapshot.GpuType.Discrete,"Adapter B"));
            return sample;
        };
        Press(form,"HardwareToggle");
        form.OpenPanel();Application.DoEvents();
        WaitForHardware(form,check);
        check(body.Visible && button.Expanded && !form.DesktopAttachedForTesting,"Expanded summary survives panel transition");
        form.ReturnToDesktop();Application.DoEvents();
        check(body.Visible && button.Expanded && form.DesktopAttachedForTesting && form.HardwareReads==3 &&
            button.Model=="Example PC" && body.Controls["HardwareValue2"].Text=="Adapter A" &&
            body.Controls["HardwareValue7"].Text=="Disk B",
            "Return to desktop keeps the cached hardware visible");
        Press(form,"HardwareToggle");
        form.ReadHardware=delegate { return new HardwareSnapshot(); };
        Press(form,"HardwareToggle");
        WaitForHardware(form,check);
        check(form.HardwareReads==4 && string.IsNullOrEmpty(button.Model) && body.Controls["HardwareValue6"]==null &&
            body.Controls["HardwareValue0"].Text=="—" && body.Controls["HardwareValue2"].Text=="—" &&
            body.Controls["HardwareValue3"].Text=="—" && body.Controls["HardwareValue5"].Text=="—",
            "Lost providers or unplugged devices clear stale values and remove extra rows");
        Press(form,"HardwareToggle");
        form.ReadHardware=read;
        Press(form,"Section3");Press(form,"LanguageToggle");Press(form,"Section0");
        check(form.ClientSize==collapsed && !button.Expanded && !Ui.English,"Hardware round trip preserves layout");
        var bounds=new Rectangle(0,0,1920,1040);
        check(DesktopHost.TopFor(bounds,998,750)+998<=bounds.Bottom-16 &&
              DesktopHost.TopFor(bounds,810,750)==DesktopHost.TopFor(bounds,750,750),
              "Disclosure only shifts upwards when the display runs out of space");
    }
}
