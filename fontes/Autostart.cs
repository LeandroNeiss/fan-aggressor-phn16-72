using System;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Windows.Forms;

namespace FanAggressor {
    // Início automático com o Windows por uma tarefa agendada no logon, com privilégio elevado,
    // criada pela interface oficial do Agendador de Tarefas (COM "Schedule.Service"), sem gravar
    // arquivos temporários nem abrir o schtasks.exe. A tarefa abre o programa na bandeja (--tray),
    // como administrador e sem a pergunta do UAC a cada logon, e também roda na bateria.
    public static class Autostart {
        public const string TaskName = "Fan Aggressor";
        // Constantes da API do Agendador de Tarefas (taskschd.h)
        const int TriggerLogon = 9, ActionExec = 0, LogonInteractiveToken = 3, RunLevelHighest = 1,
                  InstancesIgnoreNew = 2, CreateOrUpdate = 6;

        static dynamic Root() {
            dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", true));
            service.Connect();
            return service;
        }

        public static bool IsEnabled(out string registeredCommand) {
            registeredCommand = null;
            dynamic service = Root();
            dynamic task;
            try { task = service.GetFolder("\\").GetTask(TaskName); }
            catch (COMException) { return false; }
            catch (System.IO.FileNotFoundException) { return false; }
            try {
                foreach (dynamic action in task.Definition.Actions) { registeredCommand = (string)action.Path; break; }
            } catch (Exception) {
                try { registeredCommand = (string)task.Definition.Actions[1].Path; } catch (Exception) {}
            }
            return true;
        }

        public static void Enable() {
            string user = WindowsIdentity.GetCurrent().Name;
            dynamic service = Root();
            dynamic def = service.NewTask(0);
            def.RegistrationInfo.Description = "Abre o Fan Aggressor na bandeja ao entrar no Windows.";
            def.RegistrationInfo.Author = "Fan Aggressor";
            def.Principal.UserId = user;
            def.Principal.LogonType = LogonInteractiveToken;
            def.Principal.RunLevel = RunLevelHighest;
            def.Settings.MultipleInstances = InstancesIgnoreNew;
            def.Settings.DisallowStartIfOnBatteries = false;
            def.Settings.StopIfGoingOnBatteries = false;
            def.Settings.AllowHardTerminate = true;
            def.Settings.StartWhenAvailable = false;
            def.Settings.AllowDemandStart = true;
            def.Settings.Enabled = true;
            def.Settings.ExecutionTimeLimit = "PT0S";
            def.Settings.Priority = 4;
            dynamic trigger = def.Triggers.Create(TriggerLogon);
            trigger.UserId = user;
            trigger.Delay = "PT10S";
            trigger.Enabled = true;
            dynamic action = def.Actions.Create(ActionExec);
            action.Path = Application.ExecutablePath;
            action.Arguments = "--tray";
            try {
                service.GetFolder("\\").RegisterTaskDefinition(TaskName, def, CreateOrUpdate, null, null, LogonInteractiveToken, null);
            } catch (COMException e) {
                throw new InvalidOperationException("Não foi possível criar a tarefa de início automático: " + e.Message);
            }
        }

        public static void Disable() {
            dynamic service = Root();
            try { service.GetFolder("\\").DeleteTask(TaskName, 0); }
            catch (COMException) { string ignored; if (IsEnabled(out ignored)) throw; }
            catch (System.IO.FileNotFoundException) {}
        }

        // Se o executável mudou de lugar (ex.: instalado em Arquivos de Programas), a tarefa
        // aponta para o caminho antigo: recria com o atual.
        public static void RefreshPathIfEnabled() {
            string command;
            if (IsEnabled(out command) && !string.Equals(command, Application.ExecutablePath, StringComparison.OrdinalIgnoreCase)) {
                Enable();
                Program.Log("Início automático atualizado para " + Application.ExecutablePath + ".");
            }
        }
    }
}
