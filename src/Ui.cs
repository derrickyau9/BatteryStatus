namespace DerrickBatteryDesk {
    // A single language across the desktop, tray, and inspector windows.
    internal static class Ui {
        internal static volatile bool English=false;
        internal static string T(string chinese,string english) { return English ? english : chinese; }
        internal static string F(string chinese,string english,params object[] args) {
            return string.Format(T(chinese,english),args);
        }
    }
}
