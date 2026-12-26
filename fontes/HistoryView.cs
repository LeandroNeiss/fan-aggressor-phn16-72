using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Windows.Forms;

namespace FanAggressor {
    // Aba "Histórico": gráfico de temperatura/rotação e comparação por modo de controle.
    public sealed class HistoryView : Panel {
        readonly History history;
        readonly HistoryChart chart;
        readonly HistoryTable table;
        readonly List<Button> rangeButtons = new List<Button>();
        readonly List<Button> toggleButtons = new List<Button>();
        readonly Timer refresh;
        static readonly TimeSpan[] Ranges = { TimeSpan.FromMinutes(10), TimeSpan.FromHours(1), TimeSpan.FromHours(6), TimeSpan.FromHours(24), TimeSpan.FromDays(7) };
        static readonly string[] RangeNames = { "10 min", "1 hora", "6 horas", "24 horas", "7 dias" };
        TimeSpan range = TimeSpan.FromHours(1);

        public HistoryView(History history) {
            this.history = history;
            BackColor = Theme.Bg; Padding = new Padding(24, 12, 24, 16);
            var top = new Panel { Dock = DockStyle.Top, Height = 84 };
            top.Controls.Add(new Label { Text = "PERÍODO", Left = 0, Top = 12, Width = 70, Height = 22, ForeColor = Theme.Muted, Font = new Font("Segoe UI", 9) });
            for (int i = 0; i < Ranges.Length; i++) {
                int index = i;
                var b = Theme.MakeButton(RangeNames[i], 72 + i * 92, 4, 86, 32);
                b.Click += delegate { range = Ranges[index]; UpdateButtons(); RefreshNow(); };
                top.Controls.Add(b); rangeButtons.Add(b);
            }
            var open = Theme.MakeButton("Abrir pasta dos registros", 0, 4, 200, 32);
            open.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            open.Click += delegate { OpenFolder(); };
            top.Controls.Add(open);
            top.Resize += delegate { open.Left = top.Width - open.Width; };
            top.Controls.Add(new Label { Text = "MOSTRAR", Left = 0, Top = 52, Width = 70, Height = 22, ForeColor = Theme.Muted, Font = new Font("Segoe UI", 9) });
            // Intervalo de gravação no disco (0 = na hora), guardado entre aberturas do programa
            history.FlushSeconds = LoadFlushSeconds();
            var flushLabel = new Label { Text = "Gravar a cada", Left = 586, Top = 52, Width = 92, Height = 22, ForeColor = Theme.Muted, Font = new Font("Segoe UI", 9), TextAlign = ContentAlignment.TopRight };
            var flush = new NumericUpDown { Left = 680, Top = 48, Width = 50, Minimum = 0, Maximum = 60, Value = history.FlushSeconds, BackColor = Theme.ButtonBg, ForeColor = Theme.Ink, Font = new Font("Segoe UI", 10) };
            var flushHint = new Label { Text = "s (0 = na hora)", Left = 734, Top = 52, Width = 104, Height = 22, ForeColor = Theme.Muted, Font = new Font("Segoe UI", 9) };
            flush.ValueChanged += delegate { history.FlushSeconds = (int)flush.Value; SaveFlushSeconds((int)flush.Value); };
            top.Controls.Add(flushLabel); top.Controls.Add(flush); top.Controls.Add(flushHint);
            table = new HistoryTable { Dock = DockStyle.Bottom, Height = 176 };
            chart = new HistoryChart { Dock = DockStyle.Fill };
            for (int i = 0; i < HistoryChart.PanelNames.Length; i++) {
                int index = i;
                var b = Theme.MakeButton(HistoryChart.PanelNames[i], 72 + i * 84, 44, 80, 32);
                b.Font = new Font("Segoe UI", 9);
                b.Click += delegate { chart.Shown[index] = !chart.Shown[index]; UpdateToggles(); chart.Invalidate(); };
                top.Controls.Add(b); toggleButtons.Add(b);
            }
            UpdateToggles();
            Controls.Add(chart); Controls.Add(table); Controls.Add(top);
            chart.BringToFront();
            UpdateButtons();
            refresh = new Timer { Interval = 2000 };
            refresh.Tick += delegate { if (Visible) RefreshNow(); };
            refresh.Start();
            VisibleChanged += delegate { if (Visible) RefreshNow(); };
            // Inícios do Windows (para marcar quedas e reinícios no gráfico): agora e a cada 5 minutos
            LoadBoots();
            var bootsTimer = new Timer { Interval = 300000 };
            bootsTimer.Tick += delegate { LoadBoots(); };
            bootsTimer.Start();
        }

