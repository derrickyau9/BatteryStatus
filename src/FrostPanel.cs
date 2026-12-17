using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Windows.Forms;
using Microsoft.Win32;

namespace DerrickBatteryDesk {
    // A cached crop of the system wallpaper. Never sample screen pixels or other windows.
    internal sealed class FrostPanel : Panel {
        Bitmap surface;
        Rectangle previous;
        bool dirty=true, lastEnabled;
        internal int Builds { get; private set; }
        internal bool HasSurface { get { return surface!=null; } }
        internal FrostPanel() { DoubleBuffered=true; BackColor=Palette.Surface; }
        internal void MarkDirty() { dirty=true; }
        internal void Prepare(bool enabled,Rectangle position) {
            if(!dirty && enabled==lastEnabled && position==previous) return;
            dirty=false; lastEnabled=enabled; previous=position;
            if(surface!=null) {surface.Dispose();surface=null;}
            if(enabled && !SystemInformation.HighContrast) {
                try {
                    if(Convert.ToInt32(Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","EnableTransparency",1))!=0) {
                        surface=MakeGlass(position);
                        if(surface!=null) Builds++;
                    }
                } catch(Exception ex) {Program.Trace("Wallpaper unavailable "+ex.GetType().Name);}
            }
            Invalidate(true);
        }
        protected override void OnPaintBackground(PaintEventArgs e) {
            if(surface==null) base.OnPaintBackground(e);
            else e.Graphics.DrawImageUnscaled(surface,0,0);
        }
        protected override void Dispose(bool disposing) {
            if(disposing && surface!=null){surface.Dispose();surface=null;}
            base.Dispose(disposing);
        }
        static Bitmap MakeGlass(Rectangle area) {
            string cache=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                @"Microsoft\Windows\Themes\TranscodedWallpaper");
            if(!File.Exists(cache) || area.Width<=0 || area.Height<=0 || area.Width>4096 || area.Height>4096) return null;
            Rectangle screen=Screen.PrimaryScreen.Bounds;
            using(var stream=File.Open(cache,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
            using(var source=Image.FromStream(stream,false,false)) {
                if(source.Width>16384 || source.Height>16384) return null;
                string style=Convert.ToString(Registry.GetValue(@"HKEY_CURRENT_USER\Control Panel\Desktop","WallpaperStyle","10"));
                double sx=screen.Width/(double)source.Width,sy=screen.Height/(double)source.Height;
                if(style=="6") sx=sy=Math.Min(sx,sy);
                else if(style=="0") sx=sy=1;
                else if(style!="2") sx=sy=Math.Max(sx,sy);
                double x0=screen.Left+(screen.Width-source.Width*sx)/2;
                double y0=screen.Top+(screen.Height-source.Height*sy)/2;
                // RangeCallout uses 40 logical units, night_blur_primary is #272727:B3.
                int radius=Math.Max(12,(int)Math.Round(40*area.Width/504.0));
                int scale=Math.Max(4,radius/5),padding=10;
                int w=(area.Width+scale-1)/scale+padding*2,h=(area.Height+scale-1)/scale+padding*2;
                using(var small=new Bitmap(w,h,PixelFormat.Format32bppArgb)) {
                    using(var g=Graphics.FromImage(small)) {
                        g.Clear(Palette.Surface);
                        g.InterpolationMode=InterpolationMode.HighQualityBilinear;
                        g.DrawImage(source,new RectangleF((float)((x0-area.Left)/scale)+padding,(float)((y0-area.Top)/scale)+padding,
                            (float)(source.Width*sx/scale),(float)(source.Height*sy/scale)));
                    }
                    var pixels=new int[w*h]; var tmp=new int[w*h];
                    for(int j=0;j<h;j++) for(int i=0;i<w;i++) pixels[j*w+i]=small.GetPixel(i,j).ToArgb();
                    for(int pass=0;pass<3;pass++) {
                        Box(pixels,tmp,w,h,false);
                        Box(tmp,pixels,w,h,true);
                    }
                    for(int j=0;j<h;j++) for(int i=0;i<w;i++) small.SetPixel(i,j,Color.FromArgb(pixels[j*w+i]));
                    var output=new Bitmap(area.Width,area.Height,PixelFormat.Format32bppPArgb);
                    try {
                        using(var g=Graphics.FromImage(output)) {
                            g.InterpolationMode=InterpolationMode.HighQualityBicubic;
                            g.DrawImage(small,new Rectangle(0,0,output.Width,output.Height),padding,padding,
                                (float)area.Width/scale,(float)area.Height/scale,GraphicsUnit.Pixel);
                            using(var tint=new SolidBrush(Color.FromArgb(0xb3,39,39,39))) g.FillRectangle(tint,0,0,area.Width,area.Height);
                            using(var shade=new LinearGradientBrush(new Rectangle(0,0,area.Width,area.Height),
                                Color.FromArgb(46,8,8,8),Color.FromArgb(135,10,10,10),90f))
                                g.FillRectangle(shade,0,0,area.Width,area.Height);
                            using(var rim=new Pen(Color.FromArgb(45,255,255,255))) g.DrawRectangle(rim,0,0,area.Width-1,area.Height-1);
                        }
                        return output;
                    } catch {output.Dispose();throw;}
                }
            }
        }
        static void Box(int[] input,int[] output,int w,int h,bool vertical) {
            for(int y=0;y<h;y++) for(int x=0;x<w;x++) {
                int red=0,green=0,blue=0;
                for(int k=-3;k<=3;k++){
                    int i=vertical ? Math.Max(0,Math.Min(h-1,y+k))*w+x : y*w+Math.Max(0,Math.Min(w-1,x+k));
                    int rgb=input[i];
                    red+=(rgb>>16)&255; green+=(rgb>>8)&255; blue+=rgb&255;
                }
                output[y*w+x]=unchecked((int)0xff000000)|((red/7)<<16)|((green/7)<<8)|(blue/7);
            }
        }
    }
}
