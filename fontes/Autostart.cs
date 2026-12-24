using System;
using System.Diagnostics;
using System.IO;
using System.Security;
using System.Security.Principal;
using System.Text;
using System.Windows.Forms;

namespace FanAggressor {
    // Início automático com o Windows por uma tarefa agendada no logon, com privilégio elevado.
    // Diferente da chave "Run" do registro, a tarefa abre como administrador sem pedir o UAC
    // a cada logon. Ela abre o programa direto na bandeja (--tray) e também roda na bateria.
    public static class Autostart {
        public const string TaskName = "Fan Aggressor";

        public static bool IsEnabled(out string registeredCommand) {
            registeredCommand = null;
            string xml;
            if (Schtasks("/Query /TN \"" + TaskName + "\" /XML", out xml) != 0) return false;
            int a = xml.IndexOf("<Command>", StringComparison.Ordinal), b = xml.IndexOf("</Command>", StringComparison.Ordinal);
            if (a >= 0 && b > a) registeredCommand = SecurityElement.FromString("<c>" + xml.Substring(a + 9, b - a - 9) + "</c>").Text;
            return true;
        }

        public static void Enable() {
            string user = WindowsIdentity.GetCurrent().Name;
            string exe = Application.ExecutablePath;
            string xml =
"<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" +
"<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n" +
"  <RegistrationInfo><Description>Abre o Fan Aggressor na bandeja ao entrar no Windows.</Description></RegistrationInfo>\r\n" +
"  <Triggers><LogonTrigger><Enabled>true</Enabled><UserId>" + SecurityElement.Escape(user) + "</UserId><Delay>PT10S</Delay></LogonTrigger></Triggers>\r\n" +
"  <Principals><Principal id=\"Author\"><UserId>" + SecurityElement.Escape(user) + "</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>\r\n" +
"  <Settings>\r\n" +
"    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>\r\n" +
"    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>\r\n" +
"    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>\r\n" +
"    <AllowHardTerminate>true</AllowHardTerminate>\r\n" +
"    <StartWhenAvailable>false</StartWhenAvailable>\r\n" +
"    <IdleSettings><StopOnIdleEnd>false</StopOnIdleEnd><RestartOnIdle>false</RestartOnIdle></IdleSettings>\r\n" +
"    <AllowStartOnDemand>true</AllowStartOnDemand>\r\n" +
"    <Enabled>true</Enabled>\r\n" +
"    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>\r\n" +
"    <Priority>4</Priority>\r\n" +
"  </Settings>\r\n" +
"  <Actions Context=\"Author\"><Exec><Command>" + SecurityElement.Escape(exe) + "</Command><Arguments>--tray</Arguments></Exec></Actions>\r\n" +
"</Task>\r\n";
            string file = Path.Combine(Path.GetTempPath(), "FanAggressor-tarefa.xml");
            File.WriteAllText(file, xml, Encoding.Unicode);
            try {
                string output;
                int code = Schtasks("/Create /TN \"" + TaskName + "\" /XML \"" + file + "\" /F", out output);
                if (code != 0) throw new InvalidOperationException("Não foi possível criar a tarefa de início automático (código " + code + "). " + output.Trim());
            } finally { try { File.Delete(file); } catch {} }
        }

        public static void Disable() {
            string output;
            int code = Schtasks("/Delete /TN \"" + TaskName + "\" /F", out output);
            string ignored;
            if (code != 0 && IsEnabled(out ignored)) throw new InvalidOperationException("Não foi possível remover a tarefa de início automático (código " + code + "). " + output.Trim());
        }

        // Se o executável mudou de lugar, a tarefa aponta para o caminho antigo: recria com o atual.
        public static void RefreshPathIfEnabled() {
            string command;
            if (IsEnabled(out command) && !string.Equals(command, Application.ExecutablePath, StringComparison.OrdinalIgnoreCase)) {
                Enable();
                Program.Log("Início automático atualizado para " + Application.ExecutablePath + ".");
            }
        }

        static int Schtasks(string args, out string output) {
            output = "";
            using (var p = new Process { StartInfo = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "schtasks.exe"), args) {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8 } }) {
                p.Start();
                var err = p.StandardError.ReadToEndAsync();
                output = p.StandardOutput.ReadToEnd();
                if (!p.WaitForExit(15000)) { try { p.Kill(); } catch {} return -1; }
                output += err.Result;
                return p.ExitCode;
            }
        }
    }
}