        void LoadBoots() {
            bool persist = history.Persistent;
            System.Threading.ThreadPool.QueueUserWorkItem(delegate {
                try { HistoryChart.BootMarks = Boots.Load(8, persist); }
                catch (Exception ex) { Program.Log("Inícios do Windows: " + ex.Message); return; }
                try { if (IsHandleCreated) BeginInvoke(new Action(delegate { chart.Invalidate(); })); } catch (InvalidOperationException) { }
            });
        }

        void UpdateButtons() {
            for (int i = 0; i < rangeButtons.Count; i++) {
                bool on = Ranges[i] == range;
                rangeButtons[i].BackColor = on ? Theme.Accent : Theme.ButtonBg;
                rangeButtons[i].ForeColor = on ? Theme.Bg : Theme.Ink;
            }
        }

        void UpdateToggles() {
            for (int i = 0; i < toggleButtons.Count; i++) {
                bool on = chart.Shown[i];
                toggleButtons[i].BackColor = on ? Color.FromArgb(52, 92, 110) : Theme.ButtonBg;
                toggleButtons[i].ForeColor = on ? Theme.Ink : Theme.Muted;
                toggleButtons[i].FlatAppearance.BorderColor = on ? Theme.Accent : Color.FromArgb(65, 88, 106);
            }
        }

        public void RefreshNow() {
            DateTime end = DateTime.Now;
            var data = history.Since(end - range);
            chart.SetData(data, end, range, history.Loaded);
            table.SetData(ModeStats.Compute(data), range);
        }

        static string FlushFile { get { return Path.Combine(Program.DataDir, "intervalo-registro.txt"); } }
        static int LoadFlushSeconds() {
            try {
                int v;
                if (File.Exists(FlushFile) && int.TryParse(File.ReadAllText(FlushFile).Trim(), out v)) return Math.Max(0, Math.Min(60, v));
            } catch { }
            return 0;
        }
        static void SaveFlushSeconds(int v) {
            try { Directory.CreateDirectory(Program.DataDir); File.WriteAllText(FlushFile, v.ToString(CultureInfo.InvariantCulture)); }
            catch (Exception e) { Program.Log("Intervalo do registro não guardado: " + e.Message); }
        }

        void OpenFolder() {
            try {
                if (history.Folder == null) { MessageBox.Show(this, "Na demonstração os registros não são gravados.", "Fan Aggressor"); return; }
                history.Flush();
                Directory.CreateDirectory(history.Folder);
                Process.Start("explorer.exe", "\"" + history.Folder + "\"");
            } catch (Exception e) { MessageBox.Show(this, e.Message, "Fan Aggressor"); }
        }

        protected override void Dispose(bool disposing) { if (disposing) refresh.Dispose(); base.Dispose(disposing); }
    }

    public static class Theme {
        public static readonly Color Bg = Color.FromArgb(17, 23, 34), Card = Color.FromArgb(27, 36, 50), Ink = Color.FromArgb(230, 237, 245),
            Muted = Color.FromArgb(161, 177, 196), Accent = Color.FromArgb(77, 220, 185), ButtonBg = Color.FromArgb(40, 58, 72),
            Grid = Color.FromArgb(42, 54, 70), CpuColor = Color.FromArgb(255, 138, 92), GpuColor = Color.FromArgb(110, 168, 255);
        public static Button MakeButton(string text, int x, int y, int w, int h) {
            var b = new Button { Text = text, Left = x, Top = y, Width = w, Height = h, BackColor = ButtonBg, ForeColor = Ink, FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand };
            b.FlatAppearance.BorderColor = Color.FromArgb(65, 88, 106); return b;
        }
        public static Color ModeColor(int mode) {
            switch (mode) {
                case 0: return Color.FromArgb(120, 132, 150);
                case 1: return Color.FromArgb(150, 160, 175);
                case 2: return Color.FromArgb(200, 120, 255);
                case 3: return Color.FromArgb(255, 205, 80);
                case 4: return Color.FromArgb(255, 90, 90);
                case 5: return Accent;
                default: return Muted;
            }
        }
    }

    public sealed class HistoryChart : Control {
        Sample[] data = new Sample[0];
        DateTime end = DateTime.Now;
        TimeSpan range = TimeSpan.FromHours(1);
        bool loaded = true;
        int hoverX = -1;

        public HistoryChart() {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Card; Font = new Font("Segoe UI", 9);
            MouseMove += delegate(object s, MouseEventArgs e) { hoverX = e.X; Invalidate(); };
            MouseLeave += delegate { hoverX = -1; Invalidate(); };
        }

        public void SetData(Sample[] samples, DateTime end, TimeSpan range, bool loaded) {
            data = samples; this.end = end; this.range = range; this.loaded = loaded; Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e) { Render(e.Graphics, ClientRectangle, data, end, range, hoverX, Font, loaded, Shown); }

