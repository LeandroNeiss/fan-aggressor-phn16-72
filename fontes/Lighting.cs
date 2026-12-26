using System;
using System.Drawing;
using System.Globalization;
using System.Threading;
using System.Windows.Forms;

namespace FanAggressor {
    // Iluminação do teclado do PHN16-72 pela mesma AcerGamingFunction (root\WMI) das ventoinhas.
    // Leitura: GetGamingKBBacklight (15 bytes) e GetGamingRgbKb (cor de cada zona).
    // Escrita (experimental, não testada no PHN16-72): SetGamingKBBacklight (16 bytes) e SetGamingRgbKb.
    // Formato dos pacotes conferido com a documentação pública do protocolo Acer; código próprio.
    public sealed class KbState {
        public int Effect, Speed, Brightness, Direction, R, G, B;
        public byte[] Raw;
        public KbState Clone() { return (KbState)MemberwiseClone(); }
    }

    public interface IKeyboardLights {
        KbState KbGet();
        Color KbZoneGet(int zone);
        void KbSet(KbState state);
        void KbZoneSet(int zone, Color color);
    }

    public static class Lighting {
        public static readonly string[] EffectNames = { "Estático", "Respiração", "Néon", "Onda", "Deslocação", "Zoom", "Meteoro", "Tremeluzir" };
        public const int Static = 0, Neon = 2, Wave = 3;
        public static readonly int[] Zones = { 1, 2, 4, 8 };
        // A escrita só pode ser ligada a partir desta data (teste de quedas do PC em andamento).
        public static readonly DateTime WriteAllowedFrom = new DateTime(2027, 1, 2);

        public static string EffectName(int e) { return e >= 0 && e < EffectNames.Length ? EffectNames[e] : "desconhecido (" + e + ")"; }
        public static bool UsesColor(int effect) { return effect != Neon && effect != Wave; }
        public static bool UsesMotion(int effect) { return effect != Static; }
        public static bool ValidZone(int zone) { return Array.IndexOf(Zones, zone) >= 0; }

        // gmOutput de GetGamingKBBacklight: [0] efeito, [1] velocidade, [2] brilho, [3] FF,
        // [4] direção, [5..7] R G B, [8] 03.
        public static KbState Parse(byte[] raw) {
            if (raw == null || raw.Length < 9) throw new InvalidOperationException("GetGamingKBBacklight: resposta com " + (raw == null ? 0 : raw.Length) + " bytes (esperado 15).");
            var s = new KbState { Effect = raw[0], Speed = raw[1], Brightness = raw[2], Direction = raw[4], R = raw[5], G = raw[6], B = raw[7], Raw = (byte[])raw.Clone() };
            if (s.Effect > 7 || s.Brightness > 100 || s.Speed > 9 || s.Direction > 2)
                throw new InvalidOperationException("GetGamingKBBacklight: valores fora da faixa (" + Hex(raw) + ").");
            return s;
        }

        // Confere as faixas antes de qualquer escrita. Nada é ajustado "por tentativa".
        public static void Validate(KbState s) {
            if (s == null) throw new ArgumentNullException("s");
            if (s.Effect < 0 || s.Effect > 7) throw new InvalidOperationException("Efeito fora da faixa (0 a 7).");
            if (s.Brightness < 0 || s.Brightness > 100) throw new InvalidOperationException("Brilho fora da faixa (0 a 100).");
            if (UsesMotion(s.Effect)) {
                if (s.Speed < 1 || s.Speed > 9) throw new InvalidOperationException("Velocidade fora da faixa (1 a 9).");
                if (s.Direction != 1 && s.Direction != 2) throw new InvalidOperationException("Direção deve ser 1 (direita) ou 2 (esquerda).");
            } else if (s.Speed != 0 || s.Direction != 0) throw new InvalidOperationException("No efeito Estático, velocidade e direção são 0.");
            if (s.R < 0 || s.R > 255 || s.G < 0 || s.G > 255 || s.B < 0 || s.B > 255) throw new InvalidOperationException("Cor fora da faixa (0 a 255).");
            if (!UsesColor(s.Effect) && (s.R | s.G | s.B) != 0) throw new InvalidOperationException("Néon e Onda não usam cor (0, 0, 0).");
        }

        // Normaliza o pedido da tela para o que o firmware espera (Estático sem velocidade/direção, Néon/Onda sem cor).
        public static KbState Normalize(KbState s) {
            var n = s.Clone();
            if (!UsesMotion(n.Effect)) { n.Speed = 0; n.Direction = 0; }
            if (!UsesColor(n.Effect)) { n.R = n.G = n.B = 0; }
            n.Raw = null;
            return n;
        }

