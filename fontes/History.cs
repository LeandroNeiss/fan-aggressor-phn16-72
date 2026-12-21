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
    }

    // Guarda as leituras em memória (últimos 7 dias) e em CSV diário, para comparar
    // as temperaturas antes e depois de mudar a curva ou o modo de controle.
    public sealed class History : IDisposable {
        public static readonly TimeSpan Keep = TimeSpan.FromDays(7);
        const int KeepFilesDays = 30;
        const string Header = "hora;cpu_c;gpu_c;cpu_rpm;gpu_rpm;modo";
        readonly object sync = new object();
        readonly List<Sample> samples = new List<Sample>();
        readonly string folder;
        StreamWriter writer;
        DateTime writerDay, lastFlush;
        public bool Loaded { get; private set; }

        public History(string folder) { this.folder = folder; }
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

        public void Add(Reading r, Mode mode) {
            var s = new Sample {
                Time = DateTime.Now,
                Cpu = (short)r.CpuTemp, Gpu = (short)r.GpuTemp,
                CpuRpm = (short)Math.Min(short.MaxValue, r.CpuRpm), GpuRpm = (short)Math.Min(short.MaxValue, r.GpuRpm),
                Mode = (byte)mode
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
                    bool isNew = !File.Exists(path) || new FileInfo(path).Length == 0;
                    var fs = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                    writer = new StreamWriter(fs, new UTF8Encoding(true));
                    writerDay = s.Time.Date;
                    if (isNew) writer.WriteLine(Header);
                    lastFlush = DateTime.Now;
                }
                writer.WriteLine(Format(s));
                if ((DateTime.Now - lastFlush).TotalSeconds >= 30) { writer.Flush(); lastFlush = DateTime.Now; }
            } catch (Exception e) {
                Program.Log("Histórico: " + e.Message);
                try { if (writer != null) writer.Dispose(); } catch {}
                writer = null;
            }
        }

        // Copia das amostras a partir de 'from' (busca binária; a lista está em ordem de tempo).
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
            return s.Time.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + ";" + s.Cpu + ";" + (s.Gpu > 0 ? s.Gpu.ToString(CultureInfo.InvariantCulture) : "") + ";" + s.CpuRpm + ";" + s.GpuRpm + ";" + ModeName(s.Mode);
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
            s = new Sample { Time = t, Cpu = cpu, Gpu = gpu, CpuRpm = cpuRpm, GpuRpm = gpuRpm, Mode = (byte)mode };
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
        public double CpuSum, GpuSum, CpuRpmSum, GpuRpmSum;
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
