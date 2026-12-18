using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace DerrickBatteryDesk {
    // The main form owns the sampling clock. Switching views reuses the same observations.
    internal sealed class EnergyChart : Control {
        static readonly Color Green=Color.FromArgb(52,199,89), Amber=Color.FromArgb(255,159,10);
        static readonly Color Reference=Color.FromArgb(134,132,130);
        readonly PowerHistory history=new PowerHistory();
        readonly PowerPlot plot=new PowerPlot();
        readonly PointF[] vertices=new PointF[1282];
        internal int HistoryCount { get { return history.Count; } }
        internal double? MeanWatts { get; private set; }
        internal double CoveredSeconds { get { return plot.Seconds; } }
        internal bool Battery { get; private set; }
        internal int Minutes { get; private set; }
        internal string SystemHint { get; set; }
        internal double Reveal=1;
        EnergyTrip trip;
        bool powerMode=true, ac, expired, active, interrupted;
        double lastPaint=-1, reserve;
        DateTime start, target;

        internal EnergyChart() {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            TabStop=false;
            Size=new Size(456,185);
            Margin=Padding.Empty;
            SetStyle(ControlStyles.SupportsTransparentBackColor,true);
            BackColor=Color.Transparent;
            ForeColor=Color.FromArgb(170,170,170);
        }
        internal void Reset() {
            SystemHint=null;
            interrupted=true;
            lastPaint=-1;
            plot.Clear(); MeanWatts=null;
            active=expired=ac=false;
            trip=null;
            Invalidate();
        }
        internal void UpdateData(PowerReading r,EnergyTrip trip,double seconds,bool powerMode,bool battery=false,int minutes=5) {
            if(r==null || !r.Valid || !(seconds>=0 && seconds<TimeSpan.MaxValue.TotalSeconds)) {
                Reset(); return;
            }
            minutes=Settings.ValidMinutes(minutes);
            bool redraw=lastPaint<0 || seconds<lastPaint || ac!=r.Ac || this.powerMode!=powerMode ||
                Battery!=battery || Minutes!=minutes;
            if(interrupted && history.Count>0 && seconds>history.LastTime)
                history.Add(null,(history.LastTime+seconds)*.5);
            interrupted=false;
            history.Add(r,seconds);
            bool hasTrip=!r.Ac && trip!=null && trip.Active;
            if(hasTrip!=active || (hasTrip && (trip.Start!=start || trip.Target!=target ||
                trip.ReservePercent!=reserve || trip.Expired!=expired))) redraw=true;
            active=hasTrip;
            this.trip=hasTrip ? trip : null;
            if(active) {
                start=trip.Start; target=trip.Target; reserve=trip.ReservePercent; expired=trip.Expired;
            }
            this.powerMode=powerMode;
            ac=r.Ac;
            Battery=battery;
            Minutes=minutes;
            double refresh=!powerMode ? 5 : minutes<=1 ? 1 : minutes<=30 ? 3 : 5;
            if(redraw || seconds-lastPaint>=refresh || (powerMode && plot.Count<2)) {
                lastPaint=seconds;
                if(powerMode) MeanWatts=history.Read(Battery,Minutes,plot);
                Invalidate();
            }
        }
        internal static string Tick(int minutes,int back) {
            if(back==0) return Ui.T("现在","Now");
            if(minutes==1) return "-"+back+Ui.T(" 秒"," s");
            if(back%3600==0) return "-"+back/3600+Ui.T(" 小时"," h");
            return "-"+back/60+Ui.T(" 分"," min");
        }

        static float Y(RectangleF box,double value,double ceiling) {
            return box.Bottom-box.Height*(float)Math.Min(1,Math.Max(0,value/ceiling));
        }
        static double PowerCeiling(double max) {
            double quarter=Math.Max(1,max*1.05/4);
            double unit=Math.Pow(10,Math.Floor(Math.Log10(quarter)));
            double step=quarter/unit;
            return 4*unit*(step<=1 ? 1 : step<=2 ? 2 : step<=2.5 ? 2.5 : step<=5 ? 5 : 10);
        }

        protected override void OnPaint(PaintEventArgs e) {
            base.OnPaint(e);
            if(ClientSize.Width<160 || ClientSize.Height<85) return;
            Graphics g=e.Graphics;
            float scale=Math.Max(.65f,ClientSize.Width/456f);
            var box=RectangleF.FromLTRB((powerMode ? 56 : 47)*scale,13*scale,ClientSize.Width-23*scale,ClientSize.Height-30*scale);
            double ceiling=100, bottom=0, span=0;
            int count=0;
            if(powerMode && plot.Count>0) {
                if(plot.Min<0 && plot.Max>0) {
                    ceiling=PowerCeiling(Math.Max(-plot.Min,plot.Max));
                    bottom=-ceiling;
                } else if(plot.Min<0) {
                    bottom=-PowerCeiling(-plot.Min);
                    ceiling=0;
                } else {
                    ceiling=PowerCeiling(plot.Max);
                    if(plot.Max==0) bottom=-ceiling;
                }
                for(int i=0;i<plot.Count;i++) {
                    var v=plot.Points[i];
                    vertices[count++]=new PointF(box.Left+(float)v.X*box.Width,Y(box,v.Watts-bottom,ceiling-bottom));
                }
            } else if(!powerMode && trip!=null && trip.Active) {
                span=Math.Max(trip.DurationHours,trip.ElapsedHours);
                for(int i=0;i<trip.Count;i++) {
                    var point=trip[i];
                    vertices[count++]=new PointF(box.Left+(span>0 ? (float)(point.Hours/span)*box.Width : 0),Y(box,point.Percent,100));
                }
            }
            using(var font=new Font("Microsoft YaHei UI",11.5f*scale,FontStyle.Regular,GraphicsUnit.Pixel))
            using(var text=new SolidBrush(ForeColor))
            using(var align=new StringFormat { LineAlignment=StringAlignment.Center, Alignment=StringAlignment.Center })
            using(var grid=new Pen(Color.FromArgb(41,255,255,255),Math.Max(1,scale*.7f)))
            using(var reference=new Pen(Reference,1.4f*scale)) {
                if(count==0) {
                    string empty=powerMode
                        ? (Battery ? Ui.T("等待电池功率读数","Waiting for battery power data") : SystemHint ?? Ui.T("等待整机功率读数","Waiting for system power data"))
                        : (ac ? Ui.T("拔电后开始记录","Unplug to start recording") : Ui.T("等待电池读数","Waiting for battery data"));
                    g.DrawString(empty,font,text,ClientSize.Width*.5f,ClientSize.Height*.5f,align);
                    return;
                }
                align.Alignment=StringAlignment.Far;
                for(int i=0;i<=4;i++) {
                    float y=(float)Math.Round(box.Bottom-i*box.Height/4);
                    g.DrawLine(grid,box.Left,y,box.Right,y);
                    var label=(bottom+(ceiling-bottom)*i/4).ToString("0.#")+(powerMode ? " W" : "%");
                    g.DrawString(label,font,text,box.Left-6*scale,y,align);
                }
                int divisions=powerMode ? (Minutes==1 || Minutes>=60 ? (Minutes==180 ? 3 : 4) : 5) : (span>=16 ? 3 : 4);
                if(!powerMode && span<4.0/60) divisions=1;
                for(int i=0;i<=divisions;i++) {
                    if(!powerMode && span==0 && i>0) break;
                    string label;
                    if(powerMode) label=Tick(Minutes,(divisions-i)*Minutes*60/divisions);
                    else {
                        var t=trip.Start.AddHours(span*i/divisions);
                        label=t.ToString(span>=16 ? "MM-dd HH:mm" : span<4.0/60 ? "HH:mm:ss" : "HH:mm");
                    }
                    float x=box.Left+(i*box.Width/divisions);
                    align.Alignment=StringAlignment.Center;
                    if(!powerMode && (span>=16 || span<4.0/60)) {
                        if(i==0) align.Alignment=StringAlignment.Near;
                        else if(i==divisions) align.Alignment=StringAlignment.Far;
                    }
                    g.DrawString(label,font,text,x,box.Bottom+16*scale,align);
                }
                g.SmoothingMode=SmoothingMode.AntiAlias;
                // A range change reveals the new trace without interpolating
                // measurements. Never animate routine background samples.
                if(Reveal<1) {
                    float edge=box.Left+(float)Reveal*(box.Width+6*scale);
                    g.SetClip(new RectangleF(0,0,edge,Height),CombineMode.Intersect);
                }
                PointF current=vertices[count-1];
                if(powerMode) {
                    float zero=Y(box,-bottom,ceiling-bottom);
                    using(var fill=new LinearGradientBrush(box,Color.FromArgb(85,Green),Color.FromArgb(6,Green),LinearGradientMode.Vertical))
                    using(var area=new GraphicsPath()) {
                        for(int i=0;i<count;i++) {
                            var v=vertices[i];
                            if(plot.Points[i].Start) {
                                area.StartFigure();
                                area.AddLine(v.X,zero,v.X,v.Y);
                            } else area.AddLine(vertices[i-1],v);
                            if(i==count-1 || plot.Points[i+1].Start) {
                                area.AddLine(v.X,v.Y,v.X,zero);
                                area.CloseFigure();
                            }
                        }
                        g.FillPath(fill,area);
                    }
                    float mean=Y(box,MeanWatts.Value-bottom,ceiling-bottom);
                    if(Math.Abs(mean-zero)>scale) g.DrawLine(grid,box.Left,zero,box.Right,zero);
                    g.DrawLine(reference,box.Left,mean,box.Right,mean);
                } else {
                    float end=box.Left+(span>0 ? (float)(trip.DurationHours/span)*box.Width : 0);
                    if(end>box.Left)
                        g.DrawLine(reference,box.Left,Y(box,trip.StartPercent,100),end,Y(box,trip.ReservePercent,100));
                    if(trip.ForecastPercent.HasValue && span>0) {
                        double ahead=Math.Min(trip.RemainingHours,trip.HoursToEmpty.Value);
                        float finish=box.Left+(float)((trip.ElapsedHours+ahead)/span)*box.Width;
                        bool reaches=trip.HoursToReserve.Value+1e-8>=trip.RemainingHours;
                        using(var forecast=new Pen(reaches ? Green : Amber,1.9f*scale)) {
                            forecast.DashStyle=DashStyle.Dash;
                            g.DrawLine(forecast,current,new PointF(finish,Y(box,trip.ForecastPercent.Value,100)));
                        }
                    }
                }
                using(var path=new GraphicsPath())
                using(var trace=new Pen(Green,2.1f*scale) { LineJoin=LineJoin.Round })
                using(var dot=new SolidBrush(Green))
                using(var ring=new SolidBrush(Palette.Surface)) {
                    for(int i=0;i<count;i++) {
                        if(i==0 || (powerMode && plot.Points[i].Start)) {
                            path.StartFigure();
                            if(i<count-1 && powerMode && plot.Points[i+1].Start)
                                g.FillEllipse(dot,vertices[i].X-scale,vertices[i].Y-scale,2*scale,2*scale);
                        } else path.AddLine(vertices[i-1],vertices[i]);
                    }
                    if(path.PointCount>1) g.DrawPath(trace,path);
                    if(powerMode && plot.Points[count-1].X<1) return;
                    g.FillEllipse(ring,current.X-5*scale,current.Y-5*scale,10*scale,10*scale);
                    g.FillEllipse(dot,current.X-3.5f*scale,current.Y-3.5f*scale,7*scale,7*scale);
                }
            }
        }
    }
}