        // gmInput de SetGamingKBBacklight (16 bytes): [0] efeito, [1] velocidade, [2] brilho,
        // [3] 8 na Onda e 0 nos outros, [4] direção, [5..7] R G B, [9] = 1, resto 0.
        public static byte[] SetPacket(KbState s) {
            Validate(s);
            var p = new byte[16];
            p[0] = (byte)s.Effect; p[1] = (byte)s.Speed; p[2] = (byte)s.Brightness;
            p[3] = (byte)(s.Effect == Wave ? 8 : 0); p[4] = (byte)s.Direction;
            p[5] = (byte)s.R; p[6] = (byte)s.G; p[7] = (byte)s.B; p[9] = 1;
            return p;
        }

        // SetGamingRgbKb: zona | R << 8 | G << 16 | B << 24.
        public static ulong ZonePacket(int zone, Color c) {
            if (!ValidZone(zone)) throw new InvalidOperationException("Zona deve ser 1, 2, 4 ou 8.");
            return (ulong)zone | ((ulong)c.R << 8) | ((ulong)c.G << 16) | ((ulong)c.B << 24);
        }
        // GetGamingRgbKb: bits 0-7 status, 8-15 R, 16-23 G, 24-31 B.
        public static Color ZoneColor(ulong raw) {
            if ((raw & 255) != 0) throw new InvalidOperationException("GetGamingRgbKb: firmware retornou " + (raw & 255) + ".");
            return Color.FromArgb((int)((raw >> 8) & 255), (int)((raw >> 16) & 255), (int)((raw >> 24) & 255));
        }

        // Compara o que foi pedido com o que o firmware devolveu na releitura.
        public static string Mismatch(KbState wanted, KbState actual) {
            if (actual.Effect != wanted.Effect) return "efeito " + EffectName(actual.Effect) + " em vez de " + EffectName(wanted.Effect);
            if (actual.Brightness != wanted.Brightness) return "brilho " + actual.Brightness + " em vez de " + wanted.Brightness;
            if (UsesMotion(wanted.Effect)) {
                if (actual.Speed != wanted.Speed) return "velocidade " + actual.Speed + " em vez de " + wanted.Speed;
                if (actual.Direction != wanted.Direction) return "direção " + actual.Direction + " em vez de " + wanted.Direction;
            }
            if (UsesColor(wanted.Effect) && (actual.R != wanted.R || actual.G != wanted.G || actual.B != wanted.B))
                return string.Format(CultureInfo.InvariantCulture, "cor {0},{1},{2} em vez de {3},{4},{5}", actual.R, actual.G, actual.B, wanted.R, wanted.G, wanted.B);
            return null;
        }

        public static string Hex(byte[] b) { return b == null ? "" : BitConverter.ToString(b).Replace("-", " "); }
        public static byte[] FromHex(string text) {
            string[] parts = text.Trim().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            var b = new byte[parts.Length];
            for (int i = 0; i < parts.Length; i++) b[i] = byte.Parse(parts[i], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            return b;
        }
    }

    // Aba "Iluminação".
    public sealed class LightingView : Panel {
        readonly IKeyboardLights kb;
        readonly bool demo;
        readonly Label[] current = new Label[6];
        readonly Panel currentSwatch;
        readonly Panel[] zoneSwatch = new Panel[4];
        readonly Label[] zoneText = new Label[4];
        readonly Label rawText, status;
        readonly ComboBox effect, direction;
        readonly NumericUpDown speed, brightness;
        readonly Button colorButton, applyEffect, applyZones, readButton;
        readonly Button[] zoneButtons = new Button[4];
        readonly CheckBox allowWrite;
        Color effectColor = Color.FromArgb(0, 160, 255);
        readonly Color[] zoneColors = { Color.FromArgb(255, 40, 40), Color.FromArgb(40, 255, 40), Color.FromArgb(40, 120, 255), Color.FromArgb(255, 255, 255) };
        bool busy, readOnce;

