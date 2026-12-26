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

    // Aba "Iluminação". A roda, os campos e a prévia mexem só na tela; o firmware só é
    // chamado pelos botões Aplicar (e só com a escrita liberada).
    public sealed class LightingView : Panel {
        readonly IKeyboardLights kb;
        readonly Label[] current = new Label[4];
        readonly Panel currentSwatch;
        readonly Label currentColorText, rawText, status;
        readonly Panel[] zoneSwatch = new Panel[4];
        readonly Label[] zoneText = new Label[4];
        readonly ColorWheel wheel;
        readonly ValueBar valueBar;
        readonly NumericUpDown red, green, blue, speed, brightness;
        readonly TextBox hex;
        readonly Panel bigSwatch;
        readonly ComboBox target, effect, direction;
        readonly Button[] presetButtons = new Button[5], savedButtons = new Button[5];
        readonly Button saveColor, applyButton, applyZones, readButton;
        readonly KeyboardPreview preview;
        readonly CheckBox allowWrite;
        readonly System.Collections.Generic.List<Control> colorControls = new System.Collections.Generic.List<Control>();

        static readonly Color[] Presets = { Color.FromArgb(0, 174, 199), Color.FromArgb(60, 240, 60), Color.FromArgb(255, 40, 40), Color.FromArgb(160, 0, 255), Color.White };
        readonly Color[] saved = new Color[5];
        Color effectColor = Color.FromArgb(0, 174, 199);
        readonly Color[] zoneColors = { Color.FromArgb(255, 40, 40), Color.FromArgb(60, 240, 60), Color.FromArgb(0, 174, 199), Color.FromArgb(160, 0, 255) };
        double lastHue;          // mantém a matiz quando a cor é cinza (S = 0), para o marcador não pular
        bool syncing, busy, readOnce;

        public LightingView(IKeyboardLights keyboard, bool demo) {
            kb = keyboard;
            BackColor = Theme.Bg; ForeColor = Theme.Ink; AutoScroll = true; Font = new Font("Segoe UI", 10);
            Controls.Add(L("ILUMINAÇÃO DO TECLADO", 24, 8, 500, 26, 12, Theme.Ink, true));
            Controls.Add(L("Experimental: usa a AcerGamingFunction (root\\WMI), a mesma das ventoinhas. A escrita ainda não foi testada no PHN16-72.", 24, 36, 830, 22, 9, Theme.Muted, false));

            // ---- Estado atual ----
            var now = Card(24, 64, 820, 132, "ESTADO ATUAL (LIDO DO TECLADO)");
            string[] names = { "Efeito", "Velocidade", "Brilho", "Direção" };
            for (int i = 0; i < 4; i++) {
                now.Controls.Add(L(names[i], 16 + i * 130, 30, 125, 18, 9, Theme.Muted, false));
                current[i] = L("—", 16 + i * 130, 48, 125, 24, 12, Theme.Ink, false); now.Controls.Add(current[i]);
            }
            now.Controls.Add(L("Cor", 536, 30, 60, 18, 9, Theme.Muted, false));
            currentSwatch = Swatch(536, 50, 30, 20); now.Controls.Add(currentSwatch);
            currentColorText = L("", 572, 50, 110, 22, 9, Theme.Ink, false); now.Controls.Add(currentColorText);
            readButton = Theme.MakeButton("Ler do teclado", 676, 26, 128, 32); readButton.Click += delegate { ReadAll(); }; now.Controls.Add(readButton);
            now.Controls.Add(L("Zonas (clique para editar • ordem física ainda não confirmada)", 16, 78, 460, 18, 9, Theme.Muted, false));
            for (int i = 0; i < 4; i++) {
                int index = i;
                zoneSwatch[i] = Swatch(16 + i * 130, 100, 28, 20); zoneSwatch[i].Cursor = Cursors.Hand;
                zoneText[i] = L(Lighting.Zones[i] + ": —", 48 + i * 130, 101, 84, 22, 8.5f, Theme.Ink, false); zoneText[i].Cursor = Cursors.Hand;
                zoneSwatch[i].Click += delegate { SelectZone(index); };
                zoneText[i].Click += delegate { SelectZone(index); };
                now.Controls.Add(zoneSwatch[i]); now.Controls.Add(zoneText[i]);
            }
            rawText = L("", 540, 104, 270, 18, 7.5f, Theme.Muted, false); rawText.TextAlign = ContentAlignment.TopRight; now.Controls.Add(rawText);
            Controls.Add(now);

            // ---- Cor ----
            var col = Card(24, 208, 820, 340, "COR");
            wheel = new ColorWheel { Left = 16, Top = 36, Width = 232, Height = 232, BackColor = Theme.Card };
            wheel.ColorChanged += delegate { FromWheel(); };
            col.Controls.Add(wheel);
            col.Controls.Add(L("Luminosidade", 16, 272, 120, 18, 8.5f, Theme.Muted, false));
            valueBar = new ValueBar { Left = 16, Top = 290, Width = 232, Height = 28, BackColor = Theme.Card };
            valueBar.ValueChanged += delegate { FromWheel(); };
            col.Controls.Add(valueBar);

            col.Controls.Add(L("Aplicar em", 270, 34, 170, 18, 9, Theme.Muted, false));
            target = new ComboBox { Left = 270, Top = 54, Width = 180, DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Theme.Card, ForeColor = Theme.Ink };
            target.Items.AddRange(new object[] { "Teclado inteiro", "Zona 1", "Zona 2", "Zona 4", "Zona 8" }); target.SelectedIndex = 0;
            target.SelectedIndexChanged += delegate { LoadTargetColor(); UpdateEnabled(); };
            col.Controls.Add(target);
            bigSwatch = new Panel { Left = 270, Top = 92, Width = 180, Height = 70, BorderStyle = BorderStyle.FixedSingle, BackColor = effectColor };
            col.Controls.Add(bigSwatch);
            string[] rgb = { "R", "G", "B" };
            red = Channel(col, rgb[0], 270); green = Channel(col, rgb[1], 332); blue = Channel(col, rgb[2], 394);
            col.Controls.Add(L("Hexadecimal", 270, 226, 120, 18, 9, Theme.Muted, false));
            hex = new TextBox { Left = 270, Top = 246, Width = 120, BackColor = Theme.Bg, ForeColor = Theme.Ink, BorderStyle = BorderStyle.FixedSingle, MaxLength = 7, CharacterCasing = CharacterCasing.Upper, Font = new Font("Consolas", 11) };
            hex.TextChanged += delegate { FromHex(); };
            col.Controls.Add(hex);

            col.Controls.Add(L("Cores rápidas", 474, 34, 150, 18, 9, Theme.Muted, false));
            for (int i = 0; i < 5; i++) {
                int index = i;
                presetButtons[i] = ColorChip(474 + i * 38, 54, Presets[i]);
                presetButtons[i].Click += delegate { SetColor(Presets[index]); };
                col.Controls.Add(presetButtons[i]);
            }
            col.Controls.Add(L("Salvas", 474, 94, 150, 18, 9, Theme.Muted, false));
            LoadSaved();
            for (int i = 0; i < 5; i++) {
                int index = i;
                savedButtons[i] = ColorChip(474 + i * 38, 114, saved[i]);
                savedButtons[i].Click += delegate { if (!saved[index].IsEmpty) SetColor(saved[index]); };
                col.Controls.Add(savedButtons[i]);
            }
            saveColor = Theme.MakeButton("Salvar cor atual", 668, 112, 136, 32); saveColor.Font = new Font("Segoe UI", 9);
            saveColor.Click += delegate { SaveCurrent(); };
            col.Controls.Add(saveColor);
            preview = new KeyboardPreview { Left = 474, Top = 160, Width = 330, Height = 160 };
            col.Controls.Add(preview);
            Controls.Add(col);
            colorControls.AddRange(new Control[] { wheel, valueBar, red, green, blue, hex, saveColor });
            colorControls.AddRange(presetButtons); colorControls.AddRange(savedButtons);

            // ---- Efeito e envio ----
            var fx = Card(24, 560, 820, 112, "EFEITO (TECLADO INTEIRO) E ENVIO");
            fx.Controls.Add(L("Efeito", 16, 32, 160, 18, 9, Theme.Muted, false));
            effect = new ComboBox { Left = 16, Top = 52, Width = 160, DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Theme.Card, ForeColor = Theme.Ink };
            effect.Items.AddRange(Lighting.EffectNames); effect.SelectedIndex = 0; fx.Controls.Add(effect);
            effect.SelectedIndexChanged += delegate { UpdateEnabled(); UpdatePreview(); };
            fx.Controls.Add(L("Velocidade (1–9)", 190, 32, 104, 18, 9, Theme.Muted, false));
            speed = new NumericUpDown { Left = 190, Top = 52, Width = 90, Minimum = 1, Maximum = 9, Value = 5, BackColor = Theme.Bg, ForeColor = Theme.Ink }; fx.Controls.Add(speed);
            fx.Controls.Add(L("Brilho (0–100)", 296, 32, 104, 18, 9, Theme.Muted, false));
            brightness = new NumericUpDown { Left = 296, Top = 52, Width = 90, Minimum = 0, Maximum = 100, Value = 100, BackColor = Theme.Bg, ForeColor = Theme.Ink }; fx.Controls.Add(brightness);
            brightness.ValueChanged += delegate { UpdatePreview(); };
            fx.Controls.Add(L("Direção", 402, 32, 100, 18, 9, Theme.Muted, false));
            direction = new ComboBox { Left = 402, Top = 52, Width = 110, DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Theme.Card, ForeColor = Theme.Ink };
            direction.Items.AddRange(new object[] { "Direita", "Esquerda" }); direction.SelectedIndex = 0; fx.Controls.Add(direction);
            applyButton = Theme.MakeButton("Aplicar", 540, 26, 126, 36); applyButton.Click += delegate { Apply(); }; fx.Controls.Add(applyButton);
            applyZones = Theme.MakeButton("Aplicar 4 zonas", 678, 26, 126, 36); applyZones.Click += delegate { ApplyAllZones(); }; fx.Controls.Add(applyZones);
            fx.Controls.Add(L("Aplicar envia ao destino de \"Aplicar em\".", 540, 70, 270, 30, 8.5f, Theme.Muted, false));
            Controls.Add(fx);

            // ---- Trava de escrita ----
            allowWrite = new CheckBox { Left = 24, Top = 682, Width = 820, Height = 26, ForeColor = Theme.Ink, Font = new Font("Segoe UI", 10) };
            bool dateOk = demo || DateTime.Today >= Lighting.WriteAllowedFrom;
            allowWrite.Text = dateOk ? "Permitir enviar ao teclado (experimental: grava, relê e confere)"
                                     : "Envio ao teclado bloqueado até 02/01/2027 (teste de quedas do PC em andamento). A roda e a prévia funcionam.";
            allowWrite.Enabled = dateOk && kb != null;
            allowWrite.CheckedChanged += delegate { if (allowWrite.Checked) Program.Log("Iluminação: escrita experimental liberada pelo usuário."); UpdateEnabled(); };
            Controls.Add(allowWrite);
            status = L(kb == null ? "Iluminação indisponível neste modo." : "", 24, 712, 820, 40, 10, Theme.Muted, false); Controls.Add(status);

            LoadTargetColor();
            UpdateEnabled();
        }

        public void OnShown() { if (!readOnce) { readOnce = true; ReadAll(); } }

        // ---------- cor: uma só entrada para tudo, sem laço de eventos ----------
        int TargetZone { get { return target.SelectedIndex - 1; } }   // -1 = teclado inteiro
        Color CurrentColor { get { return TargetZone < 0 ? effectColor : zoneColors[TargetZone]; } }

        void SetColor(Color c) {
            c = Color.FromArgb(c.R, c.G, c.B);
            if (TargetZone < 0) effectColor = c; else zoneColors[TargetZone] = c;
            double h, s, v; ColorMath.ToHsv(c, out h, out s, out v);
            if (s <= 0 || v <= 0) h = lastHue; else lastHue = h;
            ShowColor(c, h, s, v);
        }
        void FromWheel() {
            if (syncing) return;
            double h = wheel.Hue, s = wheel.Saturation, v = valueBar.Value;
            lastHue = h;
            var c = ColorMath.FromHsv(h, s, v);
            if (TargetZone < 0) effectColor = c; else zoneColors[TargetZone] = c;
            ShowColor(c, h, s, v);
        }
        void FromChannels() {
            if (syncing) return;
            SetColor(Color.FromArgb((int)red.Value, (int)green.Value, (int)blue.Value));
        }
        void FromHex() {
            if (syncing) return;
            Color c;
            if (ColorMath.TryHex(hex.Text, out c)) SetColor(c);
        }
        // Atualiza todos os controles de cor com 'syncing' ligado: nenhum deles dispara outra atualização.
        void ShowColor(Color c, double h, double s, double v) {
            syncing = true;
            try {
                wheel.SetHsv(h, s, v); valueBar.SetHsv(h, s, v);
                if (red.Value != c.R) red.Value = c.R;
                if (green.Value != c.G) green.Value = c.G;
                if (blue.Value != c.B) blue.Value = c.B;
                string hx = ColorMath.ToHex(c);
                Color typed;
                if (!(hex.Focused && ColorMath.TryHex(hex.Text, out typed) && typed.ToArgb() == c.ToArgb())) hex.Text = hx;
                bigSwatch.BackColor = c;
            } finally { syncing = false; }
            UpdatePreview();
        }
        void LoadTargetColor() { SetColor(CurrentColor); }

        void SelectZone(int index) {
            target.SelectedIndex = index + 1;   // dispara LoadTargetColor
            if (zoneSwatch[index].BackColor != Theme.Card) { zoneColors[index] = zoneSwatch[index].BackColor; LoadTargetColor(); }
        }

        void UpdatePreview() {
            int e = effect.SelectedIndex;
            if (TargetZone < 0) {
                preview.Rainbow = !Lighting.UsesColor(e);
                for (int i = 0; i < 4; i++) preview.Bands[i] = effectColor;
                preview.Highlight = -1;
                preview.Brightness = (double)brightness.Value / 100;
                preview.Caption = "Prévia: teclado inteiro • " + Lighting.EffectName(e) + (preview.Rainbow ? " (cores do próprio efeito)" : "");
            } else {
                preview.Rainbow = false;
                for (int i = 0; i < 4; i++) preview.Bands[i] = zoneColors[i];
                preview.Highlight = TargetZone;
                preview.Brightness = 1;
                preview.Caption = "Prévia: cores por zona • zona " + Lighting.Zones[TargetZone] + " selecionada";
            }
            preview.Invalidate();
        }

        void UpdateEnabled() {
            int e = effect.SelectedIndex;
            bool colorOn = TargetZone >= 0 || Lighting.UsesColor(e);
            foreach (var c in colorControls) c.Enabled = colorOn;
            speed.Enabled = Lighting.UsesMotion(e); direction.Enabled = Lighting.UsesMotion(e);
            bool write = allowWrite.Checked && allowWrite.Enabled && kb != null && !busy;
            applyButton.Enabled = write; applyZones.Enabled = write;
            readButton.Enabled = kb != null && !busy;
        }

        // ---------- cores salvas ----------
        static string SavedFile { get { return System.IO.Path.Combine(Program.DataDir, "cores-salvas.txt"); } }
        void LoadSaved() {
            try {
                if (!System.IO.File.Exists(SavedFile)) return;
                string[] lines = System.IO.File.ReadAllLines(SavedFile);
                for (int i = 0; i < Math.Min(5, lines.Length); i++) { Color c; if (ColorMath.TryHex(lines[i], out c)) saved[i] = c; }
            } catch { }
        }
        void SaveCurrent() {
            Color c = CurrentColor;
            for (int i = 4; i > 0; i--) saved[i] = saved[i - 1];
            saved[0] = c;
            for (int i = 0; i < 5; i++) PaintChip(savedButtons[i], saved[i]);
            try {
                System.IO.Directory.CreateDirectory(Program.DataDir);
                var lines = new System.Collections.Generic.List<string>();
                foreach (var s in saved) if (!s.IsEmpty) lines.Add(ColorMath.ToHex(s));
                System.IO.File.WriteAllLines(SavedFile, lines.ToArray());
            } catch (Exception ex) { Program.Log("Cores salvas: " + ex.Message); }
        }

        // ---------- leitura e escrita (só aqui o firmware é chamado) ----------
        void ReadAll() {
            if (kb == null || busy) return;
            Run("Lendo o teclado...", delegate {
                var st = kb.KbGet();
                var z = new Color[4];
                string zoneError = null;
                for (int i = 0; i < 4; i++) {
                    try { z[i] = kb.KbZoneGet(Lighting.Zones[i]); }
                    catch (Exception ex) { z[i] = Color.Empty; zoneError = ex.Message; }
                }
                return new Action(delegate {
                    ShowState(st, z);
                    SetStatus(zoneError == null ? "Leitura feita às " + DateTime.Now.ToString("HH:mm:ss") + "." : "Efeito lido; zonas com erro: " + zoneError, zoneError != null);
                });
            });
        }

        void ShowState(KbState st, Color[] zones) {
            current[0].Text = Lighting.EffectName(st.Effect);
            current[1].Text = Lighting.UsesMotion(st.Effect) ? st.Speed.ToString() : "—";
            current[2].Text = st.Brightness + " %";
            current[3].Text = !Lighting.UsesMotion(st.Effect) ? "—" : st.Direction == 1 ? "Direita" : st.Direction == 2 ? "Esquerda" : st.Direction.ToString();
            bool color = Lighting.UsesColor(st.Effect);
            currentSwatch.BackColor = color ? Color.FromArgb(st.R, st.G, st.B) : Theme.Card;
            currentColorText.Text = color ? string.Format("{0}, {1}, {2}", st.R, st.G, st.B) : "do efeito";
            rawText.Text = "bytes: " + Lighting.Hex(st.Raw);
            for (int i = 0; i < 4; i++) {
                zoneSwatch[i].BackColor = zones[i].IsEmpty ? Theme.Card : zones[i];
                zoneText[i].Text = Lighting.Zones[i] + ": " + (zones[i].IsEmpty ? "erro" : ColorMath.ToHex(zones[i]));
                if (!zones[i].IsEmpty) zoneColors[i] = zones[i];
            }
            // Os controles passam a partir do que está no teclado.
            if (st.Effect >= 0 && st.Effect < Lighting.EffectNames.Length) effect.SelectedIndex = st.Effect;
            if (st.Speed >= 1 && st.Speed <= 9) speed.Value = st.Speed;
            brightness.Value = Math.Min(100, Math.Max(0, st.Brightness));
            if (st.Direction == 1 || st.Direction == 2) direction.SelectedIndex = st.Direction - 1;
            if (color) effectColor = Color.FromArgb(st.R, st.G, st.B);
            LoadTargetColor(); UpdateEnabled();
        }

        void Apply() {
            if (!allowWrite.Checked || !allowWrite.Enabled) return;
            if (TargetZone >= 0) { ApplyZone(new[] { TargetZone }); return; }
            var wanted = Lighting.Normalize(new KbState {
                Effect = effect.SelectedIndex, Speed = (int)speed.Value, Brightness = (int)brightness.Value,
                Direction = direction.SelectedIndex + 1, R = effectColor.R, G = effectColor.G, B = effectColor.B
            });
            try { Lighting.Validate(wanted); } catch (Exception ex) { SetStatus("Pedido inválido: " + ex.Message, true); return; }
            Program.Log("Iluminação: enviando efeito " + Lighting.EffectName(wanted.Effect) + " (" + Lighting.Hex(Lighting.SetPacket(wanted)) + ").");
            Run("Enviando o efeito e relendo...", delegate {
                kb.KbSet(wanted);
                return new Action(delegate { SetStatus("Efeito " + Lighting.EffectName(wanted.Effect) + " aplicado e conferido na releitura.", false); ReadAllLater(); });
            });
        }
        void ApplyAllZones() { if (allowWrite.Checked && allowWrite.Enabled) ApplyZone(new[] { 0, 1, 2, 3 }); }
        void ApplyZone(int[] indexes) {
            var colors = (Color[])zoneColors.Clone();
            Program.Log("Iluminação: enviando cor de " + indexes.Length + " zona(s).");
            Run("Enviando a cor e relendo...", delegate {
                foreach (int i in indexes) kb.KbZoneSet(Lighting.Zones[i], colors[i]);
                return new Action(delegate { SetStatus((indexes.Length == 1 ? "Cor da zona " + Lighting.Zones[indexes[0]] : "Cores das 4 zonas") + " aplicada(s) e conferida(s) na releitura.", false); ReadAllLater(); });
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
                try { if (IsHandleCreated) BeginInvoke(new Action(delegate { busy = false; done(); UpdateEnabled(); })); }
                catch (InvalidOperationException) { }
            });
        }

        void SetStatus(string text, bool error) { status.Text = text; status.ForeColor = error ? Color.FromArgb(255, 150, 110) : Theme.Muted; }

        // ---------- auxiliares de layout ----------
        NumericUpDown Channel(Panel p, string name, int x) {
            p.Controls.Add(L(name, x, 170, 50, 18, 9, Theme.Muted, false));
            var n = new NumericUpDown { Left = x, Top = 190, Width = 56, Minimum = 0, Maximum = 255, BackColor = Theme.Bg, ForeColor = Theme.Ink };
            n.ValueChanged += delegate { FromChannels(); };
            p.Controls.Add(n); return n;
        }
        static Button ColorChip(int x, int y, Color c) {
            var b = new Button { Left = x, Top = y, Width = 32, Height = 32, FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand, Text = "" };
            PaintChip(b, c); return b;
        }
        static void PaintChip(Button b, Color c) {
            b.BackColor = c.IsEmpty ? Theme.Card : c;
            b.FlatAppearance.BorderColor = c.IsEmpty ? Theme.Grid : Color.FromArgb(90, 110, 130);
            b.FlatAppearance.BorderSize = 1;
            b.Text = c.IsEmpty ? "+" : ""; b.ForeColor = Theme.Muted;
        }
        static Panel Card(int x, int y, int w, int h, string title) {
            var p = new Panel { Left = x, Top = y, Width = w, Height = h, BackColor = Theme.Card };
            p.Controls.Add(L(title, 16, 8, w - 32, 20, 9, Theme.Muted, false));
            return p;
        }
        static Panel Swatch(int x, int y, int w, int h) { return new Panel { Left = x, Top = y, Width = w, Height = h, BackColor = Theme.Card, BorderStyle = BorderStyle.FixedSingle }; }
        static Label L(string text, int x, int y, int w, int h, float size, Color color, bool bold) {
            return new Label { Text = text, Left = x, Top = y, Width = w, Height = h, ForeColor = color, BackColor = Color.Transparent, Font = new Font("Segoe UI", size, bold ? FontStyle.Bold : FontStyle.Regular) };
        }
    }
}
