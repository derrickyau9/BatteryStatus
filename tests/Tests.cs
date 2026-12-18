using System;
using System.Diagnostics;
using System.Threading;
using System.Windows.Forms;
using DerrickBatteryDesk;
class Tests {
    static bool ContainsText(Control root, string value) {
        if (root.Text.Contains(value)) return true;
        foreach(Control c in root.Controls) if (ContainsText(c,value)) return true;
        return false;
    }
    static bool VisibleLabel(Control root,string value) {
        foreach(Control c in root.Controls) {
            if(c.Visible && c is Label && c.Text.Contains(value)) return true;
            if(VisibleLabel(c,value)) return true;
        }
        return false;
    }
    static Control FindHeader(Control root) {
        if(root is Label && root.Name=="DeskTitle") return root;
        foreach(Control child in root.Controls) { var found=FindHeader(child); if(found!=null) return found; }
        return null;
    }
    static bool HasVisibleContent(Control root) {
        foreach(Control child in root.Controls) {
            if(child is Label && child.Name=="DeskTitle") {
                Console.WriteLine("Header: visible="+child.Visible+", handle="+child.IsHandleCreated+", bounds="+child.Bounds);
                return child.Visible && child.IsHandleCreated && child.Width>0 && child.Height>0;
            }
            if(HasVisibleContent(child)) return true;
        }
        return false;
    }
    static int count;
    static void Check(bool pass, string name) { if (!pass) throw new Exception("FAIL: " + name); count++; Console.WriteLine("PASS: " + name); }
    static bool Near(double? actual, double expected, double tolerance) { return actual.HasValue && Math.Abs(actual.Value - expected) <= tolerance; }
    static BatteryState State(uint energy, uint rate) { return new BatteryState { Present = 1, Discharging = 1, Maximum = 92000, Remaining = energy, Rate = rate }; }
    [STAThread] static int Main(string[] args) {
        if(args.Length>0 && args[0]=="--cpu-model-benchmark") {
            var serializer=new System.Web.Script.Serialization.JavaScriptSerializer();
            var model=serializer.Deserialize<LearnedModel>(System.IO.File.ReadAllText(args[1]));
            double[] input={.2,.1,.2,.4,.18,.17,.01,1}; double y=0;
            for(int i=0;i<100;i++) y=model.Predict(input);
            var watch=Stopwatch.StartNew(); for(int i=0;i<100000;i++) y=model.Predict(input); watch.Stop();
            Console.WriteLine(serializer.Serialize(new { Device="CPU managed",Iterations=100000,MeanInferenceMs=watch.Elapsed.TotalMilliseconds/100000,Output=y,SyntheticFixtureOnly=true,EnergyBenefitMeasured=false })); return 0;
        }
        if (args.Length > 0 && args[0] == "--fixture") { Application.Run(new Form { Text = "Battery Status disposable close-test fixture", Width = 320, Height = 120 }); return 0; }
        if(args.Length==1 && args[0]=="--preview-live") {
            Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
            EnergyViewTests.PreviewLive();return 0;
        }
        if(args.Length==1 && args[0]=="--preview-motion") {
            Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
            MotionTests.Preview(); return 0;
        }
        if (args.Length > 0 && args[0] == "--desktop-benchmark") {
            Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
            using (var form = new MainForm(false, delegate { var s=PowerNative.Read(); s.Ac=0; s.Charging=0; s.Discharging=1; s.Rate=unchecked((uint)-12000); return s; }))
            using (var finish=new System.Windows.Forms.Timer { Interval=120000 }) {
                finish.Tick+=delegate { finish.Stop(); Console.WriteLine("Desktop benchmark: samples="+form.SampleCountForTesting+", samplingEnabled="+form.SamplingEnabledForTesting); form.EndTest(); }; finish.Start(); Application.Run(form);
            } return 0;
        }
        try {
            PowerMeterTests.Run(Check);
            string[] counters={"_Total","RAPL_Package2_PKG","RAPL_Package2_PP0","RAPL_Package2_DRAM"};
            Check(EnergyMeter.Select(counters,"PKG")==counters[1] && EnergyMeter.Select(counters,"PP0")==counters[2],
                "CPU power counters are selected from the enumerated domains");
            Check(EnergyMeter.Select(new[]{"RAPL_Package0_PKG","RAPL_Package1_PKG"},"PKG")==null &&
                EnergyMeter.Select(new[]{"_Total","RAPL_Package0_DRAM"},"PP0")==null,
                "Multi-socket and missing counters are not reported as a single reading");
            EnergyTripTests.Run(Check);
            PowerHistoryTests.Run(Check);
            BatteryInfoTests.Run(Check);
            MsiSensorBridgeTests.Run(Check);
            MsiBatteryReaderTests.Run(Check);
            var daily = new Settings();
            daily.RefreshDailyDeadline(new DateTime(2026,10,9,12,0,0));
            Check(daily.Deadline == new DateTime(2026,10,9,18,0,0), "Daily target is today at 18:00");
            Check(!daily.RefreshDailyDeadline(new DateTime(2026,10,9,19,0,0)) && daily.Deadline.Day == 9,
                "After 18:00 daily target stays today instead of silently moving to tomorrow");
            Check(daily.RefreshDailyDeadline(new DateTime(2026,10,10,0,0,0)) && daily.Deadline == new DateTime(2026,10,10,18,0,0),
                "Midnight and next-day resume advance daily target");
            daily.DailyDeadline = false; daily.Deadline = new DateTime(2026,10,12,21,30,0);
            Check(!daily.RefreshDailyDeadline(new DateTime(2026,10,13,10,0,0)) && daily.Deadline == new DateTime(2026,10,12,21,30,0),
                "Manual deadline survives automatic refresh");
            var settingsSerializer = new System.Web.Script.Serialization.JavaScriptSerializer();
            var migrated = settingsSerializer.Deserialize<Settings>(settingsSerializer.Serialize(new { DeadlineMode = true, Deadline = new DateTime(2026,9,21,22,30,0) }));
            migrated.RefreshDailyDeadline(new DateTime(2026,10,9,12,0,0));
            Check(migrated.DailyDeadline && migrated.Deadline == new DateTime(2026,10,9,18,0,0),
                "Existing settings adopt daily 18:00 instead of keeping an expired date");
            Check(Near(Budget.Watts(92,8),11.5,.001), "92 Wh / 8 h = 11.5 W");
            Check(Math.Abs(Budget.Available(80,92,5)-75.4)<.001,"Reserve deducted from full capacity");
            Check(Near(Budget.Hours(75.4,15.0),5.026666,.001),"Runtime uses reserve");
            Check(!Budget.Watts(92,0).HasValue && !Budget.Watts(92,-1).HasValue,"Expired target has no budget");
            Check(!Budget.Hours(80,0).HasValue && !Budget.Hours(80,null).HasValue,"Missing/zero rate never means infinite runtime");
            Check(Budget.Available(3,92,5)==0,"Below reserve clamps to zero");
            var meter = new PowerMeter();
            Check(!meter.Add(State(80000,0x80000000),0).Watts.HasValue,"Firmware unknown rate rejected");
            PowerReading r = null;
            for(int i=1;i<=20;i++) r=meter.Add(State((uint)(80000-i*75),0x80000000),i*15);
            Check(Near(r.Watts,18,.001),"Capacity slope recovers 18 W over 5 minutes");
            Check(r.SpanSeconds==300,"Rolling window is bounded");
            r=meter.Add(State(78425,0x80000000),315);
            Check(r.SpanSeconds==300,"Old sample eviction");
            var ac=State(78425,0x80000000); ac.Ac=1;
            Check(!meter.Add(ac,330).Watts.HasValue,"AC clears discharge estimate");
            Check(!meter.Add(State(78350,0x80000000),345).Watts.HasValue,"Unplug starts fresh window");
            Check(Near(new PowerMeter().Add(State(80000,unchecked((uint)-18500)),0).Watts,18.5,.001),"Signed native rate decoded");
            Check(!new PowerMeter().Add(State(80000,0xffffffff),0).Watts.HasValue,"Minus-one sentinel rejected");
            Check(!new PowerMeter().Add(State(80000,15000),0).Watts.HasValue,"Positive charge rate not treated as discharge");
            meter = new PowerMeter();
            for(int i=0;i<=10;i++) r=meter.Add(State((uint)(80000-i*75),0x80000000),i*15);
            Check(!meter.Add(State(78950,0x80000000),1000).Watts.HasValue,"Sleep gap invalidates slope");
            Check(!meter.Add(State(81000,0x80000000),1015).Watts.HasValue,"Capacity increase resets estimator");
            Check(!meter.Add(State(60000,0x80000000),1030).Watts.HasValue,"Implausible capacity jump rejected");
            meter=new PowerMeter();
            for(int i=0;i<=20;i++) r=meter.Add(State(80000,0x80000000),i*15);
            Check(!r.Watts.HasValue,"Flat capacity never reports fake zero watts");
            var missing=new BatteryState(); Check(!meter.Add(missing,320).Valid,"Missing battery handled");
            Check(ProcessSampler.IsProtected("explorer") && ProcessSampler.IsProtected("MsMpEng"),"Shell and security process protected");
            Check(!ProcessSampler.RequestClose(new AppActivity { Name="explorer", Pid=0, Closable=true }),"Protected process close refused");
            Check(!ProcessSampler.RequestClose(new AppActivity { Name="fake", Pid=int.MaxValue, Closable=true }),"Exited/reused PID safe");
            var capacity=new CapacityWindow(); double? observed=null;
            for(int i=0;i<=8;i++) observed=capacity.Add(State((uint)(80000-75*i),0x80000000),i*15);
            Check(Near(observed,18,.001),"Model label is a non-overlapping 120-second energy interval");
            int epoch=capacity.Epoch;
            capacity.Add(State(79000,0x80000000),500);
            Check(capacity.Epoch!=epoch,"Gap increments model epoch to invalidate historical features");
            epoch=capacity.Epoch;
            capacity.Add(State(82000,0x80000000),515);
            Check(capacity.Epoch!=epoch,"Capacity increase invalidates learning history");
            var plugged=State(81900,0x80000000); plugged.Ac=1;
            Check(!capacity.Add(plugged,530).HasValue,"No training labels while charging");
            Check(Near(ModelSensors.CpuDelta(new ulong[]{20,60,40},new ulong[]{70,120,80}),.5,.001),"CPU feature counts kernel time including idle correctly");
            Check(double.IsNaN(ModelSensors.CpuDelta(null,null)),"Missing CPU sensor does not fabricate zero load");
            var lm=new LearnedModel { Schema=1,Accepted=true,Samples=90,TrainSamples=65,ValidationSamples=23,MaeWatts=1,BaselineMaeWatts=2,ResidualP90Watts=2,CreatedUtc=DateTime.UtcNow.ToString("O"),HiddenWeights=new double[8][],HiddenBias=new double[32],OutputWeights=new double[41],MinFeatures=new double[8],MaxFeatures=new double[]{1,1,1,1,1,1,1,1} };
            for(int i=0;i<8;i++) lm.HiddenWeights[i]=new double[32];
            lm.OutputWeights[32]=30; lm.OutputWeights[40]=8; lm.Validate();
            Check(Near(lm.Predict(new double[]{.2,.1,.2,.4,.18,.17,.01,1}),14,.001),"Native CPU network matches the NPU fixture equation");
            Check(!lm.Supports(new double[]{double.NaN,0,0,0,0,0,0,0}),"Nonfinite model features are rejected");
            lm.MaxFeatures[0]=.1;
            Check(!lm.Supports(new double[]{.5,0,0,0,0,0,0,0}),"Out-of-distribution inputs do not get model forecasts");
            lm.Accepted=false; bool refused=false; try { lm.Validate(); } catch(System.IO.InvalidDataException) { refused=true; }
            Check(refused,"Unvalidated models never become production predictors");
            lm.Accepted=true; lm.CreatedUtc=DateTime.UtcNow.AddDays(-31).ToString("O"); refused=false; try { lm.Validate(); } catch(System.IO.InvalidDataException) { refused=true; }
            Check(refused,"Old calibration expires rather than silently extrapolating");
            string learningPath=System.IO.Path.Combine(System.IO.Path.GetTempPath(),"DerrickBatteryDesk-test-"+Guid.NewGuid().ToString("N"));
            ulong ticks=0;
            using(var learner=new PowerLearning(learningPath,delegate { ticks+=100; return new ulong[]{ticks/2,ticks*3/4,ticks/4}; },()=>.2,()=>.3)) {
                for(int i=0;i<=24;i++) {
                    learner.Observe(State((uint)(80000-i*75),0x80000000),i*15,true,false);
                    var wait=Stopwatch.StartNew(); while(learner.BusyForTesting && wait.ElapsedMilliseconds<2000) Thread.Sleep(5);
                }
                Check(learner.Count==1,"Collector warms up history and pairs features with a future interval only");
                var stored=new System.Web.Script.Serialization.JavaScriptSerializer().Deserialize<ModelSample>(System.IO.File.ReadAllLines(System.IO.Path.Combine(learningPath,"samples.jsonl"))[0]);
                Check(Near(stored.Features[4]*300,18,.001) && Near(stored.TargetWatts,18,.001),"Past power feature and subsequent energy target retain correct units");
                Check(learner.PredictedWatts==null,"Cold learner emits no synthetic production prediction");
                learner.Pause();
                for(int i=0;i<=16;i++) {
                    learner.Observe(State((uint)(78000-i*75),0x80000000),1000+i*15,true,false);
                    var wait=Stopwatch.StartNew(); while(learner.BusyForTesting && wait.ElapsedMilliseconds<2000) Thread.Sleep(5);
                }
                Check(learner.Count==1,"Pause prevents targets being paired across sessions");
                learner.Observe(State(76000,0x80000000),1300,false,false);
                Check(learner.Display(70).Contains("暂停"),"Learning off exposes a paused state");
            }
            string resolved=System.IO.Path.GetFullPath(learningPath);
            if(resolved.StartsWith(System.IO.Path.GetFullPath(System.IO.Path.GetTempPath()),StringComparison.OrdinalIgnoreCase)) System.IO.Directory.Delete(resolved,true);
            string fixtureLearning=System.IO.Path.GetFullPath(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,@"..\artifacts\npu\integration-fixture"));
            if(Environment.GetEnvironmentVariable("BATTERY_DESK_TEST_NPU")=="1") {
                Check(System.IO.File.Exists(System.IO.Path.Combine(fixtureLearning,@"models\active.json")),"Optional NPU tests use an isolated synthetic generation");
                ticks=0;
                using(var trained=new PowerLearning(fixtureLearning,delegate { ticks+=100; return new ulong[]{ticks/2,ticks*3/4,ticks/4}; },()=>.2,()=>.3)) {
                    for(int i=0;i<=16;i++) {
                        trained.Observe(State((uint)(80000-i*75),0x80000000),i*15,true,true);
                        var wait=Stopwatch.StartNew(); while(trained.BusyForTesting && wait.ElapsedMilliseconds<25000) Thread.Sleep(10);
                    }
                    Check(trained.PredictedWatts.HasValue && trained.Backend=="NPU","Full coordinator loads validated synthetic generation and uses real native NPU");
                    Check(trained.Display(70).Contains("验证误差"),"Prediction displays historical validation error separately from measurements");
                    trained.Pause();
                    Check(trained.PredictedWatts==null,"Pause clears a live NPU forecast");
                }
            }
            using (var fixture = Process.Start(new ProcessStartInfo { FileName = Application.ExecutablePath, Arguments = "--fixture", UseShellExecute = false })) {
                try {
                    var deadline = DateTime.UtcNow.AddSeconds(8);
                    while (fixture.MainWindowHandle == IntPtr.Zero && DateTime.UtcNow < deadline) { Thread.Sleep(100); fixture.Refresh(); }
                    Check(fixture.MainWindowHandle != IntPtr.Zero,"Close-test fixture has a live window");
                    var a = new AppActivity { Name = fixture.ProcessName, Pid = fixture.Id, Start = fixture.StartTime.ToUniversalTime().Ticks + 1, Closable = true };
                    Check(!ProcessSampler.RequestClose(a),"Wrong start time prevents reused-PID closure");
                    a.Start = fixture.StartTime.ToUniversalTime().Ticks;
                    Check(ProcessSampler.RequestClose(a),"Normal window exit request succeeds");
                    Check(fixture.WaitForExit(5000),"Fixture actually exits without force");
                } finally { if (!fixture.HasExited) fixture.Kill(); }
            }
            Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
            PowerLifecycleTests.Run(Check);
            MotionTests.Run(Check);
            using(var help=new GpuPowerForm(true)) {
                Check(ContainsText(help,"Windows 图形设置") && ContainsText(help,"D3") &&
                    !ContainsText(help,"MSI Center"),"P16 help explains D3 and links to Windows graphics settings");
            }
            using(var help=new GpuPowerForm(false)) {
                Check(ContainsText(help,"Windows 图形设置") && !ContainsText(help,"MSI Center") &&
                    !ContainsText(help,"ThinkPad"),"Unknown models use Windows graphics settings");
            }
            using(var help=new GpuPowerForm(false,true)) {
                Check(ContainsText(help,"打开 MSI Center") && !ContainsText(help,"ThinkPad"),"Existing MSI help is preserved");
            }
            var power=State(80000,unchecked((uint)-12000)); power.Ac=1;
            using(var form=new MainForm(false,()=>power)) {
                form.Text="Battery Status disposable desktop integration fixture";
                int headerPaints=0; FindHeader(form).Paint+=delegate { headerPaints++; };
                form.Show(); Application.DoEvents();
                Check(form.IntervalForTesting==1000,"AC reads every second");
                Check(form.Visible,"AC shows the desktop widget");
                Check(VisibleLabel(form,"电池辅助供电 "+12.0.ToString("0.0")+" W"),"Desktop shows simulated 12 W assist");
                Check(VisibleLabel(form,"辅助供电峰值"),"Desktop shows assist peak");
                Check(form.DesktopAttachedForTesting,"Window successfully attached to actual Explorer desktop");
                power.Ac=0; form.PollForTesting(); Application.DoEvents();
                Check(form.IntervalForTesting==1000,"Native discharge reads every second");
                Check(form.Visible,"Simulated unplug shows the desktop widget");
                Check(!VisibleLabel(form,"辅助供电"),"Unplug clears AC assist labels");
                Check(HasVisibleContent(form),"Desktop attachment keeps content controls visible and created");
                Console.WriteLine(DesktopHost.Diagnostics(form));
                Check(headerPaints>0,"Desktop content receives actual paint events after unplug");
                power.Ac=1; form.PollForTesting(); Application.DoEvents();
                Check(form.Visible,"Simulated reconnect keeps widget visible");
                form.OpenPanel(); Application.DoEvents();
                Check(form.Visible && !form.DesktopAttachedForTesting,"Tray panel detaches from desktop while plugged in");
                Check(DesktopHost.HasPanelStyle(form),"Reopened panel is a native top-level application window");
                form.ReturnToDesktop(); Application.DoEvents();
                Check(form.Visible && form.DesktopAttachedForTesting,"Returning from panel on AC shows and attaches to Explorer");
                power.Ac=0; form.PollForTesting(); Application.DoEvents();
                Check(form.Visible && form.DesktopAttachedForTesting && !form.ShowInTaskbar && !form.TopMost,
                    "Returned desktop widget is an Explorer child, not a floating taskbar window");
                Check(HasVisibleContent(form),"Returning to desktop restores visible content controls");
                form.OpenPanel(); Application.DoEvents(); headerPaints=0; form.ReturnToDesktop(); Application.DoEvents();
                Check(form.Visible && form.DesktopAttachedForTesting && !DesktopHost.HasPanelStyle(form),
                    "Repeated panel-to-desktop transitions preserve native desktop parenting");
                Check(form.RectangleToScreen(form.ClientRectangle).Contains(FindHeader(form).RectangleToScreen(FindHeader(form).ClientRectangle)),"Native header is inside desktop child after reattachment");
                Check(headerPaints>0,"Content repaints after returning from the floating panel");
                using(var render=new System.Drawing.Bitmap(form.ClientSize.Width,form.ClientSize.Height)) {
                    form.DrawToBitmap(render,form.ClientRectangle);
                    var mark=form.Controls.Find("AppIcon",true)[0];
                    var bounds=form.RectangleToClient(mark.RectangleToScreen(mark.ClientRectangle));
                    int greenPixels=0,lightPixels=0;
                    for(int y=bounds.Top;y<bounds.Bottom;y++) for(int x=bounds.Left;x<bounds.Right;x++) {
                        var pixel=render.GetPixel(x,y);
                        if(pixel.G>100 && pixel.G>pixel.R*1.5 && pixel.G>pixel.B*1.4) greenPixels++;
                        if(pixel.R>220 && pixel.G>220 && pixel.B>220) lightPixels++;
                    }
                    Check(greenPixels>30 && lightPixels>30,"Desktop header renders the green tile and white charging mark");
                    render.Save(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"desktop-render-test.png"));
                }
                EnergyViewTests.Run(form,Check);
            }
            Console.WriteLine("ALL " + count + " TESTS PASSED"); return 0;
        } catch(Exception e) { Console.Error.WriteLine(e); return 1; }
    }
}
