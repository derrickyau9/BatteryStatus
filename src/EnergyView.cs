using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using System.Collections.Generic;

namespace DerrickBatteryDesk {
    // Share one set of icons across desktop reattachments and language changes.
    internal static class AppIcons {
        internal static Icon Load(int size) {
            using(var source=typeof(AppIcons).Assembly.GetManifestResourceStream("BatteryStatus.ico"))
                return new Icon(source,size,size);
        }
        internal static readonly Icon Window=Load(SystemInformation.IconSize.Width);
        internal static readonly Icon Tray=Load(SystemInformation.SmallIconSize.Width);
        internal static readonly Bitmap Header=LoadHeader();
        static Bitmap LoadHeader() {
            using(var icon=Load(128)) return icon.ToBitmap();
        }
    }

    // Reuse the bitmaps rendered from assets/symbols at build time.
    internal static class Palette {
        internal static readonly Color Surface=Color.FromArgb(22,22,22), Card=Color.FromArgb(36,36,36),
            Ink=Color.FromArgb(236,236,236), Secondary=Color.FromArgb(168,168,168),
            Green=Color.FromArgb(52,199,89), Orange=Color.FromArgb(255,159,10);
        static readonly Dictionary<string,Bitmap> images=new Dictionary<string,Bitmap>();
        internal static Bitmap Image(string key) {
            Bitmap b;
            if(!images.TryGetValue(key,out b)) {
                using(var stream=typeof(Palette).Assembly.GetManifestResourceStream("Symbols."+key+".png"))
                using(var image=new Bitmap(stream)) b=new Bitmap(image);
                images.Add(key,b);
            }
            return b;
        }
        internal static void Paint(Graphics g,string key,Rectangle dest) {
            var bmp=Image(key);
            var src=new Rectangle(0,0,bmp.Width,bmp.Height);
            var old=g.InterpolationMode;
            g.InterpolationMode=InterpolationMode.HighQualityBicubic;
            g.DrawImage(bmp,dest,src,GraphicsUnit.Pixel);
            g.InterpolationMode=old;
        }
    }

    internal sealed class StatusSymbol : Control {
        string key;
        internal string Key { get { return key; } set { if(key!=value) {key=value;Invalidate();} } }
        public StatusSymbol(string name) { Key=name; DoubleBuffered=true; TabStop=false; SetStyle(ControlStyles.SupportsTransparentBackColor,true); BackColor=Color.Transparent; }
        protected override void OnPaint(PaintEventArgs e) { Palette.Paint(e.Graphics,key,ClientRectangle); }
    }

