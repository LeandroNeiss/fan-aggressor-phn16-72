using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace FanAggressor {
    // Conversões RGB <-> HSV (H em graus 0–360, S e V de 0 a 1).
    public static class ColorMath {
        public static void ToHsv(Color c, out double h, out double s, out double v) {
            double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
            double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
            v = max;
            s = max <= 0 ? 0 : d / max;
            if (d <= 0) { h = 0; return; }
            if (max == r) h = 60 * (((g - b) / d) % 6);
            else if (max == g) h = 60 * ((b - r) / d + 2);
            else h = 60 * ((r - g) / d + 4);
            if (h < 0) h += 360;
        }
        public static Color FromHsv(double h, double s, double v) {
            h = ((h % 360) + 360) % 360; s = Math.Max(0, Math.Min(1, s)); v = Math.Max(0, Math.Min(1, v));
            double c = v * s, x = c * (1 - Math.Abs((h / 60) % 2 - 1)), m = v - c, r, g, b;
            if (h < 60) { r = c; g = x; b = 0; }
            else if (h < 120) { r = x; g = c; b = 0; }
            else if (h < 180) { r = 0; g = c; b = x; }
            else if (h < 240) { r = 0; g = x; b = c; }
            else if (h < 300) { r = x; g = 0; b = c; }
            else { r = c; g = 0; b = x; }
            return Color.FromArgb((int)Math.Round((r + m) * 255), (int)Math.Round((g + m) * 255), (int)Math.Round((b + m) * 255));
        }
        public static string ToHex(Color c) { return string.Format("#{0:X2}{1:X2}{2:X2}", c.R, c.G, c.B); }
        public static bool TryHex(string text, out Color c) {
            c = Color.Empty;
            string t = (text ?? "").Trim().TrimStart('#');
            int v;
            if (t.Length != 6 || !int.TryParse(t, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out v)) return false;
            c = Color.FromArgb((v >> 16) & 255, (v >> 8) & 255, v & 255);
            return true;
        }
    }

    // Roda de cores: matiz no ângulo, saturação no raio. O bitmap da roda é gerado uma vez por
    // tamanho; ao arrastar só o marcador (e o véu de luminosidade) são redesenhados.
    public sealed class ColorWheel : Control {
        Bitmap wheel;
        int wheelSize;
        double hue, sat, val = 1;
        bool dragging;
        public event EventHandler ColorChanged;   // só por ação do usuário

        public ColorWheel() {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Cross;
        }
        public double Hue { get { return hue; } }
        public double Saturation { get { return sat; } }
        public double Value { get { return val; } }
        public void SetHsv(double h, double s, double v) { hue = h; sat = s; val = v; Invalidate(); }

        int Diameter { get { return Math.Max(10, Math.Min(Width, Height) - 4); } }

        void EnsureBitmap() {
            int d = Diameter;
            if (wheel != null && wheelSize == d) return;
            if (wheel != null) wheel.Dispose();
            wheel = new Bitmap(d, d, PixelFormat.Format32bppArgb);
            wheelSize = d;
            var data = wheel.LockBits(new Rectangle(0, 0, d, d), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            var px = new int[d * d];
            double r = d / 2.0;
            for (int y = 0; y < d; y++) for (int x = 0; x < d; x++) {
                double dx = x + 0.5 - r, dy = y + 0.5 - r, dist = Math.Sqrt(dx * dx + dy * dy) / r;
                if (dist > 1.0) { px[y * d + x] = 0; continue; }
                double h = Math.Atan2(-dy, dx) * 180 / Math.PI; if (h < 0) h += 360;
                var c = ColorMath.FromHsv(h, dist, 1);
                int alpha = dist > 0.985 ? (int)(255 * Math.Max(0, (1.0 - dist) / 0.015)) : 255;   // borda suave
                px[y * d + x] = (alpha << 24) | (c.R << 16) | (c.G << 8) | c.B;
            }
            Marshal.Copy(px, 0, data.Scan0, px.Length);
            wheel.UnlockBits(data);
        }

        protected override void OnPaint(PaintEventArgs e) {
            EnsureBitmap();
            var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
            int d = Diameter, ox = (Width - d) / 2, oy = (Height - d) / 2;
            g.DrawImageUnscaled(wheel, ox, oy);
            int dark = (int)Math.Round((1 - val) * 255);
            if (dark > 0) using (var veil = new SolidBrush(Color.FromArgb(dark, 0, 0, 0))) g.FillEllipse(veil, ox, oy, d, d);
            if (!Enabled) using (var off = new SolidBrush(Color.FromArgb(170, Theme.Card))) g.FillEllipse(off, ox - 1, oy - 1, d + 2, d + 2);
            double a = hue * Math.PI / 180, rad = sat * d / 2.0;
            float mx = (float)(ox + d / 2.0 + Math.Cos(a) * rad), my = (float)(oy + d / 2.0 - Math.Sin(a) * rad);
            using (var outer = new Pen(Color.Black, 3)) g.DrawEllipse(outer, mx - 7, my - 7, 14, 14);
            using (var inner = new Pen(Color.White, 1.6f)) g.DrawEllipse(inner, mx - 7, my - 7, 14, 14);
        }

        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left && Enabled) { dragging = true; Capture = true; Pick(e.Location); } base.OnMouseDown(e); }
        protected override void OnMouseMove(MouseEventArgs e) { if (dragging) Pick(e.Location); base.OnMouseMove(e); }
        protected override void OnMouseUp(MouseEventArgs e) { dragging = false; Capture = false; base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

        void Pick(Point p) {
            int d = Diameter;
            double r = d / 2.0, dx = p.X - Width / 2.0, dy = p.Y - Height / 2.0;
            double h = Math.Atan2(-dy, dx) * 180 / Math.PI; if (h < 0) h += 360;
            hue = h; sat = Math.Min(1, Math.Sqrt(dx * dx + dy * dy) / r);
            Invalidate();
            if (ColorChanged != null) ColorChanged(this, EventArgs.Empty);
        }
        protected override void Dispose(bool disposing) { if (disposing && wheel != null) wheel.Dispose(); base.Dispose(disposing); }
    }

    // Barra de luminosidade (V do HSV), de preto até a cor pura da roda.
    public sealed class ValueBar : Control {
        double hue, sat, val = 1;
        bool dragging;
        public event EventHandler ValueChanged;
        public ValueBar() {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
        }
        public double Value { get { return val; } }
        public void SetHsv(double h, double s, double v) { hue = h; sat = s; val = v; Invalidate(); }
        protected override void OnPaint(PaintEventArgs e) {
            var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new Rectangle(6, 4, Width - 13, Height - 9);
            if (r.Width < 2 || r.Height < 2) return;
            using (var lg = new LinearGradientBrush(r, Color.Black, ColorMath.FromHsv(hue, sat, 1), LinearGradientMode.Horizontal)) g.FillRectangle(lg, r);
            using (var border = new Pen(Theme.Grid)) g.DrawRectangle(border, r);
            if (!Enabled) using (var off = new SolidBrush(Color.FromArgb(170, Theme.Card))) g.FillRectangle(off, r.Left, r.Top, r.Width + 1, r.Height + 1);
            float x = r.Left + (float)(val * r.Width);
            using (var outer = new Pen(Color.Black, 3)) g.DrawRectangle(outer, x - 4, 1, 8, Height - 3);
            using (var inner = new Pen(Color.White, 1.5f)) g.DrawRectangle(inner, x - 4, 1, 8, Height - 3);
        }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left && Enabled) { dragging = true; Capture = true; Pick(e.X); } base.OnMouseDown(e); }
        protected override void OnMouseMove(MouseEventArgs e) { if (dragging) Pick(e.X); base.OnMouseMove(e); }
        protected override void OnMouseUp(MouseEventArgs e) { dragging = false; Capture = false; base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
        void Pick(int x) {
            val = Math.Max(0, Math.Min(1, (x - 6) / (double)Math.Max(1, Width - 13)));
            Invalidate();
            if (ValueChanged != null) ValueChanged(this, EventArgs.Empty);
        }
    }

    // Prévia simples do teclado: 4 faixas (zonas 1, 2, 4 e 8, da esquerda para a direita, ordem a confirmar).
    public sealed class KeyboardPreview : Control {
        public Color[] Bands = { Color.Red, Color.Lime, Color.Blue, Color.White };
        public bool Rainbow;          // Néon e Onda: o firmware escolhe as cores
        public int Highlight = -1;    // faixa selecionada (-1 = teclado inteiro)
        public double Brightness = 1;
        public string Caption = "";
        public KeyboardPreview() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true); }
        Color BandColor(int i, float xFrac) {
            Color c = Rainbow ? ColorMath.FromHsv(xFrac * 300, 1, 1) : Bands[i];
            double b = Math.Max(0.12, Brightness);
            return Color.FromArgb((int)(c.R * b), (int)(c.G * b), (int)(c.B * b));
        }
        protected override void OnPaint(PaintEventArgs e) {
            var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Theme.Card);
            var body = new Rectangle(2, 2, Width - 5, Height - 22);
            using (var b = new SolidBrush(Color.FromArgb(14, 18, 26))) g.FillRectangle(b, body);
            using (var p = new Pen(Theme.Grid)) g.DrawRectangle(p, body);
            int rows = 5, cols = 16;
            float kw = (body.Width - 12) / (float)cols, kh = (body.Height - 10) / (float)rows;
            for (int r = 0; r < rows; r++) for (int c = 0; c < cols; c++) {
                float x = body.Left + 6 + c * kw, y = body.Top + 5 + r * kh;
                int zone = Math.Min(3, c * 4 / cols);
                if (r == rows - 1 && c >= 4 && c <= 10) { if (c != 4) continue; }   // barra de espaço
                float w = (r == rows - 1 && c == 4) ? kw * 7 : kw;
                var col = BandColor(zone, (c + 0.5f) / cols);
                using (var key = new SolidBrush(Color.FromArgb(70, col))) g.FillRectangle(key, x + 1.5f, y + 1.5f, w - 3, kh - 3);
                using (var edge = new Pen(col, 1.4f)) g.DrawRectangle(edge, x + 1.5f, y + 1.5f, w - 3, kh - 3);
            }
            if (Highlight >= 0 && Highlight < 4) {
                float x0 = body.Left + 6 + Highlight * 4 * kw;
                using (var hl = new Pen(Color.White, 2) { DashStyle = DashStyle.Dash }) g.DrawRectangle(hl, x0, body.Top + 3, kw * 4, body.Height - 6);
            }
            using (var t = new SolidBrush(Theme.Muted)) using (var f = new Font("Segoe UI", 8)) g.DrawString(Caption, f, t, 2, Height - 18);
        }
    }
}