        sealed class Column {
            public int CpuMin = int.MaxValue, CpuMax, GpuMin = int.MaxValue, GpuMax, Count, GpuCount, Mode = -1;
            public double Cpu, Gpu, CpuRpm, GpuRpm;
            public double CpuPct, GpuPct, RamPct, CpuW, GpuW, CpuMhz, GpuMhz, RamGb, VirtGb;
            public int CpuPctN, GpuPctN, RamPctN, CpuWN, GpuWN, CpuMhzN, GpuMhzN, RamGbN, VirtGbN;
            public DateTime First, Last;
        }

        // Painéis do gráfico, de cima para baixo. A aba Histórico liga e desliga cada um.
        public static readonly string[] PanelNames = { "Temp.", "Rotação", "Uso", "Energia", "Clock", "Memória" };
        public bool[] Shown = { true, true, true, true, true, true };
        // Inícios do Windows a marcar no gráfico (preenchido em segundo plano pela aba Histórico).
        public static BootMark[] BootMarks = new BootMark[0];
        public static readonly Color RamColor = Color.FromArgb(190, 140, 255), VirtColor = Color.FromArgb(255, 214, 102);

        sealed class Line { public Color Color; public Func<Column, bool> Has; public Func<Column, double> Value; public float Width = 1.8f; }
        sealed class Panel { public int Kind; public string Title, Unit; public double Min, Max, Step, RamTotal = -1, VirtLim = -1; public Rectangle Rect; public List<Line> Lines = new List<Line>(); public float Y(double v) { return Rect.Bottom - (float)((Math.Max(Min, Math.Min(Max, v)) - Min) / (Max - Min) * Rect.Height); } }

        static double NiceMax(double v, double step, double floor) { return Math.Max(floor, Math.Ceiling(v / step) * step); }

        public static void Render(Graphics g, Rectangle bounds, Sample[] data, DateTime end, TimeSpan range, int hoverX, Font font, bool loaded) {
            Render(g, bounds, data, end, range, hoverX, font, loaded, new[] { true, true, true, true, true, true });
        }

