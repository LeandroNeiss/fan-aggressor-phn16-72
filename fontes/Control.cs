using System;
using System.Diagnostics;

namespace FanAggressor {
    public enum Mode { Monitor, Auto, Hybrid, Manual, Max, Curve }
    public sealed class Settings {
        public Mode Mode = Mode.Monitor;
        public int Cpu = 60, Gpu = 60, CpuOffset = 15, GpuOffset = 15, Engage = 70, Release = 65;
        public int[] Temperatures = new int[] { 40, 55, 65, 75, 85 };
        public int[] Points = new int[] { 30, 40, 55, 75, 100 };
        public Settings Copy() { var s = (Settings)MemberwiseClone(); s.Temperatures = (int[])Temperatures.Clone(); s.Points = (int[])Points.Clone(); return s; }
        public void Validate() {
            if (!Enum.IsDefined(typeof(Mode), Mode) || Cpu < 30 || Cpu > 100 || Gpu < 30 || Gpu > 100 || CpuOffset < 0 || CpuOffset > 50 || GpuOffset < 0 || GpuOffset > 50 || Release < 40 || Engage > 85 || Engage < Release + 3 || Points == null || Points.Length != 5) throw new ArgumentException("Configuração fora dos limites.");
            if (Temperatures == null || Temperatures.Length != 5) throw new ArgumentException("A curva precisa de cinco temperaturas.");
            for (int i = 0; i < Points.Length; i++) {
                if (Temperatures[i] < 25 || Temperatures[i] > 85 || (i > 0 && Temperatures[i] <= Temperatures[i-1]))
                    throw new ArgumentException("Escolha temperaturas em ordem crescente, sem repetir, entre 25 e 85 °C.");
                if (Points[i] < 30 || Points[i] > 100 || (i > 0 && Points[i] < Points[i-1]))
                    throw new ArgumentException("As velocidades devem ficar entre 30 e 100%, sem diminuir de um ponto para o próximo.");
            }
            if (Points[4] != 100) throw new ArgumentException("O último ponto deve atingir 100%.");
        }
    }
    public sealed class Target {
        public int Behavior, Cpu, Gpu;
        public string Text;
        public Target(int behavior, int cpu, int gpu, string text) { Behavior = behavior; Cpu = cpu; Gpu = gpu; Text = text; }
    }
    public sealed class Policy {
        bool engaged, emergency;
        int baseCpu, baseGpu;
        Mode last = Mode.Monitor;
        public static int Clamp(int x) { return Math.Min(100, Math.Max(30, x)); }
        public static int Curve(int temp, Settings settings) {
            int[] temperatures = settings.Temperatures;
            int[] speeds = settings.Points;
            if (temp <= temperatures[0]) return speeds[0];
            for (int i = 1; i < temperatures.Length; i++) {
                if (temp > temperatures[i]) continue;
                double fraction = (temp - temperatures[i - 1]) / (double)(temperatures[i] - temperatures[i - 1]);
                return (int)Math.Ceiling(speeds[i - 1] + (speeds[i] - speeds[i - 1]) * fraction);
            }
            return speeds[speeds.Length - 1];
        }
        public Target Decide(Settings s, Reading r) {
            s.Validate(); AcerHardware.Validate(r);
            if (s.Mode != last) { engaged = emergency = false; last = s.Mode; }
            if (s.Mode == Mode.Monitor) return new Target(0, 0, 0, "Somente monitoramento • nenhum ajuste aplicado");
            if (s.Mode == Mode.Auto) return new Target(1, 0, 0, "Automático • controle do firmware Acer");
            int hottest = Math.Max(r.CpuTemp, r.GpuTemp);
            if (hottest >= 90) emergency = true;
            else if (hottest <= 85) emergency = false;
            if (emergency) return new Target(2, 100, 100, "Proteção térmica • máximo até cair para 85 °C");
            if (s.Mode == Mode.Max) return new Target(2, 100, 100, "Máximo • CPU e GPU");
            if (s.Mode == Mode.Manual) return new Target(3, s.Cpu, s.Gpu, "Manual • CPU " + s.Cpu + "% / GPU " + s.Gpu + "%");
            // GPU desligada: sem temperatura própria, a ventoinha da GPU segue a temperatura da CPU
            // (os heatpipes são compartilhados, então ela continua ajudando a resfriar o processador).
            int c = Curve(r.CpuTemp, s), g = Curve(r.GpuOff ? r.CpuTemp : r.GpuTemp, s);
            if (s.Mode == Mode.Curve) return new Target(3, c, g, "Curva • CPU " + c + "% / GPU " + g + "%");
            if (!engaged && hottest >= s.Engage) {
                engaged = true;
                baseCpu = Clamp((int)Math.Ceiling(r.CpuRpm * 100.0 / 7500));
                baseGpu = Clamp((int)Math.Ceiling(r.GpuRpm * 100.0 / 7500));
            } else if (engaged && hottest <= s.Release) engaged = false;
            if (!engaged || (s.CpuOffset == 0 && s.GpuOffset == 0)) return new Target(1, 0, 0, "Híbrido • aguardando " + s.Engage + " °C em automático");
            c = Clamp(Math.Max(baseCpu, c) + s.CpuOffset); g = Clamp(Math.Max(baseGpu, g) + s.GpuOffset);
            return new Target(3, c, g, "Híbrido ativo • CPU " + c + "% / GPU " + g + "%");
        }
    }
    public sealed class FanModeConflict : Exception {
        public FanModeConflict() : base("Mudanças repetidas no modo das ventoinhas. Aguardando a Acer estabilizar para retomar.") {}
    }
    public sealed class Controller {
        readonly IHardware hardware;
        Policy policy = new Policy();
        public bool Owned { get; private set; }
        public Action BeforeWrite = delegate {};
        public Action Released = delegate {};
        Target previous;
        readonly Stopwatch conflictWindow = new Stopwatch();
        public Controller(IHardware hardware) { this.hardware = hardware; }
        public string Step(Settings s, Reading r) {
            var target = policy.Decide(s, r);
            if (target.Behavior == 0) { Restore(); return target.Text; }
            bool changed = previous == null || previous.Behavior != target.Behavior || previous.Cpu != target.Cpu || previous.Gpu != target.Gpu;
            bool mismatch = r.CpuMode != target.Behavior || r.GpuMode != target.Behavior;
            if (Owned && previous != null && (r.CpuMode != previous.Behavior || r.GpuMode != previous.Behavior)) {
                if (r.CpuMode == 1 && r.GpuMode == 1) { Owned = false; Released(); }
                if (target.Behavior != 1) {
                    if (conflictWindow.IsRunning && conflictWindow.ElapsedMilliseconds < 15000) throw new FanModeConflict();
                    conflictWindow.Restart();
                }
            }
            if (changed || mismatch) {
                BeforeWrite(); Owned = true;
                try {
                    if (target.Behavior == 1) { hardware.Auto(); Owned = false; Released(); }
                    else if (target.Behavior == 2) hardware.Max();
                    else hardware.Manual(target.Cpu, target.Gpu);
                    previous = target;
                } catch { try { Restore(); } catch {} throw; }
            }
            return target.Text;
        }
        public void Restore() {
            previous = null; policy = new Policy();
            if (Owned) { hardware.Auto(); Owned = false; Released(); }
            conflictWindow.Reset();
        }
        public void ConfirmAutomatic() { Owned = false; Released(); Restore(); }
        // Chamado depois que o próprio Fan Aggressor troca o perfil de energia: o firmware pode mexer
        // no modo das ventoinhas (ex.: Turbo), e isso não deve contar como conflito com o PredatorSense.
        // Na próxima leitura o controle escolhido é reaplicado.
        public void ExternalChangeExpected() { previous = null; conflictWindow.Reset(); }
    }
}
