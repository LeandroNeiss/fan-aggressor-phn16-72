using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Threading;

namespace FanAggressor {
    // Valores ausentes ficam em -1 (sensor indisponível ou GPU desligada).
    public sealed class TelemetrySnapshot {
        public int CpuMhz = -1, GpuMhz = -1;
        public int CpuPct = -1, GpuPct = -1;     // uso em %
        public double CpuWatts = -1, GpuWatts = -1;
        public double RamUsedGb = -1, RamTotalGb = -1;   // memória RAM em uso e total
        public int RamPct = -1;
        public double VirtUsedGb = -1, VirtTotalGb = -1; // memória virtual comprometida e limite (RAM + arquivo de paginação)
        public TelemetrySnapshot Copy() { return (TelemetrySnapshot)MemberwiseClone(); }
    }

    // Clock e potência da CPU e da GPU, lidos fora do ciclo das ventoinhas (thread própria),
    // para uma leitura lenta nunca atrasar o controle.
    //  - Uso da CPU: contador "% Processor Utility" (o mesmo número do Gerenciador de Tarefas).
    //  - Clock da CPU: contador "% Processor Performance" × clock base (o mesmo cálculo do Gerenciador de Tarefas).
    //  - Potência da CPU: contadores "Energy Meter" do Windows (RAPL do pacote da CPU), sem driver extra.
    //  - GPU NVIDIA: NVML (nvml.dll do driver), só enquanto a GPU estiver ligada, para não acordá-la à toa.
    public sealed class Telemetry : IDisposable {
        readonly object sync = new object();
        readonly Func<bool> gpuOn;
        readonly bool demo;
        readonly Thread thread;
        readonly ManualResetEvent stop = new ManualResetEvent(false);
        TelemetrySnapshot latest = new TelemetrySnapshot();
        PerformanceCounter cpuPerf, cpuPower, cpuUse;
        double baseMhz;
        bool cpuClockFailed, cpuPowerFailed, cpuUseFailed, loggedCpu, loggedGpu;
        DateTime nextGpu = DateTime.MinValue;
        int gpuFailures;
        readonly DateTime started = DateTime.Now;

        public Telemetry(Func<bool> gpuOn, bool demo) {
            this.gpuOn = gpuOn; this.demo = demo;
            thread = new Thread(Loop) { IsBackground = true, Name = "Fan Aggressor telemetry", Priority = ThreadPriority.BelowNormal };
            thread.Start();
        }

        public TelemetrySnapshot Latest { get { lock (sync) return latest.Copy(); } }

        void Loop() {
            if (!demo) InitCpu();
            while (!stop.WaitOne(0)) {
                var s = demo ? Simulated() : Sample();
                lock (sync) latest = s;
                stop.WaitOne(2000);
            }
        }

        TelemetrySnapshot Simulated() {
            double t = (DateTime.Now - started).TotalSeconds;
            bool on = gpuOn();
            return new TelemetrySnapshot {
                CpuMhz = (int)(2400 + 1400 * Math.Abs(Math.Sin(t / 30))), CpuWatts = 25 + 40 * Math.Abs(Math.Sin(t / 30)), CpuPct = (int)(10 + 80 * Math.Abs(Math.Sin(t / 30))), RamTotalGb = 31.7, RamUsedGb = 14 + 6 * Math.Abs(Math.Sin(t / 60)), RamPct = (int)(100 * (14 + 6 * Math.Abs(Math.Sin(t / 60))) / 31.7), VirtTotalGb = 47.7, VirtUsedGb = 20 + 22 * Math.Abs(Math.Sin(t / 90)),
                GpuPct = on ? (int)(5 + 90 * Math.Abs(Math.Sin(t / 45))) : -1,
                GpuMhz = on ? (int)(900 + 1200 * Math.Abs(Math.Sin(t / 45))) : -1, GpuWatts = on ? 8 + 60 * Math.Abs(Math.Sin(t / 45)) : -1
            };
        }

