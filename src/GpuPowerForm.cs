using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

namespace DerrickBatteryDesk {
    // Opened on demand. No GPU queries, timers, device changes or elevated commands.
    internal sealed class GpuPowerForm : Form {
        readonly Color muted = Color.FromArgb(174, 188, 201);
        readonly Color mint = Color.FromArgb(131, 235, 191);
        readonly List<Action> translations = new List<Action>();

        void Localize(Control control, string chinese, string english) {
            Action update = delegate { control.Text = Ui.T(chinese, english); };
            translations.Add(update);
            update();
        }

        internal void RefreshLanguage() {
            SuspendLayout();
            try { foreach (var update in translations) update(); }
            finally { ResumeLayout(true); }
        }

        internal GpuPowerForm(bool isP16, bool isMsi=false) {
            Localize(this, "独显省电 · Battery Status", "GPU power saving · Battery Status");
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(560, 560);
            MinimumSize = new Size(420, 340);
            StartPosition = FormStartPosition.CenterScreen;
            ShowInTaskbar = true; TopMost = false; MaximizeBox = false;
            BackColor = Color.FromArgb(17, 24, 32);
            ForeColor = Color.FromArgb(237, 244, 250);
            Font = new Font("Microsoft YaHei UI", 9F);
            Icon = AppIcons.Window;
            Padding = new Padding(20);

            var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
            var content = new TableLayoutPanel {
                Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, Margin = Padding.Empty
            };
            content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            scroll.Controls.Add(content); Controls.Add(scroll);
            AddText(content, "独显省电", "GPU power saving", 19, mint, 12);
            if (isMsi) AddMsiHelp(content);
            else AddWindowsHelp(content,isP16);

            var actions = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Margin = Padding.Empty };
            var open = !isMsi ? Button("打开 Windows 图形设置", "Open Windows graphics settings")
                : Button("打开 MSI Center", "Open MSI Center");
            open.Click += delegate {
                try { Process.Start(new ProcessStartInfo(isMsi ? "msi-mc:" : "ms-settings:display-advancedgraphics") { UseShellExecute = true }); }
                catch (Exception) {
                    var message = !isMsi
                        ? Ui.T("请手动打开 Windows 设置 → 系统 → 显示 → 图形。", "Open Windows Settings → System → Display → Graphics.")
                        : Ui.T("无法打开 MSI Center。请从开始菜单手动打开，进入 Features → General Settings → GPU Switch。若没有此选项，请查看该机型的官方说明。",
                            "Couldn’t open MSI Center. Open it from Start and go to Features → General Settings → GPU Switch. If this option is missing, check the guide for your model.");
                    MessageBox.Show(this, message, Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            };
            var done = Button("关闭说明", "Close"); done.Click += delegate { Close(); };
            actions.Controls.Add(open); actions.Controls.Add(done); content.Controls.Add(actions);
            CancelButton = done;
            Shown += delegate {
                var area = Screen.FromControl(this).WorkingArea;
                if (Height > area.Height) Height = area.Height;
                if (Width > area.Width) Width = area.Width;
                Location = new Point(area.Left + (area.Width - Width) / 2, area.Top + (area.Height - Height) / 2);
                BeginInvoke((Action)delegate { if (!IsDisposed) scroll.AutoScrollPosition = Point.Empty; });
            };
        }
        void AddWindowsHelp(TableLayoutPanel content, bool isP16) {
            string device=isP16?"ThinkPad P16 Gen 3":"Windows";
            AddText(content, device+" · 混合显卡", device+" · Hybrid graphics", 12, mint, 6);
            AddText(content, "使用内屏并保持混合显卡模式。独显空闲时，驱动可以自动让它休眠，无需重启。",
                "Use the built-in display and keep hybrid graphics enabled. The driver can put the idle discrete GPU to sleep without a restart.", 10, ForeColor, 14);
            AddText(content, "查看电池供电时的状态", "Check GPU status on battery", 12, mint, 6);
            AddText(content, "桌面和托盘显示 Windows 最近记录的独显状态。D3 表示低功耗，无法据此确认完全断电。D0 表示已唤醒，利用率可能很低。",
                "The desktop and tray show the last GPU state Windows recorded. D3 means low power. The GPU may still draw some power. D0 means awake, even at low usage.", 9, ForeColor, 14);
            AddText(content, "独显一直保持 D0 时", "If the GPU stays in D0", 12, mint, 6);
            AddText(content, "断开由独显驱动的外屏，结束 GPU 推理或游戏，关闭显卡控制面板与监控工具。等十几秒，再看状态和整机放电功率。",
                "Disconnect displays driven by the discrete GPU. Close games, AI workloads, GPU control panels and monitoring tools. After about 15 seconds, check the GPU state and battery discharge rate again.", 9, ForeColor, 10);
            AddText(content, "要让日常应用优先使用核显，请在图形设置里为它选择“节能”，保存工作后重启该应用。此偏好在插电时也生效，部分程序会自行选择显卡。",
                "To favor integrated graphics, choose “Power saving” for the app in Graphics settings. Save your work and restart the app. This preference also applies on AC power. Some apps choose their own GPU.", 9, muted, 16);
        }
        void AddMsiHelp(TableLayoutPanel content) {
            AddText(content, "长时间电池办公：建议仅核显模式，重启后生效。",
                "For longer battery life, switch to integrated graphics and restart your PC.", 10, ForeColor, 16);
            AddText(content, "仅核显 · 需要重启", "Integrated graphics only · Restart required", 12, mint, 6);
            AddText(content,
                "在 MSI Center 中进入 Features → General Settings → GPU Switch，选择 Integrated Graphics Mode。\n" +
                "先保存工作，再按 MSI 提示重启。需要游戏或 GPU 推理时，切回 MSHybrid / Discrete 并按提示重启。",
                "In MSI Center, open Features → General Settings → GPU Switch and select Integrated Graphics Mode. Save your work and restart when prompted. For games or AI workloads, switch back to MSHybrid or Discrete and restart.", 9, ForeColor, 10);
            AddText(content,
                "Raider 16 Max HX B2WJ：HDMI 连接独显，仅核显时无法使用该输出；两个 Thunderbolt 4 接口连接核显。其他机型请查看厂商说明。",
                "On the Raider 16 Max HX B2WJ, HDMI requires the discrete GPU. Both Thunderbolt 4 ports use integrated graphics. For other models, check the manufacturer’s guide.", 9, muted, 16);
            AddText(content, "临时省电 · 无需重启", "Save power without restarting", 12, mint, 6);
            AddText(content,
                "在 MSHybrid 模式下，退出使用独显的游戏、GPU 推理等程序，并断开由独显驱动的外接屏，让驱动自动休眠空闲独显。应用可能再次唤醒独显。\n" +
                "可在 NVIDIA「GPU 活动」图标中查看占用；返回 Battery Status 可观察整机瓦数变化。",
                "In MSHybrid mode, close games and AI workloads and disconnect displays driven by the discrete GPU. The driver can put the idle GPU to sleep. Apps may wake it again. Check the NVIDIA GPU Activity icon for apps using the GPU and Battery Status for changes in system power.", 9, ForeColor, 14);
            AddText(content, "此入口打开官方设置；模式切换和重启在 MSI Center 中完成。",
                "Use MSI Center to switch modes and restart.", 9, muted, 10);
        }
        void AddText(TableLayoutPanel content, string chinese, string english, float size, Color color, int bottom) {
            var label = new Label {
                AutoSize = true, Dock = DockStyle.Fill,
                Font = new Font("Microsoft YaHei UI", size), ForeColor = color,
                Margin = new Padding(0, 0, 0, bottom)
            };
            Localize(label, chinese, english);
            content.Controls.Add(label);
        }
        Button Button(string chinese, string english) {
            var button = new Button {
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Padding = new Padding(9, 5, 9, 5), Margin = new Padding(0, 0, 8, 0),
                FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(34, 47, 59),
                ForeColor = ForeColor, Cursor = Cursors.Hand
            };
            Localize(button, chinese, english);
            button.FlatAppearance.BorderColor = Color.FromArgb(65, 86, 102);
            return button;
        }
    }
}