        public LightingView(IKeyboardLights keyboard, bool demo) {
            kb = keyboard; this.demo = demo;
            BackColor = Theme.Bg; ForeColor = Theme.Ink; Padding = new Padding(24, 8, 24, 16); AutoScroll = true;
            Font = new Font("Segoe UI", 10);
            Add(L("ILUMINAÇÃO DO TECLADO", 24, 10, 500, 26, 12, Theme.Ink, true));
            Add(L("Experimental. A leitura usa a AcerGamingFunction (root\\WMI), a mesma das ventoinhas. A escrita ainda não foi testada no PHN16-72.", 24, 38, 820, 22, 9, Theme.Muted, false));

            // Estado atual
            var now = Card(24, 68, 820, 168, "ESTADO ATUAL (LIDO DO TECLADO)");
            string[] names = { "Efeito", "Velocidade", "Brilho", "Direção", "Cor", "Zonas" };
            for (int i = 0; i < 4; i++) {
                now.Controls.Add(L(names[i], 16 + i * 150, 38, 140, 20, 9, Theme.Muted, false));
                current[i] = L("—", 16 + i * 150, 58, 145, 26, 12, Theme.Ink, false); now.Controls.Add(current[i]);
            }
            now.Controls.Add(L("Cor", 616, 38, 60, 20, 9, Theme.Muted, false));
            currentSwatch = Swatch(616, 60, 36, 22); now.Controls.Add(currentSwatch);
            current[4] = L("", 658, 60, 150, 24, 10, Theme.Ink, false); now.Controls.Add(current[4]);
            now.Controls.Add(L("Zonas (bits 1, 2, 4, 8 • ordem física ainda não confirmada)", 16, 94, 500, 20, 9, Theme.Muted, false));
            for (int i = 0; i < 4; i++) {
                zoneSwatch[i] = Swatch(16 + i * 150, 116, 30, 20); now.Controls.Add(zoneSwatch[i]);
                zoneText[i] = L("zona " + Lighting.Zones[i] + ": —", 52 + i * 150, 116, 110, 22, 9, Theme.Ink, false); now.Controls.Add(zoneText[i]);
            }
            rawText = L("", 16, 142, 600, 20, 8, Theme.Muted, false); now.Controls.Add(rawText);
            readButton = Theme.MakeButton("Ler do teclado", 656, 122, 148, 34); readButton.Click += delegate { ReadAll(); }; now.Controls.Add(readButton);
            Add(now);

            // Efeito
            var fx = Card(24, 250, 820, 150, "EFEITO DO TECLADO");
            fx.Controls.Add(L("Efeito", 16, 38, 170, 20, 9, Theme.Muted, false));
            effect = new ComboBox { Left = 16, Top = 60, Width = 170, DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Theme.Card, ForeColor = Theme.Ink };
            effect.Items.AddRange(Lighting.EffectNames); effect.SelectedIndex = 0; fx.Controls.Add(effect);
            fx.Controls.Add(L("Velocidade (1 a 9)", 206, 38, 125, 20, 9, Theme.Muted, false));
            speed = new NumericUpDown { Left = 206, Top = 60, Width = 110, Minimum = 1, Maximum = 9, Value = 5, BackColor = Theme.Bg, ForeColor = Theme.Ink }; fx.Controls.Add(speed);
            fx.Controls.Add(L("Brilho (0 a 100)", 336, 38, 125, 20, 9, Theme.Muted, false));
            brightness = new NumericUpDown { Left = 336, Top = 60, Width = 110, Minimum = 0, Maximum = 100, Value = 100, BackColor = Theme.Bg, ForeColor = Theme.Ink }; fx.Controls.Add(brightness);
            fx.Controls.Add(L("Direção", 466, 38, 120, 20, 9, Theme.Muted, false));
            direction = new ComboBox { Left = 466, Top = 60, Width = 130, DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Theme.Card, ForeColor = Theme.Ink };
            direction.Items.AddRange(new object[] { "Direita", "Esquerda" }); direction.SelectedIndex = 0; fx.Controls.Add(direction);
            fx.Controls.Add(L("Cor", 616, 38, 60, 20, 9, Theme.Muted, false));
            colorButton = Theme.MakeButton("", 616, 58, 60, 30); colorButton.BackColor = effectColor;
            colorButton.Click += delegate { var c = PickColor(effectColor); if (c.HasValue) { effectColor = c.Value; colorButton.BackColor = effectColor; } };
            fx.Controls.Add(colorButton);
            applyEffect = Theme.MakeButton("Aplicar efeito", 656, 100, 148, 34); applyEffect.Click += delegate { ApplyEffect(); }; fx.Controls.Add(applyEffect);
            fx.Controls.Add(L("Estático usa velocidade e direção 0. Néon e Onda não usam cor.", 16, 106, 600, 20, 9, Theme.Muted, false));
            effect.SelectedIndexChanged += delegate { UpdateEnabled(); };
            Add(fx);

            // Zonas
            var zones = Card(24, 414, 820, 110, "COR POR ZONA");
            for (int i = 0; i < 4; i++) {
                int index = i;
                zones.Controls.Add(L("Zona " + Lighting.Zones[i], 16 + i * 130, 38, 120, 20, 9, Theme.Muted, false));
                zoneButtons[i] = Theme.MakeButton("", 16 + i * 130, 60, 110, 30); zoneButtons[i].BackColor = zoneColors[i];
                zoneButtons[i].Click += delegate { var c = PickColor(zoneColors[index]); if (c.HasValue) { zoneColors[index] = c.Value; zoneButtons[index].BackColor = c.Value; } };
                zones.Controls.Add(zoneButtons[i]);
            }
            applyZones = Theme.MakeButton("Aplicar cores", 656, 58, 148, 34); applyZones.Click += delegate { ApplyZones(); }; zones.Controls.Add(applyZones);
            Add(zones);

            // Trava de segurança
            allowWrite = new CheckBox { Left = 24, Top = 540, Width = 820, Height = 26, ForeColor = Theme.Ink, Font = new Font("Segoe UI", 10) };
            bool dateOk = demo || DateTime.Today >= Lighting.WriteAllowedFrom;
            allowWrite.Text = dateOk ? "Permitir enviar ao teclado (experimental: grava, relê e confere)"
                                     : "Envio ao teclado bloqueado até 02/01/2027 (teste de quedas do PC em andamento)";
            allowWrite.Enabled = dateOk && kb != null;
            allowWrite.CheckedChanged += delegate {
                if (allowWrite.Checked) Program.Log("Iluminação: escrita experimental liberada pelo usuário.");
                UpdateEnabled();
            };
            Add(allowWrite);
            status = L(kb == null ? "Iluminação indisponível neste modo." : "", 24, 572, 820, 46, 10, Theme.Muted, false); Add(status);
            UpdateEnabled();
        }

