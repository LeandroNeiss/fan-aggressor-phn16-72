using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Management;
using System.Threading;

namespace FanAggressor {
    // Valores ausentes ficam em -1 (sensor indisponível ou GPU desligada).
    public sealed class TelemetrySnapshot {
        public int CpuMhz = -1, GpuMhz = -1;
        public double CpuWatts = -1, GpuWatts = -1;
        public TelemetrySnapshot Copy() { return (TelemetrySnapshot)MemberwiseClone(); }
    }

    // Clock e potência da CPU e da GPU, lidos fora do ciclo das ventoinhas (thread própria),
    // para uma leitura lenta nunca atrasar o controle.
    //  - Clock da CPU: contador "% Processor Performance" × clock base (o mesmo cálculo do Gerenciador de Tarefas).
    //  - Potência da CPU: contadores "Energy Meter" do Windows (RAPL do pacote da CPU), sem driver extra.
    //  - GPU NVIDIA: nvidia-smi, só enquanto a GPU estiver ligada, para não acordá-la à toa.
    public sealed class Telemetry : IDisposable {
        readonly object sync = new object();
        readonly Func<bool> gpuOn;
        readonly bool demo;
        readonly Thread thread;
        readonly ManualResetEvent stop = new ManualResetEvent(false);
        TelemetrySnapshot latest = new TelemetrySnapshot();
        PerformanceCounter cpuPerf, cpuPower;
        double baseMhz;
        bool cpuClockFailed, cpuPowerFailed, loggedCpu, loggedGpu;
        string nvidiaSmi;
        bool smiChecked, smiUsesInstant = true;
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
                CpuMhz = (int)(2400 + 1400 * Math.Abs(Math.Sin(t / 30))), CpuWatts = 25 + 40 * Math.Abs(Math.Sin(t / 30)),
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
            if (cpuPower != null) try {
                float raw = cpuPower.NextValue();
                s.CpuWatts = ToWatts(raw);
                if (!loggedCpu && s.CpuWatts > 0) { loggedCpu = true; Program.Log("Telemetria CPU: " + s.CpuMhz + " MHz (base " + baseMhz + "), " + s.CpuWatts.ToString("0.0", CultureInfo.InvariantCulture) + " W (Energy Meter '" + cpuPower.InstanceName + "', bruto " + raw.ToString(CultureInfo.InvariantCulture) + ")."); }
            } catch (Exception e) { if (!cpuPowerFailed) Program.Log("Potência da CPU indisponível: " + e.Message); cpuPowerFailed = true; cpuPower = null; }
            if (gpuOn()) {
                if (DateTime.Now >= nextGpu) { ReadGpu(s); nextGpu = DateTime.Now.AddSeconds(gpuFailures > 3 ? 60 : 4); }
                else { s.GpuMhz = previous.GpuMhz; s.GpuWatts = previous.GpuWatts; }
            } else nextGpu = DateTime.MinValue; // GPU desligada: não chama o nvidia-smi, que a acordaria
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

        string FindNvidiaSmi() {
            string[] candidates = {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "nvidia-smi.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"NVIDIA Corporation\NVSMI\nvidia-smi.exe")
            };
            foreach (string c in candidates) if (File.Exists(c)) return c;
            return null;
        }

        void ReadGpu(TelemetrySnapshot s) {
            if (!smiChecked) { smiChecked = true; nvidiaSmi = FindNvidiaSmi(); if (nvidiaSmi == null) Program.Log("Dados da GPU indisponíveis: nvidia-smi não encontrado."); }
            if (nvidiaSmi == null) return;
            string fields = smiUsesInstant ? "clocks.gr,power.draw.instant,power.draw" : "clocks.gr,power.draw";
            string output;
            int code = Run(nvidiaSmi, "--query-gpu=" + fields + " --format=csv,noheader,nounits", 3000, out output);
            if (code != 0 && smiUsesInstant) {
                // Drivers mais antigos não conhecem power.draw.instant.
                smiUsesInstant = false;
                code = Run(nvidiaSmi, "--query-gpu=clocks.gr,power.draw --format=csv,noheader,nounits", 3000, out output);
            }
            if (code != 0 || string.IsNullOrEmpty(output)) { gpuFailures++; if (gpuFailures == 1) Program.Log("Dados da GPU indisponíveis: nvidia-smi retornou " + code + " " + (output ?? "")); return; }
            string[] parts = output.Split('\n')[0].Split(',');
            int mhz; double w;
            if (int.TryParse(parts[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out mhz) && mhz > 0) s.GpuMhz = mhz;
            for (int i = 1; i < parts.Length; i++)
                if (double.TryParse(parts[i].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out w) && w > 0) { s.GpuWatts = w; break; }
            gpuFailures = 0;
            if (!loggedGpu) { loggedGpu = true; Program.Log("Telemetria GPU (nvidia-smi " + fields + "): " + output.Trim()); }
        }

        static int Run(string exe, string args, int timeoutMs, out string output) {
            output = null;
            try {
                using (var p = new Process { StartInfo = new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true } }) {
                    p.Start();
                    var read = p.StandardOutput.ReadToEndAsync();
                    if (!p.WaitForExit(timeoutMs)) { try { p.Kill(); } catch {} return -1; }
                    output = read.Result;
                    return p.ExitCode;
                }
            } catch (Exception e) { output = e.Message; return -2; }
        }

        public void Dispose() { stop.Set(); thread.Join(3000); try { if (cpuPerf != null) cpuPerf.Dispose(); if (cpuPower != null) cpuPower.Dispose(); } catch {} }
    }
}
