using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using DerrickBatteryDesk;

static class OrbitTests {
    [DllImport("user32.dll")]
    static extern IntPtr SendMessage(IntPtr window,int message,IntPtr wParam,IntPtr lParam);

    static IntPtr PointParam(int x,int y) { return (IntPtr)((x & 65535) | (y << 16)); }

    // Send messages to the test control alone, never moving the actual desktop pointer.
    static void Gesture(PackView image,double dx,double dy,bool right=false,Action whileHeld=null) {
        int x=image.Width/2,y=image.Height/2;
        var start=PointParam(x,y);
        var end=PointParam(x+(int)(image.Height*dx),y+(int)(image.Height*dy));
        var button=(IntPtr)(right?2:1);
        SendMessage(image.Handle,right?0x204:0x201,button,start);
        if(whileHeld!=null) {
            SendMessage(image.Handle,0x200,button,PointParam(x+(int)(image.Height*dx/2),y+(int)(image.Height*dy/2)));
            image.Refresh();
            whileHeld();
        }
        if(start!=end) SendMessage(image.Handle,0x200,button,end);
        SendMessage(image.Handle,right?0x205:0x202,IntPtr.Zero,end);
        image.Refresh();
    }
    static void Wheel(PackView image,int delta) {
        var p=image.PointToScreen(new Point(image.Width/2,image.Height/2));
        SendMessage(image.Handle,0x20a,(IntPtr)(delta<<16),PointParam(p.X,p.Y));
        image.Refresh();
    }
    static void Key(PackWindow viewer,Keys key) {
        SendMessage(viewer.Handle,0x100,(IntPtr)(int)key,IntPtr.Zero);
        SendMessage(viewer.Handle,0x101,(IntPtr)(int)key,IntPtr.Zero);
    }
    static void Click(PackWindow viewer,string name) {
        ((StatusButton)viewer.Controls.Find(name,true)[0]).PerformClick();
        viewer.Refresh();
    }