        public static void Render(Graphics g, Rectangle bounds, Sample[] data, DateTime end, TimeSpan range, int hoverX, Font font, bool loaded, bool[] show) {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            using (var bg = new SolidBrush(Theme.Card)) g.FillRectangle(bg, bounds);
            using (var muted = new SolidBrush(Theme.Muted)) using (var ink = new SolidBrush(Theme.Ink))
            using (var small = new Font(font.FontFamily, 8f)) using (var title = new Font(font.FontFamily, 8f, FontStyle.Bold)) {
                int left = bounds.Left + 46, right = bounds.Right - 60, top = bounds.Top + 52, bottom = bounds.Bottom - 30;
                int width = right - left;
                if (width < 50 || bottom - top < 80) return;
                int stripH = 8;
                int plotBottom = bottom - stripH - 6;
                var strip = new Rectangle(left, bottom - stripH, width, stripH);

                // Legenda
                float lx = bounds.Left + 14;
                lx = Legend(g, lx, bounds.Top + 9, Theme.CpuColor, "CPU", font, ink);
                lx = Legend(g, lx, bounds.Top + 9, Theme.GpuColor, "GPU (sem linha = desligada)", font, ink);
                if (show[2] || (show.Length > 5 && show[5])) lx = Legend(g, lx, bounds.Top + 9, RamColor, "RAM", font, ink);
                if (show.Length > 5 && show[5]) lx = Legend(g, lx, bounds.Top + 9, VirtColor, "Virtual", font, ink);
                g.DrawString("faixa colorida embaixo = modo", small, muted, lx + 6, bounds.Top + 11);

                // Colunas: agrega as amostras por pixel
                DateTime start = end - range;
                double ticksPerPx = range.Ticks / (double)width;
                var cols = new Column[width];
                int maxRpm = 0, maxTemp = 0; double maxW = 0, maxMhz = 0, maxGb = 0, ramTotal = -1, virtLim = -1;
                foreach (var s in data) {
                    int x = (int)((s.Time - start).Ticks / ticksPerPx);
                    if (x < 0 || x >= width) continue;
                    var c = cols[x] ?? (cols[x] = new Column { First = s.Time });
                    c.Count++; c.Cpu += s.Cpu; c.CpuRpm += s.CpuRpm; c.GpuRpm += s.GpuRpm; c.Last = s.Time; c.Mode = s.Mode;
                    c.CpuMin = Math.Min(c.CpuMin, s.Cpu); c.CpuMax = Math.Max(c.CpuMax, s.Cpu);
                    if (s.Gpu > 0) { c.GpuCount++; c.Gpu += s.Gpu; c.GpuMin = Math.Min(c.GpuMin, s.Gpu); c.GpuMax = Math.Max(c.GpuMax, s.Gpu); }
                    if (s.CpuPct >= 0) { c.CpuPct += s.CpuPct; c.CpuPctN++; }
                    if (s.GpuPct >= 0 && s.Gpu > 0) { c.GpuPct += s.GpuPct; c.GpuPctN++; }
                    if (s.RamPct >= 0) { c.RamPct += s.RamPct; c.RamPctN++; }
                    if (s.CpuW10 >= 0) { c.CpuW += s.CpuWatts; c.CpuWN++; maxW = Math.Max(maxW, s.CpuWatts); }
                    if (s.GpuW10 >= 0 && s.Gpu > 0) { c.GpuW += s.GpuWatts; c.GpuWN++; maxW = Math.Max(maxW, s.GpuWatts); }
                    if (s.CpuMhz >= 0) { c.CpuMhz += s.CpuMhz; c.CpuMhzN++; maxMhz = Math.Max(maxMhz, s.CpuMhz); }
                    if (s.GpuMhz >= 0 && s.Gpu > 0) { c.GpuMhz += s.GpuMhz; c.GpuMhzN++; maxMhz = Math.Max(maxMhz, s.GpuMhz); }
                    if (s.RamGb10 >= 0) { c.RamGb += s.RamGb; c.RamGbN++; maxGb = Math.Max(maxGb, s.RamGb); if (s.RamPct > 0) ramTotal = Math.Max(ramTotal, s.RamGb * 100 / s.RamPct); }
                    if (s.VirtGb10 >= 0) { c.VirtGb += s.VirtGb; c.VirtGbN++; maxGb = Math.Max(maxGb, s.VirtGb); }
                    if (s.VirtLimGb10 >= 0) virtLim = Math.Max(virtLim, s.VirtLimGb);
                    maxRpm = Math.Max(maxRpm, Math.Max(s.CpuRpm, s.GpuRpm));
                    maxTemp = Math.Max(maxTemp, Math.Max(s.Cpu, s.Gpu));
                }

                // Monta os painéis visíveis
                var panels = new List<Panel>();
                if (show[0]) {
                    var p = new Panel { Kind = 0, Title = "Temperatura (°C)", Unit = "°", Min = 20, Max = maxTemp > 100 ? 120 : 100, Step = 20 };
                    p.Lines.Add(new Line { Color = Theme.CpuColor, Has = c => c.Count > 0, Value = c => c.Cpu / c.Count, Width = 2f });
                    p.Lines.Add(new Line { Color = Theme.GpuColor, Has = c => c.GpuCount > 0, Value = c => c.Gpu / c.GpuCount, Width = 2f });
                    panels.Add(p);
                }
                if (show[1]) {
                    double rMax = Math.Max(6000, (maxRpm + 999) / 1000 * 1000);
                    var p = new Panel { Kind = 1, Title = "Rotação das ventoinhas (RPM)", Unit = "", Min = 0, Max = rMax, Step = rMax <= 8000 ? 2000 : 4000 };
                    p.Lines.Add(new Line { Color = Theme.CpuColor, Has = c => c.Count > 0, Value = c => c.CpuRpm / c.Count });
                    p.Lines.Add(new Line { Color = Theme.GpuColor, Has = c => c.Count > 0, Value = c => c.GpuRpm / c.Count });
                    panels.Add(p);
                }
                if (show[2]) {
                    var p = new Panel { Kind = 2, Title = "Uso (%)", Unit = " %", Min = 0, Max = 100, Step = 50 };
                    p.Lines.Add(new Line { Color = RamColor, Has = c => c.RamPctN > 0, Value = c => c.RamPct / c.RamPctN });
                    p.Lines.Add(new Line { Color = Theme.CpuColor, Has = c => c.CpuPctN > 0, Value = c => c.CpuPct / c.CpuPctN });
                    p.Lines.Add(new Line { Color = Theme.GpuColor, Has = c => c.GpuPctN > 0, Value = c => c.GpuPct / c.GpuPctN });
                    panels.Add(p);
                }
                if (show[3]) {
                    double wMax = NiceMax(maxW, 20, 40);
                    var p = new Panel { Kind = 3, Title = "Energia (W)", Unit = " W", Min = 0, Max = wMax, Step = wMax <= 80 ? 20 : wMax <= 160 ? 40 : 80 };
                    p.Lines.Add(new Line { Color = Theme.CpuColor, Has = c => c.CpuWN > 0, Value = c => c.CpuW / c.CpuWN });
                    p.Lines.Add(new Line { Color = Theme.GpuColor, Has = c => c.GpuWN > 0, Value = c => c.GpuW / c.GpuWN });
                    panels.Add(p);
                }
                if (show[4]) {
                    double mMax = NiceMax(maxMhz, 1000, 3000);
                    var p = new Panel { Kind = 4, Title = "Clock (MHz)", Unit = "", Min = 0, Max = mMax, Step = mMax <= 3000 ? 1000 : 2000 };
                    p.Lines.Add(new Line { Color = Theme.CpuColor, Has = c => c.CpuMhzN > 0, Value = c => c.CpuMhz / c.CpuMhzN });
                    p.Lines.Add(new Line { Color = Theme.GpuColor, Has = c => c.GpuMhzN > 0, Value = c => c.GpuMhz / c.GpuMhzN });
                    panels.Add(p);
                }
                if (show.Length > 5 && show[5]) {
                    double gMax = NiceMax(Math.Max(maxGb, Math.Max(virtLim, ramTotal)), 8, 16);
                    var p = new Panel { Kind = 5, Title = "Memória (GB) — tracejado: RAM física e limite virtual", Unit = " GB", Min = 0, Max = gMax, Step = gMax <= 32 ? 8 : gMax <= 64 ? 16 : 32, RamTotal = ramTotal, VirtLim = virtLim };
                    p.Lines.Add(new Line { Color = VirtColor, Has = c => c.VirtGbN > 0, Value = c => c.VirtGb / c.VirtGbN });
                    p.Lines.Add(new Line { Color = RamColor, Has = c => c.RamGbN > 0, Value = c => c.RamGb / c.RamGbN });
                    panels.Add(p);
                }
                if (panels.Count == 0) {
                    g.DrawString("Escolha acima pelo menos um dado para mostrar.", font, muted, left, top + 10);
                    return;
                }
                // Temperatura ganha mais altura; os outros dividem o resto
                const int gap = 22;
                int avail = plotBottom - top - gap * (panels.Count - 1);
                double weights = 0; foreach (var p in panels) weights += p.Kind == 0 ? 1.6 : 1.0;
                int yCur = top;
                for (int i = 0; i < panels.Count; i++) {
                    int h = i == panels.Count - 1 ? plotBottom - yCur : (int)(avail * (panels[i].Kind == 0 ? 1.6 : 1.0) / weights);
                    panels[i].Rect = new Rectangle(left, yCur, width, h);
                    yCur += h + gap;
                }
                var pt = CultureInfo.GetCultureInfo("pt-BR");

                // Grade, títulos e eixos
                using (var grid = new Pen(Theme.Grid)) {
                    foreach (var p in panels) {
                        for (double v = p.Min; v <= p.Max + 0.001; v += p.Step) {
                            float y = p.Y(v); g.DrawLine(grid, p.Rect.Left, y, p.Rect.Right, y);
                            g.DrawString(v.ToString("#,0", pt) + p.Unit, small, muted, p.Rect.Right + 4, y - 7);
                        }
                        g.DrawString(p.Title, title, muted, p.Rect.Left - 40, p.Rect.Top - 16);
                    }
                    var mp = panels.Find(q => q.Kind == 5);
                    if (mp != null) {
                        if (mp.RamTotal > 0) using (var dp = new Pen(Color.FromArgb(150, RamColor)) { DashStyle = DashStyle.Dash }) g.DrawLine(dp, mp.Rect.Left, mp.Y(mp.RamTotal), mp.Rect.Right, mp.Y(mp.RamTotal));
                        if (mp.VirtLim > 0) using (var dp = new Pen(Color.FromArgb(150, VirtColor)) { DashStyle = DashStyle.Dash }) g.DrawLine(dp, mp.Rect.Left, mp.Y(mp.VirtLim), mp.Rect.Right, mp.Y(mp.VirtLim));
                    }
                    var tp = panels.Find(q => q.Kind == 0);
                    if (tp != null) using (var warn = new Pen(Color.FromArgb(140, 255, 120, 60)) { DashStyle = DashStyle.Dash }) {
                        g.DrawLine(warn, tp.Rect.Left, tp.Y(90), tp.Rect.Right, tp.Y(90));
                        using (var warnText = new SolidBrush(Color.FromArgb(200, 255, 140, 90))) {
                            string warnLabel = "proteção térmica 90 °C";
                            var ws = g.MeasureString(warnLabel, small);
                            g.DrawString(warnLabel, small, warnText, tp.Rect.Right - ws.Width - 4, tp.Y(90) - ws.Height - 1);
                        }
                    }
                    // Marcas de tempo
                    TimeSpan step; string fmt;
                    TickFor(range, out step, out fmt);
                    DateTime t0 = new DateTime((start.Ticks / step.Ticks + 1) * step.Ticks);
                    for (DateTime t = t0; t < end; t += step) {
                        float x = left + (float)((t - start).Ticks / ticksPerPx);
                        foreach (var p in panels) g.DrawLine(grid, x, p.Rect.Top, x, p.Rect.Bottom);
                        string label = t.ToString(fmt, pt);
                        var size = g.MeasureString(label, small);
                        if (x - size.Width / 2 > left - 20 && x + size.Width / 2 < right + 40) g.DrawString(label, small, muted, x - size.Width / 2, bottom + 6);
                    }
                }

                if (data.Length == 0) {
                    string msg = loaded ? "Ainda não há leituras neste período. O gráfico vai sendo preenchido enquanto o programa estiver aberto." : "Carregando histórico...";
                    var fmtc = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                    var r0 = panels[0].Rect;
                    g.DrawString(msg, font, muted, new RectangleF(r0.Left, r0.Top, r0.Width, r0.Height), fmtc);
                    return;
                }

                // Faixa min–máx da temperatura (visível quando várias leituras caem no mesmo pixel)
                var temp = panels.Find(q => q.Kind == 0);
                if (temp != null)
                    using (var cpuBand = new Pen(Color.FromArgb(55, Theme.CpuColor))) using (var gpuBand = new Pen(Color.FromArgb(55, Theme.GpuColor))) {
                        for (int x = 0; x < width; x++) {
                            var c = cols[x]; if (c == null || c.Count < 2) continue;
                            if (c.CpuMax > c.CpuMin) g.DrawLine(cpuBand, left + x, temp.Y(c.CpuMin), left + x, temp.Y(c.CpuMax));
                            if (c.GpuCount > 1 && c.GpuMax > c.GpuMin) g.DrawLine(gpuBand, left + x, temp.Y(c.GpuMin), left + x, temp.Y(c.GpuMax));
                        }
                    }
                // Séries
                foreach (var p in panels) {
                    var panel = p;
                    var region = g.Clip; g.SetClip(new Rectangle(p.Rect.Left, p.Rect.Top - 2, p.Rect.Width, p.Rect.Height + 4));
                    foreach (var line in p.Lines) {
                        var ln = line;
                        Series(g, cols, left, ln.Has, c => panel.Y(ln.Value(c)), new Pen(ln.Color, ln.Width));
                    }
                    g.Clip = region;
                }

                // Faixa de modos (preenche os pixels entre leituras próximas para não ficar tracejada)
                int lastMode = -1; DateTime lastSeen = DateTime.MinValue;
                for (int x = 0; x < width; x++) {
                    var c = cols[x];
                    int modeHere = -1;
                    if (c != null) { modeHere = c.Mode; lastMode = c.Mode; lastSeen = c.Last; }
                    else if (lastMode >= 0 && (start + TimeSpan.FromTicks((long)(x * ticksPerPx)) - lastSeen).TotalSeconds <= 10) modeHere = lastMode;
                    if (modeHere < 0) continue;
                    using (var b = new SolidBrush(Theme.ModeColor(modeHere))) g.FillRectangle(b, left + x, strip.Top, 1, strip.Height);
                }

                // Inícios do Windows: linha tracejada; vermelha quando o desligamento anterior não foi limpo (queda)
                foreach (var boot in BootMarks) {
                    if (boot.Time < start || boot.Time > end) continue;
                    float bx0 = left + (float)((boot.Time - start).Ticks / ticksPerPx);
                    Color bc = boot.Unexpected ? Color.FromArgb(255, 90, 90) : Color.FromArgb(205, 214, 228);
                    using (var bp = new Pen(bc, 1.6f) { DashStyle = DashStyle.Dash }) g.DrawLine(bp, bx0, panels[0].Rect.Top, bx0, strip.Bottom);
                    string bl = (boot.Unexpected ? "queda → Windows reiniciou " : "Windows iniciou ") + boot.Time.ToString(range.TotalHours > 24 ? "dd/MM HH:mm" : "HH:mm", pt);
                    var bs = g.MeasureString(bl, small);
                    float lx0 = bx0 + 4; if (lx0 + bs.Width > right) lx0 = bx0 - bs.Width - 4;
                    float ly0 = strip.Top - bs.Height - 3;
                    using (var bb = new SolidBrush(Color.FromArgb(220, 12, 17, 26))) g.FillRectangle(bb, lx0 - 2, ly0, bs.Width + 4, bs.Height);
                    using (var bt = new SolidBrush(bc)) g.DrawString(bl, small, bt, lx0, ly0);
                }

                // Cursor com os valores do ponto mais próximo
                if (hoverX >= left && hoverX < right) {
                    DateTime at = start + TimeSpan.FromTicks((long)((hoverX - left) * ticksPerPx));
                    int i = Nearest(data, at);
                    if (i >= 0 && Math.Abs((data[i].Time - at).TotalSeconds) <= Math.Max(15, ticksPerPx / TimeSpan.TicksPerSecond * 3)) {
                        var s = data[i];
                        float x = left + (float)((s.Time - start).Ticks / ticksPerPx);
                        using (var p = new Pen(Color.FromArgb(150, Theme.Ink))) g.DrawLine(p, x, panels[0].Rect.Top, x, strip.Bottom);
                        if (temp != null) {
                            using (var cb = new SolidBrush(Theme.CpuColor)) g.FillEllipse(cb, x - 4, temp.Y(s.Cpu) - 4, 8, 8);
                            if (s.Gpu > 0) using (var gb = new SolidBrush(Theme.GpuColor)) g.FillEllipse(gb, x - 4, temp.Y(s.Gpu) - 4, 8, 8);
                        }
                        string text = s.Time.ToString(range.TotalHours > 24 ? "dd/MM HH:mm:ss" : "HH:mm:ss", pt) + "\n" +
                            "CPU  " + s.Cpu + " °C  /  " + s.CpuRpm + " RPM" + Extra(s.CpuPct, s.CpuMhz, s.CpuWatts) + "\n" +
                            "GPU  " + (s.Gpu > 0 ? s.Gpu + " °C" : "desligada") + "  /  " + s.GpuRpm + " RPM" + (s.Gpu > 0 ? Extra(s.GpuPct, s.GpuMhz, s.GpuWatts) : "") + "\n" +
                            (s.RamPct >= 0 ? "RAM  " + (s.RamGb10 >= 0 ? s.RamGb.ToString("0.0", pt) + " GB  (" + s.RamPct + " %)" : s.RamPct + " %") + "\n" : "") +
                            (s.VirtGb10 >= 0 ? "Virtual  " + s.VirtGb.ToString("0.0", pt) + (s.VirtLimGb10 > 0 ? " / " + s.VirtLimGb.ToString("0.0", pt) : "") + " GB\n" : "") +
                            "Modo: " + History.ModeName(s.Mode);
                        var size = g.MeasureString(text, font);
                        float bx = x + 12, by = panels[0].Rect.Top + 6;
                        if (bx + size.Width + 12 > bounds.Right) bx = x - size.Width - 22;
                        var box = new RectangleF(bx, by, size.Width + 12, size.Height + 8);
                        using (var fill = new SolidBrush(Color.FromArgb(235, 12, 17, 26))) g.FillRectangle(fill, box);
                        using (var border = new Pen(Theme.Grid)) g.DrawRectangle(border, box.X, box.Y, box.Width, box.Height);
                        g.DrawString(text, font, ink, bx + 6, by + 4);
                    }
                }
            }
        }

