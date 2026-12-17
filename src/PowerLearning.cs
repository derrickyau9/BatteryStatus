using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace DerrickBatteryDesk {
    public sealed class ModelSample {
        public double[] Features; public double TargetWatts; public string EndUtc;
    }
    public sealed class LearnedModel {
        public int Schema, Samples, TrainSamples, ValidationSamples;
        public bool Accepted; public string Reason, CreatedUtc, DataLastUtc;
        public double MaeWatts, BaselineMaeWatts, ResidualP90Watts;
        public double[][] HiddenWeights;
        public double[] HiddenBias, OutputWeights, MinFeatures, MaxFeatures;
        public void Validate() {
            if(Schema!=1 || !Accepted || Samples<90 || TrainSamples<65 || ValidationSamples<20 || !Finite(MaeWatts) || MaeWatts<0 || !Finite(BaselineMaeWatts) || !(MaeWatts<BaselineMaeWatts*.95) || !Finite(ResidualP90Watts) || ResidualP90Watts<0)
                throw new InvalidDataException("Model has not passed validation");
            if(HiddenWeights==null || HiddenWeights.Length!=8 || HiddenWeights.Any(r=>r==null || r.Length!=32 || r.Any(v=>!Finite(v))) || HiddenBias==null || HiddenBias.Length!=32 || OutputWeights==null || OutputWeights.Length!=41 || HiddenBias.Any(v=>!Finite(v)) || OutputWeights.Any(v=>!Finite(v))) throw new InvalidDataException("Invalid model weights");
            if(MinFeatures==null || MaxFeatures==null || MinFeatures.Length!=8 || MaxFeatures.Length!=8 || MinFeatures.Concat(MaxFeatures).Any(v=>!Finite(v) || v<0 || v>1)) throw new InvalidDataException("Invalid feature bounds");
            DateTime created; if(!DateTime.TryParse(CreatedUtc,out created) || DateTime.UtcNow-created.ToUniversalTime()>TimeSpan.FromDays(30)) throw new InvalidDataException("Model expired");
        }
        public static bool Finite(double x) { return !double.IsNaN(x) && !double.IsInfinity(x); }
        public bool Supports(double[] x) { return x!=null && x.Length==8 && x.Select((v,i)=>Finite(v) && v>=0 && v<=1 && v>=MinFeatures[i]-.10 && v<=MaxFeatures[i]+.10).All(v=>v); }
        public double Predict(double[] x) {
            if(x==null || x.Length!=8 || x.Any(v=>!Finite(v))) throw new ArgumentException("Invalid features");
            double y=OutputWeights[40];
            for(int j=0;j<32;j++) { double h=HiddenBias[j]; for(int i=0;i<8;i++) h+=x[i]*HiddenWeights[i][j]; y+=Math.Max(0,h)*OutputWeights[j]; }
            for(int i=0;i<8;i++) y+=x[i]*OutputWeights[32+i]; return y;
        }
    }
    public sealed class CapacityWindow {
        double start=-1, last, startWh, lastWh, lastChange;
        uint fullCapacity;
        public int Epoch { get; private set; }
        public void Reset() { start=-1; Epoch++; }
        public double? Add(BatteryState s,double seconds) {
            if(!LearnedModel.Finite(seconds) || seconds<0 || s.Ac!=0 || s.Charging!=0 || s.Present==0 || s.Maximum==0 || s.Maximum>=2000000 || s.Remaining>s.Maximum) { Reset(); return null; }
            double wh=s.Remaining/1000.0;
            if(start>=0 && s.Maximum==fullCapacity && seconds>=last && seconds-last<1) return null;
            if(start<0 || s.Maximum!=fullCapacity || seconds<last || seconds-last>90 || wh>lastWh+.03 || (lastWh-wh)*3600/Math.Max(1,seconds-lastChange)>500) {
                start=seconds; startWh=wh; lastChange=seconds; fullCapacity=s.Maximum; Epoch++;
            }
            else if(Math.Abs(lastWh-wh)>=.0005) lastChange=seconds;
            last=seconds; lastWh=wh;
            if(seconds-start<119.5) return null;
            double dt=seconds-start, watts=(startWh-wh)*3600/dt;
            start=seconds; startWh=wh;
            if(dt<=150 && watts>.1 && watts<=300) return watts;
            Epoch++; return null;
        }
    }
    public static class ModelSensors {
        [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out ulong idle,out ulong kernel,out ulong user);
        [StructLayout(LayoutKind.Sequential)] struct Memory { public uint Length, Load; public ulong TotalPhys,AvailPhys,TotalPage,AvailPage,TotalVirtual,AvailVirtual,Extended; }
        [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref Memory m);
        public static ulong[] Cpu() { ulong i,k,u; return GetSystemTimes(out i,out k,out u) ? new[]{i,k,u} : null; }
        public static double CpuDelta(ulong[] a,ulong[] b) {
            if(a==null || b==null || b[0]<a[0] || b[1]<a[1] || b[2]<a[2]) return double.NaN;
            double total=(b[1]-a[1])+(b[2]-a[2]); return total<=0 ? double.NaN : Math.Max(0,Math.Min(1,1-(b[0]-a[0])/total));
        }
        public static double MemoryLoad() { var m=new Memory { Length=(uint)Marshal.SizeOf(typeof(Memory)) }; return GlobalMemoryStatusEx(ref m)?m.Load/100.0:double.NaN; }
        public static double Brightness() {
            try { using(var q=new ManagementObjectSearcher(new ManagementScope("root\\WMI"),new ObjectQuery("SELECT CurrentBrightness FROM WmiMonitorBrightness"),new EnumerationOptions { Timeout=TimeSpan.FromSeconds(2), ReturnImmediately=false }))
                using(var results=q.Get()) { foreach(ManagementObject o in results) using(o) return Convert.ToDouble(o["CurrentBrightness"])/100; }
            } catch {} return -1;
        }
    }
    internal static class LearningStorage {
        static readonly string defaultFolder=ReadDefaultFolder();
        internal static string DefaultFolder { get { return defaultFolder; } }
        static string Normalize(string value) {
            return string.Join(" ",(value??"").Split((char[])null,StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();
        }
        internal static string ModelNamespace(string manufacturer,string product,string board) {
            string[] parts={Normalize(manufacturer),Normalize(product),Normalize(board)};
            if(parts[1].Length==0 && parts[2].Length==0) throw new InvalidOperationException("Hardware model identity unavailable");
            string identity="battery-learning-model-v1|"+string.Join("|",parts.Select(p=>p.Length+":"+p));
            using(var hash=SHA256.Create()) return "model-"+BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(identity)),0,12).Replace("-","").ToLowerInvariant();
        }
        static string ReadDefaultFolder() {
            string name;
            try {
                // These model fields are recreated from firmware at boot, even when a
                // Windows disk moves between computers. No serial number is persisted.
                using(var key=Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS")) {
                    if(key==null) throw new InvalidOperationException("Hardware model identity unavailable");
                    name=ModelNamespace(Convert.ToString(key.GetValue("SystemManufacturer")),Convert.ToString(key.GetValue("SystemProductName")),Convert.ToString(key.GetValue("BaseBoardProduct")));
                }
            } catch {
                // Never reuse unidentified or legacy mixed-machine training data.
                name="unidentified-session-"+Guid.NewGuid().ToString("N");
            }
            return Path.Combine(Settings.Folder,"learning","devices",name);
        }
    }
    public sealed class PowerLearning : IDisposable {
        readonly object gate=new object(), processGate=new object();
        readonly CapacityWindow window=new CapacityWindow();
        readonly JavaScriptSerializer json=new JavaScriptSerializer { MaxJsonLength=4194304 };
        readonly List<ModelSample> samples=new List<ModelSample>();
        readonly string folder, dataFile, modelFolder;
        readonly Func<ulong[]> cpuReader;
        readonly Func<double> brightnessReader, memoryReader;
        double[] previousFeatures;
        ulong[] previousCpu;
        double previousWatts, previousCpuLoad;
        int generation; bool busy, disposed, calibrationRejected; volatile bool connected;
        Process worker, trainer;
        string workerModel, failedNpuModel, loadedDirectory, attemptedData;
        LearnedModel model;
        DateTime predictionUtc, trainAttemptUtc;
        // Store the phase, not translated UI text. Training can span a language
        // change, and the main window only needs these strings on the settings page.
        enum Phase { Initial, Unavailable, Learning, MoreData, Paused, OnAc, Rejected, Ready,
            OutsideRange, Predicting, PredictionFailed, Calibrating, Retry, Validated, CalibrationFailed }
        Phase phase;
        string failure;
        double validationMae;
        public string Status {
            get {
                lock(gate) {
                    switch(phase) {
                        case Phase.Unavailable: return Ui.T("模型数据不可用 · 将继续采样","Model data unavailable · Collecting new samples");
                        case Phase.Learning: return Ui.F("模型学习中 · 有效样本 {0}/90（约每 2 分钟一个）","Learning · {0}/90 samples (about one every 2 min)",samples.Count);
                        case Phase.MoreData: return Ui.F("验证未优于近期均值 · 继续学习（{0} 样本）","Recent average was as good or better · {0} samples",samples.Count);
                        case Phase.Paused: return Ui.T("模型学习与预测已暂停","Learning and forecasts paused");
                        case Phase.OnAc:
                            if(samples.Count>=90 && runtimeMissing)
                                return Ui.T("本地模型需要可选的 Python 运行环境","Install the optional Python environment for local training");
                            return Ui.F("已接电 · 等待放电样本（{0}/90）","Plugged in · Waiting for battery samples ({0}/90)",samples.Count);
                        case Phase.Rejected: return Ui.T("验证未通过 · 需要更多放电数据","Validation failed · More battery samples needed");
                        case Phase.Ready: return Ui.T("模型已就绪 · 拔电后预测","Model ready · Unplug to start forecasting");
                        case Phase.OutsideRange: return Ui.T("模型输入超出校准范围 · 继续使用电池读数","Outside calibration range · Using battery readings");
                        case Phase.Predicting:
                            string device=Backend=="CPU（NPU 不可用）" ? Ui.T(Backend,"CPU (NPU unavailable)") : Backend;
                            return Ui.F("{0} 模型 · 下一段约 2 分钟 · 验证 MAE {1:0.0} W","{0} · Next 2 min · Validation MAE {1:0.0} W",device,validationMae);
                        case Phase.PredictionFailed: return Ui.T("模型暂不可用 · "+failure,"Model unavailable · Using battery readings");
                        case Phase.Calibrating: return Ui.T("已接电 · 正在校准并验证模型","Plugged in · Calibrating and validating the model");
                        case Phase.Retry: return Ui.T("模型验证未优于近期均值 · 继续学习","Recent average was as good or better · Still learning");
                        case Phase.Validated: return Ui.T("模型通过验证 · 拔电后启用预测","Model validated · Unplug to start forecasting");
                        case Phase.CalibrationFailed: return Ui.T("模型校准失败 · "+failure,"Calibration failed · Will retry on AC power");
                        default: return Ui.T("模型学习中 · 等待电池样本（0/90）","Learning · Waiting for battery samples (0/90)");
                    }
                }
            }
        }
        public double? PredictedWatts; public double ErrorWatts;
        public string Backend="";
        public int Count { get { lock(gate) return samples.Count; } }
        public string Display(double availableWh) {
            lock(gate) {
                if(PredictedWatts.HasValue && DateTime.UtcNow-predictionUtc<TimeSpan.FromSeconds(180))
                    return Status+Ui.F("\n预测 {0:0.0} W · 验证误差 P90 {1:0.0} W\n若负载维持：{2}",
                        "\nForecast {0:0.0} W · P90 error {1:0.0} W\nAt current load {2}",
                        PredictedWatts.Value,ErrorWatts,Budget.Duration(Budget.Hours(availableWh,PredictedWatts)));
                return Status;
            }
        }
        public PowerLearning(string storage=null,Func<ulong[]> cpuSource=null,Func<double> brightnessSource=null,Func<double> memorySource=null) {
            cpuReader=cpuSource??ModelSensors.Cpu; brightnessReader=brightnessSource??ModelSensors.Brightness; memoryReader=memorySource??ModelSensors.MemoryLoad;
            folder=storage??LearningStorage.DefaultFolder; dataFile=Path.Combine(folder,"samples.jsonl"); modelFolder=Path.Combine(folder,"models");
            try {
                if(File.Exists(dataFile) && new FileInfo(dataFile).Length<4194304) foreach(string line in File.ReadAllLines(dataFile).TakeLastCompat(2048)) {
                    var s=json.Deserialize<ModelSample>(line); if(ValidSample(s)) samples.Add(s);
                }
                LoadModel();
                string report=Path.Combine(modelFolder,"calibration.json");
                if(File.Exists(report)) { var r=json.Deserialize<LearnedModel>(File.ReadAllText(report)); attemptedData=r.DataLastUtc; calibrationRejected=r.Reason=="no_validated_gain"; }
            } catch { phase=Phase.Unavailable; }
            SetLearningStatus();
        }
        static bool ValidSample(ModelSample s) { return s!=null && s.Features!=null && s.Features.Length==8 && s.Features.All(v=>LearnedModel.Finite(v)&&v>=0&&v<=1) && LearnedModel.Finite(s.TargetWatts) && s.TargetWatts>.1 && s.TargetWatts<=300; }
        void SetLearningStatus() { if(model==null) phase=calibrationRejected?Phase.MoreData:Phase.Learning; }
        public void Reset() {
            lock(gate) { generation++; window.Reset(); previousFeatures=null; previousCpu=null; previousWatts=0; previousCpuLoad=0; PredictedWatts=null; }
            StopWorker();
        }
        public void Observe(BatteryState s,double seconds,bool enabled,bool preferNpu) {
            if(disposed) return;
            connected=s.Ac!=0;
            if(!enabled) { Reset(); StopTraining(); lock(gate) phase=Phase.Paused; return; }
            if(connected) {
                Reset(); TryTrain();
                lock(gate) { if(!busy) phase=model==null?(calibrationRejected?Phase.Rejected:Phase.OnAc):Phase.Ready; }
                return;
            }
            StopTraining();
            double? rate; double cpu; int token;
            lock(gate) {
                if(previousCpu==null) previousCpu=cpuReader();
                int epoch=window.Epoch;
                rate=window.Add(s,seconds);
                if(epoch!=window.Epoch) { previousFeatures=null; previousWatts=0; previousCpuLoad=0; previousCpu=cpuReader(); }
                if(!rate.HasValue) return;
                var current=cpuReader(); cpu=ModelSensors.CpuDelta(previousCpu,current); previousCpu=current;
                if(busy || !LearnedModel.Finite(cpu)) { previousFeatures=null; return; }
                busy=true; token=generation;
            }
            Task.Run(delegate {
                try {
                    double brightness=brightnessReader(), memory=memoryReader();
                    lock(gate) {
                        if(disposed || generation!=token || connected || !LearnedModel.Finite(memory)) return;
                        if(previousWatts<=0) { previousWatts=rate.Value; previousCpuLoad=cpu; return; }
                        double[] x={cpu,previousCpuLoad,Math.Max(0,brightness),memory,rate.Value/300,previousWatts/300,Math.Max(cpu,previousCpuLoad),brightness<0?0:1};
                        if(previousFeatures!=null) {
                            var row=new ModelSample { Features=previousFeatures,TargetWatts=rate.Value,EndUtc=DateTime.UtcNow.ToString("O") };
                            samples.Add(row); if(samples.Count>2048) samples.RemoveAt(0);
                            Directory.CreateDirectory(folder);
                            // One tiny append per accepted two-minute window. Compact only at 2 MB.
                            File.AppendAllText(dataFile,json.Serialize(row)+Environment.NewLine);
                            if(new FileInfo(dataFile).Length>2097152) {
                                string tmp=dataFile+".tmp"; File.WriteAllLines(tmp,samples.Select(a=>json.Serialize(a))); File.Replace(tmp,dataFile,null);
                            }
                        }
                        previousFeatures=x; previousWatts=rate.Value; previousCpuLoad=cpu;
                        SetLearningStatus();
                    }
                    Forecast(preferNpu,token);
                } catch(Exception ex) { lock(gate) { PredictedWatts=null; failure=Short(ex.Message); phase=Phase.PredictionFailed; } }
                finally { lock(gate) busy=false; }
            });
        }
        static string Short(string s) { return s.Length>70?s.Substring(0,70):s; }
        void LoadModel() {
            string pointer=Path.Combine(modelFolder,"active.json"); if(!File.Exists(pointer)) return;
            var map=json.Deserialize<Dictionary<string,string>>(File.ReadAllText(pointer)); string name=map["Directory"];
            if(!name.StartsWith("generation-") || name!=Path.GetFileName(name) || name.Contains("..")) throw new InvalidDataException("Invalid model generation");
            string dir=Path.Combine(modelFolder,name); var candidate=json.Deserialize<LearnedModel>(File.ReadAllText(Path.Combine(dir,"model.json"))); candidate.Validate();
            model=candidate; loadedDirectory=dir;
        }
        void Forecast(bool preferNpu,int token) {
            double[] x; LearnedModel m; string dir;
            lock(gate) {
                m=model; dir=loadedDirectory; x=previousFeatures;
                if(m==null || x==null) return;
                m.Validate();
                if(!m.Supports(x)) { PredictedWatts=null; phase=Phase.OutsideRange; return; }
            }
            double predicted=m.Predict(x); string backend="CPU";
            if(preferNpu && failedNpuModel!=dir) {
                try { double npu=InferNpu(dir,x); if(Math.Abs(npu-predicted)>Math.Max(.2,Math.Abs(predicted)*.01)) throw new InvalidDataException("NPU numerical mismatch"); predicted=npu; backend="NPU"; }
                catch { failedNpuModel=dir; StopWorker(); backend="CPU（NPU 不可用）"; }
            } else if(preferNpu) backend="CPU（NPU 不可用）";
            if(!LearnedModel.Finite(predicted) || predicted<=.1 || predicted>300) throw new InvalidDataException("模型输出超出合理范围");
            lock(gate) { if(generation!=token || connected || disposed) return; PredictedWatts=predicted; predictionUtc=DateTime.UtcNow; ErrorWatts=m.ResidualP90Watts; Backend=backend; validationMae=m.MaeWatts; phase=Phase.Predicting; }
        }
        double InferNpu(string directory,double[] x) {
            lock(processGate) {
                if(worker==null || worker.HasExited || workerModel!=directory) {
                    StopWorkerLocked();
                    worker=Process.Start(new ProcessStartInfo { FileName=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"DerrickBatteryDesk.exe"),Arguments="--model-worker \""+Path.Combine(directory,"model.xml")+"\"",UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true });
                    worker.ErrorDataReceived+=delegate {}; worker.BeginErrorReadLine();
                    if(ReadLine(worker,20000)!="READY NPU") throw new InvalidOperationException("NPU could not initialize"); workerModel=directory;
                }
                worker.StandardInput.WriteLine(json.Serialize(x)); worker.StandardInput.Flush();
                var response=json.Deserialize<Dictionary<string,object>>(ReadLine(worker,3000));
                if(!response.ContainsKey("Watts") || !response.ContainsKey("Device") || (string)response["Device"]!="NPU") throw new InvalidOperationException("NPU inference failed");
                return Convert.ToDouble(response["Watts"]);
            }
        }
        static string ReadLine(Process p,int timeout) { var t=p.StandardOutput.ReadLineAsync(); if(!t.Wait(timeout) || t.Result==null) throw new TimeoutException("Model worker timeout"); return t.Result; }
        void StopWorkerLocked() { if(worker!=null) { try { if(!worker.HasExited) worker.Kill(); } catch {} worker.Dispose(); worker=null; workerModel=null; } }
        void StopWorker() { Task.Run(delegate { lock(processGate) StopWorkerLocked(); }); }
        void StopTraining() { var p=trainer; if(p!=null) try { if(!p.HasExited) p.Kill(); } catch {} }
        bool runtimeMissing;
        void TryTrain() {
            string end; int token;
            lock(gate) {
                if(busy || samples.Count<90) return; end=samples[samples.Count-1].EndUtc;
                if(end==attemptedData || DateTime.UtcNow-trainAttemptUtc<TimeSpan.FromMinutes(30)) return;
                trainAttemptUtc=DateTime.UtcNow;
                runtimeMissing=!File.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,@"..\runtime\model-env\Scripts\python.exe"));
                if(runtimeMissing) return;
                busy=true; token=generation; attemptedData=end; phase=Phase.Calibrating;
            }
            Task.Run(delegate {
                try {
                    lock(gate) { if(disposed || !connected || generation!=token) { attemptedData=null; return; } }
                    string root=Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,".."));
                    var start=new ProcessStartInfo { FileName=Path.Combine(root,@"runtime\model-env\Scripts\python.exe"),Arguments="\""+Path.Combine(root,@"model\model_tools.py")+"\" train \""+dataFile+"\" \""+modelFolder+"\"",UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true };
                    using(var p=Process.Start(start)) {
                        trainer=p;
                        if(disposed || !connected || generation!=token) { p.Kill(); throw new OperationCanceledException("电源状态变化，校准已取消"); }
                        p.PriorityClass=ProcessPriorityClass.BelowNormal;
                        var stdout=p.StandardOutput.ReadToEndAsync(); var stderr=p.StandardError.ReadToEndAsync();
                        if(!p.WaitForExit(120000)) { p.Kill(); throw new TimeoutException("Calibration timed out"); }
                        if(p.ExitCode!=0) throw new InvalidOperationException("校准未完成，重新接电后重试");
                    }
                    lock(gate) {
                        var report=json.Deserialize<LearnedModel>(File.ReadAllText(Path.Combine(modelFolder,"calibration.json")));
                        calibrationRejected=report.Reason=="no_validated_gain";
                        LoadModel(); phase=model==null?Phase.Retry:Phase.Validated;
                    }
                } catch(Exception ex) { lock(gate) { attemptedData=null; failure=Short(ex.Message); phase=Phase.CalibrationFailed; } }
                finally { trainer=null; lock(gate) busy=false; }
            });
        }
        public void Dispose() { disposed=true; Reset(); StopTraining(); }
        public void Pause() { Reset(); StopTraining(); }
        internal bool BusyForTesting { get { lock(gate) return busy; } }
    }
    static class EnumerableCompat { public static IEnumerable<T> TakeLastCompat<T>(this IEnumerable<T> source,int n) { var a=source.ToArray(); return a.Skip(Math.Max(0,a.Length-n)); } }
}