        public void OnShown() { if (!readOnce) { readOnce = true; ReadAll(); } }

        void UpdateEnabled() {
            int e = effect.SelectedIndex;
            speed.Enabled = Lighting.UsesMotion(e); direction.Enabled = Lighting.UsesMotion(e); colorButton.Enabled = Lighting.UsesColor(e);
            bool write = allowWrite.Checked && allowWrite.Enabled && kb != null && !busy;
            applyEffect.Enabled = write; applyZones.Enabled = write;
            readButton.Enabled = kb != null && !busy;
        }

        void ReadAll() {
            if (kb == null || busy) return;
            Run("Lendo o teclado...", delegate {
                var s = kb.KbGet();
                var z = new Color[4];
                string zoneError = null;
                for (int i = 0; i < 4; i++) {
                    try { z[i] = kb.KbZoneGet(Lighting.Zones[i]); }
                    catch (Exception ex) { z[i] = Color.Empty; zoneError = ex.Message; }
                }
                return new Action(delegate {
                    ShowState(s, z);
                    SetStatus(zoneError == null ? "Leitura feita às " + DateTime.Now.ToString("HH:mm:ss") + "." : "Efeito lido; zonas com erro: " + zoneError, zoneError != null);
                });
            });
        }

        void ShowState(KbState s, Color[] zones) {
            current[0].Text = Lighting.EffectName(s.Effect);
            current[1].Text = Lighting.UsesMotion(s.Effect) ? s.Speed.ToString() : "—";
            current[2].Text = s.Brightness + " %";
            current[3].Text = !Lighting.UsesMotion(s.Effect) ? "—" : s.Direction == 1 ? "Direita" : s.Direction == 2 ? "Esquerda" : s.Direction.ToString();
            bool color = Lighting.UsesColor(s.Effect);
            currentSwatch.BackColor = color ? Color.FromArgb(s.R, s.G, s.B) : Theme.Card;
            current[4].Text = color ? string.Format("{0}, {1}, {2}", s.R, s.G, s.B) : "sem cor (efeito)";
            rawText.Text = "Bytes lidos: " + Lighting.Hex(s.Raw);
            for (int i = 0; i < 4; i++) {
                zoneSwatch[i].BackColor = zones[i].IsEmpty ? Theme.Card : zones[i];
                zoneText[i].Text = "zona " + Lighting.Zones[i] + ": " + (zones[i].IsEmpty ? "erro" : string.Format("{0},{1},{2}", zones[i].R, zones[i].G, zones[i].B));
                if (!zones[i].IsEmpty) { zoneColors[i] = zones[i]; zoneButtons[i].BackColor = zones[i]; }
            }
            // Preenche os controles com o que está no teclado, para a próxima escrita partir daí.
            if (s.Effect >= 0 && s.Effect < Lighting.EffectNames.Length) effect.SelectedIndex = s.Effect;
            if (s.Speed >= 1 && s.Speed <= 9) speed.Value = s.Speed;
            brightness.Value = Math.Min(100, Math.Max(0, s.Brightness));
            if (s.Direction == 1 || s.Direction == 2) direction.SelectedIndex = s.Direction - 1;
            if (color) { effectColor = Color.FromArgb(s.R, s.G, s.B); colorButton.BackColor = effectColor; }
        }

