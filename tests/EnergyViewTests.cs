using System;
using System.IO;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using DerrickBatteryDesk;

static class EnergyViewTests {
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd,IntPtr dc);
    [DllImport("gdi32.dll")] static extern uint GetPixel(IntPtr dc,int x,int y);

    // DrawToBitmap uses WM_PRINT, which can hide remnants in the shared WM_PAINT
    // buffer. Read the app's actual layered child after repainting each button.
    static void CheckButtons(MainForm form,Action<bool,string> check) {
        using(var bitmap=new Bitmap(form.ClientSize.Width,form.ClientSize.Height)) {
            form.DrawToBitmap(bitmap,form.ClientRectangle);
            CheckButtons(form,form,bitmap,check);
        }
    }
    static void CheckButtons(MainForm form,Control parent,Bitmap bitmap,Action<bool,string> check) {
        foreach(Control c in parent.Controls) {
            if(!c.Visible) continue;
            var button=c as StatusButton;
            if(button==null) { CheckButtons(form,c,bitmap,check); continue; }
            var origin=form.PointToClient(button.PointToScreen(Point.Empty));
            if(!form.ClientRectangle.Contains(origin)) continue; // Below the fold on short displays.
            uint expected=(uint)ColorTranslator.ToWin32(bitmap.GetPixel(origin.X,origin.Y));
            using(var g=button.CreateGraphics())
            using(var buffer=BufferedGraphicsManager.Current.Allocate(g,button.ClientRectangle))
                buffer.Graphics.Clear(Color.Magenta);
            button.Refresh();
            IntPtr dc=GetDC(button.Handle);
            uint actual;
            try { actual=GetPixel(dc,0,0); }
            finally {ReleaseDC(button.Handle,dc);}
            check(actual==expected && actual!=0xFF00FF,
                "Live button corner repaints over reused buffer: "+button.Text+" ("+actual.ToString("X")+" vs "+expected.ToString("X")+")");
        }
    }
    internal static void Render(MainForm form,string name) {
        string dir=AppDomain.CurrentDomain.BaseDirectory;
        using(var image=new Bitmap(form.ClientSize.Width,form.ClientSize.Height)) {
            form.DrawToBitmap(image,form.ClientRectangle);
            image.Save(Path.Combine(dir,name+".png"));
        }
    }
    internal static void PreviewLive() {
        using(var form=new MainForm(false,snapshotOnly:true)) {
            form.Show(); Application.DoEvents();
            for(int i=0;i<12;i++) {System.Threading.Thread.Sleep(100); Application.DoEvents();}
            Console.WriteLine("Attached="+form.DesktopAttachedForTesting+" WallpaperBuilds="+form.GlassBuilds);
            foreach(int key in new[]{1,3,0}) {
                ((Button)form.Controls.Find("Section"+key,true)[0]).PerformClick();
                Application.DoEvents();
                Render(form,new[]{"overview-live","battery-live","apps-live","settings-live"}[key]);
            }
            var channel=(Button)form.Controls.Find("BatteryPower",true)[0];
            if(!channel.Visible) ((Button)form.Controls.Find("ChartSwitch",true)[0]).PerformClick();
            channel.PerformClick();
            ((Button)form.Controls.Find("Minutes60",true)[0]).PerformClick();
            Application.DoEvents();
            Render(form,"flow-live");
            ((Button)form.Controls.Find("HardwareToggle",true)[0]).PerformClick();
            var sw=System.Diagnostics.Stopwatch.StartNew();
            while(form.HardwarePending && sw.ElapsedMilliseconds<15000) {
                System.Threading.Thread.Sleep(15);
                Application.DoEvents();
            }
            Render(form,"hardware-live");
            form.EndTest();
        }
    }
    internal static void Run(MainForm form, Action<bool,string> check) {
        check(form.Controls.Find("DeskTitle",true)[0].Text=="Battery Status" && Application.ProductName=="Battery Status",
            "Battery Status header and Windows product name agree");
        check(Settings.ValidMinutes(5)==5 && Settings.ValidMinutes(-1)==5 &&
            Settings.ValidMinutes(1440)==1440 && Settings.ValidMinutes(1800)==5,"Keep valid saved ranges, fall back safely for invalid settings");
        var serializer=new System.Web.Script.Serialization.JavaScriptSerializer();
        var old=serializer.Deserialize<Settings>("{\"Reserve\":9,\"Desktop\":true}");
        check(old.SystemMinutes==5 && old.BatteryMinutes==5 && !old.BatteryChart && old.Reserve==9,
            "Older settings preserve reserve and acquire default chart ranges");
        check(EnergyChart.Tick(1,45)=="-45 秒" && EnergyChart.Tick(15,540)=="-9 分" &&
            EnergyChart.Tick(1440,86400)=="-24 小时" && EnergyChart.Tick(480,0)=="现在","Seconds, minutes and hours match selected window");
        foreach(string name in new[]{"Battery","Apps","Bolt","Clock","Settings","Average","Rated","Over"})
            check(Palette.Image(name).Width>0,"Embedded SVG render loads: "+name);
        check(typeof(Palette).Assembly.GetManifestResourceNames().Length==15 &&
            typeof(Palette).Assembly.GetManifestResourceInfo("BatteryStatus.frames")!=null &&
            typeof(Palette).Assembly.GetManifestResourceInfo("Symbols.Bolt.png")!=null &&
            typeof(Palette).Assembly.GetManifestResourceInfo("P16.Orbit.gz")!=null,"App icon and live levels, eight UI symbols, four P16 renders and the orbit mesh");
        check(form.Icon==AppIcons.Window && form.Controls.Find("AppIcon",true).Length==1 &&
            AppIcons.Header.Width==128 && AppIcons.Tray.Width>0 && AppIcons.Tray.Height==AppIcons.Tray.Width,
            "Window, desktop and tray use the embedded Battery Status icon");
        foreach(int size in new[]{16,20,24,32,40,48,64,96,128}) {
            using(var icon=AppIcons.Load(size))
            using(var bitmap=icon.ToBitmap()) {
                Color center=bitmap.GetPixel(size/2,size/2);
                Color tile=bitmap.GetPixel(size/4,size/4);
                check(bitmap.Width==size && bitmap.Height==size && center.A>240 && center.R>200 &&
                    tile.A>240 && tile.G>100 && tile.G>tile.R && tile.G>tile.B &&
                    bitmap.GetPixel(0,0).A<128,"Native icon rounded corner and green color at "+size+" px");
            }
        }
        foreach(string name in new[]{"Cutaway","Standby","Internal","Exterior"})
            using(var art=PackView.ScaleArt(name,new Size(160,120))) check(art.Width==160,"Blender asset loads: "+name);
        CheckPack(form,check);
        check(form.Controls.Find("Attribution",true)[0].Text=="Battery Status   ·   Derrick Yao","Footer contains only the product and author");
        int before=form.GlassBuilds;
        for(int i=0;i<5;i++) form.PollForTesting();
        check(before==form.GlassBuilds,"Polling never rebuilds the wallpaper");
        string[] pages={"trip","battery","apps","settings","trip-again"};
        for(int i=0;i<pages.Length;i++) {
            var tab=(StatusButton)form.Controls.Find("Section"+(i%4),true)[0];
            tab.PerformClick();Application.DoEvents();
            check(tab.Visible && tab.Selected && form.DesktopAttachedForTesting,"Switch desktop tab: "+pages[i]);
            CheckButtons(form,check);
            if(i==3) {
                var toggle=(CheckBox)form.Controls.Find("FrostToggle",true)[0];
                toggle.Checked=false;
                check(!((FrostPanel)form.Controls[0]).HasSurface,"Disabling glass releases its cache");
                CheckButtons(form,check);
                toggle.Checked=true;
                check(form.GlassBuilds==(before>0 ? before+1 : 0),"Glass toggle rebuilds once or respects system transparency");
            }
            if(i!=2) Render(form,pages[i]);
            if(i==1) OrbitTests.Desktop(form,check);
        }
        ((Button)form.Controls.Find("ChartSwitch",true)[0]).PerformClick();Application.DoEvents();
        Render(form,"watts");
        var mainPlot=(EnergyChart)form.Controls.Find("PowerPlot",true)[0];
        int n=mainPlot.HistoryCount;
        Action<string> click=delegate(string name) {
            var button=(StatusButton)form.Controls.Find(name,true)[0];
            button.PerformClick();
            Application.DoEvents();
            check(button.Visible && button.Selected,"Selected visible chart option "+name);
        };
        click("Minutes15");
        click("BatteryPower");
        check(mainPlot.Minutes==5 && mainPlot.Battery,"Separate default window for battery");
        foreach(var minute in Settings.Ranges) click("Minutes"+minute);
        click("Minutes480");
        click("SystemPower");
        check(mainPlot.Minutes==15 && !mainPlot.Battery,"Switching to system restores 15 minutes");
        click("BatteryPower");
        check(mainPlot.Minutes==480 && mainPlot.Battery && mainPlot.HistoryCount>=n,"Battery remembers eight hours without clearing samples");
        CheckButtons(form,check);
        Render(form,"battery-watts");
        ((Button)form.Controls.Find("ChartSwitch",true)[0]).PerformClick();Application.DoEvents();
        check(!form.Controls.Find("Minutes480",true)[0].Visible,"Forecast hides time range buttons");
        Render(form,"forecast-return");
        LanguageTests.Run(form,check);
        HardwareTests.Run(form,check);
        using(var chart=new EnergyChart()) {
            var r=new PowerReading {Valid=true,FullWh=100,RemainingWh=75,Watts=20};
            for(int i=0;i<=500;i++)chart.UpdateData(r,null,i,true);
            chart.UpdateData(r,null,500,false);
            check(chart.HistoryCount==501 && chart.MeanWatts==20,"Store longer than five minutes, no duplicate on mode switch");
            r.Ac=true;r.EstimatedSystemWatts=33;chart.UpdateData(r,null,501,true);
            check(chart.HistoryCount==502 && chart.MeanWatts==20,"DC samples retained, no integration across AC transition");
            r.EstimatedSystemWatts=null;chart.UpdateData(r,null,502,true);
            check(chart.HistoryCount==503 && chart.MeanWatts==20,"Missing AC estimate never plots a false zero");
            chart.UpdateData(r,null,502,true,true,1);
            check(chart.Battery && chart.Minutes==1 && chart.HistoryCount==503,"New channel binds to same sample");
            chart.UpdateData(r,null,565,true,true,1);
            check(!chart.MeanWatts.HasValue,"Old points expire from one-minute battery window");
            chart.UpdateData(r,null,565,true,false,15);
            check(chart.MeanWatts==20,"Longer window restores earlier valid samples");
            chart.Reset();
            var meter=new PowerMeter();
            for(int i=0;i<=60;i++) {
                var state=new BatteryState {Present=1,Ac=1,Maximum=100000,Remaining=75000};
                if(i<20) { state.Charging=1;state.Rate=18000; }
                if(i>30) { state.Discharging=1;state.Rate=unchecked((uint)-9000); }
                chart.UpdateData(meter.Add(state,1000+i),null,1000+i,true,true,1);
            }
            check(Math.Abs(chart.MeanWatts.Value+1.425)<.0001 && chart.CoveredSeconds==60,
                "Net power across charging, standby and assistance in the one-minute window");
            chart.BackColor=Palette.Surface;
            chart.Size=new Size(684,231);
            using(var bitmap=new Bitmap(chart.Width,chart.Height)) {
                chart.DrawToBitmap(bitmap,chart.ClientRectangle);
                bitmap.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"signed-test.png"));
            }
        }
    }
    static void CheckPack(MainForm form,Action<bool,string> check) {
        using(var viewer=new PackWindow(form.Icon)) {
            viewer.ClientSize=new Size(1000,990);
            viewer.Show();Application.DoEvents();
            var image=(PackView)viewer.Controls.Find("LargePack",true)[0];
            var sample=new PowerReading {Valid=true,FullWh=100,RemainingWh=50};
            int green=0;
            foreach(int percent in new[]{0,5,50,100}) {
                sample.RemainingWh=percent;
                viewer.SetReading(sample,5);
                Application.DoEvents();
                using(var frame=new Bitmap(image.Width,image.Height)) {
                    image.DrawToBitmap(frame,image.ClientRectangle);
                    int n=0,amber=0;
                    for(int y=frame.Height/2;y<frame.Height;y+=2) for(int x=0;x<frame.Width;x+=2) {
                        var pixel=frame.GetPixel(x,y);
                        if(pixel.G>130 && pixel.G>1.22*pixel.B && pixel.G>1.35*pixel.R)n++;
                        if(pixel.R>190 && pixel.G>104 && pixel.B<62)amber++;
                    }
                    check(percent==0?n<10:percent==5?amber>50:percent==50?n>200: n>green*1.7,
                        "Pack fill at "+percent+"% (green "+n+", amber "+amber+")");
                    green=n;
                    frame.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"charge-"+percent+".png"));
                }
            }
            int renders=image.Builds;
            for(int i=0;i<8;i++) {viewer.SetReading(sample,5);image.Refresh();}
            check(image.Builds==renders,"Repeated meter updates reuse the cached image");
            foreach(int i in new[]{1,2,0}) {
                var tab=(StatusButton)viewer.Controls.Find("View"+i,true)[0];
                tab.PerformClick();Application.DoEvents();
                check(image.View==i && tab.Selected,"Expanded P16 view "+i);
                using(var frame=new Bitmap(viewer.Width,viewer.Height)) {
                    viewer.DrawToBitmap(frame,new Rectangle(Point.Empty,viewer.Size));
                    frame.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"detail-"+i+".png"));
                }
            }
            OrbitTests.Run(viewer,image,check);
            viewer.Close();
            check(viewer.IsDisposed && image.IsDisposed,"Closing the large view disposes its graphics control");
        }
    }
}