        // " • 2157 MHz • 54,3 W" (só o que houver)
        public static string Extra(int pct, int mhz, double watts) {
            string t = "";
            if (pct >= 0) t += "  •  " + pct + " %";
            if (mhz >= 0) t += "  •  " + mhz + " MHz";
            if (watts >= 0) t += "  •  " + watts.ToString("0.0", CultureInfo.GetCultureInfo("pt-BR")) + " W";
            return t;
        }
        static float Legend(Graphics g, float x, float y, Color color, string text, Font font, Brush ink) {
            using (var p = new Pen(color, 3f)) g.DrawLine(p, x, y + 9, x + 18, y + 9);
            g.DrawString(text, font, ink, x + 22, y);
            return x + 30 + g.MeasureString(text, font).Width;
        }

        static void DrawRight(Graphics g, string text, Font font, Brush brush, float x, float y) {
            var size = g.MeasureString(text, font);
            g.DrawString(text, font, brush, x - size.Width, y - size.Height / 2);
        }

        static void TickFor(TimeSpan range, out TimeSpan step, out string fmt) {
            fmt = "HH:mm";
            if (range <= TimeSpan.FromMinutes(10)) step = TimeSpan.FromMinutes(2);
            else if (range <= TimeSpan.FromHours(1)) step = TimeSpan.FromMinutes(10);
            else if (range <= TimeSpan.FromHours(6)) step = TimeSpan.FromHours(1);
            else if (range <= TimeSpan.FromHours(24)) step = TimeSpan.FromHours(3);
            else { step = TimeSpan.FromDays(1); fmt = "dd/MM"; }
        }

