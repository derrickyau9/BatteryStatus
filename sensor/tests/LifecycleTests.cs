using System;
using System.IO;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.Serialization;
using System.Windows.Forms;
namespace DerrickBatteryDesk {
 public struct BatteryState { public byte Ac, Present, Charging, Discharging; public uint Maximum, Remaining; }
 public sealed class SensorSnapshot { public int Version; public string TimestampUtc,Error; public bool Valid; public double DischargeWatts; public int VoltageMillivolt,CurrentMilliamp; public uint RemainingMilliwattHours,FullMilliwattHours; }
 public static class MsiSensorBridge { public static string SnapshotPath {get{return Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"sensor.json");}} }
 public static class PowerNative { public static int Reads; public static bool Ac,Fail; public static BatteryState ReadSystem(){Reads++;if(Fail)throw new Exception("fake standard read failure");return new BatteryState{Ac=(byte)(Ac?1:0),Present=1,Discharging=(byte)(Ac?0:1),Maximum=94000,Remaining=47000};} }
 public static class BatteryDevice { public static int Reads;public static uint? LastVoltageMv {get{return 15000;}} public static void Reset(){} public static bool TryRead(out BatteryState s){Reads++; s=new BatteryState{Ac=(byte)(PowerNative.Ac?1:0),Present=1,Discharging=(byte)(PowerNative.Ac?0:1),Maximum=94000,Remaining=47000};return true;} }
 public sealed class Sample {public string TimestampUtc=DateTime.UtcNow.ToString("o"),Error; public bool Valid=true;public double DischargeWatts=15;public int VoltageMillivolt=15000,CurrentMilliamp=-1000;}
 public sealed class MsiBatteryReader:IDisposable {public static int Reads;public static bool Fail; public Sample Read(BatteryState s,uint? v){Reads++;return new Sample{Valid=!Fail,Error=Fail?"fake failure":null};}public void Dispose(){}}
 public static class LifecycleTests {
 static void Set(object o,string n,object v){typeof(SensorContext).GetField(n,BindingFlags.Instance|BindingFlags.NonPublic).SetValue(o,v);}
 static T Get<T>(object o,string n){return (T)typeof(SensorContext).GetField(n,BindingFlags.Instance|BindingFlags.NonPublic).GetValue(o);}
 static void Check(bool b,string s){if(!b)throw new Exception(s);Console.WriteLine("PASS "+s);}
 static void Tick(SensorContext c){typeof(SensorContext).GetMethod("OnTick",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(c,new object[]{null,EventArgs.Empty});}
 [STAThread] public static void Main(){
 var c=(SensorContext)FormatterServices.GetUninitializedObject(typeof(SensorContext));var t=new System.Windows.Forms.Timer();Set(c,"timer",t);Set(c,"displayState",-1);using(var p=Process.GetCurrentProcess())Set(c,"sessionId",p.SessionId);
 c.DisplayChanged(1);Check(t.Enabled&&t.Interval==250,"first actual display-on starts promptly");var due=Get<DateTime>(c,"scheduledUtc");c.DisplayChanged(1);c.DisplayChanged(2);Check(Get<DateTime>(c,"scheduledUtc")==due,"duplicate on and on-to-dim preserve cadence");
 c.DisplayChanged(0);Check(!t.Enabled&&File.ReadAllText(MsiSensorBridge.SnapshotPath).Contains("\"Valid\":false"),"display-off stops and invalidates");Tick(c);Check(PowerNative.Reads==0&&BatteryDevice.Reads==0&&MsiBatteryReader.Reads==0,"screen-off tick performs no reads");
 c.DisplayChanged(1);c.Suspend();c.Resume();Check(!t.Enabled,"automatic resume remains stopped without display-on");c.DisplayChanged(1);Check(t.Enabled,"new display-on resumes sampler");
 PowerNative.Ac=true;Tick(c);Check(PowerNative.Reads==1&&BatteryDevice.Reads==1&&MsiBatteryReader.Reads==0&&t.Interval==60000,"AC performs native reads only at 60 seconds");
 PowerNative.Ac=false;Tick(c);Check(MsiBatteryReader.Reads==1&&t.Interval==15000&&File.ReadAllText(MsiSensorBridge.SnapshotPath).Contains("\"Valid\":true"),"DC with app produces validated snapshot at 15 seconds");
 var regularDue=Get<DateTime>(c,"scheduledUtc");int ecReads=MsiBatteryReader.Reads;for(int i=0;i<25;i++)c.PowerSourceChanged();Check(Get<DateTime>(c,"scheduledUtc")==regularDue&&t.Interval==15000&&MsiBatteryReader.Reads==ecReads,"same DC notifications preserve 15-second EC cadence");
PowerNative.Fail=true;for(int i=0;i<25;i++)c.PowerSourceChanged();PowerNative.Fail=false;Check(Get<DateTime>(c,"scheduledUtc")==regularDue&&MsiBatteryReader.Reads==ecReads,"failed status notifications do not accelerate EC reads");
PowerNative.Ac=true;c.PowerSourceChanged();Check(t.Interval==250&&MsiBatteryReader.Reads==ecReads,"actual AC transition schedules one prompt native check");Tick(c);var acDue=Get<DateTime>(c,"scheduledUtc");for(int i=0;i<25;i++)c.PowerSourceChanged();Check(Get<DateTime>(c,"scheduledUtc")==acDue&&t.Interval==60000&&MsiBatteryReader.Reads==ecReads,"same AC notifications preserve 60-second native cadence");PowerNative.Ac=false;
MsiBatteryReader.Fail=true;Tick(c);Check(MsiBatteryReader.Reads==2&&t.Interval==60000&&File.ReadAllText(MsiSensorBridge.SnapshotPath).Contains("\"Valid\":false"),"failed read invalidates and backs off 60 seconds");
 c.PowerSourceChanged();Check(t.Interval>=59000,"power notifications cannot bypass error backoff");
 int reads=PowerNative.Reads;Tick(c);Check(PowerNative.Reads==reads&&MsiBatteryReader.Reads==2,"early timer tick honors backoff");
 c.Dispose();Check(!t.Enabled,"dispose stops polling");Check(Directory.GetFiles(AppDomain.CurrentDomain.BaseDirectory,"sensor.json.*.tmp").Length==0,"atomic writes leave no temp files");
 }
 }
}