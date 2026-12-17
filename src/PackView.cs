using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Windows.Forms;

namespace DerrickBatteryDesk {
    // Use the studio render until the first gesture and whenever the view is reset.
    internal sealed partial class PackView : Control {
        int percent=-1, view;
        bool low;
        Bitmap basis,empty;
        Rectangle imageRect;
        internal int Builds { get; private set; }
        internal static readonly string[] Images={"Cutaway","Internal","Exterior"};
        internal int View {
            get { return view; }
            set {
                if(value<0 || value>=Images.Length || value==view) return;
                view=value; DropCache(); ResetOrbit();
            }
        }
        internal PackView() {
            SetStyle(ControlStyles.SupportsTransparentBackColor,true);
            SetStyle(ControlStyles.StandardClick | ControlStyles.StandardDoubleClick,false);
            Cursor=Cursors.Hand;
            DoubleBuffered=true; BackColor=Color.Transparent; TabStop=false;
            AccessibleRole=AccessibleRole.Graphic;
            RefreshLanguage();
        }
        internal void RefreshLanguage() {
            AccessibleName=Ui.T("ThinkPad P16 Gen 3 三维模型，拖动旋转，滚轮缩放，右键单击复位",
                "ThinkPad P16 Gen 3 3D model. Drag to rotate, scroll to zoom, right-click to reset.");
            UpdateDescription();
            if(OrbitError!=null) Invalidate();
        }
        void UpdateDescription() {
            AccessibleDescription=percent<0 ? Ui.T("暂无读数","No battery data") :
                Ui.F("掌托下方 · 整包电量 {0}%","Battery under the palm rest · {0}% charged",percent);
        }
        internal void SetReading(PowerReading r,double reserve) {
            int next=r!=null && r.Valid && r.FullWh>0 && r.RemainingWh>=0 && r.RemainingWh<=r.FullWh
                ? (int)Math.Round(100*r.RemainingWh/r.FullWh) : -1;
            bool alert=next>=0 && 100*r.RemainingWh/r.FullWh<=reserve;
            if(next==percent && alert==low) return;
            percent=next; low=alert;
            UpdateDescription();
            if(view==0) { dirty=true; Invalidate(); }
        }
        void DropCache() {
            if(basis!=null) basis.Dispose();
            if(empty!=null) empty.Dispose();
            basis=empty=null;
        }
        protected override void Dispose(bool disposing) { if(disposing) { DisposeOrbit(); DropCache(); } base.Dispose(disposing); }
        protected override void OnSizeChanged(EventArgs e) { DropCache(); ClearFrame(); base.OnSizeChanged(e); Invalidate(); }
        internal static Bitmap ScaleArt(string name,Size size) {
            using(var stream=typeof(PackView).Assembly.GetManifestResourceStream("P16."+name+".png"))
            using(var src=Image.FromStream(stream,false,false)) {
                var result=new Bitmap(size.Width,size.Height,PixelFormat.Format32bppPArgb);
                using(var g=Graphics.FromImage(result)) {
                    g.CompositingMode=CompositingMode.SourceCopy;
                    g.InterpolationMode=InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode=PixelOffsetMode.Half;
                    g.DrawImage(src,new Rectangle(Point.Empty,size),0,0,src.Width,src.Height,GraphicsUnit.Pixel);
                }
                return result;
            }
        }
        static PointF Pixel(Rectangle r,double u,double v) {
            return new PointF(r.Left+(float)(r.Width*u),r.Top+(float)(r.Height*v));
        }
        // The projected rear and front edges of the pack at x=24 and 339 mm.
        // Depth changes along the oblique camera axis, so interpolate projectively.
        internal static PointF Edge(Rectangle r,double t,bool front) {
            double k=front?1.0851:1.0826;
            double f=t*k/(1-t+t*k);
            return front ? Pixel(r,.362308+.516435*f,.902559-.212509*f)
                         : Pixel(r,.324842+.508455*f,.840482-.203330*f);
        }
        protected override void OnPaint(PaintEventArgs e) {
            if(Width<10 || Height<10) return;
            if(PaintOrbit(e.Graphics)) return;
            if(basis==null) {
                double ratio=view==1 ? 1.43/2 : 1.86/2;
                int w=Math.Max(1,Math.Min(Width,(int)Math.Round(Height/ratio)));
                int h=Math.Max(1,(int)Math.Round(w*ratio));
                imageRect=new Rectangle((Width-w)/2,(Height-h)/2,w,h);
                basis=ScaleArt(Images[view],imageRect.Size);
                Builds++;
            }
            Graphics g=e.Graphics;
            g.DrawImageUnscaled(basis,imageRect.Location);
            if(OrbitError!=null)
                TextRenderer.DrawText(g,Ui.T("暂时无法加载 3D，拖动重试","3D unavailable. Drag to retry."),Font,ClientRectangle,Palette.Orange,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.Bottom | TextFormatFlags.SingleLine);
            if(view!=0 || percent>=100) return;
            var r=imageRect;
            double f=Math.Max(0,percent)/100.0;
            var p=Edge(r,f,false);var q=Edge(r,f,true);
            // The idle render is a registered crop. A margin outside the pack
            // prevents a one-pixel green rim at empty and narrow fill levels.
            var crop=Rectangle.FromLTRB(r.X+(int)Math.Round(.25*r.Width),r.Y+(int)Math.Round(.60*r.Height),
                r.X+(int)Math.Round(.95*r.Width),r.Y+(int)Math.Round(.95*r.Height));
            if(empty==null) empty=ScaleArt("Standby",crop.Size);
            var state=g.Save();
            using(var path=new GraphicsPath()) {
                var v=new PointF(q.X-p.X,q.Y-p.Y);
                var start=f==0 ? Edge(r,-.02,false) : p;
                var end=f==0 ? Edge(r,-.02,true) : q;
                var right=Edge(r,1.021,false);var corner=Edge(r,1.021,true);
                path.AddPolygon(new[]{new PointF(start.X-.08f*v.X,start.Y-.08f*v.Y),
                    new PointF(right.X-.08f*v.X,right.Y-.08f*v.Y),
                    new PointF(corner.X+.08f*v.X,corner.Y+.08f*v.Y),
                    new PointF(end.X+.08f*v.X,end.Y+.08f*v.Y)});
                g.SetClip(path,CombineMode.Intersect);
                g.DrawImageUnscaled(empty,crop.Location);
            }
            g.Restore(state);
            if(low && f>0) {
                using(var orange=new SolidBrush(Color.FromArgb(225,Palette.Orange)))
                    g.FillPolygon(orange,new[]{Edge(r,0,false),p,q,Edge(r,0,true)});
            }
        }
    }