    internal sealed class StatusButton : Button {
        internal string Symbol;
        internal MotionClock Motion { get; set; }
        internal double SelectionProgress { get; private set; }
        internal double HoverProgress { get; private set; }
        internal double PressProgress { get; private set; }
        bool selected,hover,mouseDown,keyDown;
        public bool Selected { get { return selected; } set { if(value!=selected) {selected=value;Animate();} } }
        public StatusButton(string text,string icon) {
            Text=text; Symbol=icon; DoubleBuffered=true; Cursor=Cursors.Hand;
            FlatStyle=FlatStyle.Flat; FlatAppearance.BorderSize=0;
            SetStyle(ControlStyles.SupportsTransparentBackColor,true);
            UseVisualStyleBackColor=false; BackColor=Color.Transparent;
            // ButtonBase assumes the foreground covers the whole control. Rounded
            // translucent fills need a fresh parent background on every WM_PAINT.
            SetStyle(ControlStyles.Opaque,false);
        }
        // A single track per button. When input reverses, continue from the
        // painted appearance instead of jumping back to a previous endpoint.
        void Animate() {
            double s=selected?1:0, h=hover?1:0, p=keyDown || (mouseDown && hover)?1:0;
            if(Motion==null || !Motion.Enabled || !IsHandleCreated || !Visible || !Enabled) {
                if(Motion!=null) Motion.Cancel(this);
                SelectionProgress=s; HoverProgress=h; PressProgress=p;
                Invalidate();
                return;
            }
            double a=SelectionProgress, b=HoverProgress, c=PressProgress;
            if(a==s && b==h && c==p) { Motion.Cancel(this); return; }
            Motion.Start(this,p>c?80:a!=s?175:125,delegate(double t) {
                SelectionProgress=a+(s-a)*t;
                HoverProgress=b+(h-b)*t;
                PressProgress=c+(p-c)*t;
                Invalidate();
            });
        }
        protected override void OnMouseEnter(EventArgs e) { hover=true; Animate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover=false; Animate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) {
            if(e.Button==MouseButtons.Left) { mouseDown=hover=true; Animate(); }
            base.OnMouseDown(e);
        }
        protected override void OnMouseUp(MouseEventArgs e) {
            if(e.Button==MouseButtons.Left && mouseDown) { mouseDown=false; Animate(); }
            base.OnMouseUp(e);
        }
        protected override void OnMouseCaptureChanged(EventArgs e) {
            if(!Capture && mouseDown) { mouseDown=false; Animate(); }
            base.OnMouseCaptureChanged(e);
        }
        protected override void OnKeyDown(KeyEventArgs e) {
            if(e.KeyCode==Keys.Space && !keyDown) { keyDown=true; Animate(); }
            base.OnKeyDown(e);
        }
        protected override void OnKeyUp(KeyEventArgs e) {
            if(e.KeyCode==Keys.Space && keyDown) { keyDown=false; Animate(); }
            base.OnKeyUp(e);
        }
        protected override void OnLostFocus(EventArgs e) {
            if(keyDown) { keyDown=false; Animate(); }
            base.OnLostFocus(e);
        }
        protected override void OnClick(EventArgs e) {
            // Enter and short clicks may have no painted press frame.
            if(Motion!=null && Motion.Enabled && PressProgress<.55) { PressProgress=.55; Animate(); }
            base.OnClick(e);
        }
        void ResetInput() {
            mouseDown=keyDown=hover=false;
            if(Motion!=null) Motion.Cancel(this);
            SelectionProgress=selected?1:0;
            PressProgress=HoverProgress=0;
        }
        protected override void OnEnabledChanged(EventArgs e) {
            if(!Enabled) ResetInput();
            base.OnEnabledChanged(e);
        }
        protected override void OnVisibleChanged(EventArgs e) {
            if(!Visible) ResetInput();
            base.OnVisibleChanged(e);
        }
        protected override void Dispose(bool disposing) {
            if(disposing && Motion!=null) Motion.Cancel(this);
            base.Dispose(disposing);
        }
        Color BackgroundTint() {
            if(!Enabled) return Color.FromArgb(72,20,20,20);
            // Blend in premultiplied alpha so the glass stays visible throughout.
            double s=SelectionProgress,h=HoverProgress;
            double dark=98*(1-s)*(1-h), light=54*s+38*h*(1-s)+10*h*s+18*PressProgress;
            int rgb=(int)Math.Round((12*dark+255*light)/(dark+light));
            return Color.FromArgb((int)Math.Round(dark+light),rgb,rgb,rgb);
        }
        protected override void OnPaint(PaintEventArgs e) {
            var g=e.Graphics;float k=g.DpiX/96f;
            bool icon=Symbol!=null;
            int d=icon?(int)(21*k):0;
            Color bg=BackgroundTint();
            float inset=(float)(1.5*k*PressProgress), right=Width-inset-1,bottom=Height-inset-1;
            float arc=Math.Min(Math.Max(6,13*k),Math.Min(right-inset,bottom-inset));
            if(arc<=0) return;
            g.SmoothingMode=SmoothingMode.AntiAlias;
            using(var path=new GraphicsPath())
            using(var brush=new SolidBrush(bg)) {
                path.AddArc(inset,inset,arc,arc,180,90);path.AddArc(right-arc,inset,arc,arc,270,90);
                path.AddArc(right-arc,bottom-arc,arc,arc,0,90);path.AddArc(inset,bottom-arc,arc,arc,90,90);
                path.CloseFigure(); g.FillPath(brush,path);
            }
            if(Enabled && SelectionProgress>0) {
                float span=(float)(Math.Min(Width*.15,12*k)*SelectionProgress);
                float middle=(Width-1)*.5f,y=bottom-(icon?3.6f:2f)*k;
                using(var pen=new Pen(Color.FromArgb((int)(255*SelectionProgress),Palette.Green),(icon?2f:1.6f)*k)) {
                    pen.StartCap=pen.EndCap=LineCap.Round;
                    g.DrawLine(pen,middle-span,y,middle+span,y);
                }
            }
            var flags=TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPadding|TextFormatFlags.SingleLine|TextFormatFlags.EndEllipsis;
            int left=0,dy=(int)Math.Round(k*PressProgress);
            if(icon) {
                int tw=TextRenderer.MeasureText(g,Text,Font,new Size(Width,Height),TextFormatFlags.NoPadding).Width;
                int x=(Width-tw-d-(int)(6*k))/2;
                Palette.Paint(g,Symbol,new Rectangle(Math.Max(0,x),(Height-d)/2+dy,d,d));
                left=d+(int)(6*k);
            }
            TextRenderer.DrawText(g,Text,Font,new Rectangle(left,dy,Width-left,Height),
                !Enabled ? Color.Gray : selected || hover ? Color.White : ForeColor,flags);
            if(Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g,Rectangle.Inflate(ClientRectangle,-3,-3),ForeColor,bg);
        }
    }

    internal sealed class LevelBar : Control {
        double value=-1,reserve;
        internal MotionClock Motion { get; set; }
        internal double DisplayLevel { get; private set; }
        internal double DisplayReserve { get; private set; }
        internal LevelBar() {
            DoubleBuffered=true; TabStop=false; DisplayLevel=-1;
            SetStyle(ControlStyles.SupportsTransparentBackColor,true); BackColor=Color.Transparent;
        }
        internal void SetReading(PowerReading r,double floor) {
            double v=BatteryLogo.Percent(r)<0 ? -1 : Math.Round(r.RemainingWh/r.FullWh,3);
            double marker=floor>0 ? Math.Min(floor/100,1) : 0;
            if(v==value && marker==reserve) return;
            value=v; reserve=marker;
            double from=Math.Max(0,DisplayLevel), line=DisplayReserve;
            // One-pixel changes need just a single paint, and lost readings
            // must clear immediately even when the bar is moving.
            double pixels=Width*Math.Max(Math.Abs(value-from),Math.Abs(reserve-line));
            if(v<0 || pixels<2 || Motion==null || !Motion.Enabled || !IsHandleCreated || !Visible) {
                if(Motion!=null) Motion.Cancel(this);
                DisplayLevel=value; DisplayReserve=reserve;
                Invalidate();
                return;
            }
            Motion.Start(this,230,delegate(double t) {
                DisplayLevel=t==1?v:from+(v-from)*t;
                DisplayReserve=t==1?marker:line+(marker-line)*t;
                Invalidate();
            });
        }
        protected override void OnVisibleChanged(EventArgs e) {
            if(!Visible && Motion!=null) Motion.Finish(this);
            base.OnVisibleChanged(e);
        }
        protected override void Dispose(bool disposing) {
            if(disposing && Motion!=null) Motion.Cancel(this);
            base.Dispose(disposing);
        }
        protected override void OnPaint(PaintEventArgs e) {
            var g=e.Graphics;
            int bar=Height*2/3,y=(Height-bar)/2;
            using(var rail=new SolidBrush(Color.FromArgb(64,64,64))) g.FillRectangle(rail,0,y,Width,bar);
            if(DisplayLevel<0) return;
            using(var fill=new SolidBrush(value<=reserve?Palette.Orange:Palette.Green))
                g.FillRectangle(fill,0,y,(int)Math.Round(Width*DisplayLevel),bar);
            if(DisplayReserve>0) g.FillRectangle(Brushes.White,(int)(Width*DisplayReserve),0,Math.Max(2,Height/9),Height);
        }
    }

