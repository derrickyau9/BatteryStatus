using System;
using System.Diagnostics;
using System.Globalization;
using System.Management;
using System.Security.Principal;

namespace DerrickBatteryDesk {
    public sealed class MsiBatterySample {
        public string TimestampUtc, Error;
        public int CurrentMilliamp, VoltageMillivolt, RawCurrent;
        public double DischargeWatts;
        public bool Valid;
    }

    // Optional read-only route for the exact firmware whose method was audited.
    // Windows' BATTERY_UNKNOWN_RATE sentinel itself contains no recoverable current.
    public sealed class MsiBatteryReader : IDisposable {
        const string ReadMethod="Get_MasterBattery";
        const string ExpectedManufacturer="Micro-Star International Co., Ltd.";
        const string ExpectedModel="Raider 16 Max HX B2WJ";
        const string ExpectedBios="E2651IMS.113";
        const string ExpectedGuid="{ABBC0F6E-8EA1-11d1-00A0-C90629100000}";
        static readonly object gate=new object();
        ManagementObject battery;
        ManagementClass packageClass;
        ManagementBaseObject parameterTemplate;
        bool eligibilityChecked,eligible,disposed;
        string eligibilityError,lastError;
        DateTime retryAfter;
        public string LastError { get { lock(gate) return lastError; } }

        static MsiBatterySample Failure(string error) {
            return new MsiBatterySample { Valid=false,Error=error };
        }
        static int Word(byte[] bytes,int offset) { return bytes[offset]|(bytes[offset+1]<<8); }
        static int SignedCurrent(int raw) { return raw>=0x8000?raw-0x10000:raw; }
        static bool ValidPacket(byte[] bytes) {
            if(bytes==null || bytes.Length!=32 || bytes[0]!=1) return false;
            // Audited selectors populate only bytes 1..8. Unexpected tail data can
            // indicate interference with the firmware's shared response buffer.
            for(int i=9;i<bytes.Length;i++) if(bytes[i]!=0) return false;
            return true;
        }
        static bool OnBattery(BatteryState native) {
            return native.Present!=0 && native.Ac==0 && native.Charging==0 && native.Discharging!=0;
        }

        // Pure decoder: callers supply all observations; only Read adds a timestamp.
        public static bool TryDecode(byte[] block2,byte[] block3,byte[] repeat,BatteryState native,uint? nativeVoltage,out MsiBatterySample sample) {
            sample=Failure("MSI 电池数据尚未通过校验");
            if(!OnBattery(native)) { sample.Error="当前不是有效的电池放电状态"; return false; }
            if(!ValidPacket(block2) || !ValidPacket(block3) || !ValidPacket(repeat)) {
                sample.Error="MSI 电池数据包长度、状态或保留字段无效"; return false;
            }
            int firstRaw=Word(block2,7),lastRaw=Word(repeat,7),voltage=Word(block3,3);
            sample.RawCurrent=lastRaw; sample.CurrentMilliamp=SignedCurrent(lastRaw); sample.VoltageMillivolt=voltage;
            if(firstRaw==0xFFFF || lastRaw==0xFFFF) { sample.Error="MSI 电流字段返回未知值 0xFFFF"; return false; }
            int firstCurrent=SignedCurrent(firstRaw),lastCurrent=sample.CurrentMilliamp;
            if(firstCurrent>=0 || lastCurrent>=0) { sample.Error="MSI 电流方向与电池放电状态不符"; return false; }
            if(voltage<8000 || voltage>25000) { sample.Error="MSI 电池电压超出 8–25 V 有效范围"; return false; }
            if(Math.Abs(firstCurrent-lastCurrent)>500) { sample.Error="重复电流读数相差超过 500 mA，丢弃不一致样本"; return false; }
            if(nativeVoltage.HasValue && Math.Abs((long)voltage-nativeVoltage.Value)>500) {
                sample.Error="MSI 与 Windows 电池电压相差超过 500 mV"; return false;
            }
            double watts=-(double)lastCurrent*voltage/1000000.0;
            if(watts<=0 || watts>300) { sample.Error="MSI 电池放电功率超出 0–300 W 有效范围"; return false; }
            sample.DischargeWatts=watts; sample.Valid=true; sample.Error=null; return true;
        }