    internal sealed class PackWindow : Form {
        readonly PackView graphic=new PackView { Name="LargePack",Dock=DockStyle.Fill };
        readonly StatusButton[] choices=new StatusButton[3];
        readonly StatusButton reset=new StatusButton("",null){Name="ResetOrbit",Dock=DockStyle.Fill};
        readonly Label caption=new Label {Dock=DockStyle.Bottom,Height=38,ForeColor=Palette.Secondary,TextAlign=ContentAlignment.MiddleCenter};
        int percent=-1;
        internal PackWindow(Icon icon) {
            Icon=icon; Text="ThinkPad P16 Gen 3  ·  Battery Status";
            StartPosition=FormStartPosition.CenterScreen;
            BackColor=Color.FromArgb(27,32,39); ForeColor=Palette.Ink;
            Font=new Font("Microsoft YaHei UI",10F);
            AutoScaleMode=AutoScaleMode.None;
            KeyPreview=true;
            Padding=new Padding(14);
            var area=Screen.PrimaryScreen.WorkingArea;
            float scale;
            using(var g=Graphics.FromHwnd(IntPtr.Zero)) scale=g.DpiX/96f;
            int h=Math.Min((int)(900*scale),(int)(area.Height*.84));
            int w=Math.Min((int)(area.Width*.90),(int)(h*1.13));
            ClientSize=new Size(w,h);
            MinimumSize=new Size(Math.Min(w,(int)(510*scale)),Math.Min(h,(int)(450*scale)));
            caption.Height=(int)(42*scale);
            caption.AutoEllipsis=true;
            var menu=new TableLayoutPanel { Dock=DockStyle.Top, Height=(int)(42*scale),ColumnCount=4,RowCount=1 };
            for(int i=0;i<3;i++) {
                int id=i;
                menu.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,25));
                var choice=choices[i]=new StatusButton("",null){ Name="View"+i,Dock=DockStyle.Fill };
                choice.Click+=delegate { SelectView(id); };
                menu.Controls.Add(choice,i,0);
            }
            menu.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,25));
            reset.Click+=delegate { graphic.ResetOrbit(); };
            menu.Controls.Add(reset,3,0);
            Controls.Add(graphic); Controls.Add(caption); Controls.Add(menu);
            KeyDown+=delegate(object sender, KeyEventArgs e) {
                if(e.KeyCode==Keys.Escape) Close();
                else if(e.KeyCode==Keys.R || e.KeyCode==Keys.Home) { graphic.ResetOrbit(); e.Handled=true; }
                else if(e.KeyCode>=Keys.D1 && e.KeyCode<=Keys.D3) SelectView(e.KeyValue-(int)Keys.D1);
            };
            choices[0].Selected=true;
            RefreshLanguage();
        }
        internal void RefreshLanguage() {
            choices[0].Text=Ui.T("电池透视","Battery");
            choices[1].Text=Ui.T("内部俯视","Internals");
            choices[2].Text=Ui.T("整机外观","Exterior");
            reset.Text=Ui.T("复位视角","Reset view");
            graphic.RefreshLanguage();
            UpdateCaption();
        }
        internal void Follow(PackView source) {
            if(!source.OrbitActive) return;
            SelectView(source.View);
            graphic.CopyOrbit(source);
        }
        void SelectView(int index) {
            graphic.View=index;
            for(int i=0;i<3;i++) choices[i].Selected=i==index;
            UpdateCaption();
        }
        void UpdateCaption() {
            string detail=graphic.View==1 ? Ui.T("内部结构","Internals") : graphic.View==2 ? Ui.T("整机外观","Exterior") :
                (percent<0 ? Ui.T("等待电池数据","Waiting for battery data") : Ui.F("整包电量 {0}%","Battery {0}%",percent));
            caption.Text=detail+Ui.T("    ·    左键旋转    滚轮缩放    右键平移    R 复位",
                "  ·  Drag to rotate   Scroll to zoom   Right-drag to pan   R to reset");
        }
        internal void SetReading(PowerReading r,double reserve) {
            graphic.SetReading(r,reserve);
            int next=r!=null && r.Valid && r.FullWh>0 ? (int)Math.Round(100*r.RemainingWh/r.FullWh) : -1;
            if(next!=percent) {percent=next;UpdateCaption();}
        }
    }
}
