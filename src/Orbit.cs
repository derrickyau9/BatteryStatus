using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace DerrickBatteryDesk {
    // The native device belongs to the UI thread, and only lives for a gesture.
    internal sealed class OrbitRenderer : IDisposable {
        const DllImportSearchPath Local = DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32;
        [DefaultDllImportSearchPaths(Local), DllImport("DerrickOrbit.dll")]
        static extern IntPtr OrbitOpen([In] byte[] bytes,int size,out int driver);
        [DefaultDllImportSearchPaths(Local), DllImport("DerrickOrbit.dll")]
        static extern int OrbitFrame(IntPtr renderer,IntPtr pixels,int stride,int w,int h,int view,
            float yaw,float pitch,float zoom,float dx,float dy,int percent,int low);
        [DefaultDllImportSearchPaths(Local), DllImport("DerrickOrbit.dll")]
        static extern void OrbitClose(IntPtr renderer);

        static readonly WeakReference mesh=new WeakReference(null);
        IntPtr renderer;
        internal readonly int Driver;
        static byte[] ReadMesh() {
            var bytes=mesh.Target as byte[];
            if(bytes!=null) return bytes;
            using(var stream=typeof(OrbitRenderer).Assembly.GetManifestResourceStream("P16.Orbit.gz")) {
                if(stream==null || stream.Length<18) throw new InvalidDataException("P16.Orbit.gz");
                stream.Seek(-4,SeekOrigin.End);
                int size=new BinaryReader(stream).ReadInt32();
                if(size<48 || size>32*1024*1024) throw new InvalidDataException("P16 mesh size");
                stream.Position=0;
                using(var gz=new GZipStream(stream,CompressionMode.Decompress)) {
                    bytes=new byte[size];
                    for(int at=0;at<size;) {
                        int n=gz.Read(bytes,at,size-at);
                        if(n==0) throw new EndOfStreamException();
                        at+=n;
                    }
                    if(gz.ReadByte()!=-1) throw new InvalidDataException("P16 mesh length");
                }
            }
            mesh.Target=bytes;
            return bytes;
        }
        internal OrbitRenderer() {
            var bytes=ReadMesh();
            renderer=OrbitOpen(bytes,bytes.Length,out Driver);
            if(renderer==IntPtr.Zero) throw new ExternalException("OrbitOpen",Driver);
        }
        internal void Render(Bitmap frame,int view,double yaw,double pitch,double zoom,double dx,double dy,int percent,bool low) {
            var data=frame.LockBits(new Rectangle(Point.Empty,frame.Size),ImageLockMode.WriteOnly,PixelFormat.Format32bppPArgb);
            try {
                int hr=OrbitFrame(renderer,data.Scan0,data.Stride,frame.Width,frame.Height,view,
                    (float)yaw,(float)pitch,(float)zoom,(float)dx,(float)dy,percent,low?1:0);
                if(hr!=0) throw new ExternalException("OrbitFrame",hr);
            } finally { frame.UnlockBits(data); }
        }
        public void Dispose() {
            if(renderer!=IntPtr.Zero) OrbitClose(renderer);
            renderer=IntPtr.Zero;
        }
    }

    internal sealed partial class PackView {
        OrbitRenderer renderer;
        Timer idle;
        Bitmap frame;
        MouseButtons held;
        Point anchor,last;
        bool dragged,dirty;
        double yaw=-.487,pitch=.704,zoom=1,dx,dy;
        internal double OrbitZoom { get { return zoom; } }
        internal bool OrbitLoaded { get { return renderer!=null; } }
        internal bool OrbitActive { get; private set; }
        internal int OrbitDriver { get; private set; }
        internal int OrbitBuilds { get; private set; }
        internal string OrbitError { get; private set; }

        void ReleaseDevice() {
            if(idle!=null) idle.Stop();
            if(renderer!=null) { renderer.Dispose(); renderer=null; }
        }
        void ClearFrame() {
            if(frame!=null) { frame.Dispose(); frame=null; }
            dirty=true;
        }
        void DisposeOrbit() {
            ReleaseDevice();
            ClearFrame();
            if(idle!=null) { idle.Dispose(); idle=null; }
        }
        internal void ResetOrbit() {
            held=MouseButtons.None;
            if(Capture) Capture=false;
            yaw=view==1?0:-.487;
            pitch=view==1?Math.PI/2:.704;
            dx=dy=0; zoom=1;
            OrbitError=null;
            OrbitActive=false;
            ReleaseDevice();
            ClearFrame();
            Invalidate();
        }
        internal void CopyOrbit(PackView from) {
            if(!from.OrbitActive) return;
            View=from.View;
            yaw=from.yaw; pitch=from.pitch; zoom=from.zoom; dx=from.dx; dy=from.dy;
            ChangeOrbit();
        }
        void ChangeOrbit() {
            if(!OrbitActive) DropCache();
            OrbitActive=true; dirty=true;
            Invalidate();
        }
        bool PaintOrbit(Graphics g) {
            if(!OrbitActive) return false;
            if(dirty || frame==null) {
                try {
                    if(renderer==null) {
                        renderer=new OrbitRenderer();
                        OrbitDriver=renderer.Driver;
                    }
                    if(frame==null) {
                        double factor=Math.Min(1,1600.0/Math.Max(Width,Height));
                        frame=new Bitmap(Math.Max(1,(int)Math.Round(Width*factor)),
                            Math.Max(1,(int)Math.Round(Height*factor)),PixelFormat.Format32bppPArgb);
                    }
                    renderer.Render(frame,view,yaw,pitch,zoom,dx,dy,percent,low);
                    OrbitBuilds++;
                    OrbitError=null;
                    dirty=false;
                    if(idle==null) {
                        idle=new Timer { Interval=1700 };
                        idle.Tick+=delegate { ReleaseDevice(); };
                    }
                    idle.Stop(); idle.Start();
                } catch(Exception ex) {
                    ResetOrbit();
                    OrbitError=ex.ToString();
                    System.Diagnostics.Trace.WriteLine(OrbitError);
                    return false;
                }
            }
            if(frame.Size==ClientSize) g.DrawImageUnscaled(frame,0,0);
            else g.DrawImage(frame,ClientRectangle);
            return true;
        }

        protected override void OnMouseDown(MouseEventArgs e) {
            base.OnMouseDown(e);
            if(held!=MouseButtons.None || (e.Button!=MouseButtons.Left && e.Button!=MouseButtons.Right && e.Button!=MouseButtons.Middle)) return;
            held=e.Button;
            dragged=false;
            anchor=last=e.Location;
            Capture=true;
        }
        void MoveOrbit(Point p) {
            if(held==MouseButtons.None || p==last) return;
            if(!dragged) {
                Size threshold=SystemInformation.DragSize;
                if(Math.Abs(p.X-anchor.X)*2<threshold.Width && Math.Abs(p.Y-anchor.Y)*2<threshold.Height) return;
                dragged=true;
                Cursor=held==MouseButtons.Left ? Cursors.SizeAll : Cursors.NoMove2D;
            }
            int x=p.X-last.X,y=p.Y-last.Y;
            last=p;
            if(held==MouseButtons.Left) {
                double speed=4.0/Math.Max(1,Height);
                yaw=Math.IEEERemainder(yaw-speed*x,Math.PI*2);
                pitch=Math.IEEERemainder(pitch+speed*y,Math.PI*2);
            } else {
                dx=ClampPan(dx+2.0*x/Math.Max(1,Width));
                dy=ClampPan(dy-2.0*y/Math.Max(1,Height));
            }
            ChangeOrbit();
        }
        protected override void OnMouseMove(MouseEventArgs e) {
            base.OnMouseMove(e);
            MoveOrbit(e.Location);
        }
        protected override void OnMouseUp(MouseEventArgs e) {
            if(held==e.Button) {
                MoveOrbit(e.Location);
                held=MouseButtons.None;
                Cursor=Cursors.Hand;
                Capture=false;
                if(!dragged && ClientRectangle.Contains(e.Location)) {
                    if(e.Button==MouseButtons.Left) OnClick(EventArgs.Empty);
                    else ResetOrbit();
                }
            }
            base.OnMouseUp(e);
        }
        protected override void OnMouseCaptureChanged(EventArgs e) {
            if(!Capture) { held=MouseButtons.None; Cursor=Cursors.Hand; }
            base.OnMouseCaptureChanged(e);
        }
        protected override void WndProc(ref Message m) {
            // A right drag on the wallpaper must not open Explorer's desktop menu.
            if(m.Msg==0x007B) return; // WM_CONTEXTMENU
            base.WndProc(ref m);
        }
        double ClampPan(double n) {
            double max=.65+.45*zoom;
            return Math.Max(-max,Math.Min(max,n));
        }
        protected override void OnMouseWheel(MouseEventArgs e) {
            var handled=e as HandledMouseEventArgs;
            if(handled!=null) handled.Handled=true;
            double next=Math.Max(.55,Math.Min(5,zoom*Math.Pow(1.16,e.Delta/120.0)));
            if(next!=zoom) {
                double factor=next/zoom;
                zoom=next;
                dx=ClampPan(factor*dx+(1-factor)*(2.0*e.X/Math.Max(1,Width)-1));
                dy=ClampPan(factor*dy+(1-factor)*(1-2.0*e.Y/Math.Max(1,Height)));
                ChangeOrbit();
            }
            base.OnMouseWheel(e);
        }
    }
}
