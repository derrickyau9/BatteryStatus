using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace DerrickBatteryDesk {
    // The SVG is rendered during artwork export, never on a sample or repaint.
    // Index 0 means no data. Each source then has 101 whole-percentage levels.
    internal sealed class BatteryLogo : Control {
        [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr icon);
        Bitmap header;
        Icon small;
        int index=-1;
        internal MotionClock Motion { get; set; }
        internal double Inset { get; private set; }
        internal int Frame { get { return index; } }
        internal Icon Small { get { return small; } }

        internal BatteryLogo() {
            Name="AppIcon";
            DoubleBuffered=true;
            TabStop=false;
            SetStyle(ControlStyles.SupportsTransparentBackColor,true);
            BackColor=Color.Transparent;
        }
        internal static int Percent(PowerReading reading) {
            if(reading==null || !reading.Valid || !(reading.FullWh>0 && reading.FullWh<2000 &&
               reading.RemainingWh>=0 && reading.RemainingWh<=reading.FullWh)) return -1;
            if(reading.RemainingWh==reading.FullWh) return 100;
            return Math.Min(99,(int)Math.Round(100*reading.RemainingWh/reading.FullWh,MidpointRounding.AwayFromZero));
        }
        internal static Bitmap Decode(int frame,bool compact) {
            if(frame<0 || frame>202) throw new ArgumentOutOfRangeException("frame");
            using(var reader=new BinaryReader(typeof(BatteryLogo).Assembly.GetManifestResourceStream("BatteryStatus.frames"))) {
                var stream=reader.BaseStream;
                stream.Position=(2*frame+(compact?1:0))*4;
                int start=reader.ReadInt32(),end=reader.ReadInt32();
                if(start<407*4 || end<=start || end>stream.Length) throw new InvalidDataException();
                stream.Position=start;
                using(var png=new MemoryStream(reader.ReadBytes(end-start),false))
                using(var bitmap=new Bitmap(png)) return new Bitmap(bitmap);
            }
        }
        internal static Icon ToIcon(Bitmap source,int size) {
            using(var bitmap=new Bitmap(size,size,PixelFormat.Format32bppArgb)) {
                using(var g=Graphics.FromImage(bitmap)) {
                    g.InterpolationMode=InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode=PixelOffsetMode.Half;
                    g.DrawImage(source,new Rectangle(0,0,size,size));
                }
                IntPtr handle=bitmap.GetHicon();
                try {
                    using(var borrowed=Icon.FromHandle(handle)) return (Icon)borrowed.Clone();
                } finally { DestroyIcon(handle); }
            }
        }
        internal void UpdateLevel(PowerReading reading,NotifyIcon tray) {
            int percent=Percent(reading);
            int next=percent<0 ? 0 : (reading.Ac ? 102 : 1)+percent;
            if(index==next) return;
            Bitmap art=Decode(next,false);
            Icon icon=null;
            try {
                using(var source=Decode(next,true)) icon=ToIcon(source,SystemInformation.SmallIconSize.Width);
                tray.Icon=icon;
            } catch {
                art.Dispose();
                if(icon!=null) icon.Dispose();
                throw;
            }
            if(header!=null) header.Dispose();
            if(small!=null) small.Dispose();
            header=art;
            small=icon;
            bool switched=index>0 && next>0 && ((index>=102)!=(next>=102));
            index=next;
            AccessibleName="Battery Status "+(percent<0 ? "—" : percent+"%");
            Invalidate();
            if(Motion!=null && Motion.Enabled && switched && IsHandleCreated && Visible) {
                // A single short acknowledgement on a change of power source.
                // The numeric charge and tray icon are updated immediately.
                Motion.Start(this,320,delegate(double t) {
                    Inset=t>=1?0:0.095*Math.Sin(t*Math.PI);
                    Invalidate();
                });
            } else if(next==0 && Motion!=null) Motion.Finish(this);
        }
        protected override void OnPaint(PaintEventArgs e) {
            e.Graphics.InterpolationMode=InterpolationMode.HighQualityBicubic;
            e.Graphics.PixelOffsetMode=PixelOffsetMode.Half;
            int pad=(int)Math.Round(Inset*Width);
            e.Graphics.DrawImage(header??AppIcons.Header,Rectangle.Inflate(ClientRectangle,-pad,-pad));
        }
        protected override void Dispose(bool disposing) {
            if(disposing) {
                if(small!=null) { small.Dispose(); small=null; }
                if(header!=null) { header.Dispose(); header=null; }
            }
            base.Dispose(disposing);
        }
    }
}
