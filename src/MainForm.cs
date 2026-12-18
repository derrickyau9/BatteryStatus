using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace DerrickBatteryDesk {
    public sealed partial class MainForm : Form {
        readonly Settings settings;
        readonly PowerMeter meter = new PowerMeter();
        readonly SelfUsage self = new SelfUsage();
        readonly ProcessSampler processes = new ProcessSampler();
        readonly Stopwatch clock = Stopwatch.StartNew();
        readonly Func<BatteryState> batteryReader;
        readonly Func<double> timeReader;
        double Now { get { return timeReader == null ? clock.Elapsed.TotalSeconds : timeReader(); } }
        double lastHostCheck = -1000;
        double lastReadTime = -1000, lastStatusWrite = -1000;
        bool firstAcEstimateSaved;
        BatteryState lastRaw;
        string lastAuxiliaryError;
        readonly bool testSource, snapshotOnly;
        readonly PowerLearning learning;
        readonly SystemEstimate systemEstimate=new SystemEstimate();
        PerformanceCounter packagePower;
        double retryCpuAt;
        void ResetCpu() {
            systemEstimate.Reset();
            if(packagePower!=null) packagePower.Dispose();
            packagePower=null;
        }
        double? ReadCpu(double now) {
            if(testSource || now<retryCpuAt) return null;
            try {
                bool first=packagePower==null;
                if(first) packagePower=EnergyMeter.Open("PKG");
                // Windows exposes average milliwatts over two consecutive samples.
                double w=packagePower.NextValue()/1000.0;
                if(!first && w>0 && w<500) return w;
            } catch(Exception) { ResetCpu(); retryCpuAt=now+60; }
            return null;
        }
        readonly Timer timer = new Timer();
        readonly NotifyIcon tray = new NotifyIcon();
        GpuPowerForm gpuPowerForm;
        readonly Color muted=Palette.Secondary;
        Label state, watts, source, estimate, budget, guidance, experiment, footer, modelStatus;
        ComboBox targetMode; NumericUpDown hours, reserve; DateTimePicker deadline;
        ListView apps; Button closeButton; CheckBox desktopBox, startupBox, dailyDeadline;
        PowerReading reading; double lastProcesses = -1000;
        List<AppActivity> activities = new List<AppActivity>();
        bool exiting, preview, initializing = true, syncingDeadline, displayOff, suspended;
        IntPtr desktop, notification;
        AppActivity closing; double? baseline; double closeRequested, measureStarted;
        PowerMeter afterMeter;
        string measuredAppName; double measuredNetChange;
        readonly Dictionary<int,int> messageCounts = new Dictionary<int,int>();
        int sampleCount;
        const int PowerBroadcast = 0x218;
        [DllImport("user32.dll")] static extern IntPtr RegisterPowerSettingNotification(IntPtr h, ref Guid setting, uint flags);
        [DllImport("user32.dll")] static extern bool UnregisterPowerSettingNotification(IntPtr h);
        public MainForm(bool panel, Func<BatteryState> reader = null, Func<double> seconds = null, bool snapshotOnly = false) {
            this.snapshotOnly=snapshotOnly;
            batteryReader = reader ?? new Func<BatteryState>(PowerNative.ReadLive);
            timeReader = seconds;
            testSource = reader != null;
            settings = reader == null ? Settings.Load() : new Settings();
            Ui.English=settings.English;
            if(!testSource && !snapshotOnly) learning=new PowerLearning();
            Program.Trace("construct panel=" + panel);
            preview = panel;
            Text = "Battery Status";
            SuspendLayout();
            AutoScaleMode = AutoScaleMode.None;
            ClientSize = new Size(504, CollapsedUnits); MinimumSize = new Size(380, 410);
            BackColor=Palette.Surface; ForeColor=Palette.Ink;
            Font = new Font("Microsoft YaHei UI", 9F);
            FormBorderStyle = panel ? FormBorderStyle.FixedSingle : FormBorderStyle.None; ShowInTaskbar = panel; TopMost = false;
            MaximizeBox = false;
            Icon = AppIcons.Window; Padding=Padding.Empty;
            BuildUi();
            // Fixed positions are in 96-dpi logical units. Point fonts already scale with system DPI.
            using(var g=Graphics.FromHwnd(IntPtr.Zero)) {
                float k=g.DpiX/96f;
                if(Math.Abs(k-1)>.01f) {
                    Scale(new SizeF(k,k));
                    for(int i=0;i<3;i++) apps.Columns[i].Width=(int)Math.Round(apps.Columns[i].Width*k);
                }
            }
            ResumeLayout(true);
            Program.Trace("UI built");
            var menu = new ContextMenuStrip();
            menu.Items.Add("打开控制面板", null, delegate { OpenPanel(); });
            menu.Items.Add("返回自动桌面模式", null, delegate { ReturnToDesktop(); });
            menu.Items.Add("独显省电…", null, delegate { OpenGpuPower(); });
            menu.Items.Add("打开项目目录", null, delegate { Process.Start(AppDomain.CurrentDomain.BaseDirectory); });
            var preferNpu=new ToolStripMenuItem("优先使用 NPU 预测（能耗收益未测定）") { Checked=settings.PreferNpu, CheckOnClick=true };
            preferNpu.CheckedChanged+=delegate { settings.PreferNpu=preferNpu.Checked; SaveSettings(); if(learning!=null) learning.Pause(); };
            menu.Items.Add(preferNpu);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("退出", null, delegate { exiting = true; Close(); });
            tray.Icon = AppIcons.Tray; tray.Text = "Battery Status"; tray.ContextMenuStrip = menu; tray.Visible = !snapshotOnly && !testSource;
            tray.DoubleClick += delegate { OpenPanel(); };
            ApplyLanguage();
            VisibleChanged+=delegate { SyncMotion(); };
            Resize+=delegate { SyncMotion(); };
            timer.Interval = 15000;
            timer.Tick += delegate { Sample(); };
            Shown += delegate {
                Program.Trace("shown visible=" + Visible);
                Rehost(); Sample(); if(!displayOff && !suspended) timer.Start();
                ReadMotionPreference();
                Program.Trace("ready visible=" + Visible + " desktop=" + desktop + " bounds=" + Bounds);
                BeginInvoke((Action)delegate { DesktopHost.Repaint(this); if(Program.Tracing) TraceControls(this,0); });
            };
            FormClosing += delegate(object sender, FormClosingEventArgs e) {
                if (!exiting && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; ReturnToDesktop(); }
            };
            initializing = false;
            if (!testSource && settings.DailyDeadline) SaveSettings();
            Program.Trace("constructed");
        }
        static void TraceControls(Control c,int depth) {
            Program.Trace(new string(' ',depth)+c.GetType().Name+" text="+c.Text+" visible="+c.Visible+" created="+c.IsHandleCreated+" bounds="+c.Bounds);
            foreach(Control child in c.Controls) TraceControls(child,depth+1);
        }
        protected override bool ShowWithoutActivation { get { return !preview; } }
        protected override CreateParams CreateParams { get { var p = base.CreateParams; if (!preview) p.ExStyle = (p.ExStyle | 0x80) & ~0x40000; else p.ExStyle = (p.ExStyle & ~0x80) | 0x40000; return p; } }
        void SaveSettings() { if (initializing || testSource || snapshotOnly) return; try { settings.Save(); } catch { footer.Text = Ui.T("设置保存失败，请检查本地文件权限。","Cannot save settings. Check file permissions."); } }
        void OpenGpuPower() {
            if (gpuPowerForm == null || gpuPowerForm.IsDisposed) {
                gpuPowerForm = new GpuPowerForm(systemEstimate.IsP16,MsiSensorBridge.IsSupportedHardware);
                gpuPowerForm.FormClosed += delegate { gpuPowerForm = null; };
                // The main form may be a child of Explorer. Keep this window independent.
                gpuPowerForm.Show();
            }
            if (gpuPowerForm.WindowState == FormWindowState.Minimized) gpuPowerForm.WindowState = FormWindowState.Normal;
            gpuPowerForm.Activate();
        }
        void SaveControls() {
            if (initializing || syncingDeadline) return;
            settings.TargetHours = (double)hours.Value; settings.DeadlineMode = targetMode.SelectedIndex == 1;
            settings.DailyDeadline = dailyDeadline.Checked;
            settings.Deadline = deadline.Value; settings.Reserve = (double)reserve.Value;
            settings.RefreshDailyDeadline(DateTime.Now);
            SyncDeadlineControls(); SaveSettings(); RenderReading();
        }
        void SyncDeadlineControls() {
            syncingDeadline = true;
            try {
                hours.Visible = !settings.DeadlineMode;
                deadline.Visible = dailyDeadline.Visible = settings.DeadlineMode;
                deadline.Enabled = !settings.DailyDeadline;
                deadline.Value = settings.Deadline;
            } finally { syncingDeadline = false; }
        }
        public void OpenPanel() { Program.Trace("open requested"); preview = true; Rehost(); Show(); DesktopHost.ShowPanel(this); DesktopHost.Repaint(this); Activate(); Program.Trace("open complete visible="+Visible+" panelstyle="+DesktopHost.HasPanelStyle(this)+" "+DesktopHost.Diagnostics(this)); }
        public void ReturnToDesktop() {
            Hide(); preview = false; Rehost(); RefreshVisibility();
            DesktopHost.RestoreChildren(this);
            ActiveControl=null;
            AutoScrollPosition=Point.Empty;
            if(Visible) DesktopHost.Repaint(this);
            Program.Trace("returned to desktop attached="+DesktopHost.IsAttached(this,desktop)+" visible="+Visible);
        }
        void FitScreen() {
            var area=Screen.PrimaryScreen.WorkingArea;
            var content=surface.Size;
            int maxH=area.Height-42-(Height-ClientSize.Height);
            int scroll=content.Height>maxH ? SystemInformation.VerticalScrollBarWidth : 0;
            ClientSize=new Size(Math.Min(content.Width+scroll,area.Width-42),Math.Min(maxH,content.Height));
        }
        void Rehost() {
            if (!IsHandleCreated) return;
            motion.FinishAll();
            bool wasDesktop = desktop != IntPtr.Zero;
            if (desktop != IntPtr.Zero) DesktopHost.Detach(this); desktop = IntPtr.Zero;
            FormBorderStyle = preview ? FormBorderStyle.FixedSingle : FormBorderStyle.None;
            ShowInTaskbar = preview;
            if (wasDesktop && preview) RecreateHandle();
            DesktopHost.RestoreChildren(this);
            back.Visible=preview; FitScreen(); DesktopHost.SetPresentationStyle(this, preview);
            if (settings.Desktop && !preview) {
                IntPtr h = DesktopHost.FindDesktop();
                if (DesktopHost.Attach(this, h)) desktop = h;
                else footer.Text = Ui.T("等待桌面恢复 · 已暂停桌面显示 · Derrick Yao","Waiting for the desktop · Derrick Yao");
            }
            DesktopHost.Place(this, desktop);
            UpdateGlass();
            if(Visible) BeginInvoke((Action)delegate { if(!IsDisposed) { DesktopHost.RestoreChildren(this); DesktopHost.Repaint(this); } });
        }
        void RefreshVisibility() {
            bool show = preview || (settings.Desktop && DesktopHost.IsAttached(this,desktop) && reading != null && reading.Valid);
            if (show && !Visible) { Show(); DesktopHost.Repaint(this); } else if (!show && Visible) Hide();
        }
        void Sample() { Sample(false); }
        void Sample(bool force) {
            if (displayOff || suspended || exiting || IsDisposed) return;
            double now = Now;
            // Windows can broadcast several notifications for one battery update.
            if (!force && now - lastReadTime < 0.9) {
                // Keep a trailing read: a real unplug immediately after an AC poll
                // must not wait for another full polling interval.
                if(timer.Interval>1000) timer.Interval=1000; timer.Start(); return;
            }
            lastReadTime = now;
            var sampleWatch = Stopwatch.StartNew(); sampleCount++;
            BatteryState s;
            try {
                s = batteryReader(); lastRaw = s;
                bool transition = reading != null && reading.Ac != (s.Ac != 0);
                if (transition) { meter.Reset(); processes.Reset(); self.Reset(); UpdateUsage(); if(learning!=null) learning.Pause(); lastProcesses = -1000; }
                reading = meter.Add(s, now);
                if(!testSource && PowerNative.LastReadingUsedMsi && reading.Watts.HasValue)
                    { reading.MsiSource=true; reading.Source="MSI 电池电流 × 电压 · 每 15 秒更新"; }
                if(!testSource && (reading.Ac || (systemEstimate.Available && reading.Kind==PowerReadingKind.Sensor))) {
                    reading.CpuPackageWatts=ReadCpu(now);
                    RunAuxiliary(delegate { systemEstimate.Sample(reading,now); });
                } else ResetCpu();
                timer.Interval = reading.Ac || (reading.Kind==PowerReadingKind.Sensor && !PowerNative.LastReadingUsedMsi) ? 1000 : 15000;
                if(reading.Kind==PowerReadingKind.Sensor && !PowerNative.LastReadingUsedMsi) reading.Source+=" · 每秒读取";
            } catch (Exception ex) {
                // A failed read isn't a new discharge session. A prolonged gap is
                // invalidated by PowerMeter when a valid sample eventually returns.
                ResetCpu(); reading = null; timer.Interval = 15000;
                ClearView(Ui.T(ex.Message,"Battery sensor unavailable"));
                WriteStatus(); return;
            }
            if(!testSource && !snapshotOnly) RunAuxiliary(delegate {
                var previous=self.Latest;
                self.Observe(now);
                if(self.Latest!=previous) UpdateUsage();
            });
            RunAuxiliary(delegate { if(learning!=null) learning.Observe(s,now,settings.LearnModel,settings.PreferNpu); });
            RunAuxiliary(delegate {
                if (reading.Ac) CancelComparison("已接电，关闭前后功耗对比已取消。","Comparison canceled when power was connected.");
                ObserveClosing(s);
                if ((!reading.Ac || preview || settings.Desktop) && now - lastProcesses >= 59.5) RefreshApps();
            });
            RunAuxiliary(delegate {
                if (settings.Desktop && !preview && now-lastHostCheck>=5) {
                    lastHostCheck=now;
                    if(!DesktopHost.IsAttached(this,desktop) || DesktopHost.FindDesktop()!=desktop) Rehost();
                }
            });
            RunAuxiliary(delegate {
                RenderReading(); RefreshVisibility();
                if (Program.Tracing) Program.Trace("sample=" + sampleCount + " ms=" + sampleWatch.ElapsedMilliseconds + " messages=" + string.Join(",", messageCounts.OrderByDescending(x=>x.Value).Take(12).Select(x=>x.Key.ToString("X")+":"+x.Value)));
                if (Program.Tracing) messageCounts.Clear();
            });
            WriteStatus();
        }
        void RunAuxiliary(Action action) {
            try { action(); } catch(Exception ex) { lastAuxiliaryError = ex.GetType().Name + ": " + ex.Message; Program.Trace(lastAuxiliaryError); }
        }
        void WriteStatus() {
            if(testSource || snapshotOnly) return;
            // The first CPU sample only primes the counter. Publish the first
            // usable AC result promptly, then retain the normal minute cadence.
            bool ready=reading!=null && reading.Ac && reading.EstimatedSystemWatts.HasValue;
            if(Now-lastStatusWrite<59.5 && (!ready || firstAcEstimateSaved)) return;
            if(ready) firstAcEstimateSaved=true;
            lastStatusWrite=Now;
            try { Diagnostics.SaveStatus(lastRaw,reading,sampleCount,displayOff,suspended,lastAuxiliaryError,trip,self.Latest); } catch { }
        }
        void RefreshApps() {
            activities = processes.Sample(clock.Elapsed.TotalSeconds); lastProcesses = clock.Elapsed.TotalSeconds;
            PaintApps();
        }
        void PaintApps() {
            int selected = apps.SelectedItems.Count == 1 ? ((AppActivity)apps.SelectedItems[0].Tag).Pid : -1;
            apps.BeginUpdate(); apps.Items.Clear();
            foreach (var a in activities) {
                var item = new ListViewItem(new[] { a.Name, double.IsNaN(a.Cpu) ? Ui.T("采样中","Sampling") : a.Cpu.ToString("0.00"), Ui.T("无法直读","—"), a.Closable ? a.Recommendation : Ui.T("请从托盘退出","Use tray") }) { Tag = a };
                apps.Items.Add(item); if (a.Pid == selected) item.Selected = true;
            }
            if (measuredAppName != null) {
                var historical = new AppActivity { Name=measuredAppName, Closable=false };
                apps.Items.Add(new ListViewItem(new[] { measuredAppName+Ui.T(" [已关闭]"," [closed]"), "—", (measuredNetChange>=0?Ui.T("净降 ","Down "):Ui.T("净增 ","Up "))+Math.Abs(measuredNetChange).ToString("0.0"), Ui.T("整机对照结果","System change") }) { Tag=historical });
            }
            apps.EndUpdate(); ResizeColumns(); UpdateCloseButton();
        }
        void UpdateCloseButton() { closeButton.Enabled = closing == null && afterMeter == null && apps.SelectedItems.Count == 1 && ((AppActivity)apps.SelectedItems[0].Tag).Closable; }
        void CloseSelected() {
            if (apps.SelectedItems.Count != 1) return;
            var app = (AppActivity)apps.SelectedItems[0].Tag;
            if (MessageBox.Show(this, Ui.F("请求 {0} 正常退出？\n请先保存工作。不会强制终止程序。\n随后观察整机功耗变化，结果也会受其他活动影响。",
                "Ask {0} to exit? Save your work first. The app will not be forced to close.\nOther activity may also affect the change in system power.",app.Name),
                Ui.T("关闭应用并观察","Close and compare"), MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            if (!ProcessSampler.RequestClose(app)) { Describe(delegate { return Ui.T("请从该程序或系统托盘退出。","Quit the app from its window or the system tray."); }); return; }
            baseline = reading != null ? reading.Watts : null;
            closing = app; closeRequested = clock.Elapsed.TotalSeconds; afterMeter = null;
            Describe(delegate { return Ui.F("已发送退出请求 · 等待 {0} 退出…","Waiting for {0} to exit…",app.Name); }); UpdateCloseButton();
        }
        void ObserveClosing(BatteryState s) {
            if (closing == null) return;
            double now = clock.Elapsed.TotalSeconds;
            string name=closing.Name;
            if (afterMeter == null) {
                if (ProcessSampler.IsAlive(closing)) {
                    if (now - closeRequested > 90) { Describe(delegate { return Ui.T("应用仍在运行，可能有保存提示。","The app is still running. Check for a save prompt."); }); closing = null; UpdateCloseButton(); }
                    return;
                }
                if (!baseline.HasValue || s.Ac != 0) { Describe(delegate { return Ui.F("{0} 已退出，样本不足，无法比较瓦数。","{0} closed. Too few readings to compare power.",name); }); closing = null; UpdateCloseButton(); return; }
                afterMeter = new PowerMeter(); measureStarted = now;
            }
            var after = afterMeter.Add(s, now);
            double elapsed=Math.Min(180,now-measureStarted);
            Describe(delegate { return Ui.F("{0} 已退出 · 功耗对比采样 {1:0}/180 秒","{0} closed · Comparing power {1:0}/180 s",name,elapsed); });
            if (now - measureStarted >= 180 && after.Watts.HasValue) {
                double diff = baseline.Value - after.Watts.Value;
                double before=baseline.Value, wattsAfter=after.Watts.Value;
                Describe(delegate { return Ui.F("关闭 {0} 后整机 {1:0.0} → {2:0.0} W，净{3} {4:0.0} W。结果包含其他活动。",
                    "{0} closed. System power went from {1:0.0} to {2:0.0} W, {3} {4:0.0} W. Includes other activity.",
                    name,before,wattsAfter,diff>=0?Ui.T("下降","down"):Ui.T("增加","up"),Math.Abs(diff)); });
                measuredAppName=closing.Name; measuredNetChange=diff;
                closing = null; afterMeter = null; UpdateCloseButton();
                RefreshApps();
            } else if (now - measureStarted > 360) { Describe(delegate { return Ui.T("电量变化不足，无法可靠测量关闭后的差异。","Charge changed too little for a reliable comparison."); }); closing = null; afterMeter = null; UpdateCloseButton(); }
        }
        void CancelComparison(string message,string english) {
            if (closing != null) Describe(delegate { return Ui.T(message,english); });
            closing=null; afterMeter=null; baseline=null; UpdateCloseButton();
        }
        void QueueSample() {
            if(IsHandleCreated && !IsDisposed && !exiting) BeginInvoke((Action)Sample);
        }
        void SetDisplayState(bool off) {
            // Registering a new window handle immediately reports its current state.
            // Repeated on/dim reports must not erase an in-progress capacity window.
            if(displayOff == off) return;
            displayOff=off;
            SyncMotion();
            ResetEnergy(); ResetCpu(); meter.Reset(); processes.Reset(); self.Reset(); UpdateUsage(); reading=null; lastReadTime=-1000;
            if(learning!=null) learning.Pause();
            if(off) { timer.Stop(); CancelComparison("熄屏中断了功耗对比。","Display turned off. Comparison canceled."); }
            else if(!suspended) { if(!testSource) BatteryDevice.Reset(); timer.Start(); QueueSample(); }
        }
        void SetSuspendState(bool value) {
            if(suspended == value) return;
            suspended=value; SyncMotion(); ResetEnergy(); ResetCpu(); meter.Reset(); processes.Reset(); self.Reset(); UpdateUsage(); reading=null; lastReadTime=-1000;
            if(learning!=null) learning.Pause();
            if(value) { timer.Stop(); CancelComparison("休眠中断了功耗对比。","Sleep interrupted the comparison."); }
            else if(!displayOff) { if(!testSource) BatteryDevice.Reset(); timer.Start(); QueueSample(); }
        }
        protected override void WndProc(ref Message m) {
            if(m.Msg==0x001a && motion!=null && !initializing && settings!=null && !Disposing)
                ReadMotionPreference();
            if(systemEstimate!=null && (m.Msg==0x007e || (m.Msg==0x0219 && m.WParam.ToInt32()==7)))
                systemEstimate.InvalidateAdapters();
            if (Program.Tracing) { int count; messageCounts.TryGetValue(m.Msg,out count); messageCounts[m.Msg]=count+1; }
            if(surface!=null && !initializing && (m.Msg==0x007e || (m.Msg==0x001a && (m.WParam.ToInt32()==20 || m.WParam.ToInt32()==67)) || m.Msg==0x031A)) {
                motion.FinishAll();
                surface.MarkDirty();
                if(IsHandleCreated) BeginInvoke((Action)delegate { if(!IsDisposed) {FitScreen();DesktopHost.Place(this,desktop);UpdateGlass();} });
            }
            if (m.Msg == PowerBroadcast) {
                int code = m.WParam.ToInt32();
                if (code == 4) SetSuspendState(true);
                else if (code == 7 || code == 18) SetSuspendState(false);
                else if (code == 10) QueueSample();
                else if (code == 0x8013 && m.LParam != IntPtr.Zero) {
                    Guid type = (Guid)Marshal.PtrToStructure(m.LParam, typeof(Guid));
                    if (type == new Guid("6FE69556-704A-47A0-8F24-C28D936FDA47") && Marshal.ReadInt32(m.LParam, 16) == 4) {
                        SetDisplayState(Marshal.ReadInt32(m.LParam, 20) == 0);
                    }
                }
            }
            base.WndProc(ref m);
        }
        protected override void OnHandleCreated(EventArgs e) {
            base.OnHandleCreated(e);
            // Repost a completed read if returning to the desktop recreated the handle.
            if(hardwareRead!=null && hardwareRead.IsCompleted) BeginInvoke((Action)ShowHardware);
            Guid g = new Guid("6FE69556-704A-47A0-8F24-C28D936FDA47");
            notification = RegisterPowerSettingNotification(Handle, ref g, 0);
        }
        internal int IntervalForTesting { get { return timer.Interval; } }
        internal void PollForTesting() { Sample(true); }
        internal void NotifyPowerForTesting() { QueueSample(); }
        internal PowerReading ReadingForTesting { get { return reading; } }
        internal string TrayTextForTesting { get { return tray.Text; } }
        internal Icon TrayIconForTesting { get { return tray.Icon; } }
        internal void DisplayStateForTesting(bool off) { SetDisplayState(off); }
        internal void SuspendForTesting(bool value) { SetSuspendState(value); }
        internal void AuxiliaryFailureForTesting() { RunAuxiliary(delegate { throw new InvalidOperationException("test auxiliary failure"); }); }
        internal int SampleCountForTesting { get { return sampleCount; } }
        internal bool SamplingEnabledForTesting { get { return timer.Enabled && !displayOff && !suspended; } }
        internal void EndTest() { exiting = true; Close(); }
        internal bool DesktopAttachedForTesting { get { return DesktopHost.IsAttached(this,desktop); } }
        protected override void OnHandleDestroyed(EventArgs e) {
            if (notification != IntPtr.Zero) { UnregisterPowerSettingNotification(notification); notification = IntPtr.Zero; }
            base.OnHandleDestroyed(e);
        }
        protected override void Dispose(bool disposing) {
            if(disposing) motion.Dispose();
            if(disposing && packWindow!=null) { var window=packWindow; packWindow=null; window.Dispose(); }
            if (disposing && gpuPowerForm != null) { var window = gpuPowerForm; gpuPowerForm = null; window.Dispose(); }
            if (disposing) { self.Dispose(); ResetCpu(); if(learning!=null) learning.Dispose(); timer.Stop(); timer.Dispose(); tray.Visible = false; tray.Dispose(); if (notification != IntPtr.Zero) UnregisterPowerSettingNotification(notification); }
            base.Dispose(disposing);
        }
    }
}
