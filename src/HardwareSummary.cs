using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace DerrickBatteryDesk {
    // Use an actual button so keyboard focus, Space and accessibility all work
    // in the standalone panel as well as on the Explorer desktop.
    internal sealed class HardwareToggle : Button {
        internal bool Expanded;
        internal string Model;
        bool hover;
        internal HardwareToggle() {
            Name="HardwareToggle";
            FlatStyle=FlatStyle.Flat;
            FlatAppearance.BorderSize=0;
            DoubleBuffered=true;
            SetStyle(ControlStyles.SupportsTransparentBackColor,true);
            SetStyle(ControlStyles.Opaque,false);
            BackColor=Color.Transparent;
            Cursor=Cursors.Hand;
            Font=new Font("Microsoft YaHei UI",9.5f,FontStyle.Bold);
            AccessibleRole=AccessibleRole.PushButton;
        }
        protected override void OnMouseEnter(EventArgs e) { hover=true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover=false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnPaint(PaintEventArgs e) {
            var g=e.Graphics;
            float k=Width/456f, mid=Height/2f;
            if(hover) using(var wash=new SolidBrush(Color.FromArgb(12,Color.White))) g.FillRectangle(wash,ClientRectangle);
            var state=g.Save();
            g.SmoothingMode=SmoothingMode.AntiAlias;
            g.TranslateTransform(12*k,mid);
            g.ScaleTransform(k,k);
            using(var pen=new Pen(Expanded?Palette.Green:Palette.Ink,1.35f)) {
                pen.StartCap=pen.EndCap=LineCap.Round;
                pen.LineJoin=LineJoin.Round;
                g.DrawRectangle(pen,-6,-6,12,12);
                g.DrawRectangle(pen,-2.4f,-2.4f,4.8f,4.8f);
                for(int i=-4;i<=4;i+=4) {
                    g.DrawLine(pen,i,6,i,8.4f); g.DrawLine(pen,i,-6,i,-8.4f);
                    g.DrawLine(pen,6,i,8.4f,i); g.DrawLine(pen,-6,i,-8.4f,i);
                }
                float v=Expanded?-2.3f:2.3f;
                pen.Width=1.7f;
                g.DrawLines(pen,new[]{new PointF(426,-v),new PointF(431,v),new PointF(436,-v)});
            }
            g.Restore(state);
            var flags=TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter |
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
            TextRenderer.DrawText(g,Text,Font,new Rectangle((int)(31*k),0,(int)(196*k),Height),Palette.Ink,flags);
            if(!string.IsNullOrEmpty(Model))
                TextRenderer.DrawText(g,Model,Parent.Font,new Rectangle((int)(230*k),0,(int)(191*k),Height),
                    Palette.Secondary,flags|TextFormatFlags.Right);
            if(Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g,Rectangle.Inflate(ClientRectangle,-2,-2),Palette.Ink,Palette.Surface);
        }
    }

    public sealed partial class MainForm {
        const int CollapsedUnits=750;
        Panel brand,hardwareRows;
        HardwareToggle hardware;
        Label[] specKeys,specValues;
        Label specLoading;
        HardwareSnapshot hardwareData;
        Task<HardwareSnapshot> hardwareRead;
        int firstDrive;
        double? designCapacity;
        internal Func<HardwareSnapshot> ReadHardware=HardwareSnapshot.Read;
        internal bool HardwarePending { get { return hardwareRead!=null; } }
        internal int HardwareReads { get; private set; }
        internal int CollapsedHeight { get { return ScaleUnits(CollapsedUnits); } }
        int ScaleUnits(int units) { return (int)Math.Round(units*surface.Width/504.0); }
        void AddHardwareSummary(Panel root) {
            var header=At(root,new Panel {BackColor=Color.Transparent},24,650,Inner,44);
            Divider(header,0);
            hardware=At(header,new HardwareToggle { Model=HardwareSnapshot.LocalModel },0,1,Inner,43);
            hardware.Click+=delegate { ToggleHardware(); };
            hardwareRows=At(root,new Panel {Name="HardwareSummary",BackColor=Color.Transparent,Visible=false},
                24,694,Inner,1);
            specLoading=Caption(hardwareRows,"",2,0,Inner-4,40,9,muted);
            specLoading.Name="HardwareLoading";
        }
        void LocalizeHardware() {
            hardware.Text=Ui.T("硬件规格","Hardware specs");
            hardware.AccessibleName=hardware.Text;
            hardware.AccessibleDescription=hardware.Expanded ?
                Ui.T("已展开，单击收起","Expanded. Click to collapse.") : Ui.T("已收起，单击展开","Collapsed. Click to expand.");
            if(hardwareData!=null) hardware.Model=hardwareData.Model;
            hardware.Invalidate();
            specLoading.Text=Ui.T("正在读取本机配置…","Reading hardware…");
            if(hardwareData==null || specValues==null) return;
            var data=hardwareData;
            string cpu=data.Cpu;
            if(data.Cores>0 && data.Threads>0)
                cpu+=(string.IsNullOrEmpty(cpu) ? "" : "   ·   ")+Ui.F("{0} 核 {1} 线程","{0} cores / {1} threads",data.Cores,data.Threads);
            SetSpec(0,Ui.T("处理器","CPU"),cpu);
            SetSpec(1,Ui.T("内存","Memory"),data.Memory);
            int index=2;
            if(data.Graphics.Count==0) SetSpec(index++,"GPU",null);
            foreach(var card in data.Graphics) {
                string kind=card.Key==HardwareSnapshot.GpuType.Integrated ? Ui.T("核显","iGPU") :
                    card.Key==HardwareSnapshot.GpuType.Discrete ? Ui.T("独显","dGPU") : "GPU";
                SetSpec(index++,kind,card.Value);
            }
            SetSpec(index,"NPU",data.Npu);
            SetBatterySpec();
            for(int i=firstDrive;i<specValues.Length;i++) {
                string label=i==firstDrive?Ui.T("内置存储","Storage"):"";
                SetSpec(i,label,i-firstDrive<data.Drives.Length ? data.Drives[i-firstDrive] : null);
            }
        }
        void SetSpec(int index,string key,string value) {
            specKeys[index].Text=key;
            specValues[index].Text=string.IsNullOrWhiteSpace(value)?"—":value;
        }
        void SetBatterySpec() {
            SetSpec(firstDrive-1,Ui.T("电池","Battery"),designCapacity>0 && !double.IsInfinity(designCapacity.Value) ?
                Ui.F("{0:0.#} Wh   ·   设计容量","{0:0.#} Wh   ·   Design capacity",designCapacity.Value) : null);
        }
        void UpdateDesignCapacity(double? wh) {
            if(designCapacity==wh) return;
            designCapacity=wh;
            if(specValues!=null) SetBatterySpec();
        }
        // Rebuild only if the device count changes. Value and language updates
        // reuse the controls, scroll position and existing glass background.
        void CreateSpecRows(int driveStart,int count) {
            firstDrive=driveStart;
            specKeys=new Label[count]; specValues=new Label[count];
            hardwareRows.SuspendLayout();
            for(int i=hardwareRows.Controls.Count-1;i>=0;i--) {
                var child=hardwareRows.Controls[i];
                if(child!=specLoading) child.Dispose();
            }
            specLoading.Visible=false;
            int y=1;
            for(int i=0;i<count;i++) {
                if(i==firstDrive) {
                    At(hardwareRows,new Panel { BackColor=Color.FromArgb(58,61,65) },
                        0,ScaleUnits(y+6),hardwareRows.Width,1);
                    y+=13;
                }
                int top=ScaleUnits(y),h=ScaleUnits(y+24)-top,split=ScaleUnits(87);
                specKeys[i]=Caption(hardwareRows,"",0,top,split-3,h,8.8f,muted);
                specValues[i]=Caption(hardwareRows,"",split,top,hardwareRows.Width-split,h,9,ForeColor);
                specValues[i].Name="HardwareValue"+i;
                y+=24;
            }
            hardwareRows.Height=ScaleUnits(y+10);
            LocalizeHardware();
            hardwareRows.ResumeLayout(false);
        }
        void LayoutHardware() {
            int body=hardware.Expanded ? hardwareRows.Height : 0;
            int scroll=AutoScrollPosition.Y;
            SuspendLayout();
            surface.SuspendLayout();
            hardwareRows.Visible=hardware.Expanded;
            brand.Top=hardwareRows.Top+body;
            surface.Height=CollapsedHeight+body;
            surface.ResumeLayout(false);
            FitScreen();
            ResumeLayout(true);
            DesktopHost.Place(this,desktop);
            if(hardware.Expanded && surface.Height>ClientSize.Height) {
                // On small displays bring the details into view while keeping
                // their disclosure button reachable above them.
                int target=Math.Min(surface.Height-ClientSize.Height,hardware.Parent.Top);
                AutoScrollPosition=new Point(0,Math.Max(0,target));
            } else if(scroll!=0) AutoScrollPosition=Point.Empty;
            UpdateGlass();
            DesktopHost.Repaint(this);
        }
        void ToggleHardware() {
            hardware.Expanded=!hardware.Expanded;
            LocalizeHardware();
            if(hardwareData==null) hardwareRows.Height=ScaleUnits(44);
            LayoutHardware();
            if(!hardware.Expanded || hardwareRead!=null) return;
            HardwareReads++;
            hardwareRead=Task.Run(ReadHardware);
            hardwareRead.ContinueWith(delegate(Task<HardwareSnapshot> task) {
                if(task.IsFaulted) Program.Trace("Hardware details: "+task.Exception.GetBaseException().GetType().Name);
                try { BeginInvoke((Action)ShowHardware); }
                catch(InvalidOperationException) { } // Closed or recreating the handle.
            },TaskScheduler.Default);
        }
        void ShowHardware() {
            if(IsDisposed || Disposing || hardwareRead==null || !hardwareRead.IsCompleted) return;
            var task=hardwareRead;
            hardwareRead=null;
            hardwareData=task.Status==TaskStatus.RanToCompletion ? task.Result : null;
            if(hardwareData==null) hardwareData=new HardwareSnapshot();
            int driveStart=4+Math.Max(1,hardwareData.Graphics.Count);
            int count=driveStart+Math.Max(1,hardwareData.Drives.Length);
            if(firstDrive==driveStart && specValues!=null && specValues.Length==count) {
                LocalizeHardware();
                return;
            }
            CreateSpecRows(driveStart,count);
            if(hardware.Expanded) LayoutHardware();
        }
    }
}