        static string ReadSingleString(ManagementScope scope,string query,string property) {
            string value=null; int count=0;
            var options=new EnumerationOptions { ReturnImmediately=false,Rewindable=false,Timeout=TimeSpan.FromSeconds(3) };
            using(var searcher=new ManagementObjectSearcher(scope,new ObjectQuery(query),options))
            using(var rows=searcher.Get()) {
                foreach(ManagementObject row in rows) {
                    using(row) { value=Convert.ToString(row[property],CultureInfo.InvariantCulture); count++; }
                }
            }
            if(count!=1) throw new InvalidOperationException("硬件身份查询未返回唯一结果");
            return value;
        }
        void CheckEligibility() {
            if(eligibilityChecked) return;
            // Avoid slow access-denied WMI attempts and never request elevation here.
            using(var identity=WindowsIdentity.GetCurrent()) {
                if(!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)) {
                    eligibilityChecked=true; eligibilityError="MSI 只读电池接口需要管理员权限"; return;
                }
            }
            var scope=new ManagementScope(@"root\cimv2",new ConnectionOptions { Timeout=TimeSpan.FromSeconds(3) });
            string manufacturer=ReadSingleString(scope,"SELECT Manufacturer FROM Win32_ComputerSystem","Manufacturer");
            string model=ReadSingleString(scope,"SELECT Model FROM Win32_ComputerSystem","Model");
            string bios=ReadSingleString(scope,"SELECT SMBIOSBIOSVersion FROM Win32_BIOS","SMBIOSBIOSVersion");
            eligible=String.Equals(manufacturer,ExpectedManufacturer,StringComparison.Ordinal)
                && String.Equals(model,ExpectedModel,StringComparison.Ordinal)
                && String.Equals(bios,ExpectedBios,StringComparison.Ordinal);
            eligibilityChecked=true;
            if(!eligible) eligibilityError="机型或 BIOS 不在已审查的 MSI 电池接口白名单中";
        }
        void Open() {
            if(battery!=null) return;
            var scope=new ManagementScope(@"root\wmi",new ConnectionOptions { Timeout=TimeSpan.FromSeconds(3) });
            using(var methodClass=new ManagementClass(scope,new ManagementPath("MSI_ACPI"),null)) {
                methodClass.Get();
                if(!String.Equals(Convert.ToString(methodClass.Qualifiers["guid"].Value,CultureInfo.InvariantCulture),ExpectedGuid,StringComparison.OrdinalIgnoreCase)
                    || Convert.ToInt32(methodClass.Methods[ReadMethod].Qualifiers["WmiMethodId"].Value,CultureInfo.InvariantCulture)!=9)
                    throw new InvalidOperationException("MSI WMI 方法标识不匹配已审查的只读接口");
            }
            string activePath=null; int count=0;
            var options=new EnumerationOptions { ReturnImmediately=false,Rewindable=false,Timeout=TimeSpan.FromSeconds(3) };
            using(var searcher=new ManagementObjectSearcher(scope,new ObjectQuery("SELECT * FROM MSI_ACPI"),options))
            using(var rows=searcher.Get()) {
                foreach(ManagementObject row in rows) {
                    using(row) {
                        if(Convert.ToBoolean(row["Active"],CultureInfo.InvariantCulture)) { activePath=row.Path.Path; count++; }
                    }
                }
            }
            if(count!=1) throw new InvalidOperationException("未找到唯一活动的 MSI 电池 WMI 接口");
            battery=new ManagementObject(scope,new ManagementPath(activePath),null);
            parameterTemplate=battery.GetMethodParameters(ReadMethod);
            if(parameterTemplate==null) throw new InvalidOperationException("MSI 只读方法参数架构不可用");
            packageClass=new ManagementClass(scope,new ManagementPath("Package_32"),null);
        }
        byte[] ReadBlock(byte selector) {
            if(selector!=2 && selector!=3) throw new ArgumentOutOfRangeException("selector");
            using(var package=packageClass.CreateInstance())
            using(var parameters=(ManagementBaseObject)parameterTemplate.Clone()) {
                if(package==null) throw new InvalidOperationException("无法创建本地 MSI 查询参数");
                var input=new byte[32]; input[0]=selector;
                package["Bytes"]=input; parameters["Data"]=package;
                using(var output=battery.InvokeMethod(ReadMethod,parameters,new InvokeMethodOptions { Timeout=TimeSpan.FromSeconds(3) })) {
                    if(output==null) throw new InvalidOperationException("MSI 只读方法未返回数据");
                    using(var data=output["Data"] as ManagementBaseObject) {
                        if(data==null) throw new InvalidOperationException("MSI 只读方法未返回电池数据包");
                        var bytes=data["Bytes"] as byte[];
                        if(bytes==null) throw new InvalidOperationException("MSI 电池数据包类型无效");
                        return (byte[])bytes.Clone();
                    }
                }
            }
        }
        void Close() {
            if(parameterTemplate!=null) parameterTemplate.Dispose(); parameterTemplate=null;
            if(packageClass!=null) packageClass.Dispose(); packageClass=null;
            if(battery!=null) battery.Dispose(); battery=null;
        }
        public MsiBatterySample Read(BatteryState native,uint? nativeVoltage) {
            lock(gate) {
                MsiBatterySample sample;
                try {
                    if(disposed) throw new ObjectDisposedException("MsiBatteryReader");
                    if(!OnBattery(native)) sample=Failure("当前不是有效的电池放电状态");
                    else if(DateTime.UtcNow<retryAfter) sample=Failure(lastError??"MSI 接口暂时不可用，等待重试");
                    else {
                        CheckEligibility();
                        if(!eligible) sample=Failure(eligibilityError);
                        else {
                            Open();
                            var timer=Stopwatch.StartNew();
                            byte[] first=ReadBlock(2),voltage=ReadBlock(3),last=ReadBlock(2);
                            if(timer.Elapsed.TotalSeconds>3) sample=Failure("MSI 三次读取间隔过长，丢弃样本");
                            else TryDecode(first,voltage,last,native,nativeVoltage,out sample);
                        }
                    }
                } catch(Exception ex) {
                    Close(); retryAfter=DateTime.UtcNow.AddSeconds(60);
                    sample=Failure("MSI 只读电池接口不可用："+ex.Message);
                }
                sample.TimestampUtc=DateTime.UtcNow.ToString("o",CultureInfo.InvariantCulture);
                lastError=sample.Error; return sample;
            }
        }
        public void Dispose() { lock(gate) { if(disposed) return; disposed=true; Close(); } }
    }
}
