using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("Battery Status")]
[assembly: AssemblyDescription("Low-overhead Windows desktop battery companion")]
[assembly: AssemblyCompany("Derrick Yao")]
[assembly: AssemblyProduct("Battery Status")]
[assembly: AssemblyCopyright("Copyright © 2026 Derrick Yao")]
[assembly: AssemblyVersion("2.3.0.0")]
namespace DerrickBatteryDesk {
    static class Program {
        internal static bool Tracing;
        internal static void Trace(string message) { if (Tracing) File.AppendAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "trace.txt"), DateTime.Now.ToString("O") + " " + message + Environment.NewLine); }
        [STAThread] static int Main(string[] args) {
            if(args.Length==2 && args[0]=="--model-worker") return NpuBackend.Worker(args[1]);
            Tracing = Array.IndexOf(args, "--trace") >= 0;
            Trace("main args=" + string.Join(" ", args));
            if(args.Length==3 && args[0]=="--monitor") {
                int seconds;
                if(!int.TryParse(args[1],out seconds) || seconds<60 || seconds>1800) return 2;
                return Diagnostics.Monitor(seconds,args[2]);
            }
            if (Array.IndexOf(args, "--diagnose") >= 0) {
                return Diagnostics.Diagnose();
            }
            bool fresh;
            bool panel = Array.IndexOf(args, "--panel") >= 0;
            using (var openSignal = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\DerrickYao.BatteryDesk.Open"))
            using (var desktopSignal = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\DerrickYao.BatteryDesk.Desktop"))
            using (var mutex = new Mutex(true, "Local\\DerrickYao.BatteryDesk.v1", out fresh)) {
                if (!fresh) { if (panel) openSignal.Set(); else desktopSignal.Set(); return 0; }
                Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
                using (var form = new MainForm(panel)) {
                    if(Array.IndexOf(args,"--battery")>=0) form.StartOnBatteryPage();
                    var waiter = ThreadPool.RegisterWaitForSingleObject(openSignal, delegate(object state, bool timeout) {
                        if (form.IsHandleCreated && !form.IsDisposed) try { form.BeginInvoke((Action)form.OpenPanel); } catch (InvalidOperationException) { }
                    }, null, Timeout.Infinite, false);
                    var desktopWaiter = ThreadPool.RegisterWaitForSingleObject(desktopSignal, delegate(object state, bool timeout) {
                        if (form.IsHandleCreated && !form.IsDisposed) try { form.BeginInvoke((Action)form.ReturnToDesktop); } catch (InvalidOperationException) { }
                    }, null, Timeout.Infinite, false);
                    try { Application.Run(form); } finally { waiter.Unregister(null); desktopWaiter.Unregister(null); }
                }
            }
            return 0;
        }
    }
}