    sealed class Frame {
        internal int Hash,Green,Amber;
        internal Frame(Control control,string name=null) {
            using(var frame=new Bitmap(control.Width,control.Height)) {
                control.DrawToBitmap(frame,new Rectangle(Point.Empty,frame.Size));
                if(name!=null) frame.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,name+".png"),ImageFormat.Png);
                for(int y=0;y<frame.Height;y+=3) for(int x=0;x<frame.Width;x+=3) {
                    var c=frame.GetPixel(x,y);
                    Hash=unchecked(Hash*31+c.ToArgb());
                    if(c.G>115 && c.G>1.22*c.B && c.G>1.35*c.R) Green++;
                    if(c.R>170 && c.G>85 && c.G<.75*c.R && c.B<64) Amber++;
                }
            }
        }
    }

    static void Thumbnail(PackWindow host,Action<bool,string> check) {
        using(var small=new PackView { Size=new Size(320,240) }) {
            int clicks=0;
            small.Click+=delegate { clicks++; };
            host.Controls.Add(small);
            small.BringToFront();
            Gesture(small,0,0);
            check(clicks==1 && !small.OrbitLoaded,"Thumbnail click enlarges without loading 3D");
            Gesture(small,.21,-.02);
            check(clicks==1 && small.OrbitActive && small.OrbitBuilds>0 && !small.Capture,
                "Thumbnail drag rotates without firing another click or retaining capture: "+small.OrbitError);
            Gesture(small,0,0,true);
            check(clicks==1 && !small.OrbitActive,"Thumbnail right-click resets without enlarging");
        }
    }

    internal static void Desktop(MainForm form,Action<bool,string> check) {
        var controls=form.Controls.Find("PackView",true);
        if(controls.Length==0) return; // Only present on the supported P16.
        var preview=(PackView)controls[0];
        int previous=Application.OpenForms.Count;
        Gesture(preview,-.27,.04);
        check(preview.OrbitActive && Application.OpenForms.Count==previous && form.DesktopAttachedForTesting,
            "Attached desktop preview rotates without opening a window");
        Wheel(preview,120);
        new Frame(form,"orbit-desktop");
        Gesture(preview,0,0);
        Application.DoEvents();
        PackWindow popup=null;
        foreach(Form open in Application.OpenForms) if(open is PackWindow) popup=(PackWindow)open;
        check(popup!=null && popup.Visible && Application.OpenForms.Count==previous+1,
            "Single desktop click opens one inspector");
        if(popup!=null) {
            var large=(PackView)popup.Controls.Find("LargePack",true)[0];
            large.Refresh();
            check(large.OrbitActive && large.OrbitBuilds>0 && large.OrbitZoom==preview.OrbitZoom && large.OrbitZoom>1,
                "Inspector inherits the desktop camera and zoom");
            popup.Close();
        }
        Gesture(preview,0,0,true);
        check(!preview.OrbitActive && !preview.OrbitLoaded && form.DesktopAttachedForTesting,
            "Desktop view resets and stays attached after closing inspector");
    }

    internal static void Run(PackWindow viewer,PackView image,Action<bool,string> check) {
        check(!image.OrbitLoaded && !image.OrbitActive && image.OrbitBuilds==0,
            "Static views keep the 3D renderer unloaded");
        var sample=new PowerReading {Valid=true,FullWh=100,RemainingWh=50};
        viewer.SetReading(sample,5);
        int duringDrag=0;
        Gesture(image,-.285,.06,false,delegate { duringDrag=image.OrbitBuilds; });
        check(image.OrbitActive && image.OrbitLoaded && image.OrbitBuilds>0 &&
            (image.OrbitDriver==1 || image.OrbitDriver==2),
            "3D drag renders with "+(image.OrbitDriver==1?"GPU":"WARP")+" "+image.OrbitError);
        check(duringDrag>0 && image.OrbitBuilds>duringDrag,"Drag renders intermediate angles before mouse-up");
        var half=new Frame(image,"orbit-tilt");
        new Frame(viewer,"orbit-viewer");
        check(half.Green>100,"Half-full pack remains visible after rotation ("+half.Green+")");
        int builds=image.OrbitBuilds;
        for(int i=0;i<5;i++) { viewer.SetReading(sample,5); image.Refresh(); }
        check(image.OrbitBuilds==builds,"Unchanged samples and repaints reuse the cached 3D frame");

        // Idle release is asynchronous. Pump the UI until it fires, with a deadline.
        var wait=Stopwatch.StartNew();
        while(image.OrbitLoaded && wait.ElapsedMilliseconds<4000) {
            Application.DoEvents();
            System.Threading.Thread.Sleep(15);
        }
        check(!image.OrbitLoaded && image.OrbitActive && new Frame(image).Hash==half.Hash &&
            image.OrbitBuilds==builds,"Idle release preserves the rotated frame without rendering");
        sample.RemainingWh=100;
        viewer.SetReading(sample,5);
        var full=new Frame(image);
        check(image.OrbitActive && full.Green>1.5*half.Green,
            "Rotated pack refills after idle ("+full.Green+" green samples)");
        sample.RemainingWh=5;
        viewer.SetReading(sample,5);
        var low=new Frame(image);
        check(low.Amber>full.Amber+12 && low.Green<half.Green*.15,"Low charge turns amber on the rotated mesh");
        viewer.SetReading(null,5);
        var missing=new Frame(image);
        check(missing.Green<half.Green*.15 && missing.Amber<low.Amber,"Missing data removes stale 3D charge");

        Wheel(image,120);
        var zoomed=new Frame(image);
        check(image.OrbitZoom>1 && zoomed.Hash!=missing.Hash,"Wheel zooms the rotated model");
        Gesture(image,.07,.06,true);
        check(image.OrbitZoom>1 && zoomed.Hash!=new Frame(image).Hash,"Right drag pans without resetting zoom");
        Wheel(image,-120);
        check(Math.Abs(image.OrbitZoom-1)<.001,"Inverse wheel movement restores scale");
        Click(viewer,"ResetOrbit");
        check(!image.OrbitActive && !image.OrbitLoaded,"Reset button restores the still and releases the renderer");

        Gesture(image,.19,-.02);
        Click(viewer,"View1");
        check(!image.OrbitActive && image.View==1,"Switching views restores the selected home position");
        Gesture(image,.13,-.15);
        var inside=new Frame(image,"orbit-internal");
        check(image.OrbitActive && inside.Hash!=half.Hash,"Internal view rotates independently");
        Key(viewer,Keys.R);
        check(!image.OrbitActive && image.View==1,"R restores the current view");
        Click(viewer,"View2");
        Gesture(image,-.31,-.054);
        var exterior=new Frame(image,"orbit-exterior");
        check(image.OrbitActive && exterior.Hash!=inside.Hash,"Exterior rotates independently");
        Gesture(image,-.43,-.02);
        var rear=new Frame(image,"orbit-rear");
        check(image.OrbitActive && rear.Hash!=exterior.Hash,"Horizontal drag reveals the back of the display");
        Key(viewer,Keys.Home);
        check(!image.OrbitActive && image.View==2,"Home restores the current view");
        Gesture(image,-.08,-.46);
        var bottom=new Frame(image,"orbit-bottom");
        check(image.OrbitActive && bottom.Hash!=exterior.Hash,"Vertical drag reveals the underside");
        Thumbnail(viewer,check);
    }
}
