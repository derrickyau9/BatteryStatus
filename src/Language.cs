using System;
using System.Collections.Generic;
using System.Windows.Forms;

namespace DerrickBatteryDesk {
    public sealed partial class MainForm {
        // Preserve the controls (and the current chart, selection and 3D camera)
        // across language changes. Only fixed captions use this table.
        static readonly Dictionary<string,string> captions=new Dictionary<string,string> {
            {"能耗","Energy"},
            {"电池","Battery"},
            {"应用","Apps"},
            {"设置","Settings"},
            {"返回桌面","Desktop"},
            {"整机功率","System power"},
            {"电池功率","Battery power"},
            {"调整目标","Edit goal"},
            {"电池电量","Battery level"},
            {"白线为预留电量  ·  拖动旋转  ·  滚轮缩放  ·  单击放大  ·  右键复位","Drag to rotate   ·   Scroll to zoom   ·   Click to enlarge   ·   Right-click to reset"},
            {"白线标记预留电量  ·  填充表示整包电量","The white line marks the reserve. The fill shows the charge."},
            {"剩余容量","Remaining energy"},
            {"满充容量","Full charge capacity"},
            {"设计容量","Design capacity"},
            {"容量健康度","Battery health"},
            {"电池电压","Voltage"},
            {"循环次数","Cycle count"},
            {"独显状态","Discrete GPU"},
            {"健康度按满充容量与设计容量的比值计算。未上报的数据留空。","Health = full charge capacity / design capacity.\nThe white line marks the reserve. Dashes indicate missing data."},
            {"应用活动","App activity"},
            {"刷新应用","Refresh"},
            {"关闭所选并观察","Close and compare"},
            {"独显省电","GPU power"},
            {"续航目标","Battery goal"},
            {"每天 18:00","Daily 18:00"},
            {"预留电量（%）","Reserve (%)"},
            {"达到预留时提醒","Reserve alert"},
            {"桌面与预测","Desktop & forecast"},
            {"壁纸毛玻璃","Wallpaper blur"},
            {"界面动画","Animations"},
            {"嵌入桌面","On desktop"},
            {"登录时启动","Start at sign-in"},
            {"本地模型学习","Learn locally"},
            {"实时预测采用近期和较长期平均功率。修改目标后会重新规划，预留设置只用于估算和提醒。","Forecasts use short- and long-term power averages. Changing the goal updates the plan. The reserve only affects estimates and alerts."},
            {"本机处理  ·  不上传数据  ·  不更改硬件充电上限","Local processing   ·   No uploads   ·   Charging limits unchanged"}
        };
        readonly Dictionary<Control,string> localized=new Dictionary<Control,string>();
        void RegisterText(Control c) {
            if(c.Text.Length>0 && captions.ContainsKey(c.Text)) localized[c]=c.Text;
        }
        StatusButton language;
        Label usageValue,usageNote;
        Func<string> description=delegate {
            return Ui.T("无法直接测量每个应用的功率。关闭前请先保存工作，确认后只请求正常退出。",
                "Per-app power is unavailable. Save your work before closing an app. Only a normal exit is requested.");
        };
        void Describe(Func<string> text) { description=text; experiment.Text=description(); }
        void ToggleLanguage() {
            motion.FinishAll();
            settings.English=!settings.English;
            ApplyLanguage();
            SaveSettings();
        }
        void ApplyLanguage() {
            Ui.English=settings.English;
            foreach(var pair in localized)
                pair.Key.Text=Ui.T(pair.Value,captions[pair.Value]);
            if(Ui.English) { systemChannel.Text="System"; batteryChannel.Text="Battery"; }
            language.Text=Ui.T("English","简体中文");
            language.AccessibleName=Ui.T("切换为英文","Switch to Simplified Chinese");
            syncingDeadline=true;
            try {
                targetMode.Items[0]=Ui.T("持续时长（小时）","Duration (hours)");
                targetMode.Items[1]=Ui.T("坚持到指定时间","Last until");
                targetMode.SelectedIndex=settings.DeadlineMode?1:0;
            } finally { syncingDeadline=false; }
            var menu=tray.ContextMenuStrip.Items;
            menu[0].Text=Ui.T("打开控制面板","Open control panel");
            menu[1].Text=Ui.T("返回自动桌面模式","Return to desktop mode");
            menu[2].Text=Ui.T("独显省电…","GPU power settings…");
            menu[3].Text=Ui.T("打开项目目录","Open app folder");
            menu[4].Text=Ui.T("优先使用 NPU 预测（能耗收益未测定）","Prefer NPU predictions (power savings unverified)");
            menu[6].Text=Ui.T("退出","Quit Battery Status");
            for(int i=0;i<periods.Length;i++) {
                periods[i].Text=TimeLabel(Settings.Ranges[i]);
                periods[i].AccessibleName=Ui.T("最近 ","Last ")+periods[i].Text;
            }
            apps.Columns[0].Text=Ui.T("应用 / 进程","App / process");
            apps.Columns[2].Text=Ui.T("功耗 W","Watts");
            apps.Columns[3].Text=Ui.T("建议","Action");
            experiment.Text=description();
            LocalizeHardware();
            PaintApps();
            if(!pack.IsDisposed) pack.RefreshLanguage();
            if(packWindow!=null) packWindow.RefreshLanguage();
            if(gpuPowerForm!=null) gpuPowerForm.RefreshLanguage();
            chart.Invalidate();
            UpdateUsage();
            if(!initializing) RenderReading();
            else {
                source.Text=state.Text=Ui.T("正在读取电池","Reading battery…");
                estimate.Text=Ui.T("等待采样","Sampling…");
                budget.Text=Ui.T("正在计算预算","Calculating budget…");
                chartTitle.Text=Ui.T("电量预测","Forecast");
                legend.Text=Ui.T("预测","Forecast");
                refLabel.Text=Ui.T("原计划","Plan");
                summary.Text=Ui.T("预计可用","Time left");
                ShowChart(false,false);
            }
        }
        void UpdateUsage() {
            var s=self.Latest;
            if(s==null) {
                usageValue.Text=Ui.T("Battery Status  ·  正在采样 CPU 和内存…","Battery Status  ·  Sampling CPU and memory…");
                usageNote.Text=Ui.T("约 1 分钟后显示本应用的 CPU 估算功耗，不含显卡和屏幕。",
                    "CPU power estimate in about 1 min. Excludes GPU and display.");
                return;
            }
            string estimateText=s.EstimatedCpuWatts.HasValue ?
                (s.EstimatedCpuWatts<.005?"<0.01 W":"≈ "+s.EstimatedCpuWatts.Value.ToString("0.00")+" W") : "—";
            usageValue.Text=string.Format("Battery Status    ·    CPU {0:0.000}%    ·    {1:0} MiB    ·    {2}",s.CpuPercent,s.WorkingSetMiB,estimateText);
            usageNote.Text=s.EstimatedCpuWatts.HasValue ?
                Ui.F("过去 {0:0} 秒 CPU 功耗估算，不含显卡和屏幕。","CPU estimate over {0:0} s. Excludes GPU and display.",s.Seconds) :
                Ui.F("过去 {0:0} 秒  ·  暂无可用的 CPU 功率估算。","Last {0:0} s  ·  CPU power estimate unavailable.",s.Seconds);
        }
        void TrayText(string text) {
            string value=text.Length>63 ? text.Substring(0,62)+"…" : text;
            if(tray.Text!=value) tray.Text=value;
        }
    }
}
