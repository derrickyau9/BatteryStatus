using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Web.Script.Serialization;

namespace DerrickBatteryDesk {
    // The optional native runtime lives only in this separate worker process.
    // Closing stdin releases it; the UI can terminate its own worker on timeout.
    public sealed class NpuBackend : IDisposable {
        IntPtr core, model, compiled, request, input, output;
        const string Dll="openvino_c.dll";
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)] static extern IntPtr AddDllDirectory(string path);
        [DllImport("kernel32.dll")] static extern bool SetDefaultDllDirectories(uint flags);
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)] static extern IntPtr LoadLibraryEx(string path, IntPtr file, uint flags);
        [DllImport(Dll, CallingConvention=CallingConvention.Cdecl)] static extern int ov_core_create(out IntPtr core);
        [DllImport(Dll, CallingConvention=CallingConvention.Cdecl)] static extern int ov_core_read_model(IntPtr core, byte[] xml, byte[] bin, out IntPtr model);
        [StructLayout(LayoutKind.Sequential)] struct Property { public IntPtr Key, Value; }
        [DllImport(Dll, CallingConvention=CallingConvention.Cdecl)] static extern int ov_core_compile_model_props(IntPtr core, IntPtr model, string device, UIntPtr n, [In] Property[] properties, out IntPtr compiled);
        [DllImport(Dll, CallingConvention=CallingConvention.Cdecl)] static extern int ov_compiled_model_create_infer_request(IntPtr model, out IntPtr request);
        [DllImport(Dll, CallingConvention=CallingConvention.Cdecl)] static extern int ov_infer_request_get_input_tensor(IntPtr request, out IntPtr tensor);
        [DllImport(Dll, CallingConvention=CallingConvention.Cdecl)] static extern int ov_infer_request_get_output_tensor(IntPtr request, out IntPtr tensor);
        [DllImport(Dll, CallingConvention=CallingConvention.Cdecl)] static extern int ov_tensor_get_size(IntPtr tensor, out UIntPtr elements);
        [DllImport(Dll, CallingConvention=CallingConvention.Cdecl)] static extern int ov_tensor_data(IntPtr tensor, out IntPtr data);
        [DllImport(Dll, CallingConvention=CallingConvention.Cdecl)] static extern int ov_infer_request_infer(IntPtr request);
        [DllImport(Dll, CallingConvention=CallingConvention.Cdecl)] static extern IntPtr ov_get_last_err_msg();
        [DllImport(Dll, CallingConvention=CallingConvention.Cdecl)] static extern void ov_tensor_free(IntPtr p);
        [DllImport(Dll, CallingConvention=CallingConvention.Cdecl)] static extern void ov_infer_request_free(IntPtr p);
        [DllImport(Dll, CallingConvention=CallingConvention.Cdecl)] static extern void ov_compiled_model_free(IntPtr p);
        [DllImport(Dll, CallingConvention=CallingConvention.Cdecl)] static extern void ov_model_free(IntPtr p);
        [DllImport(Dll, CallingConvention=CallingConvention.Cdecl)] static extern void ov_core_free(IntPtr p);
        static byte[] Utf8(string s) { return System.Text.Encoding.UTF8.GetBytes(s+"\0"); }
        static void Check(int status) { if(status!=0) throw new InvalidOperationException("OpenVINO "+status+": "+Marshal.PtrToStringAnsi(ov_get_last_err_msg())); }
        public NpuBackend(string libraryFolder, string xml) {
            SetDefaultDllDirectories(0x1000);
            if(AddDllDirectory(Path.GetFullPath(libraryFolder))==IntPtr.Zero || LoadLibraryEx(Path.Combine(libraryFolder,Dll),IntPtr.Zero,0x1100)==IntPtr.Zero)
                throw new InvalidOperationException("NPU runtime DLL unavailable: "+Marshal.GetLastWin32Error());
            try { Initialize(xml); } catch { Dispose(); throw; }
        }
        void Initialize(string xml) {
            Check(ov_core_create(out core)); Check(ov_core_read_model(core,Utf8(xml),Utf8(Path.ChangeExtension(xml,"bin")),out model));
            var p=new Property[2];
            p[0].Key=Marshal.StringToHGlobalAnsi("PERFORMANCE_HINT"); p[0].Value=Marshal.StringToHGlobalAnsi("LATENCY");
            p[1].Key=Marshal.StringToHGlobalAnsi("NPU_TURBO"); p[1].Value=Marshal.StringToHGlobalAnsi("NO");
            try { Check(ov_core_compile_model_props(core,model,"NPU",new UIntPtr(2),p,out compiled)); }
            finally { foreach(var value in p) { Marshal.FreeHGlobal(value.Key); Marshal.FreeHGlobal(value.Value); } }
            Check(ov_compiled_model_create_infer_request(compiled,out request));
            Check(ov_infer_request_get_input_tensor(request,out input)); Check(ov_infer_request_get_output_tensor(request,out output));
            UIntPtr size; Check(ov_tensor_get_size(input,out size)); if(size.ToUInt64()!=8) throw new InvalidDataException("Expected eight input features");
            Check(ov_tensor_get_size(output,out size)); if(size.ToUInt64()!=1) throw new InvalidDataException("Expected one output");
        }
        public float Infer(float[] x) {
            if(x.Length!=8) throw new ArgumentException("Expected eight features");
            IntPtr data; Check(ov_tensor_data(input,out data)); Marshal.Copy(x,0,data,8);
            Check(ov_infer_request_infer(request)); Check(ov_tensor_data(output,out data));
            float[] y=new float[1]; Marshal.Copy(data,y,0,1); return y[0];
        }
        public void Dispose() {
            if(input!=IntPtr.Zero) { ov_tensor_free(input); input=IntPtr.Zero; }
            if(output!=IntPtr.Zero) { ov_tensor_free(output); output=IntPtr.Zero; }
            if(request!=IntPtr.Zero) { ov_infer_request_free(request); request=IntPtr.Zero; }
            if(compiled!=IntPtr.Zero) { ov_compiled_model_free(compiled); compiled=IntPtr.Zero; }
            if(model!=IntPtr.Zero) { ov_model_free(model); model=IntPtr.Zero; }
            if(core!=IntPtr.Zero) { ov_core_free(core); core=IntPtr.Zero; }
        }
        public static int Worker(string xml) {
            var json=new JavaScriptSerializer();
            try {
                Process.GetCurrentProcess().PriorityClass=ProcessPriorityClass.BelowNormal;
                string libraries=Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,@"..\runtime\model-env\Lib\site-packages\openvino\libs"));
                using(var engine=new NpuBackend(libraries,xml)) {
                    Console.WriteLine("READY NPU"); Console.Out.Flush();
                    string line; while((line=Console.ReadLine())!=null) {
                        if(line.Length>2048) throw new InvalidDataException("Request too long");
                        var x=json.Deserialize<float[]>(line);
                        var watch=Stopwatch.StartNew(); float watts=engine.Infer(x);
                        Console.WriteLine(json.Serialize(new { Watts=watts, Milliseconds=watch.Elapsed.TotalMilliseconds, Device="NPU" })); Console.Out.Flush();
                    }
                } return 0;
            } catch(Exception ex) { Console.WriteLine(json.Serialize(new { Error=ex.Message })); Console.Out.Flush(); return 1; }
        }
    }
}
