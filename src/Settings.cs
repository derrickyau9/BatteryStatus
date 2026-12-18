using System;
using System.IO;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace DerrickBatteryDesk {
    public sealed class Settings {
        public double TargetHours = 8;
        public bool DeadlineMode;
        public bool DailyDeadline = true;
        public DateTime Deadline = DateTime.Today.AddHours(18);
        public double Reserve = 5;
        public bool Desktop = true;
        public bool LearnModel = true;
        public bool ReserveReminder;
        public bool Frosted = true;
        public bool Animations = true;
        public bool English;
        public bool BatteryChart;
        public int SystemMinutes = 5, BatteryMinutes = 5;
        internal static readonly int[] Ranges={1,5,15,30,60,180,480,1440};
        internal static int ValidMinutes(int value) { return Array.IndexOf(Ranges,value)>=0 ? value : 5; }
        public bool PreferNpu = false;
        public static string Folder { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DerrickBatteryDesk"); } }
        public static Settings Load() {
            try {
                var s = new JavaScriptSerializer().Deserialize<Settings>(File.ReadAllText(Path.Combine(Folder, "settings.json")));
                if (s == null) return new Settings();
                s.SystemMinutes=ValidMinutes(s.SystemMinutes);
                s.BatteryMinutes=ValidMinutes(s.BatteryMinutes);
                if (double.IsNaN(s.TargetHours) || double.IsInfinity(s.TargetHours)) s.TargetHours=8;
                if (double.IsNaN(s.Reserve) || double.IsInfinity(s.Reserve)) s.Reserve=5;
                if (s.Deadline.Year<1900 || s.Deadline.Year>9998) s.Deadline=DateTime.Today.AddHours(18);
                s.RefreshDailyDeadline(DateTime.Now);
                s.TargetHours = Math.Max(.5, Math.Min(48, s.TargetHours)); s.Reserve = Math.Max(0, Math.Min(30, s.Reserve));
                return s;
            } catch { return new Settings(); }
        }
        public bool RefreshDailyDeadline(DateTime localNow) {
            if (!DailyDeadline) return false;
            DateTime target = localNow.Date.AddHours(18);
            if (Deadline == target) return false;
            Deadline = target; return true;
        }
        public void Save() {
            Directory.CreateDirectory(Folder);
            string path = Path.Combine(Folder, "settings.json"), temp = path + ".tmp";
            File.WriteAllText(temp, new JavaScriptSerializer().Serialize(this));
            if (File.Exists(path)) File.Replace(temp, path, null); else File.Move(temp, path);
        }
        public static bool Startup {
            get { using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run")) return k != null && k.GetValue("DerrickBatteryDesk") != null; }
            set { using (var k = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run")) {
                if (value) k.SetValue("DerrickBatteryDesk", "\"" + System.Windows.Forms.Application.ExecutablePath + "\" --background");
                else k.DeleteValue("DerrickBatteryDesk", false);
            }}
        }
    }
}
