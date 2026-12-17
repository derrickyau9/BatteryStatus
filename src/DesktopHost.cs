using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace DerrickBatteryDesk {
    public static class DesktopHost {
        delegate bool EnumProc(IntPtr h, IntPtr parameter);
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc proc, IntPtr parameter);
        [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr child, string className, string title);
        [DllImport("user32.dll", SetLastError=true)] static extern IntPtr SetParent(IntPtr child, IntPtr parent);
        [DllImport("user32.dll")] static extern IntPtr GetParent(IntPtr child);
        [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr h,out Rect rect);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h,out Rect rect);
        [StructLayout(LayoutKind.Sequential)] struct Rect { public int Left,Top,Right,Bottom; public override string ToString() { return Left+","+Top+","+Right+","+Bottom; } }
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h,int command);
        [DllImport("user32.dll")] static extern bool RedrawWindow(IntPtr h,IntPtr rect,IntPtr region,uint flags);
        [DllImport("user32.dll",SetLastError=true)] static extern bool SetLayeredWindowAttributes(IntPtr h,uint key,byte alpha,uint flags);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h,int attribute,out int value,int size);
        [DllImport("user32.dll", EntryPoint="GetWindowLong")] static extern int GetStyle(IntPtr h, int index);
        [DllImport("user32.dll", EntryPoint="SetWindowLong")] static extern int SetStyle(IntPtr h, int index, int value);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] static extern int MapWindowPoints(IntPtr from, IntPtr to, ref Point point, uint count);
        [StructLayout(LayoutKind.Sequential)] struct Point { public int X,Y; }
        public static IntPtr FindDesktop() {
            IntPtr host = IntPtr.Zero;
            EnumWindows(delegate(IntPtr h, IntPtr unused) {
                if (FindWindowEx(h, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero) { host = h; return false; }
                return true;
            }, IntPtr.Zero); return host;
        }
        public static void SetPresentationStyle(Form form, bool panel) {
            int ex=GetStyle(form.Handle,-20);
            SetStyle(form.Handle,-20,panel ? (ex & ~0x80)|0x40000 : (ex|0x80)&~0x40000);
        }
        public static bool HasPanelStyle(Form form) { return IsWindowVisible(form.Handle) && GetParent(form.Handle)==IntPtr.Zero && (GetStyle(form.Handle,-20)&0x80)==0 && (GetStyle(form.Handle,-16)&0x40000000)==0; }
        public static bool IsAttached(Form form, IntPtr host) {
            return host != IntPtr.Zero && IsWindow(host) && GetParent(form.Handle) == host &&
                (GetStyle(form.Handle,-16) & 0x40000000) != 0;
        }
        public static string Diagnostics(Form form) { int cloak; Rect parentRect,windowRect; GetClientRect(GetParent(form.Handle),out parentRect); GetWindowRect(form.Handle,out windowRect); DwmGetWindowAttribute(form.Handle,14,out cloak,4); return "hwnd="+form.Handle+" nativeVisible="+IsWindowVisible(form.Handle)+" cloak="+cloak+" parentClient="+parentRect+" window="+windowRect+" style="+GetStyle(form.Handle,-16).ToString("X")+" ex="+GetStyle(form.Handle,-20).ToString("X"); }
        public static void ShowPanel(Form form) { ShowWindow(form.Handle,5); }
        // Changing ShowInTaskbar can recreate the form handle. Reattach any child
        // that WinForms left parked during this transition, before painting.
        internal static void RestoreChildren(Control parent) {
            if(!parent.IsHandleCreated) return;
            foreach(Control c in parent.Controls) {
                if(!c.IsHandleCreated) continue;
                if(GetParent(c.Handle)!=parent.Handle) {
                    SetParent(c.Handle,parent.Handle);
                    SetWindowPos(c.Handle,IntPtr.Zero,c.Left,c.Top,c.Width,c.Height,0x14u|(c.Visible ? 0x40u : 0));
                }
                RestoreChildren(c);
            }
        }
        public static void Repaint(Form form) {
            if(!form.Visible || !form.IsHandleCreated) return;
            form.PerformLayout();
            form.Invalidate(true);
            // SetParent changes the native render target. Repaint descendants as well
            // as the form; changing its parent/style alone does not invalidate them.
            RedrawWindow(form.Handle,IntPtr.Zero,IntPtr.Zero,0x1|0x4|0x80|0x100|0x400);
        }
        public static bool Attach(Form form, IntPtr host) {
            if (host == IntPtr.Zero) return false;
            int old = GetStyle(form.Handle, -16);
            SetStyle(form.Handle, -16, (old & ~unchecked((int)0x80000000)) | 0x40000000);
            SetParent(form.Handle, host);
            if (GetParent(form.Handle) != host) { SetStyle(form.Handle, -16, old); return false; }
            // Explorer's desktop composition can discard ordinary child-window GDI
            // output. An opaque layered child gives the controls a retained surface.
            int ex=GetStyle(form.Handle,-20);
            SetStyle(form.Handle,-20,ex|0x80000);
            if(!SetLayeredWindowAttributes(form.Handle,0,255,2)) {
                SetStyle(form.Handle,-20,ex); SetParent(form.Handle,IntPtr.Zero);
                SetStyle(form.Handle,-16,old); return false;
            }
            Place(form, host); return true;
        }
        internal static int TopFor(System.Drawing.Rectangle area,int height,int collapsed) {
            int centered=(area.Height-Math.Min(height,collapsed))/2;
            return area.Top+Math.Max(16,Math.Min(centered,area.Height-height-16));
        }
        public static void Place(Form form, IntPtr host) {
            var area = Screen.PrimaryScreen.WorkingArea;
            var desk=form as MainForm;
            Point p = new Point { X = area.Right - form.Width - 24,
                Y = TopFor(area,form.Height,desk==null ? form.Height : desk.CollapsedHeight) };
            if (host != IntPtr.Zero) MapWindowPoints(IntPtr.Zero, host, ref p, 1);
            // Keep visibility under WinForms control. SWP_SHOWWINDOW here can expose
            // an empty surface before managed child controls have been restored.
            SetWindowPos(form.Handle, IntPtr.Zero, p.X, p.Y, form.Width, form.Height, 0x10 | 0x20);
        }
        public static void Detach(Form form) {
            SetParent(form.Handle, IntPtr.Zero);
            SetStyle(form.Handle,-20,GetStyle(form.Handle,-20)&~0x80000);
            int old = GetStyle(form.Handle, -16);
            SetStyle(form.Handle, -16, (old & ~0x40000000) | unchecked((int)0x80000000));
            Place(form, IntPtr.Zero);
        }
    }
}