        TelemetrySnapshot Sample() {
            var s = new TelemetrySnapshot();
            TelemetrySnapshot previous; lock (sync) previous = latest;
            if (cpuPerf != null) try {
                double pct = cpuPerf.NextValue();
                if (pct > 0 && baseMhz > 0) s.CpuMhz = (int)Math.Round(pct * baseMhz / 100.0);
            } catch (Exception e) { if (!cpuClockFailed) Program.Log("Clock da CPU indisponível: " + e.Message); cpuClockFailed = true; cpuPerf = null; }
            ReadRam(s);
            if (cpuUse != null) try {
                double use = cpuUse.NextValue();
                s.CpuPct = (int)Math.Round(Math.Max(0, Math.Min(100, use)));
            } catch (Exception e) { if (!cpuUseFailed) Program.Log("Uso da CPU indisponível: " + e.Message); cpuUseFailed = true; cpuUse = null; }
            if (cpuPower != null) try {
                float raw = cpuPower.NextValue();
                s.CpuWatts = ToWatts(raw);
                if (!loggedCpu && s.CpuWatts > 0) { loggedCpu = true; Program.Log("Telemetria CPU: " + s.CpuMhz + " MHz (base " + baseMhz + "), " + s.CpuWatts.ToString("0.0", CultureInfo.InvariantCulture) + " W (Energy Meter '" + cpuPower.InstanceName + "', bruto " + raw.ToString(CultureInfo.InvariantCulture) + ")."); }
            } catch (Exception e) { if (!cpuPowerFailed) Program.Log("Potência da CPU indisponível: " + e.Message); cpuPowerFailed = true; cpuPower = null; }
            if (gpuOn()) {
                if (DateTime.Now >= nextGpu) { ReadGpu(s); nextGpu = DateTime.Now.AddSeconds(gpuFailures > 3 ? 60 : 4); }
                else { s.GpuMhz = previous.GpuMhz; s.GpuWatts = previous.GpuWatts; s.GpuPct = previous.GpuPct; }
            } else nextGpu = DateTime.MinValue; // GPU desligada: não consulta a NVML, que a acordaria
            return s;
        }

        // O contador "Power" do Energy Meter vem em miliwatts; se um driver informar em watts, o valor é baixo.
        static double ToWatts(float raw) {
            if (raw <= 0) return -1;
            return raw > 1000 ? raw / 1000.0 : raw;
        }

        void InitCpu() {
            try {
                using (var search = new ManagementObjectSearcher("SELECT MaxClockSpeed FROM Win32_Processor"))
                using (var results = search.Get())
                    foreach (ManagementObject m in results) using (m) { baseMhz = Convert.ToDouble(m["MaxClockSpeed"], CultureInfo.InvariantCulture); break; }
                cpuPerf = new PerformanceCounter("Processor Information", "% Processor Performance", "_Total", true);
                cpuPerf.NextValue();
            } catch (Exception e) { Program.Log("Clock da CPU indisponível: " + e.Message); cpuPerf = null; cpuClockFailed = true; }
            // "% Processor Utility" acompanha o Gerenciador de Tarefas (pode passar de 100 com turbo; é limitado a 100).
            // Em Windows sem ele, cai para "% Processor Time".
            try { cpuUse = new PerformanceCounter("Processor Information", "% Processor Utility", "_Total", true); cpuUse.NextValue(); }
            catch {
                try { cpuUse = new PerformanceCounter("Processor Information", "% Processor Time", "_Total", true); cpuUse.NextValue(); }
                catch (Exception e) { Program.Log("Uso da CPU indisponível: " + e.Message); cpuUse = null; cpuUseFailed = true; }
            }
            try {
                if (PerformanceCounterCategory.Exists("Energy Meter")) {
                    var category = new PerformanceCounterCategory("Energy Meter");
                    string chosen = null;
                    foreach (string name in category.GetInstanceNames()) {
                        string n = name.ToUpperInvariant();
                        if (n.Contains("PKG")) { chosen = name; break; }
                        if (chosen == null && n.Contains("PACKAGE")) chosen = name;
                    }
                    if (chosen != null) { cpuPower = new PerformanceCounter("Energy Meter", "Power", chosen, true); cpuPower.NextValue(); }
                    else Program.Log("Potência da CPU indisponível: Energy Meter sem instância do pacote (" + string.Join(", ", category.GetInstanceNames()) + ").");
                } else Program.Log("Potência da CPU indisponível: o Windows não expõe o contador Energy Meter.");
            } catch (Exception e) { Program.Log("Potência da CPU indisponível: " + e.Message); cpuPower = null; cpuPowerFailed = true; }
        }

