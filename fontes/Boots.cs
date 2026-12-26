using System;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;

namespace FanAggressor {
    // Inícios do Windows, para marcar no gráfico onde o PC reiniciou.
    // - O início atual vem de GetTickCount64 (tempo desde que o Windows ligou).
    // - Os anteriores vêm do log do Sistema (evento 12 do Kernel-General = "o sistema operacional iniciou").
    // - Se houver Kernel-Power 41 ou EventLog 6008 logo depois de um início, ele é marcado como queda
    //   (o desligamento anterior não foi limpo).
    // Os inícios vistos pelo programa ficam também em inicios-windows.txt, caso o log do Sistema seja limpo.
    public struct BootMark {
        public DateTime Time;
        public bool Unexpected;
    }

    public static class Boots {
        [DllImport("kernel32.dll")] static extern ulong GetTickCount64();

        public static DateTime CurrentBoot() { return DateTime.Now - TimeSpan.FromMilliseconds(GetTickCount64()); }

        static string FilePath { get { return Path.Combine(Program.DataDir, "inicios-windows.txt"); } }

        public static BootMark[] Load(int days, bool persist) {
            var marks = new List<BootMark>();
            var crashes = new List<DateTime>();
            DateTime since = DateTime.Now.AddDays(-days);
            try { ReadEvents(days, marks, crashes); }
            catch (Exception ex) { Program.Log("Log do Sistema indisponível para os inícios do Windows: " + ex.Message); }

            // Arquivo próprio + início atual
            var saved = new List<BootMark>();
            try {
                if (File.Exists(FilePath)) foreach (string line in File.ReadAllLines(FilePath)) {
                    string[] f = line.Split(';');
                    DateTime t;
                    if (f.Length >= 1 && DateTime.TryParseExact(f[0], "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out t))
                        saved.Add(new BootMark { Time = t, Unexpected = f.Length > 1 && f[1] == "queda" });
                }
            } catch { }
            foreach (var b in saved) if (b.Time >= since) Add(marks, b.Time, b.Unexpected);
            DateTime current = DateTime.MinValue;
            try { current = CurrentBoot(); Add(marks, current, false); } catch { persist = false; }

            for (int i = 0; i < marks.Count; i++) {
                var m = marks[i];
                foreach (var c in crashes) if (c >= m.Time.AddMinutes(-2) && c <= m.Time.AddMinutes(15)) { m.Unexpected = true; break; }
                marks[i] = m;
            }
            marks.Sort((a, b) => a.Time.CompareTo(b.Time));

            if (persist) try {
                bool known = false;
                foreach (var b in saved) if (Math.Abs((b.Time - current).TotalMinutes) < 3) known = true;
                if (!known) {
                    bool crash = false;
                    foreach (var m in marks) if (Math.Abs((m.Time - current).TotalMinutes) < 3) crash = m.Unexpected;
                    Directory.CreateDirectory(Program.DataDir);
                    File.AppendAllText(FilePath, current.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + ";" + (crash ? "queda" : "normal") + Environment.NewLine);
                }
            } catch (Exception ex) { Program.Log("inicios-windows.txt: " + ex.Message); }
            return marks.ToArray();
        }

        // Separado (e sem inline) para que a falta do leitor de eventos, fora do Windows, vire só um erro tratado.
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static void ReadEvents(int days, List<BootMark> marks, List<DateTime> crashes) {
            long ms = (long)TimeSpan.FromDays(days).TotalMilliseconds;
            string xpath = "*[System[(EventID=12 or EventID=41 or EventID=6008) and TimeCreated[timediff(@SystemTime) <= " + ms.ToString(CultureInfo.InvariantCulture) + "]]]";
            using (var reader = new EventLogReader(new EventLogQuery("System", PathType.LogName, xpath))) {
                EventRecord e;
                while ((e = reader.ReadEvent()) != null) using (e) {
                    if (!e.TimeCreated.HasValue) continue;
                    DateTime t = e.TimeCreated.Value;
                    string provider = e.ProviderName ?? "";
                    if (e.Id == 12 && provider.IndexOf("Kernel-General", StringComparison.OrdinalIgnoreCase) >= 0) Add(marks, t, false);
                    else if ((e.Id == 41 && provider.IndexOf("Kernel-Power", StringComparison.OrdinalIgnoreCase) >= 0) || (e.Id == 6008 && provider.IndexOf("EventLog", StringComparison.OrdinalIgnoreCase) >= 0)) crashes.Add(t);
                }
            }
        }

        // Junta marcas a menos de 3 minutos uma da outra (o mesmo início visto por fontes diferentes).
        static void Add(List<BootMark> list, DateTime t, bool unexpected) {
            for (int i = 0; i < list.Count; i++)
                if (Math.Abs((list[i].Time - t).TotalMinutes) < 3) {
                    var m = list[i]; m.Unexpected |= unexpected;
                    if (t < m.Time) m.Time = t;
                    list[i] = m; return;
                }
            list.Add(new BootMark { Time = t, Unexpected = unexpected });
        }

        // Só consulta o estado do driver inpoutx64 (nada é alterado).
        public static bool InpoutRunning() {
            try {
                using (var search = new ManagementObjectSearcher("SELECT State FROM Win32_SystemDriver WHERE Name='inpoutx64'"))
                using (var results = search.Get())
                    foreach (ManagementObject d in results) using (d)
                        if (string.Equals(Convert.ToString(d["State"]), "Running", StringComparison.OrdinalIgnoreCase)) return true;
            } catch { }
            return false;
        }
    }
}
