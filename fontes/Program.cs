using System;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;

namespace FanAggressor {
    static class Program {
        public static string DataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FanAggressorWindows");
        static readonly object logLock = new object();
        // Cada linha do log é confirmada no disco (Flush(true)), para não se perder numa queda brusca.
        public static void Log(string text) {
            try {
                lock (logLock) {
                    Directory.CreateDirectory(DataDir); string p = Path.Combine(DataDir, "log.txt");
                    if (File.Exists(p) && new FileInfo(p).Length > 1000000) File.Delete(p);
                    byte[] line = System.Text.Encoding.UTF8.GetBytes(DateTime.Now.ToString("s") + " " + text + Environment.NewLine);
                    using (var fs = new FileStream(p, FileMode.Append, FileAccess.Write, FileShare.ReadWrite)) { fs.Write(line, 0, line.Length); fs.Flush(true); }
                }
            } catch {}
        }
        [STAThread] static int Main(string[] args) {
            try {
                if (args.Length > 0 && args[0] == "--self-test") { File.WriteAllText(args[1], Tests.Run()); return 0; }
                if (args.Length > 0 && args[0] == "--guard") return Guard.Run(int.Parse(args[1]), args[2]);
                if (args.Length > 0 && args[0] == "--wmi-worker-demo") { HardwareTransport.Run(true); return 0; }
                bool demo = args.Length > 0 && args[0] == "--demo";
                bool admin = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
                if (args.Length > 0 && args[0] == "--wmi-worker") {
                    if (!admin) return 1;
                    HardwareTransport.Run(false); return 0;
                }
                bool tray = args.Length > 0 && args[0] == "--tray";
                // O manifesto do executável já pede administrador ao abrir (requireAdministrator);
                // o programa não se reabre sozinho com "runas".
                if (!demo && !admin) throw new InvalidOperationException("O Fan Aggressor precisa ser executado como administrador para acessar o firmware da Acer.");
                // Usado pelo desinstalador: remove a tarefa de início automático, se existir.
                if (args.Length > 0 && args[0] == "--remove-autostart") {
                    try { Autostart.Disable(); Log("Início automático removido pelo desinstalador."); } catch (Exception e) { Log("Remover início automático: " + e.Message); }
                    return 0;
                }
                if (args.Length > 1 && args[0] == "--diagnose") {
                    using (var hw = new HardwareTransport()) File.WriteAllText(args[1], hw.Read().ToString());
                    return 0;
                }
                bool first;
                using (var single = new Mutex(true, "Local\\FanAggressorWindows-" + (demo ? "demo" : "hardware"), out first)) {
                    if (!first) throw new InvalidOperationException("O Fan Aggressor já está aberto. Use a janela existente.");
                    if (args.Length > 1 && args[0] == "--hardware-test") { HardwareTest(args[1]); return 0; }
                    Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
                    Application.Run(new MainForm(demo) { StartInTray = tray });
                }
                return 0;
            } catch (Exception e) {
                Log(e.ToString());
                if (args.Length > 1 && (args[0] == "--hardware-test" || args[0] == "--self-test" || args[0] == "--diagnose")) File.WriteAllText(args[1], "FALHA: " + e.ToString());
                else if (args.Length == 0 || !args[0].StartsWith("--wmi-worker") && args[0] != "--guard" && args[0] != "--remove-autostart") MessageBox.Show(e.Message, "Fan Aggressor", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 1;
            }
        }
        static void HardwareTest(string path) {
            using (var guard = new Guard()) using (var hw = new HardwareTransport()) {
                var report = new System.Text.StringBuilder();
                var before = hw.Read(); report.AppendLine("ANTES: " + before);
                if (before.CpuMode != 1 || before.GpuMode != 1) throw new InvalidOperationException("Teste cancelado: o notebook já está em modo não automático.");
                guard.Pulse(); guard.Acquire();
                try {
                    hw.Max();
                    for (int i = 0; i < 8; i++) { Thread.Sleep(1000); guard.Pulse(); report.AppendLine("MAX: " + hw.Read()); }
                    hw.Manual(100, 100); guard.Pulse(); report.AppendLine("MANUAL 100/100: " + hw.Read());
                    var safe = hw.Read();
                    if (safe.CpuTemp < 85 && safe.GpuTemp < 80) {
                        hw.Manual(95, 90); guard.Pulse();
                        for (int i = 0; i < 4; i++) {
                            Thread.Sleep(1000); guard.Pulse(); var actual = hw.Read();
                            report.AppendLine("MANUAL 95/90: " + actual);
                            if (actual.CpuTemp >= 85 || actual.GpuTemp >= 80) break;
                        }
                    }
                } finally {
                    hw.Auto(); guard.Release(); report.AppendLine("RESTAURADO: " + hw.Read()); File.WriteAllText(path, report.ToString());
                }
            }
        }
    }
}
