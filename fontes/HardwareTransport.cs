using System;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace FanAggressor {
    // All WMI work happens in a disposable child process. A synchronous COM call
    // can ignore its requested timeout, so the caller enforces a real deadline.
    public sealed class HardwareTransport : IHardware, IKeyboardLights {
        readonly bool simulated;
        readonly int timeoutMs;
        readonly object sync = new object();
        Process worker;
        BlockingCollection<string> replies;
        bool disposed, injectReadHang;

        public HardwareTransport(bool simulated = false, int timeoutMs = 4500) {
            if (timeoutMs <= 0) throw new ArgumentOutOfRangeException("timeoutMs");
            this.simulated = simulated;
            this.timeoutMs = timeoutMs;
        }

        public void InjectReadHang() {
            if (!simulated) throw new InvalidOperationException("Disponível apenas em simulação.");
            lock (sync) injectReadHang = true;
        }

        public Reading Read() {
            lock (sync) {
                string operation = injectReadHang ? "hang" : "read";
                injectReadHang = false;
                string[] values = Request(operation, "ler os sensores").Split(' ');
                try {
                    if (values.Length != 6) throw new FormatException("Resposta incompleta.");
                    var reading = new Reading {
                        CpuTemp = Number(values[0]), GpuTemp = Number(values[1]),
                        CpuRpm = Number(values[2]), GpuRpm = Number(values[3]),
                        CpuMode = Number(values[4]), GpuMode = Number(values[5])
                    };
                    AcerHardware.Validate(reading);
                    return reading;
                } catch { StopWorker(); throw; }
            }
        }

        public ProfileInfo GetProfile() {
            lock (sync) {
                string[] values = Request("profile", "ler o perfil de energia").Split(' ');
                if (values.Length != 2) { StopWorker(); throw new FormatException("Resposta incompleta do perfil de energia."); }
                return new ProfileInfo { Current = Number(values[0]), SupportedMask = Number(values[1]) };
            }
        }
        public void SetProfile(int value) {
            Profiles.SetPacket(value);
            lock (sync) Request("profile-set " + value.ToString(CultureInfo.InvariantCulture), "trocar o perfil de energia");
        }
        public void Auto() { lock (sync) Request("auto", "voltar ao automático"); }
        public void Max() { lock (sync) Request("max", "ativar a ventilação máxima"); }
        public void Manual(int cpu, int gpu) {
            AcerHardware.SpeedPacket(1, cpu);
            AcerHardware.SpeedPacket(4, gpu);
            lock (sync) Request(string.Format(CultureInfo.InvariantCulture, "manual {0} {1}", cpu, gpu), "ajustar as ventoinhas");
        }

        // Iluminação do teclado: mesmo processo de WMI, mesma trava e mesmo prazo.
        public KbState KbGet() {
            lock (sync) {
                string reply = Request("kb-get", "ler a iluminação do teclado");
                try { return Lighting.Parse(Lighting.FromHex(reply)); } catch (FormatException) { StopWorker(); throw new FormatException("Resposta inválida da iluminação do teclado."); }
            }
        }
        public Color KbZoneGet(int zone) {
            if (!Lighting.ValidZone(zone)) throw new ArgumentOutOfRangeException("zone");
            lock (sync) {
                string[] v = Request("kb-zone-get " + zone.ToString(CultureInfo.InvariantCulture), "ler a cor da zona " + zone).Split(' ');
                if (v.Length != 3) { StopWorker(); throw new FormatException("Resposta incompleta da zona " + zone + "."); }
                return Color.FromArgb(Number(v[0]), Number(v[1]), Number(v[2]));
            }
        }
        public void KbSet(KbState s) {
            Lighting.SetPacket(s);   // valida antes de mandar ao processo de WMI
            lock (sync) Request(string.Format(CultureInfo.InvariantCulture, "kb-set {0} {1} {2} {3} {4} {5} {6}", s.Effect, s.Speed, s.Brightness, s.Direction, s.R, s.G, s.B), "enviar o efeito ao teclado");
        }
        public void KbZoneSet(int zone, Color c) {
            Lighting.ZonePacket(zone, c);
            lock (sync) Request(string.Format(CultureInfo.InvariantCulture, "kb-zone-set {0} {1} {2} {3}", zone, c.R, c.G, c.B), "enviar a cor da zona " + zone);
        }

        string Request(string command, string description) {
            if (disposed) throw new ObjectDisposedException("HardwareTransport");
            var elapsed = Stopwatch.StartNew();
            try {
                EnsureWorker();
                worker.StandardInput.WriteLine(command);
                worker.StandardInput.Flush();
                string reply;
                int remaining = Math.Max(0, timeoutMs - (int)elapsed.ElapsedMilliseconds);
                if (!replies.TryTake(out reply, remaining))
                    throw new TimeoutException("O firmware Acer não respondeu a tempo ao " + description + ".");
                if (reply == "OK") return "";
                if (reply.StartsWith("OK ", StringComparison.Ordinal)) return reply.Substring(3);
                if (reply.StartsWith("ERR ", StringComparison.Ordinal))
                    throw new InvalidOperationException(Encoding.UTF8.GetString(Convert.FromBase64String(reply.Substring(4))));
                throw new IOException("A comunicação com o firmware Acer foi interrompida ao " + description + ".");
            } catch {
                StopWorker();
                throw;
            }
        }

        void EnsureWorker() {
            if (worker != null && replies != null && !worker.HasExited) return;
            StopWorker();
            var buffer = new BlockingCollection<string>();
            var start = new ProcessStartInfo(Application.ExecutablePath, simulated ? "--wmi-worker-demo" : "--wmi-worker") {
                UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
                RedirectStandardInput = true, RedirectStandardOutput = true
            };
            worker = new Process { StartInfo = start };
            worker.OutputDataReceived += delegate(object sender, DataReceivedEventArgs e) { buffer.Add(e.Data ?? ""); };
            replies = buffer;
            if (!worker.Start()) throw new IOException("Não foi possível iniciar a comunicação com o firmware Acer.");
            worker.BeginOutputReadLine();
        }

        void StopWorker() {
            if (worker == null) return;
            replies = null;
            try {
                if (!worker.HasExited) {
                    try { worker.Kill(); }
                    catch (Win32Exception) { if (!worker.HasExited) throw; }
                    if (!worker.WaitForExit(500)) throw new TimeoutException("O processo anterior de comunicação ainda não encerrou.");
                }
            }
            catch (InvalidOperationException) { }
            worker.Dispose();
            worker = null;
        }

        public void Dispose() {
            lock (sync) { disposed = true; StopWorker(); }
        }

        static int Number(string value) { return int.Parse(value, CultureInfo.InvariantCulture); }
        static IKeyboardLights Keyboard(IHardware h) {
            var k = h as IKeyboardLights;
            if (k == null) throw new InvalidOperationException("Iluminação do teclado indisponível.");
            return k;
        }

        public static void Run(bool simulated) {
            using (var input = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8))
            using (var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true })
            using (var commands = new BlockingCollection<string>()) {
                // EOF means the owner exited. Keep watching the pipe even while WMI
                // is blocked so the abandoned worker cannot continue issuing writes.
                var readPipe = new Thread(delegate() {
                    try {
                        string line;
                        while ((line = input.ReadLine()) != null) commands.Add(line);
                    } catch (IOException) { }
                    finally { Environment.Exit(0); }
                }) { IsBackground = true, Name = "Fan Aggressor hardware pipe" };
                readPipe.Start();

                IHardware hardware = null;
                try {
                    while (true) {
                        string[] args = commands.Take().Split(' ');
                        try {
                            if (hardware == null) hardware = simulated ? (IHardware)new DemoHardware() : new AcerHardware(false);
                            output.WriteLine(Execute(hardware, args, simulated));
                        } catch (Exception e) {
                            output.WriteLine("ERR " + Convert.ToBase64String(Encoding.UTF8.GetBytes(e.Message)));
                            return;
                        }
                    }
                } finally { if (hardware != null) hardware.Dispose(); }
            }
        }

        static string Execute(IHardware hardware, string[] args, bool simulated) {
            switch (args[0]) {
                case "read":
                    var r = hardware.Read();
                    return string.Format(CultureInfo.InvariantCulture, "OK {0} {1} {2} {3} {4} {5}", r.CpuTemp, r.GpuTemp, r.CpuRpm, r.GpuRpm, r.CpuMode, r.GpuMode);
                case "profile":
                    var p = hardware.GetProfile();
                    return string.Format(CultureInfo.InvariantCulture, "OK {0} {1}", p.Current, p.SupportedMask);
                case "profile-set": hardware.SetProfile(Number(args[1])); return "OK";
                case "auto": hardware.Auto(); return "OK";
                case "max": hardware.Max(); return "OK";
                case "manual": hardware.Manual(Number(args[1]), Number(args[2])); return "OK";
                case "kb-get": return "OK " + Lighting.Hex(Keyboard(hardware).KbGet().Raw);
                case "kb-zone-get":
                    var z = Keyboard(hardware).KbZoneGet(Number(args[1]));
                    return string.Format(CultureInfo.InvariantCulture, "OK {0} {1} {2}", z.R, z.G, z.B);
                case "kb-set":
                    Keyboard(hardware).KbSet(new KbState { Effect = Number(args[1]), Speed = Number(args[2]), Brightness = Number(args[3]), Direction = Number(args[4]), R = Number(args[5]), G = Number(args[6]), B = Number(args[7]) });
                    return "OK";
                case "kb-zone-set":
                    Keyboard(hardware).KbZoneSet(Number(args[1]), Color.FromArgb(Number(args[2]), Number(args[3]), Number(args[4])));
                    return "OK";
                case "hang":
                    if (simulated) Thread.Sleep(Timeout.Infinite);
                    break;
            }
            throw new InvalidOperationException("Comando do firmware não reconhecido.");
        }
    }
}