        // ---- GPU NVIDIA pela NVML (nvml.dll, instalada com o driver) ----
        // Chamada dentro do próprio processo, sem abrir o nvidia-smi. A biblioteca é iniciada e
        // encerrada a cada leitura, para não manter a GPU acordada entre as consultas.
        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr LoadLibrary(string path);
        [DllImport("nvml.dll")] static extern int nvmlInit_v2();
        [DllImport("nvml.dll")] static extern int nvmlShutdown();
        [DllImport("nvml.dll")] static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);
        [DllImport("nvml.dll")] static extern int nvmlDeviceGetClockInfo(IntPtr device, int clockType, out uint mhz);
        [DllImport("nvml.dll")] static extern int nvmlDeviceGetPowerUsage(IntPtr device, out uint milliwatts);
        [StructLayout(LayoutKind.Sequential)] struct NvmlUtilization { public uint Gpu, Memory; }
        [StructLayout(LayoutKind.Sequential)] class MemoryStatusEx {
            public uint Length = (uint)Marshal.SizeOf(typeof(MemoryStatusEx)), MemoryLoad;
            public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
        }
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool GlobalMemoryStatusEx([In, Out] MemoryStatusEx status);
        static void ReadRam(TelemetrySnapshot s) {
            try {
                var m = new MemoryStatusEx();
                if (!GlobalMemoryStatusEx(m) || m.TotalPhys == 0) return;
                s.RamTotalGb = m.TotalPhys / 1073741824.0;
                s.RamUsedGb = (m.TotalPhys - m.AvailPhys) / 1073741824.0;
                s.RamPct = (int)Math.Round(100.0 * (m.TotalPhys - m.AvailPhys) / m.TotalPhys);
                if (m.TotalPageFile > 0) {   // "confirmada" do Gerenciador de Tarefas: em uso / limite
                    s.VirtTotalGb = m.TotalPageFile / 1073741824.0;
                    s.VirtUsedGb = (m.TotalPageFile - m.AvailPageFile) / 1073741824.0;
                }
            } catch { }
        }
        [DllImport("nvml.dll")] static extern int nvmlDeviceGetUtilizationRates(IntPtr device, out NvmlUtilization utilization);
        const int NvmlClockGraphics = 0;
        bool nvmlChecked, nvmlAvailable;

        bool LoadNvml() {
            if (nvmlChecked) return nvmlAvailable;
            nvmlChecked = true;
            string[] candidates = {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "nvml.dll"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"NVIDIA Corporation\NVSMI\nvml.dll")
            };
            foreach (string c in candidates) if (File.Exists(c) && LoadLibrary(c) != IntPtr.Zero) { nvmlAvailable = true; break; }
            if (!nvmlAvailable) Program.Log("Dados da GPU indisponíveis: nvml.dll (driver NVIDIA) não encontrada.");
            return nvmlAvailable;
        }

        void ReadGpu(TelemetrySnapshot s) {
            if (!LoadNvml()) return;
            int code = -1;
            try {
                code = nvmlInit_v2();
                if (code != 0) { gpuFailures++; if (gpuFailures == 1) Program.Log("Dados da GPU indisponíveis: nvmlInit retornou " + code + "."); return; }
                IntPtr device;
                if (nvmlDeviceGetHandleByIndex_v2(0, out device) != 0) { gpuFailures++; return; }
                uint mhz, mw;
                if (nvmlDeviceGetClockInfo(device, NvmlClockGraphics, out mhz) == 0 && mhz > 0) s.GpuMhz = (int)mhz;
                if (nvmlDeviceGetPowerUsage(device, out mw) == 0 && mw > 0) s.GpuWatts = mw / 1000.0;
                NvmlUtilization use;
                if (nvmlDeviceGetUtilizationRates(device, out use) == 0 && use.Gpu <= 100) s.GpuPct = (int)use.Gpu;
                gpuFailures = 0;
                if (!loggedGpu) { loggedGpu = true; Program.Log("Telemetria GPU (NVML): " + s.GpuPct + " %, " + s.GpuMhz + " MHz, " + s.GpuWatts.ToString("0.00", CultureInfo.InvariantCulture) + " W."); }
            } catch (Exception e) {
                gpuFailures++;
                if (gpuFailures == 1) Program.Log("Dados da GPU indisponíveis: " + e.Message);
                if (e is DllNotFoundException || e is EntryPointNotFoundException || e is BadImageFormatException) nvmlAvailable = false;
            } finally {
                if (code == 0) try { nvmlShutdown(); } catch {}
            }
        }

        public void Dispose() { stop.Set(); thread.Join(3000); try { if (cpuPerf != null) cpuPerf.Dispose(); if (cpuPower != null) cpuPower.Dispose(); if (cpuUse != null) cpuUse.Dispose(); } catch {} }
    }
}