        void ApplyEffect() {
            var wanted = Lighting.Normalize(new KbState {
                Effect = effect.SelectedIndex, Speed = (int)speed.Value, Brightness = (int)brightness.Value,
                Direction = direction.SelectedIndex + 1, R = effectColor.R, G = effectColor.G, B = effectColor.B
            });
            try { Lighting.Validate(wanted); } catch (Exception ex) { SetStatus("Pedido inválido: " + ex.Message, true); return; }
            if (!allowWrite.Checked) return;
            Program.Log("Iluminação: enviando efeito " + Lighting.EffectName(wanted.Effect) + " (" + Lighting.Hex(Lighting.SetPacket(wanted)) + ").");
            Run("Enviando o efeito e relendo...", delegate {
                kb.KbSet(wanted);
                return new Action(delegate { SetStatus("Efeito " + Lighting.EffectName(wanted.Effect) + " aplicado e conferido na releitura.", false); readOnce = true; ReadAllLater(); });
            });
        }

        void ApplyZones() {
            if (!allowWrite.Checked) return;
            var colors = (Color[])zoneColors.Clone();
            Program.Log("Iluminação: enviando cores das zonas.");
            Run("Enviando as cores das zonas e relendo...", delegate {
                for (int i = 0; i < 4; i++) kb.KbZoneSet(Lighting.Zones[i], colors[i]);
                return new Action(delegate { SetStatus("Cores das 4 zonas aplicadas e conferidas na releitura.", false); ReadAllLater(); });
            });
        }

        void ReadAllLater() { var t = new System.Windows.Forms.Timer { Interval = 300 }; t.Tick += delegate { t.Dispose(); ReadAll(); }; t.Start(); }

        void Run(string message, Func<Action> work) {
            busy = true; UpdateEnabled(); SetStatus(message, false);
            ThreadPool.QueueUserWorkItem(delegate {
                Action done;
                try { done = work(); }
                catch (Exception ex) {
                    string m = ex.Message;
                    Program.Log("Iluminação: " + m);
                    done = new Action(delegate { SetStatus("Erro: " + m, true); });
                }
                try {
                    if (IsHandleCreated) BeginInvoke(new Action(delegate { busy = false; done(); UpdateEnabled(); }));
                } catch (InvalidOperationException) { }
            });
        }

        void SetStatus(string text, bool error) { status.Text = text; status.ForeColor = error ? Color.FromArgb(255, 150, 110) : Theme.Muted; }

        static Color? PickColor(Color start) {
            using (var d = new ColorDialog { Color = start, FullOpen = true }) return d.ShowDialog() == DialogResult.OK ? (Color?)d.Color : null;
        }
        void Add(Control c) { Controls.Add(c); }
        static Panel Card(int x, int y, int w, int h, string title) {
            var p = new Panel { Left = x, Top = y, Width = w, Height = h, BackColor = Theme.Card };
            p.Controls.Add(L(title, 16, 10, w - 32, 22, 9, Theme.Muted, false));
            return p;
        }
        static Panel Swatch(int x, int y, int w, int h) { return new Panel { Left = x, Top = y, Width = w, Height = h, BackColor = Theme.Card, BorderStyle = BorderStyle.FixedSingle }; }
        static Label L(string text, int x, int y, int w, int h, float size, Color color, bool bold) {
            return new Label { Text = text, Left = x, Top = y, Width = w, Height = h, ForeColor = color, BackColor = Color.Transparent, Font = new Font("Segoe UI", size, bold ? FontStyle.Bold : FontStyle.Regular) };
        }
    }
}
