using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace DerrickBatteryDesk {
    // An elevated, read-only sampler. Its only output is the protected snapshot;
    // it accepts no commands and never starts processes or changes system settings.
    internal static class SensorProgram {
        const string MutexName = @"Local\DerrickBatteryDesk.MsiSensor.v1";

        [STAThread]
        static int Main() {
            try {
                bool fresh;
                using(var mutex = new Mutex(true, MutexName, out fresh)) {
                    if(!fresh) return 0;
                    try {
                        using(var identity = WindowsIdentity.GetCurrent()) {
                            if(!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)) {
                                TryWriteInvalid("MSI 只读传感器需要管理员权限", new BatteryState());
                                return 1;
                            }
                        }
                        // Installation creates this directory and its ACL. Runtime
                        // must not manufacture or loosen the protected destination.
                        if(!Directory.Exists(Path.GetDirectoryName(MsiSensorBridge.SnapshotPath))) return 1;
                        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
                        using(var context = new SensorContext()) Application.Run(context);
                        return 0;
                    } finally { mutex.ReleaseMutex(); }
                }
            } catch(Exception ex) {
                TryWriteInvalid("传感器启动失败：" + ex.Message, new BatteryState());
                return 1;
            } finally { BatteryDevice.Reset(); }
        }

        internal static SensorSnapshot Snapshot(BatteryState native, string error) {
            if(error != null && error.Length > 1024) error = error.Substring(0, 1024);
            return new SensorSnapshot {
                Version = 1,
                TimestampUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
                Valid = false,
                RemainingMilliwattHours = native.Remaining,
                FullMilliwattHours = native.Maximum,
                Error = error
            };
        }

        internal static void WriteSnapshot(SensorSnapshot snapshot) {
            string destination = MsiSensorBridge.SnapshotPath;
            string temporary;
            using(var current = Process.GetCurrentProcess())
                temporary = destination + "." + current.Id.ToString(CultureInfo.InvariantCulture) + ".tmp";
            try {
                string json = new JavaScriptSerializer { MaxJsonLength = 16384 }.Serialize(snapshot);
                using(var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
                using(var writer = new StreamWriter(stream, new UTF8Encoding(false))) writer.Write(json);
                if(File.Exists(destination)) File.Replace(temporary, destination, null);
                else File.Move(temporary, destination);
            } finally {
                try { if(File.Exists(temporary)) File.Delete(temporary); } catch { }
            }
        }

        internal static void TryWriteInvalid(string error, BatteryState native) {
            try { WriteSnapshot(Snapshot(native, error)); } catch { }
        }
    }

    internal sealed class SensorContext : ApplicationContext {
        const int BatteryIntervalMs = 15000, IdleIntervalMs = 60000, SoonIntervalMs = 250;
        readonly System.Windows.Forms.Timer timer;
        readonly PowerWindow window;
        readonly int sessionId;
        MsiBatteryReader reader;
        BatteryState lastNative;
        DateTime scheduledUtc, retryAfterUtc;
        int displayState = -1;
        bool suspended, disposed;

        internal SensorContext() {
            using(var current = Process.GetCurrentProcess()) sessionId = current.SessionId;
            timer = new System.Windows.Forms.Timer();
            timer.Tick += OnTick;
            SensorProgram.WriteSnapshot(SensorProgram.Snapshot(lastNative, "等待显示器电源状态通知"));
            try { window = new PowerWindow(this); }
            catch { timer.Dispose(); throw; }
        }

        bool MaySample { get { return !disposed && !suspended && displayState > 0; } }

        void Schedule(int milliseconds) {
            timer.Stop();
            if(!MaySample) return;
            int wait = milliseconds;
            double backoff = (retryAfterUtc - DateTime.UtcNow).TotalMilliseconds;
            if(backoff > wait) wait = (int)Math.Min(IdleIntervalMs, Math.Ceiling(backoff));
            timer.Interval = Math.Max(1, wait);
            scheduledUtc = DateTime.UtcNow.AddMilliseconds(timer.Interval);
            timer.Start();
        }

        void RequestSoon() {
            if(!MaySample) return;
            DateTime earliest = DateTime.UtcNow.AddMilliseconds(SoonIntervalMs);
            if(retryAfterUtc > earliest) earliest = retryAfterUtc;
            // Repeated notifications must not continually postpone the next tick.
            if(timer.Enabled && scheduledUtc <= earliest) return;
            Schedule(SoonIntervalMs);
        }

        void ReleaseReader() {
            if(reader == null) return;
            reader.Dispose(); reader = null;
        }

        void Pause(string reason) {
            timer.Stop();
            ReleaseReader();
            BatteryDevice.Reset();
            SensorProgram.TryWriteInvalid(reason, lastNative);
        }

        internal void DisplayChanged(int state) {
            if(disposed || state < 0 || state > 2) return;
            bool wasVisible = displayState > 0;
            if(displayState == state) return;
            displayState = state;
            if(state == 0) { Pause("显示器已关闭，传感器已暂停"); return; }
            // On <-> dim is still visible and must keep the existing cadence.
            if(!wasVisible && !suspended) {
                BatteryDevice.Reset();
                RequestSoon();
            }
        }

        internal void Suspend() {
            if(disposed || suspended) return;
            suspended = true;
            // An automatic resume can happen with no user present. Require a new
            // display-on notification before restarting any periodic polling.
            displayState = 0;
            Pause("系统正在睡眠，传感器已暂停");
        }

        internal void Resume() {
            if(disposed || !suspended) return;
            suspended = false;
            BatteryDevice.Reset();
            if(displayState > 0) RequestSoon();
        }

        internal void PowerSourceChanged() {
            if(!MaySample) return;
            try {
                // PBT_APMPOWERSTATUSCHANGE also announces capacity changes.
                // Only an AC/DC transition may accelerate a scheduled EC read.
                BatteryState current = PowerNative.ReadSystem();
                if(lastNative.Present == 0 || current.Ac != lastNative.Ac) RequestSoon();
            } catch {
                // Keep the normal timer/backoff when this notification cannot be
                // classified. Repeated failures must not cause extra EC queries.
            }
        }

        internal void EndSession() {
            if(disposed) return;
            Pause("用户会话已结束，传感器已暂停");
            ExitThread();
        }

        bool MainApplicationRunning() {
            Process[] processes = Process.GetProcessesByName("DerrickBatteryDesk");
            try {
                foreach(var process in processes) {
                    try { if(process.SessionId == sessionId && !process.HasExited) return true; }
                    catch(InvalidOperationException) { }
                }
                return false;
            } finally { foreach(var process in processes) process.Dispose(); }
        }

        static bool ValidNative(BatteryState native) {
            return native.Present != 0 && native.Maximum > 0 && native.Maximum < 2000000 && native.Remaining <= native.Maximum;
        }

        static BatteryState ReadNative() {
            BatteryState system = new BatteryState(), device;
            Exception systemError = null;
            try { system = PowerNative.ReadSystem(); }
            catch(Exception ex) { systemError = ex; }
            if(BatteryDevice.TryRead(out device)) return device;
            if(systemError != null) throw new InvalidOperationException("Windows 电池状态不可用", systemError);
            return system;
        }

        void OnTick(object sender, EventArgs args) {
            timer.Stop();
            if(!MaySample) return;
            if(DateTime.UtcNow < retryAfterUtc) { Schedule(SoonIntervalMs); return; }
            int nextInterval = IdleIntervalMs;
            try {
                // Never call PowerNative.Read(): it consumes this very snapshot.
                lastNative = ReadNative();
                if(!ValidNative(lastNative)) throw new InvalidOperationException("Windows 电池容量无效");
                bool onBattery = lastNative.Ac == 0 && lastNative.Charging == 0 && lastNative.Discharging != 0;
                string paused = !onBattery ? "已接电或当前未放电，MSI 传感器已暂停" :
                    !MainApplicationRunning() ? "Battery Status 未运行，MSI 传感器已暂停" : null;
                if(paused != null) {
                    ReleaseReader();
                    SensorProgram.WriteSnapshot(SensorProgram.Snapshot(lastNative, paused));
                } else {
                    if(reader == null) reader = new MsiBatteryReader();
                    // Read performs the three audited blocks once (2, 3, 2),
                    // including direction, voltage and duplicate-current checks.
                    var sample = reader.Read(lastNative, BatteryDevice.LastVoltageMv);
                    if(!sample.Valid) throw new InvalidOperationException(sample.Error ?? "MSI 电池读数未通过校验");
                    var snapshot = SensorProgram.Snapshot(lastNative, null);
                    snapshot.TimestampUtc = sample.TimestampUtc;
                    snapshot.Valid = true;
                    snapshot.DischargeWatts = sample.DischargeWatts;
                    snapshot.VoltageMillivolt = sample.VoltageMillivolt;
                    snapshot.CurrentMilliamp = sample.CurrentMilliamp;
                    SensorProgram.WriteSnapshot(snapshot);
                    nextInterval = BatteryIntervalMs;
                }
            } catch(Exception ex) {
                retryAfterUtc = DateTime.UtcNow.AddMilliseconds(IdleIntervalMs);
                SensorProgram.TryWriteInvalid(ex.Message, lastNative);
            }
            Schedule(nextInterval);
        }

        protected override void Dispose(bool disposing) {
            if(disposing && !disposed) {
                disposed = true;
                timer.Stop(); timer.Tick -= OnTick; timer.Dispose();
                ReleaseReader();
                if(window != null) window.Dispose();
                BatteryDevice.Reset();
                SensorProgram.TryWriteInvalid("传感器已停止", lastNative);
            }
            base.Dispose(disposing);
        }
    }

    internal sealed class PowerWindow : NativeWindow, IDisposable {
        const int WM_POWERBROADCAST = 0x0218, WM_QUERYENDSESSION = 0x0011, WM_ENDSESSION = 0x0016;
        static readonly Guid ConsoleDisplayState = new Guid("6FE69556-704A-47A0-8F24-C28D936FDA47");
        readonly SensorContext context;
        IntPtr notification;

        [DllImport("user32.dll", SetLastError = true)]
        static extern IntPtr RegisterPowerSettingNotification(IntPtr recipient, ref Guid setting, uint flags);
        [DllImport("user32.dll", SetLastError = true)]
        static extern bool UnregisterPowerSettingNotification(IntPtr handle);

        internal PowerWindow(SensorContext context) {
            this.context = context;
            // A hidden top-level window receives suspend/resume broadcasts;
            // HWND_MESSAGE windows do not receive those broadcasts.
            CreateHandle(new CreateParams { Caption = "DerrickBatteryDeskSensor", Style = 0, ExStyle = 0x08000080 });
            Guid setting = ConsoleDisplayState;
            notification = RegisterPowerSettingNotification(Handle, ref setting, 0);
            if(notification == IntPtr.Zero) {
                int error = Marshal.GetLastWin32Error();
                DestroyHandle();
                throw new Win32Exception(error, "无法订阅显示器电源状态，传感器保持停止");
            }
        }

        protected override void WndProc(ref Message message) {
            if(message.Msg == WM_POWERBROADCAST) {
                int kind = message.WParam.ToInt32();
                if(kind == 0x0004) context.Suspend();
                else if(kind == 0x0007 || kind == 0x0012) context.Resume();
                else if(kind == 0x000A) context.PowerSourceChanged();
                else if(kind == 0x8013 && message.LParam != IntPtr.Zero) {
                    Guid setting = (Guid)Marshal.PtrToStructure(message.LParam, typeof(Guid));
                    if(setting == ConsoleDisplayState && Marshal.ReadInt32(message.LParam, 16) == 4)
                        context.DisplayChanged(Marshal.ReadInt32(message.LParam, 20));
                }
                message.Result = new IntPtr(1);
                return;
            }
            if(message.Msg == WM_QUERYENDSESSION) { message.Result = new IntPtr(1); return; }
            if(message.Msg == WM_ENDSESSION && message.WParam != IntPtr.Zero) context.EndSession();
            base.WndProc(ref message);
        }

        public void Dispose() {
            if(notification != IntPtr.Zero) { UnregisterPowerSettingNotification(notification); notification = IntPtr.Zero; }
            if(Handle != IntPtr.Zero) DestroyHandle();
        }
    }
}
