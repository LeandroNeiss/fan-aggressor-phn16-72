using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

namespace FanAggressor {
    public sealed class MainForm : Form {
        readonly bool demo;
        readonly object sync = new object();
        Settings requested = new Settings();
        Reading reading;
        string status = "Conectando aos sensores Acer...";
        string notice;
        readonly Stopwatch conflictQuiet = new Stopwatch();
        readonly int initialConflictDelay;
        int conflictDelay, nextConflictDelay;
        bool connected, failed;
        volatile bool stopping, suspended;
        bool exitRequested, trayHintShown;
        readonly ManualResetEvent wake = new ManualResetEvent(false);
        Thread worker;
        Telemetry telemetry;
        Label ramLabel, subtitle;
        string SubtitleText { get { return "Windows 11  /  Acer Predator PHN16-72" + (demo ? "  /  DADOS SIMULADOS" : ""); } }
        // Só consulta o estado do driver inpoutx64 (o programa não o usa nem o altera).
        void CheckInpout() {
            if (demo) return;
            System.Threading.ThreadPool.QueueUserWorkItem(delegate {
                bool running = Boots.InpoutRunning();
                try {
                    if (IsHandleCreated) BeginInvoke(new Action(delegate {
                        if (running && !inpoutWarned) Program.Log("Aviso: o driver inpoutx64 está em execução.");
                        inpoutWarned = running;
                        subtitle.Text = SubtitleText + (running ? "   •   ⚠ driver inpoutx64 em execução" : "");
                        subtitle.ForeColor = running ? Color.FromArgb(255, 176, 32) : Muted;
                    }));
                } catch (InvalidOperationException) { }
            });
        }
        bool inpoutWarned;
        Label cpuDetail, gpuDetail;
        CheckBox autostartBox;
        bool autostartUpdating, startupApply;
        Mode lastApplied = Mode.Monitor;
        // Iniciado pelo Windows (--tray): abre direto na bandeja, sem mostrar a janela.
        public bool StartInTray;
        Controller controller;
        IHardware hardware;
        Guard guard;
        ComboBox mode;
        NumericUpDown cpu, gpu, cpuOffset, gpuOffset, engage, release;
        readonly NumericUpDown[] curve = new NumericUpDown[5], temperatures = new NumericUpDown[5];
        Label cpuRead, gpuRead, state;
        Button apply;
        readonly NotifyIcon trayIcon;
        readonly ContextMenuStrip trayMenu;
        System.Windows.Forms.Timer timer;
        readonly Stopwatch readingAge = new Stopwatch();
        readonly History history;
        HistoryView historyView;
        TableLayoutPanel controlPage;
        Button controlTab, historyTab, lightingTab;
        LightingView lightingView;
        readonly Button[] profileButtons = new Button[Profiles.Order.Length];
        Label profileLabel;
        readonly ToolTip tips = new ToolTip();
        ProfileInfo profile;
        bool profileUnavailable, profileBusy;
        int profileRequest = -1, profilePollCountdown;
        string profileMessage;
        readonly Stopwatch profileMessageAge = new Stopwatch();
        public static Icon AppIcon = LoadIcon();
        static readonly Color Bg = Color.FromArgb(17, 23, 34), Card = Color.FromArgb(27, 36, 50), Ink = Color.FromArgb(230, 237, 245), Muted = Color.FromArgb(161, 177, 196), Accent = Color.FromArgb(77, 220, 185);
        public MainForm(bool demo) : this(demo, null, 30000) {}
        internal MainForm(bool demo, IHardware testHardware, int conflictDelayMs) {
            this.demo = demo;
            initialConflictDelay = nextConflictDelay = conflictDelayMs;
            hardware = testHardware ?? (demo ? (IHardware)new DemoHardware() : new HardwareTransport());
            Text = "Fan Aggressor • Windows" + (demo ? " • DEMONSTRAÇÃO" : "");
            Font = new Font("Segoe UI", 10); BackColor = Bg; ForeColor = Ink;
            if (AppIcon != null) Icon = AppIcon;
            AutoScaleMode = AutoScaleMode.Dpi; ClientSize = new Size(885, 906); MinimumSize = new Size(900, 640); StartPosition = FormStartPosition.CenterScreen;
            history = new History(demo || testHardware != null ? null : Path.Combine(Program.DataDir, "historico"));
            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 10, Padding = new Padding(24, 8, 24, 24), AutoScroll = true };
            controlPage = root;
            int[] heights = { 65, 118, 74, 68, 104, 77, 144, 61, 53, 39 };
            foreach (int h in heights) root.RowStyles.Add(new RowStyle(SizeType.Absolute, h));
            Controls.Add(root);
            var title = new Panel { Dock = DockStyle.Fill };
            title.Controls.Add(Label("FAN AGGRESSOR", 0, 0, 420, 34, 22, Ink));
            subtitle = Label(SubtitleText, 1, 39, 620, 24, 10, Muted); title.Controls.Add(subtitle);
            ramLabel = Label("RAM   — / — GB\nVIRTUAL   — / — GB", 400, 0, 437, 40, 11, Ink);
            ramLabel.TextAlign = ContentAlignment.TopRight; title.Controls.Add(ramLabel); root.Controls.Add(title);
            trayMenu = new ContextMenuStrip();
            trayMenu.Items.Add("Abrir Fan Aggressor", null, delegate { RestoreFromTray(); });
            trayMenu.Items.Add(new ToolStripSeparator());
            trayMenu.Items.Add("Fechar Fan Aggressor (devolve o controle à Acer)", null, delegate { ExitApplication(); });
            trayIcon = new NotifyIcon {
                Icon = AppIcon ?? SystemIcons.Application,
                Text = demo ? "Fan Aggressor (demonstração)" : "Fan Aggressor",
                ContextMenuStrip = trayMenu
            };
            trayIcon.MouseDoubleClick += delegate(object sender, MouseEventArgs e) {
                if (e.Button == MouseButtons.Left) RestoreFromTray();
            };
            var sensors = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2 };
            sensors.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50)); sensors.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            cpuRead = SensorCard(sensors, "CPU", out cpuDetail); gpuRead = SensorCard(sensors, "GPU", out gpuDetail); root.Controls.Add(sensors);
            root.Controls.Add(BuildProfileRow());
            var modes = new Panel { Dock = DockStyle.Fill };
            modes.Controls.Add(Label("MODO DE CONTROLE", 0, 6, 300, 24, 9, Muted));
            mode = new ComboBox { Left = 0, Top = 32, Width = 440, DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Card, ForeColor = Ink };
            mode.Items.AddRange(new object[] { "Somente monitorar", "Automático Acer", "Híbrido com reforço", "Manual • CPU e GPU", "Máximo", "Curva por temperatura" }); mode.SelectedIndex = 0; modes.Controls.Add(mode);
            apply = Button("Aplicar controle", 462, 25, 170, 38); apply.Enabled = demo; apply.Click += Apply; modes.Controls.Add(apply);
            var auto = Button("Voltar ao automático", 645, 25, 164, 38); auto.Click += delegate { mode.SelectedIndex = 1; Apply(null, EventArgs.Empty); }; modes.Controls.Add(auto); root.Controls.Add(modes);
            var manual = new Panel { Dock = DockStyle.Fill, BackColor = Card, Padding = new Padding(12) };
            manual.Controls.Add(Label("VELOCIDADES E REFORÇO", 16, 10, 600, 24, 9, Muted));
            cpu = Number(manual, "CPU manual (%)", 16, 45, 30, 100, 60);
            gpu = Number(manual, "GPU manual (%)", 211, 45, 30, 100, 60);
            cpuOffset = Number(manual, "Reforço CPU (+p.p.)", 406, 45, 0, 50, 15);
            gpuOffset = Number(manual, "Reforço GPU (+p.p.)", 601, 45, 0, 50, 15); root.Controls.Add(manual);
            var thresholds = new Panel { Dock = DockStyle.Fill };
            engage = Number(thresholds, "Ativar híbrido (°C)", 16, 9, 43, 85, 70);
            release = Number(thresholds, "Voltar ao auto (°C)", 211, 9, 40, 82, 65);
            thresholds.Controls.Add(Label("Híbrido: usa uma estimativa inicial por RPM e\na curva abaixo; não lê a curva interna da Acer.", 406, 27, 390, 52, 9, Muted)); root.Controls.Add(thresholds);
            var curves = new Panel { Dock = DockStyle.Fill, BackColor = Card };
            curves.Controls.Add(Label("CURVA POR TEMPERATURA", 16, 8, 350, 24, 9, Muted));
            curves.Controls.Add(Label("Escolha até 85 °C para atingir 100%.", 490, 8, 320, 24, 9, Muted));
            curves.Controls.Add(Label("Temperatura (°C)", 16, 69, 120, 24, 9, Muted));
            curves.Controls.Add(Label("Velocidade (%)", 16, 106, 120, 24, 9, Muted));
            var defaults = new Settings();
            for (int i = 0; i < temperatures.Length; i++) {
                int x = 155 + i * 132;
                curves.Controls.Add(Label("Ponto " + (i + 1), x, 41, 110, 22, 9, Muted));
                temperatures[i] = Numeric(curves, x, 66, 108, 25, 85, defaults.Temperatures[i], "Temperatura do ponto " + (i + 1) + " em °C");
                curve[i] = Numeric(curves, x, 103, 108, 30, 100, defaults.Points[i], "Velocidade do ponto " + (i + 1) + " em %");
            }
            curve[4].ReadOnly = true;
            curve[4].Minimum = curve[4].Maximum = 100;
            root.Controls.Add(curves);
            var actions = new Panel { Dock = DockStyle.Fill };
            var save = Button("Salvar ajustes", 0, 12, 155, 36); save.Click += Save; actions.Controls.Add(save);
            var max = Button("Ventilação máxima", 168, 12, 175, 36); max.Click += delegate { mode.SelectedIndex = 4; Apply(null, EventArgs.Empty); }; actions.Controls.Add(max);
            actions.Controls.Add(Label("A partir de 90 °C: máximo no modo manual, híbrido ou curva.\nO X oculta na bandeja. Para fechar: botão direito no ícone da bandeja.", 363, 9, 455, 48, 9, Muted)); root.Controls.Add(actions);
            state = new Label { Dock = DockStyle.Fill, ForeColor = Accent, Text = status, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(12), BackColor = Card }; root.Controls.Add(state);
            var footer = new Panel { Dock = DockStyle.Fill };
            autostartBox = new CheckBox { Text = "Iniciar com o Windows (na bandeja)", Dock = DockStyle.Right, Width = 270, ForeColor = Ink, TextAlign = ContentAlignment.MiddleLeft, Enabled = false, Cursor = Cursors.Hand };
            tips.SetToolTip(autostartBox, "Cria uma tarefa agendada que abre o Fan Aggressor na bandeja ao entrar no Windows, já com o último modo aplicado.");
            autostartBox.CheckedChanged += AutostartChanged;
            footer.Controls.Add(new Label { Dock = DockStyle.Fill, Text = "Ao abrir, o último modo aplicado é retomado. Evite ajustar pelo PredatorSense ao mesmo tempo.", ForeColor = Muted, Font = new Font("Segoe UI", 9), TextAlign = ContentAlignment.MiddleLeft });
            footer.Controls.Add(autostartBox);
            root.Controls.Add(footer);
            BuildTabs();
            history.LoadAsync(delegate { try { if (IsHandleCreated) BeginInvoke(new Action(delegate { historyView.RefreshNow(); })); } catch (InvalidOperationException) {} });
            if (!demo) LoadSettings();
            telemetry = new Telemetry(delegate { lock (sync) return reading != null && !reading.GpuOff && readingAge.ElapsedMilliseconds < 6000 && !failed; }, demo);
            if (!demo) new Thread(delegate() {
                bool enabled = false;
                try { Autostart.RefreshPathIfEnabled(); string ignored; enabled = Autostart.IsEnabled(out ignored); }
                catch (Exception e) { Program.Log("Início automático: " + e.Message); }
                try { BeginInvoke(new Action(delegate { autostartUpdating = true; autostartBox.Checked = enabled; autostartUpdating = false; autostartBox.Enabled = true; })); } catch (InvalidOperationException) {}
            }) { IsBackground = true }.Start();
            mode.SelectedIndexChanged += delegate { RefreshEnabled(); }; RefreshEnabled();
            timer = new System.Windows.Forms.Timer { Interval = 500 }; timer.Tick += RefreshDisplay; timer.Start();
            HandleCreated += delegate { CheckInpout(); };
            var inpoutTimer = new System.Windows.Forms.Timer { Interval = 60000 }; inpoutTimer.Tick += delegate { CheckInpout(); }; inpoutTimer.Start();
            FormClosing += ClosingForm;
            SystemEvents.PowerModeChanged += PowerChanged; SystemEvents.SessionEnding += SessionEnding;
            worker = new Thread(Work) { IsBackground = true, Name = "Acer fan monitor" }; worker.Start();
        }
        Panel BuildProfileRow() {
            var panel = new Panel { Dock = DockStyle.Fill };
            panel.Controls.Add(Label("PERFIL DE ENERGIA ACER", 0, 6, 260, 22, 9, Muted));
            profileLabel = Label("Lendo o perfil atual...", 262, 6, 548, 22, 9, Muted);
            profileLabel.TextAlign = ContentAlignment.TopRight;
            panel.Controls.Add(profileLabel);
            string[] hints = {
                "Eco: menor consumo e menos calor; desempenho reduzido.",
                "Silencioso: ventoinhas mais baixas; limita a potência.",
                "Balanceado: padrão para o dia a dia.",
                "Desempenho: mais potência para CPU e GPU; esquenta mais.",
                "Turbo: potência máxima; é o que mais esquenta. A Acer costuma colocar as ventoinhas no máximo."
            };
            for (int i = 0; i < Profiles.Order.Length; i++) {
                int value = Profiles.Order[i];
                var b = Button(Profiles.Name(value), i * 164, 32, 154, 36);
                b.Enabled = false;
                b.Click += delegate { RequestProfile(value); };
                tips.SetToolTip(b, hints[i]);
                profileButtons[i] = b; panel.Controls.Add(b);
            }
            return panel;
        }
        void RequestProfile(int value) {
            lock (sync) {
                if (profileBusy || profileUnavailable || (profile != null && profile.Current == value)) return;
                profileRequest = value; profileBusy = true; profileMessage = null;
            }
            wake.Set();
        }
        // Roda na thread de monitoramento: aplica um pedido pendente e relê o perfil a cada ~10 s
        // (ele também muda pelo botão de modo do teclado ou pelo PredatorSense).
        void ProfileCycle() {
            int request;
            lock (sync) { request = profileRequest; profileRequest = -1; }
            if (request < 0 && --profilePollCountdown > 0) return;
            profilePollCountdown = 5;
            try {
                if (request >= 0) {
                    hardware.SetProfile(request);
                    controller.ExternalChangeExpected();
                    Program.Log("Perfil de energia alterado para " + Profiles.Name(request) + ".");
                }
                var p = hardware.GetProfile();
                if (profile == null || profile.SupportedMask != p.SupportedMask)
                    Program.Log("Perfil de energia: atual " + Profiles.Name(p.Current) + "; firmware informa aceitos " + AcceptedNames(p.SupportedMask) + " (0x" + p.SupportedMask.ToString("X2") + ").");
                lock (sync) {
                    profile = p; profileUnavailable = false; profileBusy = false;
                    if (request >= 0) { profileMessage = "Perfil " + Profiles.Name(p.Current) + " aplicado."; profileMessageAge.Restart(); }
                }
            } catch (Exception e) {
                Program.Log("Perfil de energia: " + e.Message);
                lock (sync) {
                    profileBusy = false;
                    if (request >= 0) {
                        profileMessage = e.Message + (OnBattery() ? " Na bateria a Acer costuma aceitar só Eco e Balanceado; ligue o carregador." : "");
                        profileMessageAge.Restart(); profilePollCountdown = 1;
                    }
                    else { profileUnavailable = true; profilePollCountdown = 30; }
                }
            }
        }
        void RefreshProfile(bool online) {
            bool battery = OnBattery();
            if (profileMessage != null && profileMessageAge.ElapsedMilliseconds > 10000) profileMessage = null;
            for (int i = 0; i < profileButtons.Length; i++) {
                int value = Profiles.Order[i];
                bool current = profile != null && profile.Current == value;
                var b = profileButtons[i];
                b.Enabled = online && !profileUnavailable && !profileBusy;
                b.BackColor = current ? Accent : Color.FromArgb(40, 58, 72);
                b.ForeColor = current ? Bg : Ink;
            }
            string text;
            if (profileUnavailable) text = "Não foi possível ler o perfil neste firmware. As ventoinhas seguem funcionando.";
            else if (profileBusy) text = "Aplicando o perfil...";
            else if (profile == null) text = "Lendo o perfil atual...";
            else text = profileMessage ?? ("Atual: " + Profiles.Name(profile.Current) + (battery ? "  •  na bateria a Acer libera menos perfis" : ""));
            profileLabel.Text = text;
            profileLabel.ForeColor = profileMessage != null && profileMessage.StartsWith("O firmware") ? Color.Salmon : Muted;
            tips.SetToolTip(profileLabel, profileMessage ?? "");
        }
        static string AcceptedNames(int mask) {
            var names = new List<string>();
            foreach (int v in Profiles.Order) if (Profiles.Supported(mask, v)) names.Add(Profiles.Name(v));
            return names.Count == 0 ? "nenhum" : string.Join(", ", names.ToArray());
        }
        protected override void SetVisibleCore(bool value) {
            if (StartInTray && value && !IsHandleCreated) {
                StartInTray = false;
                CreateHandle();
                trayIcon.Visible = true; ShowInTaskbar = false;
                value = false;
            }
            base.SetVisibleCore(value);
        }
        static bool OnBattery() {
            try { return SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Offline; } catch { return false; }
        }
        static Icon LoadIcon() {
            try {
                using (var stream = typeof(MainForm).Assembly.GetManifestResourceStream("FanAggressor.fan.ico"))
                    return stream == null ? null : new Icon(stream);
            } catch { return null; }
        }
        void BuildTabs() {
            historyView = new HistoryView(history) { Dock = DockStyle.Fill, Visible = false };
            lightingView = new LightingView(hardware as IKeyboardLights, demo) { Dock = DockStyle.Fill, Visible = false };
            var bar = new Panel { Dock = DockStyle.Top, Height = 50, BackColor = Bg };
            controlTab = TabButton("Controle", 24); historyTab = TabButton("Histórico", 162); lightingTab = TabButton("Iluminação", 300);
            controlTab.Click += delegate { ShowTab(0); };
            historyTab.Click += delegate { ShowTab(1); };
            lightingTab.Click += delegate { ShowTab(2); };
            bar.Controls.Add(controlTab); bar.Controls.Add(historyTab); bar.Controls.Add(lightingTab);
            bar.Paint += delegate(object sender, PaintEventArgs e) {
                using (var line = new Pen(Color.FromArgb(42, 54, 70))) e.Graphics.DrawLine(line, 24, bar.Height - 1, bar.Width - 24, bar.Height - 1);
                var active = historyView.Visible ? historyTab : lightingView.Visible ? lightingTab : controlTab;
                using (var accent = new SolidBrush(Accent)) e.Graphics.FillRectangle(accent, active.Left, bar.Height - 3, active.Width, 3);
            };
            Controls.Add(historyView); Controls.Add(lightingView); Controls.Add(bar);
            controlPage.BringToFront(); historyView.BringToFront(); lightingView.BringToFront();
            ShowTab(0);
        }
        Button TabButton(string text, int x) {
            var b = new Button { Text = text, Left = x, Top = 10, Width = 130, Height = 36, FlatStyle = FlatStyle.Flat, BackColor = Bg, ForeColor = Muted, Cursor = Cursors.Hand, Font = new Font("Segoe UI", 10.5f) };
            b.FlatAppearance.BorderSize = 0; b.FlatAppearance.MouseOverBackColor = Card; b.FlatAppearance.MouseDownBackColor = Card;
            return b;
        }
        void ShowTab(int tab) {
            historyView.Visible = tab == 1; lightingView.Visible = tab == 2; controlPage.Visible = tab == 0;
            var tabs = new[] { controlTab, historyTab, lightingTab };
            for (int i = 0; i < tabs.Length; i++) {
                tabs[i].ForeColor = i == tab ? Ink : Muted;
                tabs[i].Font = new Font("Segoe UI", 10.5f, i == tab ? FontStyle.Bold : FontStyle.Regular);
            }
            if (controlTab.Parent != null) controlTab.Parent.Invalidate();
            if (tab == 1) historyView.RefreshNow();
            if (tab == 2) lightingView.OnShown();
        }
        static Label Label(string text, int x, int y, int w, int h, float size, Color color) { return new Label { Text = text, Left = x, Top = y, Width = w, Height = h, ForeColor = color, Font = new Font("Segoe UI", size) }; }
        static Button Button(string text, int x, int y, int w, int h) { var b = new Button { Text = text, Left = x, Top = y, Width = w, Height = h, BackColor = Color.FromArgb(40, 58, 72), ForeColor = Ink, FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand }; b.FlatAppearance.BorderColor = Color.FromArgb(65, 88, 106); return b; }
        static NumericUpDown Number(Panel p, string name, int x, int y, int min, int max, int value) {
            p.Controls.Add(Label(name, x, y, 175, 24, 9, Muted));
            return Numeric(p, x, y + 25, 130, min, max, value, name);
        }
        static NumericUpDown Numeric(Panel p, int x, int y, int width, int min, int max, int value, string name) {
            var n = new NumericUpDown { Left = x, Top = y, Width = width, Minimum = min, Maximum = max, Value = value, BackColor = Bg, ForeColor = Ink, BorderStyle = BorderStyle.FixedSingle, AccessibleName = name }; p.Controls.Add(n); return n;
        }
        static Label SensorCard(TableLayoutPanel p, string name, out Label detail) {
            var card = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 12, 10), BackColor = Card };
            card.Controls.Add(Label(name + "  /  TEMPERATURA E ROTAÇÃO", 16, 10, 370, 23, 9, Muted));
            var value = Label("— °C   /   — RPM", 16, 36, 390, 40, 22, Ink); card.Controls.Add(value);
            detail = Label("— %   •   — MHz   •   — W", 18, 78, 390, 26, 12, Muted); card.Controls.Add(detail);
            p.Controls.Add(card); return value;
        }
        static string Detail(int pct, int mhz, double watts) {
            return (pct >= 0 ? pct + " %" : "— %") + "   •   " + (mhz >= 0 ? mhz + " MHz" : "— MHz") + "   •   " + (watts >= 0 ? watts.ToString("0.0", System.Globalization.CultureInfo.GetCultureInfo("pt-BR")) + " W" : "— W");
        }
        Settings ReadSettings() {
            var s = new Settings { Mode = (Mode)mode.SelectedIndex, Cpu = (int)cpu.Value, Gpu = (int)gpu.Value, CpuOffset = (int)cpuOffset.Value, GpuOffset = (int)gpuOffset.Value, Engage = (int)engage.Value, Release = (int)release.Value };
            for (int i = 0; i < temperatures.Length; i++) { s.Temperatures[i] = (int)temperatures[i].Value; s.Points[i] = (int)curve[i].Value; }
            s.Validate(); return s;
        }
        void RefreshEnabled() {
            cpu.Enabled = gpu.Enabled = mode.SelectedIndex == 3;
            cpuOffset.Enabled = gpuOffset.Enabled = engage.Enabled = release.Enabled = mode.SelectedIndex == 2;
            bool usesCurve = mode.SelectedIndex == 2 || mode.SelectedIndex == 5;
            for (int i = 0; i < temperatures.Length; i++) temperatures[i].Enabled = usesCurve;
            for (int i = 0; i < curve.Length - 1; i++) curve[i].Enabled = usesCurve;
        }
        void Apply(object sender, EventArgs e) { ApplySelected(false); }
        void ApplySelected(bool silent) {
            try {
                Settings s;
                // Emergency/auto actions must remain available even if the editable curve is invalid.
                if (mode.SelectedIndex == 0 || mode.SelectedIndex == 1 || mode.SelectedIndex == 4) s = new Settings { Mode = (Mode)mode.SelectedIndex };
                else s = ReadSettings();
                lock (sync) {
                    if (!connected || failed || suspended || readingAge.ElapsedMilliseconds > 6000) throw new InvalidOperationException("Aguarde a conexão com os sensores. " + status);
                    requested = s;
                    notice = null;
                    nextConflictDelay = initialConflictDelay;
                    status = silent ? "Retomando o último modo: " + mode.Text + "..." : "Aplicando...";
                }
                wake.Set();
                lastApplied = s.Mode;
                if (!demo) PersistMode(s.Mode);
            } catch (Exception ex) {
                if (silent) Program.Log("Retomar o último modo: " + ex.Message);
                else MessageBox.Show(this, ex.Message, "Fan Aggressor", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }
        // Guarda o modo aplicado para ser retomado ao abrir. Mantém os ajustes já salvos se os da tela forem inválidos.
        void PersistMode(Mode applied) {
            try {
                Settings s;
                try { s = ReadSettings(); } catch { s = ReadSavedSettings() ?? new Settings(); }
                s.Mode = applied;
                WriteSettings(s);
            } catch (Exception e) { Program.Log("Não foi possível guardar o modo: " + e.Message); }
        }
        static Settings ReadSavedSettings() {
            try {
                string path = Path.Combine(Program.DataDir, "settings.json"); if (!File.Exists(path)) return null;
                var s = new JavaScriptSerializer().Deserialize<Settings>(File.ReadAllText(path)); s.Validate(); return s;
            } catch { return null; }
        }
        static void WriteSettings(Settings s) {
            Directory.CreateDirectory(Program.DataDir);
            File.WriteAllText(Path.Combine(Program.DataDir, "settings.json"), new JavaScriptSerializer().Serialize(s));
        }
        void AutostartChanged(object sender, EventArgs e) {
            if (autostartUpdating) return;
            bool want = autostartBox.Checked;
            try { if (want) Autostart.Enable(); else Autostart.Disable(); Program.Log("Início automático " + (want ? "ativado" : "desativado") + "."); }
            catch (Exception ex) {
                autostartUpdating = true; autostartBox.Checked = !want; autostartUpdating = false;
                MessageBox.Show(this, ex.Message, "Fan Aggressor", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
        void Save(object sender, EventArgs e) {
            try { var s = ReadSettings(); if (demo) { MessageBox.Show(this, "Ajustes válidos na demonstração.", "Fan Aggressor"); return; } s.Mode = lastApplied; WriteSettings(s); MessageBox.Show(this, "Ajustes salvos. Ao abrir, o Fan Aggressor retoma o último modo aplicado (" + History.ModeName((int)lastApplied) + ").", "Fan Aggressor"); }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "Não foi possível salvar"); }
        }
        void LoadSettings() {
            try {
                string path = Path.Combine(Program.DataDir, "settings.json"); if (!File.Exists(path)) return;
                var s = new JavaScriptSerializer().Deserialize<Settings>(File.ReadAllText(path)); s.Validate();
                cpu.Value = s.Cpu; gpu.Value = s.Gpu; cpuOffset.Value = s.CpuOffset; gpuOffset.Value = s.GpuOffset; engage.Value = s.Engage; release.Value = s.Release;
                for (int i = 0; i < temperatures.Length; i++) { temperatures[i].Value = s.Temperatures[i]; curve[i].Value = s.Points[i]; }
                // Retoma o último modo aplicado assim que os sensores responderem.
                mode.SelectedIndex = (int)s.Mode; lastApplied = s.Mode;
                startupApply = s.Mode != Mode.Monitor;
            } catch (Exception e) { Program.Log("Configuração ignorada: " + e.Message); }
        }
        void Work() {
            controller = new Controller(hardware);
            if (!demo) {
                controller.BeforeWrite = delegate { EnsureGuard(); guard.Pulse(); guard.Acquire(); };
                controller.Released = delegate { if (guard != null) guard.Release(); };
            }
            int samplesToResume = 0;
            bool needsRestore = false;
            try {
                while (!stopping) {
                    wake.Reset();
                    if ((needsRestore || suspended) && !TryRestoreAutomatic()) {
                        SetUnavailable("Tentando devolver o controle à Acer. Modo automático ainda não confirmado.");
                    } else if (!suspended) {
                        needsRestore = false;
                        try {
                            if (controller.Owned && guard != null && !guard.Healthy) throw new InvalidOperationException("O processo de segurança perdeu a conexão.");
                            var r = hardware.Read();
                            if (guard != null) guard.Pulse();
                            Settings s;
                            string pausedForConflict;
                            lock (sync) {
                                s = requested.Copy();
                                if (notice != null) {
                                    if (r.CpuMode != 1 || r.GpuMode != 1) conflictQuiet.Restart();
                                    if (conflictQuiet.ElapsedMilliseconds >= conflictDelay) notice = null;
                                }
                                pausedForConflict = notice;
                            }
                            if (stopping || suspended) continue;
                            string message;
                            if (pausedForConflict != null) {
                                message = pausedForConflict;
                            } else if (samplesToResume > 0 && --samplesToResume > 0) {
                                message = "Leituras voltaram. Confirmando os sensores antes de retomar o controle...";
                            } else {
                                try { message = controller.Step(s, r); }
                                catch (FanModeConflict e) {
                                    Program.Log(e.Message);
                                    lock (sync) {
                                        notice = e.Message;
                                        conflictDelay = nextConflictDelay;
                                        nextConflictDelay = Math.Min(300000, nextConflictDelay * 2);
                                        conflictQuiet.Restart();
                                    }
                                    controller.Restore();
                                    message = e.Message;
                                }
                            }
                            history.Add(r, pausedForConflict != null ? Mode.Auto : s.Mode, telemetry.Latest);
                            lock (sync) {
                                reading = r; readingAge.Restart();
                                status = (demo ? "DEMONSTRAÇÃO • " : "") + (notice ?? message);
                                connected = true; failed = false;
                            }
                            if (!stopping && !suspended) ProfileCycle();
                        } catch (Exception e) {
                            Program.Log("Falha no ciclo de ventilação: " + e.Message);
                            SetUnavailable("Falha ao consultar ou controlar as ventoinhas. Reconectando...");
                            samplesToResume = 3;
                            lock (sync) { if (notice != null) conflictQuiet.Restart(); }
                            needsRestore = !TryRestoreAutomatic();
                            if (needsRestore) SetUnavailable("Tentando devolver o controle à Acer. Modo automático ainda não confirmado.");
                        }
                    }
                    wake.WaitOne(needsRestore || suspended ? 1000 : 2000);
                }
            } finally {
                TryRestoreAutomatic();
                try { hardware.Dispose(); } catch (Exception e) { Program.Log("Encerrando comunicação Acer: " + e.Message); }
                if (guard != null) guard.Dispose();
                history.Dispose();
            }
        }
        void SetUnavailable(string message) {
            lock (sync) { status = message; failed = true; connected = false; }
        }
        void EnsureGuard() {
            if (guard != null && guard.Healthy) return;
            if (guard != null) {
                if (!guard.Finished) throw new InvalidOperationException("A recuperação anterior ainda está em andamento.");
                guard.Dispose(); guard = null;
            }
            guard = new Guard();
        }
        bool TryRestoreAutomatic() {
            if (!controller.Owned) { controller.Restore(); return true; }
            if (guard != null && guard.Restored) { controller.ConfirmAutomatic(); return true; }
            if (guard != null && !guard.Healthy && !guard.Finished) return false;
            try { controller.Restore(); return true; }
            catch (Exception ex) {
                Program.Log("Falha ao restaurar modo automático: " + ex.Message);
                if (guard != null && !guard.Finished) guard.RequestRecovery();
                return false;
            }
        }
        void RefreshDisplay(object sender, EventArgs e) {
            lock (sync) {
                if (reading != null) {
                    bool stale = readingAge.ElapsedMilliseconds > 6000 || failed || suspended;
                    cpuRead.Text = stale ? "Leitura indisponível" : reading.CpuTemp + " °C  /  " + reading.CpuRpm + " RPM";
                    gpuRead.Text = stale ? "Leitura indisponível" : (reading.GpuOff ? "Desligada" : reading.GpuTemp + " °C") + "  /  " + reading.GpuRpm + " RPM";
                    cpuRead.ForeColor = !stale && reading.CpuTemp >= 90 ? Color.Orange : Ink;
                    var t = telemetry.Latest;
                    cpuDetail.Text = stale ? "" : Detail(t.CpuPct, t.CpuMhz, t.CpuWatts);
                    var ptc = CultureInfo.GetCultureInfo("pt-BR");
                    string ramText = t.RamTotalGb > 0 ? string.Format(ptc, "RAM   {0:0.0} / {1:0.0} GB  ({2} %)", t.RamUsedGb, t.RamTotalGb, t.RamPct) : "RAM   — / — GB";
                    string virtText = t.VirtTotalGb > 0 ? string.Format(ptc, "VIRTUAL   {0:0.0} / {1:0.0} GB  ({2:0} %)", t.VirtUsedGb, t.VirtTotalGb, 100 * t.VirtUsedGb / t.VirtTotalGb) : "VIRTUAL   — / — GB";
                    ramLabel.Text = ramText + "\n" + virtText;
                    bool memWarn = t.RamPct >= 90 || (t.VirtTotalGb > 0 && t.VirtUsedGb >= 0.9 * t.VirtTotalGb);
                    ramLabel.ForeColor = memWarn ? Color.FromArgb(255, 176, 32) : Ink;
                    gpuDetail.Text = stale ? "" : reading.GpuOff ? "Desligada (economia de energia)" : Detail(t.GpuPct, t.GpuMhz, t.GpuWatts);
                }
                state.Text = status; state.ForeColor = failed || notice != null ? Color.Salmon : Accent;
                apply.Enabled = connected && !failed && !suspended && readingAge.ElapsedMilliseconds <= 6000;
                RefreshProfile(apply.Enabled);
            }
            if (startupApply && apply.Enabled) { startupApply = false; ApplySelected(true); }
        }
        void SuspendControl() {
            lock (sync) { suspended = true; requested = new Settings(); notice = null; status = "Controle pausado. O aplicativo voltará a apenas monitorar."; }
            wake.Set();
        }
        void PowerChanged(object sender, PowerModeChangedEventArgs e) {
            if (e.Mode == PowerModes.Suspend) try { SuspendControl(); } catch (Exception ex) { Program.Log("Suspensão: " + ex.Message); }
            else if (e.Mode == PowerModes.Resume) { suspended = false; wake.Set(); }
        }
        void SessionEnding(object sender, SessionEndingEventArgs e) { try { SuspendControl(); } catch (Exception ex) { Program.Log("Sessão: " + ex.Message); } }
        void HideToTray() {
            trayIcon.Visible = true;
            Hide();
            ShowInTaskbar = false;
        }
        void RestoreFromTray() {
            ShowInTaskbar = true;
            Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
            trayIcon.Visible = false;
        }
        // Fechar de verdade só pelo menu do ícone da bandeja. O X da janela (e Alt+F4) só oculta,
        // para o controle das ventoinhas continuar. Desligar o Windows ou encerrar pelo
        // Gerenciador de Tarefas continua fechando normalmente.
        void ExitApplication() { exitRequested = true; Close(); }
        void ClosingForm(object sender, FormClosingEventArgs e) {
            if (!exitRequested && e.CloseReason == CloseReason.UserClosing) {
                e.Cancel = true;
                HideToTray();
                if (!trayHintShown) {
                    trayHintShown = true;
                    try { trayIcon.ShowBalloonTip(4000, "Fan Aggressor continua rodando", "Para fechar, clique com o botão direito no ícone da bandeja e escolha Fechar.", ToolTipIcon.Info); } catch {}
                }
                return;
            }
            timer.Stop(); stopping = true; wake.Set();
            SystemEvents.PowerModeChanged -= PowerChanged; SystemEvents.SessionEnding -= SessionEnding;
            if (worker != null) worker.Join(5000);
        }
        protected override void OnFormClosed(FormClosedEventArgs e) {
            if (telemetry != null) telemetry.Dispose();
            trayIcon.Dispose();
            trayMenu.Dispose();
            base.OnFormClosed(e);
        }
    }
    public sealed class DemoHardware : IHardware, IKeyboardLights {
        int mode = 1;
        readonly DateTime started = DateTime.Now;
        // Dados simulados variando no tempo; a GPU "desliga" por um trecho a cada 4 minutos.
        public Reading Read() {
            double t = (DateTime.Now - started).TotalSeconds;
            int cpu = (int)Math.Round(62 + 10 * Math.Sin(t / 40) + 4 * Math.Sin(t / 7));
            bool gpuOff = (t % 240) > 170;
            int gpu = gpuOff ? 0 : (int)Math.Round(55 + 8 * Math.Sin(t / 55 + 1));
            int boost = mode == 2 ? 2600 : 0;
            return new Reading { CpuTemp = cpu, GpuTemp = gpu, CpuRpm = 2600 + (cpu - 50) * 60 + boost, GpuRpm = (gpuOff ? 2200 : 2400 + (gpu - 45) * 50) + boost, CpuMode = mode, GpuMode = mode };
        }
        public void Auto() { mode = 1; } public void Max() { mode = 2; } public void Manual(int c, int g) { mode = 3; } public void Dispose() {}
        int profile = Profiles.Balanced;
        public ProfileInfo GetProfile() { return new ProfileInfo { Current = profile, SupportedMask = (1 << 0) | (1 << 1) | (1 << 4) | (1 << 5) | (1 << 6) }; }
        public void SetProfile(int value) { Profiles.SetPacket(value); profile = value; if (value == Profiles.Turbo) mode = 2; }
        // Teclado simulado (mesmos formatos do firmware)
        byte[] kb = { 3, 5, 80, 0xFF, 1, 0, 0, 0, 3, 0, 0, 0, 0, 0, 0 };
        readonly Color[] zones = { Color.FromArgb(255, 0, 60), Color.FromArgb(255, 120, 0), Color.FromArgb(0, 200, 255), Color.FromArgb(120, 0, 255) };
        public KbState KbGet() { return Lighting.Parse(kb); }
        public Color KbZoneGet(int zone) { int i = Array.IndexOf(Lighting.Zones, zone); if (i < 0) throw new ArgumentOutOfRangeException("zone"); return zones[i]; }
        public void KbSet(KbState s) { var p = Lighting.SetPacket(s); kb = new byte[] { p[0], p[1], p[2], 0xFF, p[4], p[5], p[6], p[7], 3, 0, 0, 0, 0, 0, 0 }; }
        public void KbZoneSet(int zone, Color c) { Lighting.ZonePacket(zone, c); zones[Array.IndexOf(Lighting.Zones, zone)] = c; }
    }
}