        // Liga colunas vizinhas; só interrompe a linha quando há um buraco real nas leituras
        // (programa fechado, GPU desligada etc.), não por causa da resolução do gráfico.
        static void Series(Graphics g, Column[] cols, int left, Func<Column, bool> has, Func<Column, float> y, Pen pen) {
            using (pen) {
                pen.LineJoin = LineJoin.Round;
                var points = new List<PointF>();
                DateTime lastTime = DateTime.MinValue;
                for (int x = 0; x < cols.Length; x++) {
                    var c = cols[x];
                    if (c == null) continue;
                    if (!has(c)) { Flush(g, pen, points); lastTime = DateTime.MinValue; continue; }
                    if (points.Count > 0 && (c.First - lastTime).TotalSeconds > 10) Flush(g, pen, points);
                    points.Add(new PointF(left + x, y(c)));
                    lastTime = c.Last;
                }
                Flush(g, pen, points);
            }
        }

        static void Flush(Graphics g, Pen pen, List<PointF> points) {
            if (points.Count == 1) using (var dot = new SolidBrush(pen.Color)) g.FillEllipse(dot, points[0].X - 1.5f, points[0].Y - 1.5f, 3, 3);
            else if (points.Count > 1) g.DrawLines(pen, points.ToArray());
            points.Clear();
        }

