using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace DerrickBatteryDesk {
    // Read-only battery-class queries. No vendor EC access, driver or WMI service.
    public static class BatteryDevice {
        static readonly object gate=new object();
        static SafeFileHandle device;
        static DateTime retryAfter;
        static uint cachedTag;
        // Copy all values under one lock so a new battery cannot be mixed with the previous one.
        internal struct DeviceSample {
            internal uint DesignMWh, FullMWh, RemainingMWh, Cycles;
            internal uint? VoltageMv;
            internal bool Ac;
            internal DateTime? Utc;
            internal static DeviceSample FromInformation(byte[] info) {
                if((U(info,0)&0x80000000)==0) throw new InvalidOperationException("设备不是为整机供电的系统电池");
                if((U(info,0)&0x40000000)!=0) throw new InvalidOperationException("电池仅提供相对容量，不能换算 Wh / W");
                // BATTERY_INFORMATION.DesignedCapacity, FullChargedCapacity and CycleCount.
                return new DeviceSample { DesignMWh=U(info,12), FullMWh=U(info,16), Cycles=U(info,32) };
            }
        }
        static DeviceSample latest;
        internal static DeviceSample Latest { get { lock(gate) return latest; } }
        static string lastError,identity;
        static int? lastRawRate;
        public static string LastError { get { lock(gate) return lastError; } }
        public static string Identity { get { lock(gate) return identity; } }
        public static uint? LastVoltageMv { get { lock(gate) return latest.VoltageMv; } }
        public static int? LastRawRate { get { lock(gate) return lastRawRate; } }
        public static DateTime? LastReadUtc { get { lock(gate) return latest.Utc; } }
        static readonly Guid batteryInterface=new Guid("72631e54-78a4-11d0-bcf7-00aa00b7b32a");
        [StructLayout(LayoutKind.Sequential)] struct InterfaceData { public uint Size; public Guid Class; public uint Flags; public IntPtr Reserved; }
        [DllImport("setupapi.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern IntPtr SetupDiGetClassDevs(ref Guid guid,string enumerator,IntPtr parent,uint flags);
        [DllImport("setupapi.dll",SetLastError=true)] static extern bool SetupDiEnumDeviceInterfaces(IntPtr set,IntPtr info,ref Guid guid,uint index,ref InterfaceData data);
        [DllImport("setupapi.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set,ref InterfaceData data,IntPtr detail,uint size,out uint needed,IntPtr info);
        [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern SafeFileHandle CreateFile(string path,uint access,uint share,IntPtr security,uint creation,uint flags,IntPtr template);
        [DllImport("kernel32.dll",SetLastError=true)] static extern bool DeviceIoControl(SafeFileHandle handle,uint code,byte[] input,uint inputSize,[Out] byte[] output,uint outputSize,out uint returned,IntPtr overlapped);
        static uint U(byte[] bytes,int offset) { return BitConverter.ToUInt32(bytes,offset); }
        static void Put(byte[] bytes,int offset,uint value) { Array.Copy(BitConverter.GetBytes(value),0,bytes,offset,4); }
        static Exception Win32Failure(string operation,int error) { return new InvalidOperationException(operation+"失败："+new Win32Exception(error).Message+" (Win32 "+error+")"); }
        static byte[] Query(uint code,byte[] input,int outputSize) {
            var output=new byte[outputSize]; uint returned;
            if(!DeviceIoControl(device,code,input,(uint)input.Length,output,(uint)outputSize,out returned,IntPtr.Zero)) throw Win32Failure("电池查询 0x"+code.ToString("X"),Marshal.GetLastWin32Error());
            if(returned<outputSize) throw new InvalidOperationException("电池查询返回数据不完整："+returned+" / "+outputSize+" 字节");
            return output;
        }
        static string HashIdentity(string path) {
            using(var hash=SHA256.Create()) return "battery-"+BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(path.ToUpperInvariant()))).Replace("-","").ToLowerInvariant();
        }
        static SafeFileHandle OpenSingleBattery() {
            Guid guid=batteryInterface;
            IntPtr set=SetupDiGetClassDevs(ref guid,null,IntPtr.Zero,0x12);
            if(set==new IntPtr(-1)) throw Win32Failure("枚举电池设备",Marshal.GetLastWin32Error());
            try {
                var paths=new List<string>();
                for(uint i=0;i<16;i++) {
                    var data=new InterfaceData { Size=(uint)Marshal.SizeOf(typeof(InterfaceData)) };
                    if(!SetupDiEnumDeviceInterfaces(set,IntPtr.Zero,ref guid,i,ref data)) {
                        int error=Marshal.GetLastWin32Error();
                        if(error==259) break; // ERROR_NO_MORE_ITEMS
                        throw Win32Failure("枚举电池接口",error);
                    }
                    uint needed; SetupDiGetDeviceInterfaceDetail(set,ref data,IntPtr.Zero,0,out needed,IntPtr.Zero);
                    if(needed<8 || needed>65536) throw new InvalidOperationException("电池设备路径长度无效");
                    IntPtr detail=Marshal.AllocHGlobal((int)needed);
                    try {
                        Marshal.WriteInt32(detail,IntPtr.Size==8?8:6);
                        if(!SetupDiGetDeviceInterfaceDetail(set,ref data,detail,needed,out needed,IntPtr.Zero)) throw Win32Failure("读取电池接口路径",Marshal.GetLastWin32Error());
                        paths.Add(Marshal.PtrToStringUni(IntPtr.Add(detail,4)));
                    } finally { Marshal.FreeHGlobal(detail); }
                }
                // Do not substitute one battery's capacity for a multi-battery aggregate.
                if(paths.Count==0) throw new InvalidOperationException("未发现可读取的电池设备");
                if(paths.Count!=1) throw new InvalidOperationException("检测到多个电池设备；保留系统汇总值，避免混用单块电池容量");
                var opened=CreateFile(paths[0],0x80000000,3,IntPtr.Zero,3,0,IntPtr.Zero);
                if(opened.IsInvalid) { int error=Marshal.GetLastWin32Error(); opened.Dispose(); throw Win32Failure("打开电池设备",error); }
                identity=HashIdentity(paths[0]);
                return opened;
            } finally { SetupDiDestroyDeviceInfoList(set); }
        }
        // Called after suspend/resume or device changes. The next read enumerates afresh.
        public static void Reset() {
            lock(gate) {
                if(device!=null) device.Dispose();
                device=null; cachedTag=0; latest=default(DeviceSample); retryAfter=DateTime.MinValue;
                lastError=null; identity=null; lastRawRate=null;
            }
        }
        public static bool TryRead(out BatteryState state) {
            lock(gate) {
                state=new BatteryState();
                try {
                    if(device==null || device.IsInvalid || device.IsClosed) {
                        if(DateTime.UtcNow<retryAfter) return false;
                        device=OpenSingleBattery();
                        if(device==null || device.IsInvalid) throw new InvalidOperationException("电池设备句柄不可用");
                        cachedTag=0;
                    }
                    uint tag=U(Query(0x294040,new byte[4],4),0);
                    if(tag==0) throw new InvalidOperationException("电池设备尚未就绪，未返回有效标记");
                    if(tag!=cachedTag) {
                        var input=new byte[12]; Put(input,0,tag);
                        latest=DeviceSample.FromInformation(Query(0x294044,input,36));
                        cachedTag=tag;
                    }
                    var wait=new byte[20]; Put(wait,0,tag); // Timeout=0: immediate read.
                    var status=Query(0x29404c,wait,16);
                    uint flags=U(status,0),capacity=U(status,4);
                    if(latest.FullMWh==0 || latest.FullMWh>=2000000 || capacity>latest.FullMWh) throw new InvalidOperationException("电池容量无效或超出满充容量");
                    state.Present=1; state.Maximum=latest.FullMWh; state.Remaining=capacity; state.Rate=U(status,12);
                    state.Ac=(byte)((flags&1)!=0?1:0); state.Discharging=(byte)((flags&2)!=0?1:0); state.Charging=(byte)((flags&4)!=0?1:0);
                    state.EstimatedSeconds=uint.MaxValue;
                    uint voltage=U(status,8);
                    latest.VoltageMv=voltage==0 || voltage==uint.MaxValue ? (uint?)null : voltage;
                    latest.RemainingMWh=capacity; latest.Ac=state.Ac!=0; latest.Utc=DateTime.UtcNow;
                    lastRawRate=unchecked((int)state.Rate);
                    lastError=lastRawRate==int.MinValue ? "电池驱动返回 BATTERY_UNKNOWN_RATE (0x80000000)，仅容量和电压可用" : null;
                    return true;
                } catch(Exception ex) {
                    if(device!=null) device.Dispose(); device=null; cachedTag=0;
                    latest=default(DeviceSample); lastError=ex.Message; identity=null; lastRawRate=null;
                    retryAfter=DateTime.UtcNow.AddSeconds(60); return false;
                }
            }
        }
    }
}