    public sealed partial class MainForm {
        readonly EnergyTrip trip=new EnergyTrip();
        readonly BatteryLogo logo=new BatteryLogo();
        readonly FrostPanel surface=new FrostPanel();
        readonly PackView pack=new PackView();
        PackWindow packWindow;
        void OpenPackWindow() {
            if(packWindow==null || packWindow.IsDisposed) {
                packWindow=new PackWindow(Icon);
                packWindow.FormClosed+=delegate {packWindow=null;};
                packWindow.SetReading(reading,settings.Reserve);
                packWindow.Follow(pack);
                packWindow.Show();
            } else {
                if(packWindow.WindowState==FormWindowState.Minimized) packWindow.WindowState=FormWindowState.Normal;
                packWindow.Follow(pack);
            }
            packWindow.Activate();
        }
        internal void StartOnBatteryPage() { SwitchSection(1); }
        void UpdateGlass() {
            var screen=Screen.PrimaryScreen;
            var area=screen.WorkingArea;
            var bounds=new Rectangle(area.Right-surface.Width-24,DesktopHost.TopFor(area,Height,CollapsedHeight),surface.Width,surface.Height);
            surface.Prepare(settings.Frosted,bounds);
        }
        internal int GlassBuilds { get { return surface.Builds; } }
        readonly EnergyChart chart=new EnergyChart();
        readonly Panel[] pages=new Panel[4];
        readonly StatusButton[] tabs=new StatusButton[4];
        readonly Label[] facts=new Label[8];
        Label chartTitle,comparison,legend,refLabel,metric,summary,goalTitle,goalValue,levelText,levelHint;
        StatusSymbol legendImage;
        StatusButton chartSwitch,back,systemChannel,batteryChannel;
        readonly StatusButton[] periods=new StatusButton[Settings.Ranges.Length];
        Label coverage;
        LevelBar chargeLevel;
        bool showingHistory,reminded;
        int currentPage;
        const int Inner=456;
        T At<T>(Control parent,T c,int x,int y,int w,int h) where T:Control {
            c.SetBounds(x,y,w,h);
            parent.Controls.Add(c);
            if(c is Label || c is Button || c is CheckBox) RegisterText(c);
            return c;
        }
        Label Caption(Control parent,string text,int x,int y,int w,int h,float size,Color color,bool strong=false,bool right=false) {
            var l=new Label {Text=text,AutoSize=false,AutoEllipsis=true,UseMnemonic=false,BackColor=Color.Transparent,
                TextAlign=right?ContentAlignment.MiddleRight:ContentAlignment.MiddleLeft,
                ForeColor=color,Font=new Font("Microsoft YaHei UI",size,strong?FontStyle.Bold:FontStyle.Regular)};
            return At(parent,l,x,y,w,h);
        }
        StatusButton ActionButton(Control parent,string label,int x,int y,int w,int h,Action action,string symbol=null) {
            var b=At(parent,new StatusButton(label,symbol) {Motion=motion},x,y,w,h);
            b.Click+=delegate {action();};return b;
        }
        void Divider(Control page,int y) {At(page,new Panel {BackColor=Color.FromArgb(54,54,54)},0,y,Inner,1);}
        void SwitchSection(int index) {
            var old=currentPage;
            if(old!=index) {
                motion.Finish(pageTransition);
                motion.Finish(chart);
            }
            currentPage=index;
            for(int i=0;i<pages.Length;i++){pages[i].Visible=i==index;tabs[i].Selected=i==index;}
            if(!initializing && reading!=null) RenderReading();
            if(index==2 && !initializing && activities.Count==0) RefreshApps();
            AnimatePage(old,index);
        }
        void BuildUi() {
            AutoScroll=true;
            var root=At(this,surface,0,0,504,CollapsedUnits);
            logo.Motion=motion;
            At(root,logo,24,20,36,36);
            Caption(root,"Battery Status",72,17,190,40,15,ForeColor,true).Name="DeskTitle";
            state=Caption(root,"正在读取电池",263,19,217,35,9.6f,muted,false,true);
            string[] titles={"能耗","电池","应用","设置"}, icons={"Bolt","Battery","Apps","Settings"};
            for(int i=0;i<pages.Length;i++) {
                int index=i;
                tabs[i]=ActionButton(root,titles[i],24+i*115,75,111,42,delegate {SwitchSection(index);},icons[i]);
                tabs[i].Name="Section"+i;
                pages[i]=At(root,new Panel { BackColor=Color.Transparent, Name="Page"+index },24,135,Inner,511);
            }
            Overview(pages[0]); BatteryPage(pages[1]); AppsPage(pages[2]); OptionsPage(pages[3]);
            AddHardwareSummary(root);
            brand=At(root,new Panel { BackColor=Color.Transparent },24,CollapsedUnits-56,Inner,54); Divider(brand,0);
            footer=Caption(brand,"Battery Status   ·   Derrick Yao",0,8,324,36,8.5f,muted);
            footer.Name="Attribution";
            back=ActionButton(brand,"返回桌面",350,10,106,32,ReturnToDesktop);
            SwitchSection(0);
        }
        int SelectedMinutes { get { return settings.BatteryChart ? settings.BatteryMinutes : settings.SystemMinutes; } }
        void SelectPower(bool battery,int minutes) {
            bool changed=settings.BatteryChart!=battery || SelectedMinutes!=minutes;
            settings.BatteryChart=battery;
            if(battery) settings.BatteryMinutes=minutes;
            else settings.SystemMinutes=minutes;
            showingHistory=true;
            SaveSettings();
            RenderReading();
            if(changed) RevealChart();
        }
        static string TimeLabel(int minutes) {
            return minutes>=60 ? minutes/60+Ui.T(" 小时"," h") : minutes+Ui.T(" 分钟"," min");
        }
        static string RecordedTime(double seconds) {
            if(seconds<1) return Ui.T("开始记录","Recording…");
            if(seconds<60) return Ui.F("已采样 {0} 秒","Recorded {0} s",(int)seconds);
            int n=(int)(seconds/60);
            if(Ui.English) return "Recorded "+(n<60 ? n+" min" : n/60+" h "+n%60+" min");
            return "已采样 "+(n<60 ? n+" 分钟" : n/60+" 小时 "+n%60+" 分");
        }
        void ShowChart(bool history,bool canForecast) {
            chartSwitch.Visible=canForecast;
            chartSwitch.Enabled=canForecast;
            chartSwitch.Text=history?Ui.T("电量预测","Forecast"):Ui.T("功率趋势","Power trend");
            chartTitle.Visible=!history;
            systemChannel.Visible=batteryChannel.Visible=history;
            systemChannel.Selected=!settings.BatteryChart;
            batteryChannel.Selected=settings.BatteryChart;
            coverage.Visible=history && !canForecast;
            if(history && !canForecast) coverage.Text=RecordedTime(chart.CoveredSeconds);
            for(int i=0;i<periods.Length;i++) {
                periods[i].Visible=history;
                periods[i].Selected=SelectedMinutes==Settings.Ranges[i];
            }
            if(history!=lastHistoryLayout) {
                lastHistoryLayout=history;
                int h=(int)Math.Round(chart.Parent.Height*(history?154:185)/511.0);
                chart.SetBounds(chart.Left,chart.Bottom-h,chart.Width,h);
            }
        }
        bool lastHistoryLayout;
        void Overview(Control p) {
            metric=Caption(p,"整机功率",0,0,216,24,9.5f,muted);
            watts=Caption(p,"— W",0,23,233,61,29,ForeColor,true);
            summary=Caption(p,"预计可用",232,0,224,24,9.5f,muted,false,true);
            estimate=Caption(p,"等待采样",226,25,230,57,16,ForeColor,true,true);
            source=Caption(p,"正在读取电池",0,83,Inner,24,8.8f,muted);
            Divider(p,119);
            chartTitle=Caption(p,"电量预测",0,130,304,33,11,ForeColor,true);
            chartSwitch=ActionButton(p,"功率趋势",330,127,126,32,delegate{ showingHistory=!showingHistory;RenderReading();RevealChart(); });
            chartSwitch.Name="ChartSwitch";
            systemChannel=ActionButton(p,"整机功率",0,127,109,32,delegate {SelectPower(false,settings.SystemMinutes);});
            batteryChannel=ActionButton(p,"电池功率",114,127,109,32,delegate {SelectPower(true,settings.BatteryMinutes);});
            systemChannel.Name="SystemPower";batteryChannel.Name="BatteryPower";
            coverage=Caption(p,"",230,127,226,32,8.7f,muted,false,true);
            for(int i=0;i<periods.Length;i++) {
                int range=Settings.Ranges[i];
                int x=i*460/8;
                var b=ActionButton(p,TimeLabel(range),x,165,(i+1)*460/8-x-4,28,delegate {SelectPower(settings.BatteryChart,range);});
                b.Name="Minutes"+range;
                b.Font=new Font("Microsoft YaHei UI",8.3f);
                b.AccessibleName="最近 "+TimeLabel(range);
                periods[i]=b;
            }
            At(p,chart,0,173,Inner,185);
            chart.Name="PowerPlot";
            ShowChart(false,false);
            legendImage=At(p,new StatusSymbol("Average"),2,370,27,3);
            legend=Caption(p,"预测",39,356,185,30,8.8f,muted);
            At(p,new StatusSymbol("Rated"),233,370,26,3);
            refLabel=Caption(p,"原计划",269,356,187,30,8.8f,muted);
            Divider(p,396);
            budget=Caption(p,"正在计算预算",0,405,Inner,32,11,ForeColor,true);
            guidance=Caption(p,"",0,437,Inner,38,9,muted);
            comparison=Caption(p,"",0,479,321,29,8.6f,muted);
            ActionButton(p,"调整目标",330,476,126,34,delegate {SwitchSection(3);},"Clock");
        }
        void BatteryPage(Control p) {
            string model=HardwareSnapshot.LocalModel;
            Caption(p,String.IsNullOrWhiteSpace(model)?"电池电量":model,0,0,systemEstimate.IsP16?205:Inner,29,11,ForeColor,true);
            levelText=Caption(p,"—",0,34,154,60,25,ForeColor,true);
            levelHint=Caption(p,"",0,88,186,52,9.5f,muted);
            if(systemEstimate.IsP16) {
                At(p,pack,207,0,249,188);
                pack.Name="PackView"; pack.Cursor=Cursors.Hand;
                pack.Click+=delegate {OpenPackWindow();};
            }
            else pack.Dispose();
            chargeLevel=At(p,new LevelBar {Motion=motion,Name="ChargeBar"},0,190,Inner,12);
            Caption(p,systemEstimate.IsP16 ? "白线为预留电量  ·  拖动旋转  ·  滚轮缩放  ·  单击放大  ·  右键复位" :
                "白线标记预留电量  ·  填充表示整包电量",0,205,Inner,24,8.5f,muted);
            Divider(p,237);
            string[] keys={"剩余容量","满充容量","设计容量","容量健康度","电池电压","循环次数","电池功率","独显状态"};
            for(int i=0;i<keys.Length;i++) {
                int x=(i%2)*236, y=246+(i/2)*55;
                Caption(p,keys[i],x,y,210,21,9,muted);
                facts[i]=Caption(p,"—",x,y+19,221,31,11.5f,ForeColor,true);
            }
            Caption(p,"健康度按满充容量与设计容量的比值计算。未上报的数据留空。",0,465,Inner,42,8.5f,muted);
        }
        void AppsPage(Control p) {
            Caption(p,"应用活动",0,2,221,33,13,ForeColor,true);
            ActionButton(p,"刷新应用",335,2,121,34,RefreshApps);
            usageValue=Caption(p,"",0,45,Inner,26,9.5f,ForeColor,true);
            usageValue.Name="SelfUsage";
            usageNote=Caption(p,"",0,71,Inner,24,8.5f,muted);
            usageNote.Name="SelfUsageNote";
            apps=At(p,new ListView {View=View.Details,FullRowSelect=true,MultiSelect=false,HideSelection=false,
                BackColor=Palette.Surface,ForeColor=ForeColor,BorderStyle=BorderStyle.None,OwnerDraw=true,HeaderStyle=ColumnHeaderStyle.Nonclickable},0,105,Inner,280);
            apps.Resize+=delegate {ResizeColumns();};
            apps.Columns.Add("应用 / 进程",155); apps.Columns.Add("CPU %",75); apps.Columns.Add("功耗 W",80); apps.Columns.Add("建议",117);
            apps.DrawColumnHeader+=delegate(object sender,DrawListViewColumnHeaderEventArgs e) {
                using(var bg=new SolidBrush(Palette.Card)) e.Graphics.FillRectangle(bg,e.Bounds);
                TextRenderer.DrawText(e.Graphics,e.Header.Text,Font,e.Bounds,muted,TextFormatFlags.Left|TextFormatFlags.VerticalCenter);
            };
            apps.DrawItem+=delegate(object sender,DrawListViewItemEventArgs e){ e.DrawDefault=true; };
            apps.DrawSubItem+=delegate(object sender,DrawListViewSubItemEventArgs e){e.DrawDefault=true;};
            apps.SelectedIndexChanged+=delegate { UpdateCloseButton(); };
            closeButton=ActionButton(p,"关闭所选并观察",0,398,232,40,CloseSelected); closeButton.Enabled=false;
            ActionButton(p,"独显省电",246,398,210,40,OpenGpuPower);
            experiment=Caption(p,"",0,444,Inner,66,9,muted);
        }
        void ResizeColumns() {
            if(apps==null || apps.Columns.Count<4) return;
            int width=apps.ClientSize.Width-apps.Columns[0].Width-apps.Columns[1].Width-apps.Columns[2].Width;
            if(width>60 && apps.Columns[3].Width!=width) apps.Columns[3].Width=width;
        }
        CheckBox Option(Control p,string label,bool value,int x,int y,int w) {
            return At(p,new CheckBox {Text=label,Checked=value,AutoSize=false,ForeColor=ForeColor,BackColor=Color.Transparent,Cursor=Cursors.Hand},x,y,w,31);
        }
        void OptionsPage(Control p) {
            Caption(p,"续航目标",0,0,290,32,13,ForeColor,true);
            language=ActionButton(p,"English",330,0,126,32,ToggleLanguage);
            language.Name="LanguageToggle";
            targetMode=At(p,new ComboBox { DropDownStyle=ComboBoxStyle.DropDownList,FlatStyle=FlatStyle.Flat,
                BackColor=Palette.Card,ForeColor=ForeColor },0,48,183,31);
            targetMode.Items.AddRange(new object[]{"持续时长（小时）","坚持到指定时间"});
            targetMode.SelectedIndex=settings.DeadlineMode?1:0;
            hours=At(p,new NumericUpDown {Minimum=.5M,Maximum=48,DecimalPlaces=1,Increment=.5M,
                Value=(decimal)settings.TargetHours,BackColor=Palette.Card,ForeColor=ForeColor},199,48,103,30);
            deadline=At(p,new DateTimePicker {Format=DateTimePickerFormat.Custom,CustomFormat="MM-dd HH:mm",ShowUpDown=true,Value=settings.Deadline},198,48,144,30);
            dailyDeadline=Option(p,"每天 18:00",settings.DailyDeadline,352,45,104);
            Caption(p,"预留电量（%）",0,90,181,30,10,ForeColor);
            reserve=At(p,new NumericUpDown {Minimum=0,Maximum=30,Value=(decimal)settings.Reserve,BackColor=Palette.Card,ForeColor=ForeColor},199,92,103,30);
            var alert=Option(p,"达到预留时提醒",settings.ReserveReminder,315,90,141);
            alert.CheckedChanged+=delegate {settings.ReserveReminder=alert.Checked;SaveSettings();};
            targetMode.SelectedIndexChanged+=delegate { SaveControls(); }; hours.ValueChanged+=delegate { SaveControls(); };
            deadline.ValueChanged+=delegate { SaveControls(); }; reserve.ValueChanged+=delegate { SaveControls(); };
            dailyDeadline.CheckedChanged+=delegate { SaveControls(); };
            SyncDeadlineControls();
            goalTitle=Caption(p,"",0,141,Inner,27,10,Palette.Green,true);
            goalValue=Caption(p,"",0,169,Inner,45,9,muted);
            Divider(p,226);
            Caption(p,"桌面与预测",0,239,166,34,10,ForeColor,true);
            var effects=Option(p,"界面动画",settings.Animations,173,240,121);
            effects.Name="MotionToggle";
            effects.CheckedChanged+=delegate {
                settings.Animations=effects.Checked;
                SyncMotion();
                SaveSettings();
            };
            var glass=Option(p,"壁纸毛玻璃",settings.Frosted,298,240,158);
            glass.Name="FrostToggle";
            glass.CheckedChanged+=delegate { settings.Frosted=glass.Checked; SaveSettings(); UpdateGlass(); };
            desktopBox=Option(p,"嵌入桌面",settings.Desktop,0,283,128);
            startupBox=Option(p,"登录时启动",Settings.Startup,141,283,142);
            var learnBox=Option(p,"本地模型学习",settings.LearnModel,298,283,158);
            desktopBox.CheckedChanged+=delegate { settings.Desktop=desktopBox.Checked; SaveSettings(); Rehost(); RefreshVisibility(); };
            startupBox.CheckedChanged+=delegate { if(testSource || snapshotOnly) return; try { Settings.Startup=startupBox.Checked; } catch(Exception ex) { MessageBox.Show(this,ex.Message,Text); } };
            learnBox.CheckedChanged+=delegate { settings.LearnModel=learnBox.Checked; SaveSettings(); if(learning!=null) learning.Pause(); Sample(); };
            modelStatus=Caption(p,"",0,319,Inner,80,9,muted);
            Divider(p,409);
            Caption(p,"实时预测采用近期和较长期平均功率。修改目标后会重新规划，预留设置只用于估算和提醒。",0,420,Inner,55,9,muted);
            Caption(p,"本机处理  ·  不上传数据  ·  不更改硬件充电上限",0,479,Inner,29,8.5f,muted);
        }
        static string Units(double? value,string unit,string digits="0.0") {
            return value.HasValue ? value.Value.ToString(digits)+unit : "—";
        }
        void RenderBattery(BatteryInfo info) {
            var r=reading;
            bool ok=r!=null && r.Valid;
            chargeLevel.SetReading(r,settings.Reserve);
            if(!pack.IsDisposed) pack.SetReading(r,settings.Reserve);
            if(!ok) { foreach(var l in facts) l.Text="—";levelText.Text="—";levelHint.Text=Ui.T("电池数据不可用","No battery data");return; }
            levelText.Text=BatteryLogo.Percent(r)+"%";
            levelHint.Text=info.HoursToFull.HasValue ? Ui.F("按当前充电速度估算\n约 {0} 后充满","Time to full\nAbout {0}",Budget.Duration(info.HoursToFull)) :
                r.Ac ? (r.RemainingWh>=r.FullWh?Ui.T("电池已充满","Fully charged"):r.DisplayBatteryFlow) :
                Ui.F("预留 {0:0}% 后可用\n{1}","Above {0:0}% reserve\n{1}",settings.Reserve,Units(Budget.Available(r.RemainingWh,r.FullWh,settings.Reserve)," Wh"));
            facts[0].Text=Units(r.RemainingWh," Wh");facts[1].Text=Units(r.FullWh," Wh");
            facts[2].Text=Units(info.DesignWh," Wh");facts[3].Text=Units(info.HealthPercent,"%");
            facts[4].Text=Units(info.VoltageV," V","0.00");facts[5].Text=info.Cycles.HasValue?info.Cycles+Ui.T(" 次",""):"—";
            facts[6].Text=r.Ac ? r.DisplayBatteryFlow : (r.IsEstimated?Ui.T("估算 ","Est. "):Ui.T("放电 ","Discharge "))+Units(r.Watts," W");
            facts[7].Text=r.DisplayGpuState??"—";
        }
        void ResetEnergy() { motion.Finish(chart); trip.Reset(); chart.Reset(); }
        void ClearView(string message) {
            UpdateDesignCapacity(null);
            RunAuxiliary(delegate { logo.UpdateLevel(null,tray); });
            if(packWindow!=null) packWindow.SetReading(null,settings.Reserve);
            ResetEnergy();state.Text=Ui.T("电池数据不可用","No battery data"); watts.Text="— W";source.Text=message;estimate.Text=Ui.T("等待采样","Sampling…");
            budget.Text=Ui.T("暂停续航预测","Forecast paused");guidance.Text=Ui.T("电池数据恢复后自动更新。","Forecasting resumes when battery data returns.");comparison.Text="";
            goalTitle.Text=goalValue.Text=legend.Text=refLabel.Text=modelStatus.Text="";
            ShowChart(false,false); chartTitle.Text=Ui.T("等待数据","Waiting for data"); RenderBattery(null);
            TrayText(Ui.T("Battery Status · 电池数据不可用","Battery Status · Battery unavailable"));
        }
        void RenderReading() {
            var now=DateTime.Now;
            if(settings.RefreshDailyDeadline(now)) { SyncDeadlineControls(); SaveSettings(); }
            var r=reading;
            if(r==null || !r.Valid) { ClearView(Ui.T("没有可用的电池读数","No battery reading")); return; }
            RunAuxiliary(delegate { logo.UpdateLevel(r,tray); });
            trip.Observe(r,lastReadTime,now,settings);
            bool history=r.Ac || showingHistory || !trip.Active || trip.DurationHours<=0;
            bool battery=history && settings.BatteryChart;
            chart.SystemHint=null;
            if(r.Ac && !r.SystemWatts.HasValue && !testSource) {
                if(!r.ComponentWatts.HasValue)
                    chart.SystemHint=Ui.T("暂无完整的整机功率数据\n切换到「电池」查看充放电情况",
                        "System power data is incomplete.\nSelect Battery to check charge or discharge.");
                else
                    chart.SystemHint=Ui.T("整机功率待校准\n拔电后保持亮屏，让独显休眠，连续采样至少 60 秒",
                        "System power needs calibration.\nUnplug with the screen on and dGPU asleep for 60+ seconds.");
            }
            chart.UpdateData(r,trip,lastReadTime,history,battery,SelectedMinutes);
            ShowChart(history,!r.Ac && trip.Active && trip.DurationHours>0);
            bool partial=r.Ac && !r.EstimatedSystemWatts.HasValue && r.ComponentWatts.HasValue;
            if(!battery && r.Ac && !r.EstimatedSystemWatts.HasValue)
                coverage.Text=partial ? Ui.T("整机待校准","Calibration needed") : Ui.T("等待读数","Awaiting data");
            if(!history) chartTitle.Text=Ui.T("电量预测  ·  ","Forecast  ·  ")+trip.Target.ToString(trip.Target.Date==now.Date?"HH:mm":"MM-dd HH:mm");
            var info=BatteryInfo.Snapshot(r,!testSource);
            UpdateDesignCapacity(info.DesignWh);
            if(currentPage==1) RenderBattery(info);
            if(packWindow!=null) packWindow.SetReading(r,settings.Reserve);
            double pct=100*r.RemainingWh/r.FullWh;
            double available=Budget.Available(r.RemainingWh,r.FullWh,settings.Reserve);
            double goal=trip.Active ? trip.RemainingHours : settings.DeadlineMode ? (settings.Deadline-now).TotalHours : settings.TargetHours;
            double? allowance=Budget.Watts(available,goal);
            string until=settings.DeadlineMode ? settings.Deadline.ToString(settings.Deadline.Date==now.Date?"HH:mm":"MM-dd HH:mm") :
                trip.Active ? trip.Target.ToString(trip.Target.Date==now.Date?"HH:mm":"MM-dd HH:mm") : settings.TargetHours.ToString("0.#")+Ui.T(" 小时"," h");
            string plan=allowance.HasValue ? ((settings.DeadlineMode||trip.Active?Ui.T("到 ","Until "):Ui.T("持续 ","For "))+until+Ui.T("  ·  平均功耗 ≤ ","  ·  Average power ≤ ")+Units(allowance," W")) :
                (settings.DeadlineMode && settings.DailyDeadline ? Ui.T("今日目标已到  ·  明日自动更新","Goal reached  ·  Resets tomorrow") : Ui.T("目标时间已到，请调整目标","Time is up. Choose a new goal."));
            if(currentPage==3) {
                goalTitle.Text=plan;
                goalValue.Text=Ui.F("预留 {0:0}% 后可用 {1}。","{1} above a {0:0}% reserve. ",settings.Reserve,Units(available," Wh"))+
                    (r.Ac?Ui.T("预算按现在拔电计算。","Assumes you unplug now."):Ui.T("按本次连续放电的剩余时间计算。","Based on time left in this session."));
                modelStatus.Text=testSource?Ui.T("测试数据 · 不记录模型样本","Test data · No samples saved"):snapshotOnly?Ui.T("预览 · 不记录模型样本","Preview · No samples saved"):learning.Display(available);
            }
            bool miss=trip.HoursToReserve.HasValue && trip.HoursToReserve.Value<trip.RemainingHours;
            string percent=BatteryLogo.Percent(r)+"%";
            state.Text=(testSource?Ui.T("测试数据  ·  ","Test  ·  "):"")+(r.Ac?Ui.T("外接电源","Plugged in"):Ui.T("电池供电","On battery"))+"  "+percent;
            string capacity="Battery Status · "+percent+" · "+r.RemainingWh.ToString("0.0")+"/"+r.FullWh.ToString("0.0")+" Wh";
            state.ForeColor=!r.Ac && pct<=settings.Reserve || r.AssistWatts.HasValue?Palette.Orange:muted;
            metric.Text=battery ? (r.IsEstimated?Ui.T("电池功率  ·  估算","Battery power  ·  Est."):Ui.T("电池功率","Battery power")) :
                r.Ac?Ui.T("整机功率  ·  估算","System power  ·  Est."):r.IsEstimated?Ui.T("放电功率  ·  估算","Discharge  ·  Est."):Ui.T("整机放电功率","System discharge");
            if(!battery && r.Ac) {
                if(r.ProvisionalSystemEstimate) metric.Text=Ui.T("整机功率  ·  初步估算","System power  ·  Preliminary");
                else if(partial) metric.Text=Ui.T("CPU + 显卡  ·  分项合计","CPU + GPU  ·  Subtotal");
                else if(!r.SystemWatts.HasValue) metric.Text=Ui.T("整机功率  ·  等待读数","System power  ·  Waiting");
            }
            watts.Text=Units(battery?r.BatteryWatts:partial?r.ComponentWatts:r.SystemWatts," W");
            legendImage.Key=!history && miss?"Over":"Average";
            legend.Text=history ? (battery?Ui.T("＋放电  /  −充电","+ Discharge  /  − Charge"):r.Ac?Ui.T("整机估算","System estimate"):r.IsEstimated?Ui.T("放电估算","Est. discharge"):Ui.T("整机放电","System discharge")) : Ui.T("预计剩余  ","Forecast  ")+Units(trip.ForecastPercent,"%");
            refLabel.Text=history ? (battery?Ui.T("平均净功率  ","Net avg  "):Ui.T("平均  ","Average  "))+Units(chart.MeanWatts," W") : Ui.T("预留目标  ","Reserve  ")+Units(settings.Reserve,"%","0");
            budget.Text=plan; budget.ForeColor=miss?Palette.Orange:ForeColor;
            guidance.ForeColor=muted;
            if(r.Ac) {
                reminded=false;
                summary.Text=info.HoursToFull.HasValue?Ui.T("预计充满还需","Time to full"):Ui.T("电池状态","Battery status");
                estimate.Text=info.HoursToFull.HasValue?Budget.Duration(info.HoursToFull):
                    r.RemainingWh>=r.FullWh && !r.AssistWatts.HasValue?Ui.T("已充满","Full"):r.DisplayChargeState;
                string totalLabel=r.ProvisionalSystemEstimate?Ui.T("整机初估 ","Prelim. system "):Ui.T("整机估算 ","System est. ");
                string other=battery?totalLabel+Units(r.SystemWatts," W"):r.DisplayBatteryFlow;
                source.Text=other+"   ·   CPU "+Units(r.CpuPackageWatts," W")+"   ·   "+(r.GpuWatts.HasValue?Ui.T("独显 ","dGPU ")+Units(r.GpuWatts," W"):r.DisplayGpuState??Ui.T("独显 —","dGPU —"));
                var delta=(r.NetDropWh>=0?Ui.T("净减 ","Net loss "):Ui.T("净增 ","Net gain "))+Units(Math.Abs(r.NetDropWh)," Wh","0.00");
                if(r.PeakAssistWatts>0 || r.RecentDrainWatts.HasValue) {
                    guidance.ForeColor=Palette.Orange;
                    guidance.Text=Ui.T("辅助供电峰值 ","Peak assist ")+(r.PeakAssistWatts>0?Units(r.PeakAssistWatts," W"):"—")+"  ·  "+delta+
                        (r.RecentDrainWatts.HasValue?Ui.T("\n近一分钟净放电约 ","\nNet discharge over the last minute ≈ ")+Units(r.RecentDrainWatts," W"):"");
                } else if(!battery && r.ProvisionalSystemEstimate) {
                    guidance.Text=Ui.F("屏幕等其他部件暂按 {0:0.0} W 估算，不含充电功率。\n拔电亮屏且独显休眠时，连续采样 60 秒后自动校准。",
                        "Other components ≈ {0:0.0} W. Charging is excluded.\nCalibrates after 60 s unplugged with screen on and dGPU asleep.",r.SystemBaselineWatts);
                } else if(!battery && partial) {
                    guidance.Text=Ui.T("当前仅显示 CPU 和显卡合计，未计入屏幕等部件。\n拔电亮屏且独显休眠时，连续采样 60 秒后自动校准。",
                        "Subtotal excludes the display and other components.\nCalibrates after 60 s unplugged with screen on and dGPU asleep.");
                } else guidance.Text=Ui.F("若现在拔电，预留 {0:0}% 后可用 {1}。\n整机估算不含充电功率，拔电后使用实测放电数据。",
                    "If unplugged now, {1} remains above a {0:0}% reserve.\nSystem power excludes charging. On battery we use discharge data.",settings.Reserve,Units(available," Wh"));
                comparison.Text=Ui.T("当前电量  ","Charge  ")+Units(r.RemainingWh," Wh")+"  /  "+Units(r.FullWh," Wh");
                string acTotal=r.EstimatedSystemWatts.HasValue?
                    (r.ProvisionalSystemEstimate?Ui.T("整机初估 ","Prelim. "):Ui.T("整机约 ","System ~"))+Units(r.EstimatedSystemWatts," W")+" · ":"";
                TrayText(capacity+"\n"+acTotal+r.DisplayBatteryFlow);
            } else {
                summary.Text=Ui.F("预计可用  ·  预留 {0:0}%","Time left  ·  {0:0}% reserve",settings.Reserve);
                estimate.Text=Budget.Duration(trip.HoursToReserve);
                source.Text=(r.IsEstimated?Ui.T("容量变化估算","Capacity estimate"):r.Kind==PowerReadingKind.Sensor?r.DisplaySource:Ui.T("等待有效功率","Waiting for a power reading"))+"   ·   "+(r.DisplayGpuState??Units(r.RemainingWh," Wh"));
                if(!trip.ForecastWatts.HasValue) guidance.Text=r.DisplaySource;
                else if(trip.Expired) guidance.Text=Ui.T("已记录到目标时间，修改目标可开始新一段预测。","Goal reached. Set a new target to start another forecast.");
                else if(pct<=settings.Reserve) guidance.Text=Ui.T("电量已达预留值，建议保存工作并连接电源。","Reserve reached. Save your work and plug in.");
                else if(miss) guidance.Text=Ui.F("约 {0} 达到预留值，平均功耗还需降低 {1}。",
                    "Reserve expected at {0}. Reduce average power by {1}.",
                    now.AddHours(Math.Min(999,trip.HoursToReserve.Value)).ToString("HH:mm"),
                    Units(Math.Max(0,trip.ForecastWatts.Value-allowance.GetValueOrDefault())," W"));
                else guidance.Text=Ui.F("按近期负载，到 {0} 预计剩余 {1}，高于预留值 {2} 个百分点。",
                    "At this load, expect {1} at {0}, {2} points above reserve.",until,Units(trip.ForecastPercent,"%"),Units(trip.ForecastDeltaPercent,""));
                comparison.Text=trip.Active && !trip.Expired ?
                    Ui.F("当前比计划{0} {1:0.0} 个百分点","{1:0.0} points {0} plan",trip.DeltaPercent<-.05?Ui.T("少","below"):Ui.T("多","above"),Math.Abs(trip.DeltaPercent)) :
                    Ui.T("预留电量  ","Reserve  ")+settings.Reserve.ToString("0")+"%";
                if(trip.Active && Math.Abs(trip.DeltaPercent)<.05 && !trip.Expired) comparison.Text=Ui.T("当前电量与计划一致","On track");
                TrayText(capacity+"\n"+watts.Text+" · "+estimate.Text+(r.DisplayGpuState==null?"":" · "+r.DisplayGpuState));
                if(!testSource && !snapshotOnly && settings.ReserveReminder && pct<=settings.Reserve && !reminded) {
                    reminded=true;
                    tray.ShowBalloonTip(5000,"Battery Status",Ui.T("已达预留电量，请保存工作并接入电源。","Reserve reached. Save your work and plug in."),ToolTipIcon.Warning);
                }
            }
        }
    }
}