        static int Nearest(Sample[] data, DateTime t) {
            if (data.Length == 0) return -1;
            int lo = 0, hi = data.Length - 1;
            while (lo < hi) { int mid = (lo + hi) / 2; if (data[mid].Time < t) lo = mid + 1; else hi = mid; }
            if (lo > 0 && (t - data[lo - 1].Time) < (data[lo].Time - t)) return lo - 1;
            return lo;
        }
    }

    public sealed class HistoryTable : Control {
        List<ModeStats> stats = new List<ModeStats>();
        TimeSpan range;

        public HistoryTable() {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Bg; Font = new Font("Segoe UI", 9.5f);
        }

        public void SetData(List<ModeStats> stats, TimeSpan range) { this.stats = stats; this.range = range; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e) { Render(e.Graphics, ClientRectangle, stats, Font); }

        public static void Render(Graphics g, Rectangle bounds, List<ModeStats> stats, Font font) {
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            using (var bg = new SolidBrush(Theme.Bg)) g.FillRectangle(bg, bounds);
            var card = new Rectangle(bounds.Left, bounds.Top + 12, bounds.Width, bounds.Height - 12);
            using (var cb = new SolidBrush(Theme.Card)) g.FillRectangle(cb, card);
            using (var muted = new SolidBrush(Theme.Muted)) using (var ink = new SolidBrush(Theme.Ink)) using (var small = new Font(font.FontFamily, 9f)) {
                g.DrawString("COMPARAÇÃO POR MODO NO PERÍODO", small, muted, card.Left + 16, card.Top + 10);
                g.DrawString("Compare o mesmo tipo de uso (ex.: jogo) antes e depois de mudar o modo ou a curva.", small, muted, card.Left + 300, card.Top + 10);
                string[] heads = { "Modo", "Tempo", "CPU média", "CPU máx.", "GPU média", "GPU máx.", "RPM CPU", "RPM GPU", "W CPU", "W GPU" };
                float[] xs = { 16, 168, 248, 334, 410, 494, 566, 636, 708, 774 };
                float scale = Math.Max(1f, (card.Width - 20) / 840f);
                int y = card.Top + 38;
                for (int i = 0; i < heads.Length; i++) g.DrawString(heads[i], small, muted, card.Left + xs[i] * scale, y);
                using (var line = new Pen(Theme.Grid)) g.DrawLine(line, card.Left + 16, y + 22, card.Right - 16, y + 22);
                y += 28;
                if (stats.Count == 0) { g.DrawString("Sem leituras no período.", font, muted, card.Left + 16, y); return; }
                var pt = CultureInfo.GetCultureInfo("pt-BR");
                foreach (var m in stats) {
                    if (y + 20 > card.Bottom) break;
                    using (var mb = new SolidBrush(Theme.ModeColor(m.Mode))) g.FillRectangle(mb, card.Left + 16, y + 5, 10, 10);
                    string[] cells = {
                        History.ModeName(m.Mode), Duration(m.Duration),
                        m.CpuAvg.ToString("0.0", pt) + " °C", m.CpuMax + " °C",
                        m.GpuCount == 0 ? "desligada" : m.GpuAvg.ToString("0.0", pt) + " °C", m.GpuCount == 0 ? "—" : m.GpuMax + " °C",
                        m.CpuRpmAvg.ToString("#,0", pt), m.GpuRpmAvg.ToString("#,0", pt),
                        m.CpuWAvg < 0 ? "—" : m.CpuWAvg.ToString("0.0", pt), m.GpuWAvg < 0 ? "—" : m.GpuWAvg.ToString("0.0", pt)
                    };
                    for (int i = 0; i < cells.Length; i++) g.DrawString(cells[i], font, ink, card.Left + xs[i] * scale + (i == 0 ? 16 : 0), y);
                    y += 22;
                }
            }
        }

        static string Duration(TimeSpan d) {
            if (d.TotalHours >= 1) return (int)d.TotalHours + " h " + d.Minutes.ToString("00") + " min";
            if (d.TotalMinutes >= 1) return (int)d.TotalMinutes + " min";
            return (int)d.TotalSeconds + " s";
        }
    }
}
