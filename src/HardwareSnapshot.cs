using System;
using System.Collections.Generic;
using System.Globalization;
using System.Management;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace DerrickBatteryDesk {
    // One snapshot per expansion. One unavailable provider must not hide other rows.
    internal sealed class HardwareSnapshot {
        internal string Model, Cpu, Memory, Npu;
        internal enum GpuType { Unspecified, Integrated, Discrete }
        internal readonly List<KeyValuePair<GpuType,string>> Graphics=new List<KeyValuePair<GpuType,string>>();
        internal string[] Drives=new string[0];
        internal int Cores, Threads;

        internal static HardwareSnapshot Read() {
            var result=new HardwareSnapshot { Model=LocalModel };
            if(string.IsNullOrEmpty(result.Model))
                TryRead(delegate {
                    Query("SELECT Model FROM Win32_ComputerSystem",delegate(ManagementObject row) {
                        result.Model=Clean(row["Model"]);
                    });
                });
            TryRead(result.ReadProcessor);
            TryRead(result.ReadMemory);
            if(result.Memory==null) TryRead(result.ReadInstalledCapacity);
            TryRead(delegate { result.ReadAdapters(Display); });
            TryRead(delegate { result.ReadAdapters(Compute); });
            TryRead(result.ReadDrives);
            return result;
        }

        static void TryRead(Action read) {
            try { read(); }
            catch(Exception ex) { System.Diagnostics.Trace.WriteLine("Hardware summary: "+ex.GetType().Name); }
        }
        static string Clean(object value) {
            string text=Convert.ToString(value).Replace("(R)","").Replace("(TM)","").Replace('\0',' ');
            text=Regex.Replace(text,@"\s+"," ").Trim();
            return Regex.IsMatch(text,@"^(?:unknown|not (?:available|specified|applicable)|n/?a|none|default string|system (?:family|version|product name)|to be filled by o\.?e\.?m\.?)$",
                RegexOptions.IgnoreCase|RegexOptions.CultureInvariant) ? "" : text;
        }
        static string Number(double value) { return value.ToString("0.#",CultureInfo.InvariantCulture); }
        static void Query(string query,Action<ManagementObject> visitor) {
            using(var search=new ManagementObjectSearcher(query)) {
                search.Options.Timeout=TimeSpan.FromSeconds(4);
                using(var rows=search.Get())
                    foreach(ManagementObject row in rows)
                        using(row) visitor(row);
            }
        }
        internal static string SelectModel(object productName,object familyName,object versionName) {
            string product=Clean(productName),family=Clean(familyName),version=Clean(versionName);
            // Some manufacturers put a part number in the product field and
            // publish the readable model in both family and version.
            if(family.Length>0 && family.Equals(version,StringComparison.OrdinalIgnoreCase)) return family;
            return product.Length>0 ? product : family;
        }
        internal static string LocalModel {
            get {
                string model="";
                TryRead(delegate {
                    using(var bios=Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS")) {
                        if(bios!=null) model=SelectModel(bios.GetValue("SystemProductName"),
                            bios.GetValue("SystemFamily"),bios.GetValue("SystemVersion"));
                    }
                });
                return model;
            }
        }
        void ReadProcessor() {
            TryRead(delegate {
                Cpu=Clean(Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0","ProcessorNameString",""));
            });
            int physical=0, logical=0;
            bool complete=true;
            Query("SELECT Name, NumberOfCores, NumberOfLogicalProcessors FROM Win32_Processor",delegate(ManagementObject cpu) {
                if(string.IsNullOrEmpty(Cpu)) Cpu=Clean(cpu["Name"]);
                int cores=Convert.ToInt32(cpu["NumberOfCores"]),threads=Convert.ToInt32(cpu["NumberOfLogicalProcessors"]);
                if(cores<1 || threads<1) complete=false;
                physical+=cores; logical+=threads;
            });
            if(complete) { Cores=physical; Threads=logical; }
        }
        [DllImport("kernel32.dll")]
        static extern bool GetPhysicallyInstalledSystemMemory(out ulong installedKb);
        void ReadInstalledCapacity() {
            ulong kb;
            if(GetPhysicallyInstalledSystemMemory(out kb) && kb>0) Memory=Number(kb/1048576.0)+" GB";
        }
        void ReadMemory() {
            double total=0, first=0;
            int count=0, type=0, rate=0;
            bool uniform=true, complete=true;
            Query("SELECT Capacity, SMBIOSMemoryType, ConfiguredClockSpeed FROM Win32_PhysicalMemory",delegate(ManagementObject module) {
                double size=Convert.ToDouble(module["Capacity"])/1073741824.0;
                int kind=Convert.ToInt32(module["SMBIOSMemoryType"]);
                int speed=Convert.ToInt32(module["ConfiguredClockSpeed"]);
                if(count==0) { first=size; type=kind; rate=speed; }
                if(size!=first) uniform=false;
                if(size<=0) complete=false;
                if(type!=kind) type=0;
                if(rate!=speed) rate=0;
                count++; total+=size;
            });
            if(!complete || count==0) return;
            Memory=Number(total)+" GB";
            switch(type) {
                case 24: Memory+=" DDR3"; break;
                case 26: Memory+=" DDR4"; break;
                case 30: Memory+=" LPDDR4"; break;
                case 34: Memory+=" DDR5"; break;
                case 35: Memory+=" LPDDR5"; break;
            }
            if(uniform && count>1) Memory+=" · "+count+" × "+Number(first)+" GB";
            if(rate>0 && rate<65535) Memory+=" · "+rate+" MT/s";
        }

        [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode)]
        static extern int CM_Locate_DevNodeW(out uint node,string id,uint flags);
        [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode)]
        static extern int CM_Get_DevNode_Registry_PropertyW(uint node,uint property,out uint type,out uint value,ref uint size,uint flags);
        static bool HasProperty(uint node,uint property,uint expected) {
            uint type,value,size=4;
            return CM_Get_DevNode_Registry_PropertyW(node,property,out type,out value,ref size,0)==0 &&
                type==4 && size==4 && value==expected;
        }

        // Registry class keys can survive a disk migration. Only enumerate devices
        // currently present, without creating a GPU context or polling an idle dGPU.
        [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode)]
        static extern int CM_Get_Device_ID_List_SizeW(out uint length,string filter,uint flags);
        [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode)]
        static extern int CM_Get_Device_ID_ListW(string filter,[Out] char[] buffer,uint length,uint flags);
        const string Display="{4d36e968-e325-11ce-bfc1-08002be10318}", Compute="{f01a9d53-3ff6-48d2-9f97-c8a7004be10c}";
        void ReadAdapters(string group) {
            const uint flags=0x100|0x200; // CM_GETIDLIST_FILTER_PRESENT | CM_GETIDLIST_FILTER_CLASS
            uint length;
            if(CM_Get_Device_ID_List_SizeW(out length,group,flags)!=0 || length<=1 || length>1048576) return;
            var ids=new char[length];
            if(CM_Get_Device_ID_ListW(group,ids,length,flags)!=0) return;
            foreach(string id in new string(ids).Split(new[]{'\0'},StringSplitOptions.RemoveEmptyEntries)) {
                if(!id.StartsWith(@"PCI\",StringComparison.OrdinalIgnoreCase) &&
                    !id.StartsWith(@"ACPI\",StringComparison.OrdinalIgnoreCase)) continue;
                TryRead(delegate { ReadAdapter(group,id); });
            }
        }
        internal static GpuType ClassifyGpu(string id,string name,bool busZero) {
            if(id.StartsWith(@"PCI\VEN_8086&",StringComparison.OrdinalIgnoreCase) && busZero) return GpuType.Integrated;
            if(id.StartsWith(@"PCI\VEN_10DE&",StringComparison.OrdinalIgnoreCase)) return GpuType.Discrete;
            if(id.StartsWith(@"PCI\VEN_1002&",StringComparison.OrdinalIgnoreCase)) {
                if(Regex.IsMatch(name,@"\bRadeon \d{3}M\b",RegexOptions.IgnoreCase)) return GpuType.Integrated;
                if(Regex.IsMatch(name,@"\bRadeon RX \d{4}",RegexOptions.IgnoreCase)) return GpuType.Discrete;
            }
            return GpuType.Unspecified;
        }
        internal static bool IsNpu(string name) {
            return Regex.IsMatch(name,@"AI Boost|\bNPU\b|Ryzen AI|Neural Processing Unit|AMD IPU Device|Hexagon",
                RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        }
        void ReadAdapter(string group,string id) {
            uint node;
            if(CM_Locate_DevNodeW(out node,id,0)!=0) return;
            string name,path;
            using(var adapter=Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\"+id)) {
                if(adapter==null) return;
                name=Clean(adapter.GetValue("FriendlyName"));
                // Indirect INF resource strings are not human-readable.
                if(name.StartsWith("@",StringComparison.Ordinal)) name="";
                path=Clean(adapter.GetValue("Driver"));
            }
            object raw=null;
            if(path.StartsWith(group+@"\",StringComparison.OrdinalIgnoreCase))
                using(var driver=Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\"+path)) {
                    if(driver!=null) {
                        if(name=="") name=Clean(driver.GetValue("DriverDesc"));
                        raw=driver.GetValue("HardwareInformation.qwMemorySize");
                    }
                }
            if(name=="" || Regex.IsMatch(name,@"^@|Virtual Display|Remote Display|Microsoft Basic Display",RegexOptions.IgnoreCase)) return;
            if(group==Compute) {
                if(IsNpu(name)) Npu=string.IsNullOrEmpty(Npu)?name:Npu+" · "+name;
                return;
            }
            var kind=ClassifyGpu(id,name,HasProperty(node,0x16,0)); // CM_DRP_BUSNUMBER
            if(kind==GpuType.Discrete) {
                // Reserve room for VRAM in the compact hardware row.
                name=Regex.Replace(name,@"\s+Laptop GPU$","",RegexOptions.IgnoreCase);
                long bytes=raw is long ? (long)raw : raw is byte[] && ((byte[])raw).Length==8 ? BitConverter.ToInt64((byte[])raw,0) : 0;
                if(bytes>=1073741824L)
                    name+=" · "+Math.Round(bytes/1073741824.0).ToString(CultureInfo.InvariantCulture)+" GB";
            }
            Graphics.Add(new KeyValuePair<GpuType,string>(kind,name));
        }

        void ReadDrives() {
            var disks=new SortedDictionary<int,string>();
            Query("SELECT Index, Model, Size, PNPDeviceID, InterfaceType, MediaType FROM Win32_DiskDrive",delegate(ManagementObject disk) {
                if(!string.Equals(Clean(disk["MediaType"]),"Fixed hard disk media",StringComparison.OrdinalIgnoreCase) ||
                    Clean(disk["InterfaceType"]).Equals("USB",StringComparison.OrdinalIgnoreCase)) return;
                string id=Clean(disk["PNPDeviceID"]);
                if(Regex.IsMatch(id,@"^(?:ROOT|USBSTOR|SWD)\\|\\DISK&VEN_(?:VIRTUAL|MSFT&PROD_VIRTUAL)",RegexOptions.IgnoreCase)) return;
                uint node;
                // CM_DRP_REMOVAL_POLICY: include devices expected to remain attached.
                if(id.Length==0 || CM_Locate_DevNodeW(out node,id,0)!=0 || !HasProperty(node,0x20,1)) return;
                double bytes=Convert.ToDouble(disk["Size"]);
                if(bytes<=0) return;
                string model=Regex.Replace(Clean(disk["Model"]),@"\s+\d+(\.\d+)?\s*[TG]B?$","",RegexOptions.IgnoreCase);
                string capacity=bytes>=990e9 ? Number(bytes/1e12)+" TB" : Number(bytes/1e9)+" GB";
                disks[Convert.ToInt32(disk["Index"])]=(model==""?"":model+" · ")+capacity;
            });
            Drives=new List<string>(disks.Values).ToArray();
        }
    }
}
