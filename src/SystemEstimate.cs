using System;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;

namespace DerrickBatteryDesk {
    // GPU discovery uses the present Display class. It never opens a graphics context.
    internal sealed class SystemEstimate {
        const string DisplayClass="{4d36e968-e325-11ce-bfc1-08002be10318}";
        const uint PresentDisplays=0x100|0x200; // CM_GETIDLIST_FILTER_PRESENT | CM_GETIDLIST_FILTER_CLASS
        [DllImport("cfgmgr32.dll", CharSet=CharSet.Unicode)]
        static extern int CM_Get_Device_ID_List_SizeW(out uint length,string filter,uint flags);
        [DllImport("cfgmgr32.dll", CharSet=CharSet.Unicode)]
        static extern int CM_Get_Device_ID_ListW(string filter,[Out] char[] buffer,uint length,uint flags);
        [DllImport("cfgmgr32.dll", CharSet=CharSet.Unicode)]
        static extern int CM_Locate_DevNodeW(out uint node, string id, uint flags);
        [DllImport("cfgmgr32.dll", CharSet=CharSet.Unicode)]
        static extern int CM_Get_DevNode_Registry_PropertyW(uint node,uint prop,out uint type,byte[] data,ref uint size,uint flags);
        [DllImport("kernel32.dll")]
        static extern uint GetSystemFirmwareTable(uint provider,uint table,[Out] byte[] buffer,uint length);
        string gpuId,cacheKey;
        readonly byte[] machineId;
        DateTime calibratedUtc,lastWriteUtc;
        bool supported,dirty,nvmlUnavailable;
        readonly byte[] data=new byte[128];
        double? residual,reference;
        double start=-1, previous, cpuEnergy, batteryEnergy;

