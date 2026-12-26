using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace FanAggressor {
    public struct Sample {
        public DateTime Time;
        public short Cpu, Gpu, CpuRpm, GpuRpm;   // Gpu == 0: GPU dedicada desligada
        public byte Mode;                        // modo do Fan Aggressor (enum Mode)
        public short CpuMhz, GpuMhz;             // -1: sem leitura
        public short CpuW10, GpuW10;             // potência em décimos de watt; -1: sem leitura
        public short CpuPct, GpuPct;             // uso em %; -1: sem leitura
        public short RamPct;                     // memória RAM em uso, %; -1: sem leitura
        public short RamGb10, VirtGb10, VirtLimGb10; // RAM usada, memória virtual comprometida e limite, em décimos de GB; -1: sem leitura
        public double RamGb { get { return RamGb10 < 0 ? -1 : RamGb10 / 10.0; } }
        public double VirtGb { get { return VirtGb10 < 0 ? -1 : VirtGb10 / 10.0; } }
        public double VirtLimGb { get { return VirtLimGb10 < 0 ? -1 : VirtLimGb10 / 10.0; } }
        public double CpuWatts { get { return CpuW10 < 0 ? -1 : CpuW10 / 10.0; } }
        public double GpuWatts { get { return GpuW10 < 0 ? -1 : GpuW10 / 10.0; } }
    }

    // Guarda as leituras em memória (últimos 7 dias) e em CSV diário, para comparar
    // as temperaturas antes e depois de mudar a curva ou o modo de controle.
    public sealed class History : IDisposable {
        public static readonly TimeSpan Keep = TimeSpan.FromDays(7);
        const int KeepFilesDays = 30;
        const string OldHeader = "hora;cpu_c;gpu_c;cpu_rpm;gpu_rpm;modo";
        const string Header14 = "hora;cpu_c;gpu_c;cpu_rpm;gpu_rpm;modo;cpu_mhz;gpu_mhz;cpu_w;gpu_w";
        const string Header16 = "hora;cpu_c;gpu_c;cpu_rpm;gpu_rpm;modo;cpu_mhz;gpu_mhz;cpu_w;gpu_w;cpu_uso;gpu_uso";
        const string Header17 = "hora;cpu_c;gpu_c;cpu_rpm;gpu_rpm;modo;cpu_mhz;gpu_mhz;cpu_w;gpu_w;cpu_uso;gpu_uso;ram_uso";
        const string Header = "hora;cpu_c;gpu_c;cpu_rpm;gpu_rpm;modo;cpu_mhz;gpu_mhz;cpu_w;gpu_w;cpu_uso;gpu_uso;ram_uso;ram_gb;virtual_gb;virtual_limite_gb";
        readonly object sync = new object();
        readonly List<Sample> samples = new List<Sample>();
        readonly string folder;
        StreamWriter writer;
        DateTime writerDay, lastFlush;
        public bool Loaded { get; private set; }

        public History(string folder) { this.folder = folder; }
        public bool Persistent { get { return folder != null; } }
        // Intervalo para gravar no disco, em segundos. 0: cada leitura é gravada e confirmada na hora.
        public volatile int FlushSeconds;
        public string Folder { get { return folder; } }

        public static string ModeName(int mode) {
            switch (mode) {
                case 0: return "Somente monitorar";
                case 1: return "Automático Acer";
                case 2: return "Híbrido";
                case 3: return "Manual";
                case 4: return "Máximo";
                case 5: return "Curva";
                default: return "?";
            }
        }

        // Carrega os CSVs dos últimos dias em segundo plano para não atrasar a abertura.
        public void LoadAsync(Action done) {
            if (folder == null) { Loaded = true; if (done != null) done(); return; }
            var t = new Thread(delegate() {
                var loaded = new List<Sample>();
                try {
                    Cleanup();
                    DateTime from = DateTime.Now - Keep;
                    for (DateTime day = from.Date; day <= DateTime.Today; day = day.AddDays(1)) {
                        string path = FileFor(day);
                        if (!File.Exists(path)) continue;
                        using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                        using (var reader = new StreamReader(fs, Encoding.UTF8)) {
                            string line;
                            while ((line = reader.ReadLine()) != null) {
                                Sample s;
                                if (TryParse(line, out s) && s.Time >= from) loaded.Add(s);
                            }
                        }
                    }
                } catch (Exception e) { Program.Log("Histórico: " + e.Message); }
                lock (sync) {
                    loaded.Sort((a, b) => a.Time.CompareTo(b.Time));
                    // Leituras feitas durante o carregamento ficam depois das antigas.
                    loaded.AddRange(samples);
                    samples.Clear(); samples.AddRange(loaded);
                    Loaded = true;
                }
                if (done != null) done();
            }) { IsBackground = true, Name = "Fan Aggressor history" };
            t.Start();
        }

        static short Clip(double v) { return v < 0 ? (short)-1 : (short)Math.Min(short.MaxValue, Math.Round(v)); }
        public void Add(Reading r, Mode mode, TelemetrySnapshot t) {
            if (t == null) t = new TelemetrySnapshot();
            var s = new Sample {
                Time = DateTime.Now,
                Cpu = (short)r.CpuTemp, Gpu = (short)r.GpuTemp,
                CpuRpm = (short)Math.Min(short.MaxValue, r.CpuRpm), GpuRpm = (short)Math.Min(short.MaxValue, r.GpuRpm),
                Mode = (byte)mode,
                CpuMhz = Clip(t.CpuMhz), GpuMhz = r.GpuOff ? (short)-1 : Clip(t.GpuMhz),
                CpuW10 = t.CpuWatts < 0 ? (short)-1 : Clip(t.CpuWatts * 10), GpuW10 = r.GpuOff || t.GpuWatts < 0 ? (short)-1 : Clip(t.GpuWatts * 10),
                CpuPct = Clip(t.CpuPct), GpuPct = r.GpuOff ? (short)-1 : Clip(t.GpuPct), RamPct = Clip(t.RamPct),
                RamGb10 = t.RamUsedGb < 0 ? (short)-1 : Clip(t.RamUsedGb * 10), VirtGb10 = t.VirtUsedGb < 0 ? (short)-1 : Clip(t.VirtUsedGb * 10), VirtLimGb10 = t.VirtTotalGb < 0 ? (short)-1 : Clip(t.VirtTotalGb * 10)
            };
            lock (sync) {
                samples.Add(s);
                DateTime limit = s.Time - Keep;
                if (samples.Count > 1000 && samples[0].Time < limit) {
                    int cut = Find(limit);
                    samples.RemoveRange(0, cut);
                }
                Write(s);
            }
        }

        void Write(Sample s) {
            if (folder == null) return;
            try {
                if (writer == null || writerDay != s.Time.Date) {
                    if (writer != null) writer.Dispose();
                    Directory.CreateDirectory(folder);
                    string path = FileFor(s.Time.Date);
                    UpgradeHeader(path);
                    bool isNew = !File.Exists(path) || new FileInfo(path).Length == 0;
                    var fs = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                    writer = new StreamWriter(fs, new UTF8Encoding(true));
                    writerDay = s.Time.Date;
                    if (isNew) writer.WriteLine(Header);
                    lastFlush = DateTime.Now;
                }
                writer.WriteLine(Format(s));
                // Grava e confirma no disco (sem ficar no cache do Windows), para o registro chegar
                // até os últimos segundos se o Windows travar ou reiniciar sozinho.
                if (FlushSeconds <= 0 || (DateTime.Now - lastFlush).TotalSeconds >= FlushSeconds) {
                    writer.Flush();
                    var fs2 = writer.BaseStream as FileStream;
                    if (fs2 != null) fs2.Flush(true);
                    lastFlush = DateTime.Now;
                }
            } catch (Exception e) {
                Program.Log("Histórico: " + e.Message);
                try { if (writer != null) writer.Dispose(); } catch {}
                writer = null;
            }
        }

        // Arquivo do dia criado por versão anterior: troca só o cabeçalho, para o Excel nomear as colunas novas.
        static void UpgradeHeader(string path) {
            try {
                if (!File.Exists(path)) return;
                string[] lines = File.ReadAllLines(path, Encoding.UTF8);
                string first = lines.Length == 0 ? null : lines[0].TrimStart('\uFEFF');
                if (first != OldHeader && first != Header14 && first != Header16 && first != Header17) return;
                lines[0] = Header;
                File.WriteAllLines(path, lines, new UTF8Encoding(true));
            } catch (Exception e) { Program.Log("Histórico: " + e.Message); }
        }

        // Cópia das amostras a partir de 'from' (busca binária; a lista está em ordem de tempo).
        public Sample[] Since(DateTime from) {
            lock (sync) {
                int i = Find(from);
                var result = new Sample[samples.Count - i];
                samples.CopyTo(i, result, 0, result.Length);
                return result;
            }
        }

        int Find(DateTime t) {
            int lo = 0, hi = samples.Count;
            while (lo < hi) { int mid = (lo + hi) / 2; if (samples[mid].Time < t) lo = mid + 1; else hi = mid; }
            return lo;
        }

        string FileFor(DateTime day) { return Path.Combine(folder, "temperaturas-" + day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".csv"); }

        void Cleanup() {
            if (!Directory.Exists(folder)) return;
            DateTime limit = DateTime.Today.AddDays(-KeepFilesDays);
            foreach (string path in Directory.GetFiles(folder, "temperaturas-*.csv")) {
                DateTime day;
                string name = Path.GetFileNameWithoutExtension(path).Substring("temperaturas-".Length);
                if (DateTime.TryParseExact(name, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day) && day < limit)
                    try { File.Delete(path); } catch {}
            }
        }

        // Formato pensado para abrir direto no Excel em português (separador ';').
        // GPU desligada fica com a temperatura em branco.
        public static string Format(Sample s) {
            // Potência com vírgula decimal, para o Excel em português reconhecer como número.
            var pt = CultureInfo.GetCultureInfo("pt-BR");
            return s.Time.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + ";" + s.Cpu + ";" + (s.Gpu > 0 ? s.Gpu.ToString(CultureInfo.InvariantCulture) : "") + ";" + s.CpuRpm + ";" + s.GpuRpm + ";" + ModeName(s.Mode)
                + ";" + (s.CpuMhz >= 0 ? s.CpuMhz.ToString(CultureInfo.InvariantCulture) : "") + ";" + (s.GpuMhz >= 0 ? s.GpuMhz.ToString(CultureInfo.InvariantCulture) : "")
                + ";" + (s.CpuW10 >= 0 ? s.CpuWatts.ToString("0.0", pt) : "") + ";" + (s.GpuW10 >= 0 ? s.GpuWatts.ToString("0.0", pt) : "")
                + ";" + (s.CpuPct >= 0 ? s.CpuPct.ToString(CultureInfo.InvariantCulture) : "") + ";" + (s.GpuPct >= 0 ? s.GpuPct.ToString(CultureInfo.InvariantCulture) : "")
                + ";" + (s.RamPct >= 0 ? s.RamPct.ToString(CultureInfo.InvariantCulture) : "")
                + ";" + (s.RamGb10 >= 0 ? s.RamGb.ToString("0.0", pt) : "") + ";" + (s.VirtGb10 >= 0 ? s.VirtGb.ToString("0.0", pt) : "") + ";" + (s.VirtLimGb10 >= 0 ? s.VirtLimGb.ToString("0.0", pt) : "");
        }

        public static bool TryParse(string line, out Sample s) {
            s = new Sample();
            string[] f = line.Split(';');
            if (f.Length < 6) return false;
            DateTime t; short cpu, gpu = 0, cpuRpm, gpuRpm;
            if (!DateTime.TryParseExact(f[0], "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out t)) return false;
            if (!short.TryParse(f[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out cpu)) return false;
            if (f[2].Length > 0 && !short.TryParse(f[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out gpu)) return false;
            if (!short.TryParse(f[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out cpuRpm)) return false;
            if (!short.TryParse(f[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out gpuRpm)) return false;
            int mode = -1;
            for (int m = 0; m <= 5; m++) if (ModeName(m) == f[5]) { mode = m; break; }
            if (mode < 0) return false;
            s = new Sample { Time = t, Cpu = cpu, Gpu = gpu, CpuRpm = cpuRpm, GpuRpm = gpuRpm, Mode = (byte)mode, CpuMhz = -1, GpuMhz = -1, CpuW10 = -1, GpuW10 = -1, CpuPct = -1, GpuPct = -1, RamPct = -1, RamGb10 = -1, VirtGb10 = -1, VirtLimGb10 = -1 };
            if (f.Length >= 10) {   // colunas novas (clock e potência); arquivos antigos têm só 6
                var pt = CultureInfo.GetCultureInfo("pt-BR");
                short v; double w;
                if (short.TryParse(f[6], NumberStyles.Integer, CultureInfo.InvariantCulture, out v)) s.CpuMhz = v;
                if (short.TryParse(f[7], NumberStyles.Integer, CultureInfo.InvariantCulture, out v)) s.GpuMhz = v;
                if (double.TryParse(f[8], NumberStyles.Float, pt, out w)) s.CpuW10 = (short)Math.Round(w * 10);
                if (double.TryParse(f[9], NumberStyles.Float, pt, out w)) s.GpuW10 = (short)Math.Round(w * 10);
            }
            if (f.Length >= 12) {   // uso da CPU e da GPU (versão 1.4.2 em diante)
                short v;
                if (short.TryParse(f[10], NumberStyles.Integer, CultureInfo.InvariantCulture, out v)) s.CpuPct = v;
                if (short.TryParse(f[11], NumberStyles.Integer, CultureInfo.InvariantCulture, out v)) s.GpuPct = v;
            }
            if (f.Length >= 13) {   // memória RAM (versão 1.4.3 em diante)
                short v;
                if (short.TryParse(f[12], NumberStyles.Integer, CultureInfo.InvariantCulture, out v)) s.RamPct = v;
            }
            if (f.Length >= 16) {   // RAM e memória virtual em GB (versão 1.4.3 em diante)
                var pt = CultureInfo.GetCultureInfo("pt-BR");
                double g;
                if (double.TryParse(f[13], NumberStyles.Float, pt, out g)) s.RamGb10 = (short)Math.Round(g * 10);
                if (double.TryParse(f[14], NumberStyles.Float, pt, out g)) s.VirtGb10 = (short)Math.Round(g * 10);
                if (double.TryParse(f[15], NumberStyles.Float, pt, out g)) s.VirtLimGb10 = (short)Math.Round(g * 10);
            }
            return true;
        }

        public void Flush() { lock (sync) { try { if (writer != null) writer.Flush(); } catch {} } }

        public void Dispose() {
            lock (sync) { try { if (writer != null) writer.Dispose(); } catch {} writer = null; }
        }
    }

    // Médias por modo de controle dentro do período exibido.
    public sealed class ModeStats {
        public int Mode, Count, CpuMax, GpuMax, GpuCount;
        public double CpuSum, GpuSum, CpuRpmSum, GpuRpmSum, CpuWSum, GpuWSum;
        public int CpuWCount, GpuWCount;
        public double CpuWAvg { get { return CpuWCount == 0 ? -1 : CpuWSum / CpuWCount; } }
        public double GpuWAvg { get { return GpuWCount == 0 ? -1 : GpuWSum / GpuWCount; } }
        public TimeSpan Duration;
        public double CpuAvg { get { return Count == 0 ? 0 : CpuSum / Count; } }
        public double GpuAvg { get { return GpuCount == 0 ? 0 : GpuSum / GpuCount; } }
        public double CpuRpmAvg { get { return Count == 0 ? 0 : CpuRpmSum / Count; } }
        public double GpuRpmAvg { get { return Count == 0 ? 0 : GpuRpmSum / Count; } }

        public static List<ModeStats> Compute(Sample[] data) {
            var byMode = new Dictionary<int, ModeStats>();
            for (int i = 0; i < data.Length; i++) {
                var s = data[i];
                ModeStats m;
                if (!byMode.TryGetValue(s.Mode, out m)) { m = new ModeStats { Mode = s.Mode }; byMode[s.Mode] = m; }
                m.Count++; m.CpuSum += s.Cpu; m.CpuRpmSum += s.CpuRpm; m.GpuRpmSum += s.GpuRpm;
                if (s.Cpu > m.CpuMax) m.CpuMax = s.Cpu;
                if (s.Gpu > 0) { m.GpuCount++; m.GpuSum += s.Gpu; if (s.Gpu > m.GpuMax) m.GpuMax = s.Gpu; }
                if (s.CpuW10 >= 0) { m.CpuWCount++; m.CpuWSum += s.CpuWatts; }
                if (s.GpuW10 >= 0) { m.GpuWCount++; m.GpuWSum += s.GpuWatts; }
                if (i + 1 < data.Length) {
                    var gap = data[i + 1].Time - s.Time;
                    if (gap.TotalSeconds <= 10) m.Duration += gap;
                }
            }
            var list = new List<ModeStats>(byMode.Values);
            list.Sort((a, b) => b.Duration.CompareTo(a.Duration));
            return list;
        }
    }
}
