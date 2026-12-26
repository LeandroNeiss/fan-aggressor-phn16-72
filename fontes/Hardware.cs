using System;
using System.Drawing;
using System.Management;

namespace FanAggressor {
    public sealed class Reading {
        // GpuTemp == 0 significa que a GPU dedicada está desligada (Optimus/economia de energia):
        // o firmware não informa a temperatura dela, mas a ventoinha da GPU continua controlável.
        public int CpuTemp, GpuTemp, CpuRpm, GpuRpm, CpuMode, GpuMode;
        public bool GpuOff { get { return GpuTemp == 0; } }
        public override string ToString() { return string.Format("CPU {0} C / {1} RPM; GPU {2} / {3} RPM; modos {4}/{5}", CpuTemp, CpuRpm, GpuOff ? "desligada" : GpuTemp + " C", GpuRpm, CpuMode, GpuMode); }
    }
    // Perfis de energia da Acer (os mesmos do PredatorSense e do botão de modo do teclado).
    // Valores do firmware conforme o driver acer-wmi do Linux (Predator v4, índice 0x0B de GamingMiscSetting).
    public static class Profiles {
        public const int Quiet = 0, Balanced = 1, Performance = 4, Turbo = 5, Eco = 6;
        public static readonly int[] Order = { Eco, Quiet, Balanced, Performance, Turbo };
        public static string Name(int value) {
            switch (value) {
                case Eco: return "Eco";
                case Quiet: return "Silencioso";
                case Balanced: return "Balanceado";
                case Performance: return "Desempenho";
                case Turbo: return "Turbo";
                default: return "Desconhecido (" + value + ")";
            }
        }
        public static bool Known(int value) { return Array.IndexOf(Order, value) >= 0; }
        // O firmware informa os perfis aceitos como um mapa de bits em que o bit N corresponde ao valor N.
        public static bool Supported(int mask, int value) { return Known(value) && ((mask >> value) & 1) == 1; }
        public static ulong SetPacket(int value) {
            if (!Known(value)) throw new ArgumentOutOfRangeException("value");
            return 0x0BUL | ((ulong)(uint)value << 8);
        }
    }
    public sealed class ProfileInfo {
        public int Current, SupportedMask;
    }
    public interface IHardware : IDisposable {
        Reading Read();
        ProfileInfo GetProfile();
        void SetProfile(int value);
        void Auto();
        void Max();
        void Manual(int cpu, int gpu);
    }
    // Independently implemented Windows WMI adapter. Protocol references in LEIA-ME.txt.
    public sealed class AcerHardware : IHardware, IKeyboardLights {
        ManagementObject device;
        bool sensorsChecked;
        public AcerHardware(bool validateSensors = true) {
            using (var search = new ManagementObjectSearcher("SELECT Manufacturer,Model FROM Win32_ComputerSystem")) {
                bool supported = false;
                using (var machines = search.Get()) foreach (ManagementObject m in machines) using(m) {
                    supported = string.Equals(Convert.ToString(m["Manufacturer"]), "Acer", StringComparison.OrdinalIgnoreCase)
                        && string.Equals(Convert.ToString(m["Model"]), "Predator PHN16-72", StringComparison.OrdinalIgnoreCase);
                }
                if (!supported) throw new InvalidOperationException("Esta versão aceita somente o Acer Predator PHN16-72.");
            }
            var scope = new ManagementScope(@"\\.\root\WMI", new ConnectionOptions { EnablePrivileges = true, Timeout = TimeSpan.FromSeconds(4) });
            scope.Connect();
            using (var search = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT * FROM AcerGamingFunction"), new EnumerationOptions { Timeout = TimeSpan.FromSeconds(4) }))
            using (var devices = search.Get()) foreach (ManagementObject m in devices) { device = m; break; }
            if (device == null) throw new InvalidOperationException("Interface AcerGamingFunction indisponível.");
            if (validateSensors) try { CheckSensors(); } catch { Dispose(); throw; }
        }
        void CheckSensors() {
            if (sensorsChecked) return;
            ulong sensors = (Call("GetGamingSysInfo", 0) >> 24) & 0xffff;
            // Sensores obrigatórios: temperatura da CPU (bit 0), RPM da CPU (bit 1) e RPM da GPU (bit 5).
            // A temperatura da GPU (bit 9) é opcional: com a GPU dedicada desligada o firmware pode não anunciá-la.
            const ulong required = (1UL << 0) | (1UL << 1) | (1UL << 5);
            if ((sensors & required) != required) throw new InvalidOperationException("O firmware não anunciou todos os sensores necessários.");
            sensorsChecked = true;
        }
        ulong Call(string method, ulong value) {
            using (var args = device.GetMethodParameters(method)) {
                if (method.StartsWith("Get")) args["gmInput"] = (uint)value;
                else args["gmInput"] = value;
                using (var output = device.InvokeMethod(method, args, new InvokeMethodOptions { Timeout = TimeSpan.FromSeconds(4) })) {
                    if (output == null || output["gmOutput"] == null) throw new InvalidOperationException(method + ": resposta vazia.");
                    ulong raw = Convert.ToUInt64(output["gmOutput"]);
                    if ((raw & 255) != 0) throw new InvalidOperationException(method + ": firmware retornou " + (raw & 255));
                    return raw;
                }
            }
        }
        int Sensor(int index) { return (int)((Call("GetGamingSysInfo", (ulong)((index << 8) | 1)) >> 8) & 65535); }
        // Com a GPU dedicada desligada, o firmware devolve 0, um valor inválido ou um código de erro
        // para a temperatura dela. Nesses casos a leitura é tratada como "GPU desligada" (0),
        // em vez de derrubar a leitura inteira e interromper o controle das ventoinhas.
        int GpuSensor() {
            int value;
            try { value = Sensor(10); }
            catch (InvalidOperationException) { return 0; }
            return value >= 1 && value <= 115 ? value : 0;
        }
        public Reading Read() {
            CheckSensors();
            ulong modes = Call("GetGamingFanBehavior", 9);
            var r = new Reading { CpuTemp = Sensor(1), GpuTemp = GpuSensor(), CpuRpm = Sensor(2), GpuRpm = Sensor(6), CpuMode = (int)((modes >> 8) & 3), GpuMode = (int)((modes >> 14) & 3) };
            Validate(r); return r;
        }
        public static void Validate(Reading r) {
            if (r.CpuTemp < 1 || r.CpuTemp > 115 || r.GpuTemp < 0 || r.GpuTemp > 115 || r.CpuRpm < 0 || r.CpuRpm > 15000 || r.GpuRpm < 0 || r.GpuRpm > 15000 || r.CpuMode < 1 || r.CpuMode > 3 || r.GpuMode < 1 || r.GpuMode > 3)
                throw new InvalidOperationException("Leitura ausente ou inválida. Controle interrompido.");
        }
        public static ulong ModePacket(int mode) {
            if (mode < 1 || mode > 3) throw new ArgumentOutOfRangeException("mode");
            return 9UL | ((ulong)mode << 16) | ((ulong)mode << 22);
        }
        public static ulong SpeedPacket(int fan, int speed) {
            if ((fan != 1 && fan != 4) || speed < 30 || speed > 100) throw new ArgumentOutOfRangeException("speed");
            return (uint)fan | ((ulong)(uint)speed << 8);
        }
        void Mode(int mode) {
            Call("SetGamingFanBehavior", ModePacket(mode));
            ulong actual = Call("GetGamingFanBehavior", 9);
            if (((actual >> 8) & 3) != (ulong)mode || ((actual >> 14) & 3) != (ulong)mode)
                throw new InvalidOperationException("O modo solicitado não foi confirmado pelo firmware. Verifique o PredatorSense.");
        }
        public void Auto() { Mode(1); }
        public void Max() { Mode(2); }
        public void Manual(int cpu, int gpu) {
            ulong c = SpeedPacket(1, cpu), g = SpeedPacket(4, gpu);
            // Program both targets before entering custom mode, to avoid stale low targets.
            Call("SetGamingFanSpeed", c); Call("SetGamingFanSpeed", g);
            ulong mode = Call("GetGamingFanBehavior", 9);
            if (((mode >> 8) & 3) != 3 || ((mode >> 14) & 3) != 3) Mode(3);
            if (((Call("GetGamingFanSpeed", 1) >> 8) & 255) != (ulong)cpu || ((Call("GetGamingFanSpeed", 4) >> 8) & 255) != (ulong)gpu)
                throw new InvalidOperationException("A velocidade solicitada não foi confirmada pelo firmware.");
        }
        const ulong MiscSupportedProfiles = 0x0A, MiscPlatformProfile = 0x0B;
        public ProfileInfo GetProfile() {
            int current = (int)((Call("GetGamingMiscSetting", MiscPlatformProfile) >> 8) & 255);
            int mask = (int)((Call("GetGamingMiscSetting", MiscSupportedProfiles) >> 8) & 255);
            return new ProfileInfo { Current = current, SupportedMask = mask };
        }
        // Todos os perfis podem ser pedidos; quem decide é o firmware. Se ele recusar
        // ou não confirmar, o perfil anterior continua valendo e o erro é mostrado.
        public void SetProfile(int value) {
            ulong packet = Profiles.SetPacket(value);
            try { Call("SetGamingMiscSetting", packet); }
            catch (InvalidOperationException e) { throw new InvalidOperationException("O firmware recusou o perfil " + Profiles.Name(value) + " (" + e.Message + ")."); }
            int actual = (int)((Call("GetGamingMiscSetting", MiscPlatformProfile) >> 8) & 255);
            if (actual != value) throw new InvalidOperationException("O firmware não confirmou o perfil " + Profiles.Name(value) + " (ficou em " + Profiles.Name(actual) + ").");
        }
        // ---- Iluminação do teclado (ver Lighting.cs) ----
        static object Prop(ManagementBaseObject o, string name) {
            foreach (PropertyData p in o.Properties) if (p.Name == name) return p.Value;
            return null;
        }
        static void CheckReturn(ManagementBaseObject output, string method) {
            if (output == null) throw new InvalidOperationException(method + ": resposta vazia.");
            object ret = Prop(output, "gmReturn");
            if (ret != null && Convert.ToUInt64(ret) != 0) throw new InvalidOperationException(method + ": firmware retornou " + ret + ".");
        }
        static byte[] Bytes(object value, string method) {
            var direct = value as byte[];
            if (direct != null) return direct;
            var array = value as Array;
            if (array == null) throw new InvalidOperationException(method + ": resposta sem bytes.");
            var b = new byte[array.Length];
            for (int i = 0; i < b.Length; i++) b[i] = Convert.ToByte(array.GetValue(i));
            return b;
        }
        public KbState KbGet() {
            const string method = "GetGamingKBBacklight";
            using (var args = device.GetMethodParameters(method)) {
                args["gmInput"] = 1u;
                using (var output = device.InvokeMethod(method, args, new InvokeMethodOptions { Timeout = TimeSpan.FromSeconds(4) })) {
                    CheckReturn(output, method);
                    return Lighting.Parse(Bytes(Prop(output, "gmOutput"), method));
                }
            }
        }
        public Color KbZoneGet(int zone) {
            if (!Lighting.ValidZone(zone)) throw new ArgumentOutOfRangeException("zone");
            using (var args = device.GetMethodParameters("GetGamingRgbKb")) {
                args["gmInput"] = (uint)zone;
                using (var output = device.InvokeMethod("GetGamingRgbKb", args, new InvokeMethodOptions { Timeout = TimeSpan.FromSeconds(4) })) {
                    CheckReturn(output, "GetGamingRgbKb");
                    object v = Prop(output, "gmOutput");
                    if (v == null) throw new InvalidOperationException("GetGamingRgbKb: resposta vazia.");
                    return Lighting.ZoneColor(Convert.ToUInt64(v));
                }
            }
        }
        public void KbSet(KbState state) {
            byte[] packet = Lighting.SetPacket(state);   // valida as faixas
            const string method = "SetGamingKBBacklight";
            using (var args = device.GetMethodParameters(method)) {
                args["gmInput"] = packet;
                using (var output = device.InvokeMethod(method, args, new InvokeMethodOptions { Timeout = TimeSpan.FromSeconds(4) })) {
                    CheckReturn(output, method);
                    object status = Prop(output, "gmOutput");
                    if (status != null && !(status is Array) && (Convert.ToUInt64(status) & 255) != 0) throw new InvalidOperationException(method + ": firmware retornou " + (Convert.ToUInt64(status) & 255) + ".");
                }
            }
            string diff = Lighting.Mismatch(state, KbGet());
            if (diff != null) throw new InvalidOperationException("O teclado não confirmou o efeito (releitura: " + diff + ").");
        }
        public void KbZoneSet(int zone, Color color) {
            ulong packet = Lighting.ZonePacket(zone, color);   // valida a zona
            using (var args = device.GetMethodParameters("SetGamingRgbKb")) {
                args["gmInput"] = packet;
                using (var output = device.InvokeMethod("SetGamingRgbKb", args, new InvokeMethodOptions { Timeout = TimeSpan.FromSeconds(4) })) {
                    CheckReturn(output, "SetGamingRgbKb");
                    object status = Prop(output, "gmOutput");
                    if (status != null && (Convert.ToUInt64(status) & 255) != 0) throw new InvalidOperationException("SetGamingRgbKb: firmware retornou " + (Convert.ToUInt64(status) & 255) + ".");
                }
            }
            Color actual = KbZoneGet(zone);
            if (actual.R != color.R || actual.G != color.G || actual.B != color.B)
                throw new InvalidOperationException(string.Format("A zona {0} não confirmou a cor (releitura {1},{2},{3} em vez de {4},{5},{6}).", zone, actual.R, actual.G, actual.B, color.R, color.G, color.B));
        }
        public void Dispose() { if (device != null) device.Dispose(); }
    }
}