        internal SystemEstimate() {
            machineId=ReadMachineId();
            try {
                using(var bios=Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS"))
                    if(bios!=null) IsP16=MatchesP16(bios.GetValue("SystemManufacturer") as string,
                        bios.GetValue("SystemFamily") as string,bios.GetValue("SystemVersion") as string,
                        bios.GetValue("SystemProductName") as string);
            } catch(Exception) { IsP16=false; }
            dirty=true;
        }
        // Isolate synthetic samples from live adapter discovery and local storage.
        internal SystemEstimate(double? initialReference) { reference=initialReference; }
        // SMBIOS type 1 is tied to the physical system, unlike Windows MachineGuid
        // which follows a migrated disk. A missing hardware ID disables persistence.
        static byte[] ReadMachineId() {
            try {
                const uint rawSmbios=0x52534d42;
                uint length=GetSystemFirmwareTable(rawSmbios,0,null,0);
                if(length<8 || length>1048576) return null;
                var bytes=new byte[length];
                if(GetSystemFirmwareTable(rawSmbios,0,bytes,length)!=length) return null;
                int offset=8;
                while(offset+4<=bytes.Length && bytes[offset]!=127) {
                    int size=bytes[offset+1];
                    if(size<4 || offset+size>bytes.Length) break;
                    if(bytes[offset]==1 && size>=24) {
                        var id=new byte[16];
                        Buffer.BlockCopy(bytes,offset+8,id,0,id.Length);
                        return id;
                    }
                    offset+=size;
                    while(offset+1<bytes.Length && (bytes[offset]!=0 || bytes[offset+1]!=0)) offset++;
                    offset+=2;
                }
            } catch(Exception) { }
            return null;
        }
        internal static string CalibrationKey(byte[] uuid,string[] displays) {
            if(uuid==null || uuid.Length!=16 || Array.TrueForAll(uuid,b=>b==0) || Array.TrueForAll(uuid,b=>b==255)) return null;
            var ids=Array.FindAll(displays,id=>id.StartsWith(@"PCI\",StringComparison.OrdinalIgnoreCase));
            if(ids.Length==0) return null;
            Array.Sort(ids,StringComparer.OrdinalIgnoreCase);
            string identity=BitConverter.ToString(uuid)+"|"+string.Join("|",ids).ToUpperInvariant();
            using(var hash=SHA256.Create()) return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(identity))).Replace("-","");
        }
        static readonly TimeSpan FreshFor=TimeSpan.FromDays(7), RetainFor=TimeSpan.FromDays(30);
        internal static double? ParseCache(string record,string key,DateTime now,out DateTime timestamp) {
            timestamp=DateTime.MinValue;
            if(string.IsNullOrEmpty(key) || string.IsNullOrEmpty(record) || record.Length>160) return null;
            string[] fields=record.Split('|');
            double value;
            if(fields.Length!=3 || fields[0]!=key ||
               !DateTime.TryParseExact(fields[1],"o",CultureInfo.InvariantCulture,DateTimeStyles.RoundtripKind,out timestamp) ||
               timestamp.Kind!=DateTimeKind.Utc || timestamp>now || now-timestamp>RetainFor ||
               !double.TryParse(fields[2],NumberStyles.Float,CultureInfo.InvariantCulture,out value) || !(value>=3 && value<=60)) return null;
            return value;
        }
        // This optional, machine-bound reference has no calibration timestamp.
        // Never blend a reference into a new measurement or save it as one.
        internal static double? ParseReference(string record,string key) {
            if(string.IsNullOrEmpty(key) || string.IsNullOrEmpty(record) || record.Length>160) return null;
            string[] parts=record.Split('|');
            double value;
            if(parts.Length!=2 || parts[0]!=key ||
               !double.TryParse(parts[1],NumberStyles.Float,CultureInfo.InvariantCulture,out value) ||
               !(value>=3 && value<=60)) return null;
            return value;
        }
        static string ReadSmallFile(string path) {
            try {
                var file=new FileInfo(path);
                if(file.Exists && file.Length<=160) return File.ReadAllText(file.FullName);
            } catch(Exception) { }
            return null;
        }
        static string CacheFile { get { return Path.Combine(LearningStorage.DefaultFolder,"power-baseline-v1.txt"); } }
        void RestoreCache() {
            reference=residual=null;
            lastWriteUtc=DateTime.MinValue;
            if(cacheKey==null) return;
            string file=Path.Combine(LearningStorage.DefaultFolder,"power-reference-v1.txt");
            reference=ParseReference(ReadSmallFile(file),cacheKey);
            residual=ParseCache(ReadSmallFile(CacheFile),cacheKey,DateTime.UtcNow,out calibratedUtc);
        }
        void SaveCache() {
            if(cacheKey==null || (lastWriteUtc<=calibratedUtc && calibratedUtc-lastWriteUtc<TimeSpan.FromMinutes(15))) return;
            lastWriteUtc=calibratedUtc;
            try {
                Directory.CreateDirectory(LearningStorage.DefaultFolder);
                string record=string.Format(CultureInfo.InvariantCulture,"{0}|{1:o}|{2:R}",cacheKey,calibratedUtc,residual.Value);
                File.WriteAllText(CacheFile,record);
            } catch(Exception) { } // Retain the in-memory estimate on a read-only volume.
        }
        internal static bool MatchesP16(string maker,params string[] models) {
            if(!string.Equals((maker??"").Trim(),"Lenovo",StringComparison.OrdinalIgnoreCase)) return false;
            foreach(string name in models)
                if(string.Equals((name??"").Trim(),"ThinkPad P16 Gen 3",StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }
        static string[] PresentAdapters() {
            for(int attempt=0;attempt<2;attempt++) {
                uint count;
                if(CM_Get_Device_ID_List_SizeW(out count,DisplayClass,PresentDisplays)!=0 || count<2 || count>65536) break;
                var buffer=new char[count];
                int rc=CM_Get_Device_ID_ListW(DisplayClass,buffer,count,PresentDisplays);
                if(rc==0) return new string(buffer).Split(new[]{'\0'},StringSplitOptions.RemoveEmptyEntries);
                if(rc!=0x1a) break; // CR_BUFFER_SMALL if a device appeared between calls.
            }
            return new string[0];
        }
        bool OnRootBus(string id) {
            uint node,type,size=4;
            return CM_Locate_DevNodeW(out node,id,0)==0 &&
                CM_Get_DevNode_Registry_PropertyW(node,0x16,out type,data,ref size,0)==0 &&
                type==4 && size==4 && BitConverter.ToUInt32(data,0)==0;
        }
        // Resolved display IDs can include virtual adapters, or more than one board.
        // A single Intel root-bus iGPU can be covered by package power. Unknown PCI
        // boards or two dGPUs would leave part of the system draw unaccounted for.
        internal static bool SelectAdapter(string[] displays,Func<string,bool> onRootBus,out string nvidia) {
            nvidia=null;
            bool integrated=false;
            string candidate=null;
            foreach(string id in displays) {
                if(!id.StartsWith(@"PCI\",StringComparison.OrdinalIgnoreCase)) continue;
                if(candidate==null && id.StartsWith(@"PCI\VEN_10DE&",StringComparison.OrdinalIgnoreCase)) candidate=id;
                else if(!integrated && id.StartsWith(@"PCI\VEN_8086&",StringComparison.OrdinalIgnoreCase) && onRootBus(id)) integrated=true;
                else return false;
            }
            nvidia=candidate;
            return integrated || candidate!=null;
        }
        internal void InvalidateAdapters() { dirty=true; }
        void RefreshAdapters() {
            if(!dirty) return;
            dirty=false;
            nvmlUnavailable=false;
            string next,key=null;
            bool ok;
            try {
                var displays=PresentAdapters();
                ok=SelectAdapter(displays,OnRootBus,out next);
                if(ok) key=CalibrationKey(machineId,displays);
            }
            catch(Exception) { ok=false; next=null; }
            if(ok!=supported || next!=gpuId || key!=cacheKey) {
                Reset();
                supported=ok;
                gpuId=next;
                cacheKey=key;
                RestoreCache();
            }
        }
        internal bool IsP16 { get; private set; }
        internal bool Available { get { RefreshAdapters(); return supported; } }
        // CM_POWER_DATA reports the last known device state. D3 does not imply D3cold.
        internal static string DescribeState(int state,bool english=false) {
            switch(state) {
                case 1: return english ? "dGPU D0 active" : "独显 D0 工作态";
                case 4: return english ? "dGPU D3 low power" : "独显 D3 低功耗";
                default: return null;
            }
        }
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("nvml.dll")] static extern int nvmlInit_v2();
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("nvml.dll")] static extern int nvmlShutdown();
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("nvml.dll")] static extern int nvmlDeviceGetCount_v2(out uint count);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("nvml.dll")] static extern int nvmlDeviceGetHandleByIndex_v2(uint index,out IntPtr handle);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("nvml.dll")] static extern int nvmlDeviceGetPowerUsage(IntPtr handle,out uint mw);
        internal void Sample(PowerReading r,double now) {
            RefreshAdapters();
            int state=PowerState();
            r.GpuState=DescribeState(state);
            r.EnglishGpuState=DescribeState(state,true);
            r.GpuWatts=null;
            if(r.Ac && state==1 && !nvmlUnavailable) {
                try { r.GpuWatts=NvidiaPower(); }
                catch(DllNotFoundException) { nvmlUnavailable=true; }
                catch(EntryPointNotFoundException) { nvmlUnavailable=true; }
                catch(BadImageFormatException) { nvmlUnavailable=true; }
            }
            Apply(r,now,supported && (gpuId==null || state==4));
        }
        static double? NvidiaPower() {
            if(nvmlInit_v2()!=0) return null;
            try {
                uint count,mw; IntPtr handle;
                if(nvmlDeviceGetCount_v2(out count)==0 && count==1 &&
                   nvmlDeviceGetHandleByIndex_v2(0,out handle)==0 &&
                   nvmlDeviceGetPowerUsage(handle,out mw)==0 && mw>0 && mw<300000)
                    return mw/1000.0;
                return null;
            } finally { nvmlShutdown(); }
        }
        int PowerState() {
            if(gpuId==null) return 0;
            uint node,type,size=(uint)data.Length;
            return CM_Locate_DevNodeW(out node,gpuId,0)==0 &&
                CM_Get_DevNode_Registry_PropertyW(node,0x1f,out type,data,ref size,0)==0 &&
                type==3 && size>=8 ? BitConverter.ToInt32(data,4) : 0;
        }
        internal void Reset() { start=-1; }
        internal void Apply(PowerReading r,double now,bool noDiscreteLoad) {
            Apply(r,now,noDiscreteLoad,DateTime.UtcNow);
        }
        internal void Apply(PowerReading r,double now,bool noDiscreteLoad,DateTime utc) {
            r.EstimatedSystemWatts=r.ComponentWatts=r.SystemBaselineWatts=null;
            r.ProvisionalSystemEstimate=false;
            if(residual.HasValue && (utc<calibratedUtc || utc-calibratedUtc>RetainFor)) residual=null;
            bool calibrated=residual.HasValue && utc-calibratedUtc<=FreshFor;
            double cpu=r.CpuPackageWatts.GetValueOrDefault();
            double gpu=noDiscreteLoad ? 0 : r.GpuWatts.GetValueOrDefault();
            if(!r.Valid || !(cpu>0 && cpu<500) || !(now>=0 && now<double.PositiveInfinity) ||
               (!noDiscreteLoad && !(r.Ac && gpu>0 && gpu<300))) { Reset(); return; }
            if(r.Ac) {
                Reset();
                r.ComponentWatts=cpu+gpu;
                r.SystemBaselineWatts=residual??reference;
                if(r.SystemBaselineWatts.HasValue) {
                    r.ProvisionalSystemEstimate=!calibrated;
                    r.EstimatedSystemWatts=r.ComponentWatts.Value+r.SystemBaselineWatts.Value;
                }
                return;
            }
            if(r.Kind!=PowerReadingKind.Sensor || !(r.Watts>0 && r.Watts<500)) { Reset(); return; }
            double dt=now-previous;
            previous=now;
            if(start<0 || dt<=0 || dt>3) { start=now; cpuEnergy=batteryEnergy=0; return; }
            cpuEnergy+=cpu*dt;
            batteryEnergy+=r.Watts.Value*dt;
            if(now-start<60) return;
            double measured=(batteryEnergy-cpuEnergy)/(now-start);
            if(measured>=3 && measured<=60) {
                residual=calibrated ? (residual.Value+measured)/2 : measured;
                calibratedUtc=utc;
                SaveCache();
            }
            Reset();
        }
    }
}
