using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Windows.Forms;
using Microsoft.Win32;

namespace FreefallGui
{
    public enum DropBuddyState
    {
        Idle,
        Listening,
        Thinking,
        Working,
        Paused,
        Error,
        Done
    }

    /// <summary>
    /// Exact design tokens mirrored from app/Sources/FreefallClient/UI/Theme.swift.
    /// Supports Light, Dark, and System (Windows AppsUseLightTheme).
    /// </summary>
    public static class UiTheme
    {
        private static bool isDark = true;
        public static bool IsDark { get { return isDark; } }

        public static void ApplyMode(string themeMode)
        {
            string m = (themeMode ?? "system").Trim().ToLowerInvariant();
            if (m == "light") isDark = false;
            else if (m == "dark") isDark = true;
            else isDark = !SystemPrefersLight();
        }

        public static bool SystemPrefersLight()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", false))
                {
                    if (key != null)
                    {
                        object val = key.GetValue("AppsUseLightTheme");
                        if (val is int) return ((int)val) != 0;
                    }
                }
            }
            catch { }
            return false;
        }

        public static Color Canopy { get { return isDark ? Color.FromArgb(0xFF, 0x72, 0x46) : Color.FromArgb(0xFF, 0x62, 0x33); } }
        public static Color CanopyHi { get { return isDark ? Color.FromArgb(0xFF, 0x9C, 0x73) : Color.FromArgb(0xFF, 0x8F, 0x61); } }
        public static Color CanopyDeep { get { return isDark ? Color.FromArgb(0xF0, 0x58, 0x2B) : Color.FromArgb(0xE3, 0x4A, 0x1C); } }
        public static Color CanopySoft { get { return isDark ? Color.FromArgb(0x3B, 0x24, 0x1E) : Color.FromArgb(0xFF, 0xE8, 0xE0); } }
        public static Color Sky { get { return isDark ? Color.FromArgb(0x7E, 0xAF, 0xFF) : Color.FromArgb(0x5E, 0x9B, 0xFF); } }
        public static Color Hold { get { return isDark ? Color.FromArgb(0xFF, 0xBB, 0x2E) : Color.FromArgb(0xF2, 0xA6, 0x00); } }
        public static Color HoldDeep { get { return isDark ? Color.FromArgb(0xE8, 0xA0, 0x10) : Color.FromArgb(0xD4, 0x8A, 0x00); } }
        public static Color Cutaway { get { return isDark ? Color.FromArgb(0xFF, 0x55, 0x77) : Color.FromArgb(0xE3, 0x36, 0x5A); } }
        public static Color CutawaySoft { get { return isDark ? Color.FromArgb(0x3D, 0x1E, 0x27) : Color.FromArgb(0xFC, 0xE4, 0xEA); } }
        public static Color Landed { get { return isDark ? Color.FromArgb(0x38, 0xC9, 0x8B) : Color.FromArgb(0x1F, 0xA9, 0x71); } }

        public static Color Surface { get { return isDark ? Color.FromArgb(0x1D, 0x1F, 0x26) : Color.FromArgb(0xFF, 0xFF, 0xFF); } }
        public static Color SurfaceSunken { get { return isDark ? Color.FromArgb(0x15, 0x17, 0x1C) : Color.FromArgb(0xF2, 0xF3, 0xF5); } }
        public static Color SurfaceOverlay { get { return isDark ? Color.FromArgb(0x25, 0x28, 0x32) : Color.FromArgb(0xFF, 0xFF, 0xFF); } }
        public static Color Ink { get { return isDark ? Color.FromArgb(0xF3, 0xF4, 0xF7) : Color.FromArgb(0x15, 0x17, 0x1C); } }
        public static Color Ink2 { get { return isDark ? Color.FromArgb(0xA4, 0xA9, 0xB5) : Color.FromArgb(0x5A, 0x60, 0x6C); } }
        public static Color Ink3 { get { return isDark ? Color.FromArgb(0x6D, 0x73, 0x80) : Color.FromArgb(0x8C, 0x91, 0x9C); } }
        public static Color Hairline { get { return isDark ? Color.FromArgb(0x2D, 0x30, 0x3A) : Color.FromArgb(0xE6, 0xE8, 0xEC); } }
        public static Color HairlineStrong { get { return isDark ? Color.FromArgb(0x3E, 0x42, 0x50) : Color.FromArgb(0xD2, 0xD5, 0xDC); } }
        public static Color PillBg { get { return Color.FromArgb(242, 0x1A, 0x1D, 0x24); } }

        public static Font DisplayFont { get { return MakeFont(20f, FontStyle.Bold); } }
        public static Font HeadlineFont { get { return MakeFont(10.0f, FontStyle.Bold); } }
        public static Font BodyFont { get { return MakeFont(9.2f, FontStyle.Regular); } }
        public static Font LabelFont { get { return MakeFont(8.5f, FontStyle.Bold); } }
        public static Font CalloutFont { get { return MakeFont(8.5f, FontStyle.Regular); } }
        public static Font CaptionFont { get { return MakeFont(7.8f, FontStyle.Regular); } }
        public static Font MonoFont { get { return new Font("Consolas", 8.0f, FontStyle.Regular); } }

        private static Font MakeFont(float size, FontStyle style)
        {
            if (style == FontStyle.Bold)
            {
                try { return new Font("Segoe UI Semibold", size, FontStyle.Regular); }
                catch { return new Font("Segoe UI", size, FontStyle.Bold); }
            }
            return new Font("Segoe UI", size, style);
        }

        public static GraphicsPath RoundedPath(RectangleF bounds, float radius)
        {
            var path = new GraphicsPath();
            float r = Math.Max(1f, Math.Min(radius, Math.Min(bounds.Width, bounds.Height) / 2f));
            float d = r * 2f;
            path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
            path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
            path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        public static void ApplyWindowRoundRegion(Form form, int radius)
        {
            if (form == null || form.Width <= 0 || form.Height <= 0) return;
            using (var path = RoundedPath(new RectangleF(0, 0, form.Width, form.Height), radius))
            {
                form.Region = new Region(path);
            }
        }

        public static void PaintAltitudeGradient(Graphics g, Rectangle rect)
        {
            var blend = new ColorBlend(4);
            blend.Colors = new[]
            {
                Color.FromArgb(0x8D, 0xB3, 0xEC),
                Color.FromArgb(0xC9, 0xD3, 0xEA),
                Color.FromArgb(0xF6, 0xC9, 0xA8),
                Color.FromArgb(0xF4, 0xA2, 0x7C)
            };
            blend.Positions = new[] { 0f, 0.35f, 0.72f, 1f };
            using (var br = new LinearGradientBrush(rect, blend.Colors[0], blend.Colors[3], LinearGradientMode.Vertical))
            {
                br.InterpolationColors = blend;
                g.FillRectangle(br, rect);
            }
        }
    }

    public static class DropPainter
    {
        public static GraphicsPath CreateDropPath(RectangleF b)
        {
            var path = new GraphicsPath();
            float x = b.X, y = b.Y, w = b.Width, h = b.Height;
            path.AddBezier(
                x + w * 0.08f, y + h * 0.08f,
                x + w * 0.56f, y + h * 0.01f,
                x + w * 0.99f, y + h * 0.36f,
                x + w * 0.87f, y + h * 0.74f);
            path.AddBezier(
                x + w * 0.87f, y + h * 0.74f,
                x + w * 0.72f, y + h * 1.03f,
                x + w * 0.25f, y + h * 0.97f,
                x + w * 0.14f, y + h * 0.62f);
            path.AddBezier(
                x + w * 0.14f, y + h * 0.62f,
                x + w * 0.06f, y + h * 0.39f,
                x + w * 0.02f, y + h * 0.20f,
                x + w * 0.08f, y + h * 0.08f);
            path.CloseFigure();
            return path;
        }

        public static void DrawDrop(Graphics g, RectangleF r, DropBuddyState state, float phase, bool showBorder)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float cx = r.X + r.Width / 2f;
            float cy = r.Y + r.Height / 2f;

            // Voice rings for Listening state
            if (state == DropBuddyState.Listening)
            {
                float r1 = r.Width * (0.72f + 0.12f * (float)Math.Sin(phase));
                float r2 = r.Width * (0.98f + 0.14f * (float)Math.Cos(phase * 0.85f));
                using (var p1 = new Pen(Color.FromArgb(115, 0xFF, 0x72, 0x46), 3.0f))
                using (var p2 = new Pen(Color.FromArgb(55, 0xFF, 0x72, 0x46), 2.5f))
                {
                    g.DrawEllipse(p1, cx - r1, cy - r1, r1 * 2f, r1 * 2f);
                    g.DrawEllipse(p2, cx - r2, cy - r2, r2 * 2f, r2 * 2f);
                }
            }

            // Soft glow halo
            Color cHi, cMid, cDeep;
            if (state == DropBuddyState.Paused)
            {
                cHi = Color.FromArgb(0xFF, 0xD2, 0x5E);
                cMid = Color.FromArgb(0xF5, 0xB0, 0x16);
                cDeep = Color.FromArgb(0xD4, 0x8A, 0x00);
            }
            else if (state == DropBuddyState.Error)
            {
                cHi = Color.FromArgb(0xFF, 0x78, 0x94);
                cMid = Color.FromArgb(0xE8, 0x3F, 0x62);
                cDeep = Color.FromArgb(0xC6, 0x26, 0x49);
            }
            else
            {
                cHi = Color.FromArgb(0xFF, 0x98, 0x6E);
                cMid = Color.FromArgb(0xFF, 0x68, 0x38);
                cDeep = Color.FromArgb(0xE3, 0x4A, 0x1C);
            }

            using (var halo = new SolidBrush(Color.FromArgb(42, cMid)))
                g.FillEllipse(halo, r.X - 4, r.Y - 4, r.Width + 8, r.Height + 8);

            using (var path = CreateDropPath(r))
            {
                using (var grad = new LinearGradientBrush(r, cHi, cDeep, 45f))
                {
                    var cb = new ColorBlend(3);
                    cb.Colors = new[] { cHi, cMid, cDeep };
                    cb.Positions = new[] { 0f, 0.55f, 1f };
                    grad.InterpolationColors = cb;
                    g.FillPath(grad, path);
                }

                // Specular highlight inside the drop
                var spec = new RectangleF(r.X + r.Width * 0.25f, r.Y + r.Height * 0.28f, r.Width * 0.36f, r.Height * 0.38f);
                using (var sbr = new SolidBrush(Color.FromArgb(95, 255, 255, 255)))
                    g.FillEllipse(sbr, spec);

                // Light shimmer sweep for Thinking
                if (state == DropBuddyState.Thinking)
                {
                    float offset = (float)(Math.Sin(phase * 1.4f) * 0.5 + 0.5) * r.Width * 0.9f;
                    var clipSave = g.Save();
                    g.SetClip(path);
                    using (var sh = new LinearGradientBrush(
                        new PointF(r.X + offset - r.Width * 0.3f, r.Y),
                        new PointF(r.X + offset + r.Width * 0.3f, r.Bottom),
                        Color.FromArgb(0, 255, 255, 255),
                        Color.FromArgb(140, 255, 255, 255)))
                    {
                        g.FillRectangle(sh, r.X + offset - r.Width * 0.35f, r.Y, r.Width * 0.7f, r.Height);
                    }
                    g.Restore(clipSave);
                }

                if (showBorder)
                {
                    using (var pen = new Pen(Color.FromArgb(245, 255, 255, 255), Math.Max(1.2f, r.Width * 0.06f)))
                        g.DrawPath(pen, path);
                }
            }

            // State inner glyphs matching assets/freefall-app-states-dark.png
            if (state == DropBuddyState.Paused)
            {
                float bw = Math.Max(2f, r.Width * 0.095f);
                float bh = r.Height * 0.30f;
                float gx = cx - bw * 1.3f;
                float gy = cy - bh * 0.38f;
                using (var br = new SolidBrush(Color.White))
                {
                    g.FillRectangle(br, gx, gy, bw, bh);
                    g.FillRectangle(br, gx + bw * 1.8f, gy, bw, bh);
                }
            }
            else if (state == DropBuddyState.Error)
            {
                float bw = Math.Max(2f, r.Width * 0.10f);
                float bh = r.Height * 0.25f;
                using (var br = new SolidBrush(Color.White))
                {
                    g.FillRectangle(br, cx - bw * 0.45f, cy - bh * 0.75f, bw, bh);
                    g.FillEllipse(br, cx - bw * 0.45f, cy + bh * 0.42f, bw, bw);
                }
            }
            else if (state == DropBuddyState.Done)
            {
                using (var pen = new Pen(Color.White, Math.Max(1.8f, r.Width * 0.085f)))
                {
                    pen.StartCap = LineCap.Round;
                    pen.EndCap = LineCap.Round;
                    pen.LineJoin = LineJoin.Round;
                    g.DrawLines(pen, new[]
                    {
                        new PointF(cx - r.Width * 0.16f, cy + r.Height * 0.05f),
                        new PointF(cx - r.Width * 0.03f, cy + r.Height * 0.18f),
                        new PointF(cx + r.Width * 0.20f, cy - r.Height * 0.08f)
                    });
                }
            }
        }
    }

    public class RoundedCardPanel : Panel
    {
        public int CornerRadius { get; set; }
        public bool UseSunken { get; set; }
        public bool DrawBorder { get; set; }

        public RoundedCardPanel()
        {
            CornerRadius = 10;
            UseSunken = true;
            DrawBorder = true;
            DoubleBuffered = true;
            ResizeRedraw = true;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent != null ? Parent.BackColor : UiTheme.Surface);
            var rect = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (var path = UiTheme.RoundedPath(rect, CornerRadius))
            {
                using (var br = new SolidBrush(UseSunken ? UiTheme.SurfaceSunken : UiTheme.Surface))
                    g.FillPath(br, path);
                if (DrawBorder)
                {
                    using (var pen = new Pen(UiTheme.Hairline, 1f))
                        g.DrawPath(pen, path);
                }
            }
        }
    }

    /// <summary>
    /// Exact macOS ModeSegments control: Dry-run | Background | Drive | Guide.
    /// White/elevated active pill with subtle shadow on a sunken track.
    /// </summary>
    public class ModeSegmentsControl : Control
    {
        private readonly string[] labels = { "Dry-run", "Background", "Drive", "Guide" };
        private readonly float[] weights = { 0.22f, 0.33f, 0.22f, 0.23f };
        private int selectedIndex = 0;
        public event Action<int> ModeSelected;

        public int SelectedIndex
        {
            get { return selectedIndex; }
            set
            {
                if (value < 0) value = 0;
                if (value >= labels.Length) value = labels.Length - 1;
                selectedIndex = value;
                Invalidate();
            }
        }

        public ModeSegmentsControl()
        {
            DoubleBuffered = true;
            ResizeRedraw = true;
            Cursor = Cursors.Hand;
            Height = 32;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            float innerW = Width - 6f;
            float cur = 3f;
            for (int i = 0; i < labels.Length; i++)
            {
                float sw = innerW * weights[i];
                if (e.X >= cur && e.X <= cur + sw)
                {
                    if (ModeSelected != null) ModeSelected(i);
                    return;
                }
                cur += sw;
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.Clear(Parent != null ? Parent.BackColor : UiTheme.Surface);

            // Sunken track
            var trackRect = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (var trackPath = UiTheme.RoundedPath(trackRect, 9f))
            using (var trackBg = new SolidBrush(UiTheme.SurfaceSunken))
                g.FillPath(trackBg, trackPath);

            float innerW = Width - 6f;
            float xAt = 3f;
            var segRects = new RectangleF[labels.Length];
            for (int i = 0; i < labels.Length; i++)
            {
                float sw = innerW * weights[i];
                segRects[i] = new RectangleF(xAt, 3f, sw, Height - 6f);
                xAt += sw;
            }

            var activeRect = segRects[selectedIndex];
            var shadowRect = new RectangleF(activeRect.X, activeRect.Y + 1f, activeRect.Width, activeRect.Height);
            using (var sp = UiTheme.RoundedPath(shadowRect, 7f))
            using (var sb = new SolidBrush(Color.FromArgb(UiTheme.IsDark ? 60 : 24, 0, 0, 0)))
                g.FillPath(sb, sp);
            using (var ap = UiTheme.RoundedPath(activeRect, 7f))
            using (var ab = new SolidBrush(UiTheme.IsDark ? Color.FromArgb(0x28, 0x2B, 0x34) : Color.White))
                g.FillPath(ab, ap);

            var sf = new StringFormat(StringFormatFlags.NoWrap) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            for (int i = 0; i < labels.Length; i++)
            {
                bool active = (i == selectedIndex);
                using (var font = active ? UiTheme.LabelFont : UiTheme.CalloutFont)
                using (var br = new SolidBrush(active ? UiTheme.Ink : UiTheme.Ink2))
                    g.DrawString(labels[i], font, br, segRects[i], sf);
            }
        }
    }

    /// <summary>
    /// Exact macOS askField: rounded 40px sunken container, circular Canopy-outlined
    /// mic button (filled Canopy while listening), live animated voice waveform,
    /// borderless input text box, and ^Space keycap badge.
    /// </summary>
    public class AskInputBar : Panel
    {
        public readonly TextBox Input;
        private readonly Panel micBtn;
        private readonly Panel waveformPanel;
        private readonly Label lblKeycap;
        private readonly Label lblPlaceholder;
        private readonly Timer waveTimer;
        private float wavePhase = 0f;
        private bool isListening;
        private bool isFocused;

        public event Action MicClicked;
        public event Action SubmitRequested;

        public AskInputBar()
        {
            Height = 42;
            DoubleBuffered = true;
            ResizeRedraw = true;

            micBtn = new Panel
            {
                Location = new Point(7, 7),
                Size = new Size(28, 28),
                Cursor = Cursors.Hand
            };
            micBtn.Paint += PaintMic;
            micBtn.Click += (s, e) => { if (MicClicked != null) MicClicked(); };

            Input = new TextBox
            {
                BorderStyle = BorderStyle.None,
                Location = new Point(43, 12),
                Size = new Size(216, 18),
                Font = UiTheme.BodyFont
            };
            Input.GotFocus += (s, e) => { isFocused = true; lblPlaceholder.Visible = false; Invalidate(); };
            Input.LostFocus += (s, e) => { isFocused = false; lblPlaceholder.Visible = string.IsNullOrEmpty(Input.Text) && !isListening; Invalidate(); };
            Input.TextChanged += (s, e) => { lblPlaceholder.Visible = string.IsNullOrEmpty(Input.Text) && !isFocused && !isListening; };
            Input.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter && !e.Shift)
                {
                    e.SuppressKeyPress = true;
                    if (SubmitRequested != null) SubmitRequested();
                }
            };

            lblPlaceholder = new Label
            {
                Text = "Ask Freefall to do something",
                Location = new Point(43, 12),
                Size = new Size(212, 18),
                Font = UiTheme.BodyFont,
                Cursor = Cursors.IBeam
            };
            lblPlaceholder.Click += (s, e) => Input.Focus();

            waveformPanel = new Panel
            {
                Location = new Point(43, 7),
                Size = new Size(212, 28),
                Visible = false
            };
            waveformPanel.Paint += PaintWaveform;

            lblKeycap = new Label
            {
                Text = "^Space",
                Location = new Point(268, 10),
                Size = new Size(56, 22),
                TextAlign = ContentAlignment.MiddleCenter,
                Font = UiTheme.CaptionFont,
                Cursor = Cursors.Hand
            };
            lblKeycap.Paint += (s, e) =>
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(UiTheme.SurfaceSunken);
                var r = new RectangleF(0.5f, 0.5f, lblKeycap.Width - 1.5f, lblKeycap.Height - 1.5f);
                using (var p = UiTheme.RoundedPath(r, 5f))
                using (var br = new SolidBrush(UiTheme.Surface))
                using (var pen = new Pen(UiTheme.HairlineStrong, 1f))
                {
                    g.FillPath(br, p);
                    g.DrawPath(pen, p);
                }
                var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                using (var br = new SolidBrush(UiTheme.Ink2))
                    g.DrawString(lblKeycap.Text, UiTheme.CaptionFont, br, r, sf);
            };
            lblKeycap.Click += (s, e) => { if (SubmitRequested != null && !string.IsNullOrWhiteSpace(Input.Text)) SubmitRequested(); else Input.Focus(); };

            waveTimer = new Timer { Interval = 55 };
            waveTimer.Tick += (s, e) =>
            {
                wavePhase += 0.35f;
                waveformPanel.Invalidate();
            };

            Controls.AddRange(new Control[] { micBtn, lblPlaceholder, Input, waveformPanel, lblKeycap });
            ApplyTheme();
        }

        public void ShowPlaceholderForShot()
        {
            lblPlaceholder.Visible = true;
            lblPlaceholder.BringToFront();
            Invalidate();
        }

        public void SetListening(bool listening)
        {
            isListening = listening;
            waveformPanel.Visible = listening;
            Input.Visible = !listening;
            lblPlaceholder.Visible = !listening && string.IsNullOrEmpty(Input.Text) && !isFocused;
            if (listening) waveTimer.Start();
            else waveTimer.Stop();
            micBtn.Invalidate();
            Invalidate();
        }

        public void ApplyTheme()
        {
            BackColor = UiTheme.SurfaceSunken;
            micBtn.BackColor = UiTheme.SurfaceSunken;
            Input.BackColor = UiTheme.SurfaceSunken;
            Input.ForeColor = UiTheme.Ink;
            lblPlaceholder.BackColor = UiTheme.SurfaceSunken;
            lblPlaceholder.ForeColor = UiTheme.Ink3;
            waveformPanel.BackColor = UiTheme.SurfaceSunken;
            lblKeycap.BackColor = UiTheme.SurfaceSunken;
            lblKeycap.ForeColor = UiTheme.Ink2;
            lblKeycap.Invalidate();
            micBtn.Invalidate();
            Invalidate();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (lblKeycap != null && Input != null)
            {
                lblKeycap.Location = new Point(Width - 64, 10);
                int inputW = Math.Max(80, Width - 116);
                Input.Size = new Size(inputW, 18);
                lblPlaceholder.Size = new Size(inputW, 18);
                waveformPanel.Size = new Size(inputW, 28);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent != null ? Parent.BackColor : UiTheme.Surface);
            var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (var p = UiTheme.RoundedPath(r, 9f))
            using (var br = new SolidBrush(UiTheme.SurfaceSunken))
            using (var pen = new Pen(isFocused || isListening ? UiTheme.Canopy : UiTheme.Hairline, isFocused || isListening ? 1.5f : 1f))
            {
                g.FillPath(br, p);
                g.DrawPath(pen, p);
            }
        }

        private void PaintMic(object sender, PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(UiTheme.SurfaceSunken);
            var r = new RectangleF(1f, 1f, 25f, 25f);
            if (isListening)
            {
                using (var br = new SolidBrush(UiTheme.Canopy))
                    g.FillEllipse(br, r);
            }
            else
            {
                using (var pen = new Pen(UiTheme.Canopy, 1.4f))
                    g.DrawEllipse(pen, r);
            }

            Color fg = isListening ? Color.White : UiTheme.Canopy;
            using (var br = new SolidBrush(fg))
            using (var pen = new Pen(fg, 1.4f))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                // Capsule mic body
                using (var mp = UiTheme.RoundedPath(new RectangleF(10.8f, 6.8f, 5.4f, 8.8f), 2.7f))
                    g.FillPath(br, mp);
                // U-arc cradle
                g.DrawArc(pen, 8.5f, 9.5f, 10f, 8.2f, 0, 180);
                // Stem + base
                g.DrawLine(pen, 13.5f, 18.0f, 13.5f, 20.6f);
                g.DrawLine(pen, 10.6f, 20.6f, 16.4f, 20.6f);
            }
        }

        private void PaintWaveform(object sender, PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(UiTheme.SurfaceSunken);
            int bars = 9;
            float startX = 2f;
            float midY = waveformPanel.Height / 2f;
            using (var br = new SolidBrush(UiTheme.Canopy))
            {
                for (int i = 0; i < bars; i++)
                {
                    float amp = 0.25f + 0.72f * (float)Math.Abs(Math.Sin(wavePhase + i * 0.65f));
                    float bh = 4f + amp * 16f;
                    using (var bp = UiTheme.RoundedPath(new RectangleF(startX + i * 6.5f, midY - bh / 2f, 3.2f, bh), 1.6f))
                        g.FillPath(br, bp);
                }
            }
            using (var br = new SolidBrush(UiTheme.Ink2))
                g.DrawString("Listening...", UiTheme.CalloutFont, br, startX + bars * 6.5f + 6f, 6f);
        }
    }

    public class StopCapsuleButton : Control
    {
        public StopCapsuleButton()
        {
            Size = new Size(64, 24);
            Cursor = Cursors.Hand;
            DoubleBuffered = true;
            Text = "Stop";
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.Clear(Parent != null ? Parent.BackColor : UiTheme.SurfaceSunken);
            var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (var p = UiTheme.RoundedPath(r, (Height - 2f) / 2f))
            using (var br = new SolidBrush(UiTheme.Surface))
            using (var pen = new Pen(UiTheme.HairlineStrong, 1f))
            {
                g.FillPath(br, p);
                g.DrawPath(pen, p);
            }
            using (var sq = UiTheme.RoundedPath(new RectangleF(10f, Height / 2f - 3.5f, 7f, 7f), 1.5f))
            using (var sbr = new SolidBrush(UiTheme.Cutaway))
                g.FillPath(sbr, sq);
            using (var tbr = new SolidBrush(UiTheme.Ink))
                g.DrawString(Text, UiTheme.LabelFont, tbr, 21f, (Height - 15f) / 2f - 0.5f);
        }
    }

    public class StepRowItem
    {
        public string Status; // "done", "active", "waiting", "todo", "failed"
        public string Label;
        public string Timing;
    }

    public class StepTimelinePanel : Panel
    {
        private readonly List<StepRowItem> items = new List<StepRowItem>();
        public StepTimelinePanel()
        {
            DoubleBuffered = true;
            ResizeRedraw = true;
        }

        public void SetSteps(List<StepRowItem> newItems)
        {
            items.Clear();
            if (newItems != null) items.AddRange(newItems);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.Clear(UiTheme.SurfaceSunken);
            if (items.Count == 0) return;

            int rowH = 23;
            float cx = 9f;
            if (items.Count > 1)
            {
                using (var linePen = new Pen(UiTheme.HairlineStrong, 1f))
                    g.DrawLine(linePen, cx, 11f, cx, 11f + (items.Count - 1) * rowH);
            }

            var sfRight = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center };
            for (int i = 0; i < items.Count; i++)
            {
                var it = items[i];
                float y = i * rowH;
                var gr = new RectangleF(cx - 7.5f, y + 3.5f, 15f, 15f);
                if (it.Status == "done")
                {
                    using (var bg = new SolidBrush(UiTheme.CanopySoft)) g.FillEllipse(bg, gr);
                    using (var pen = new Pen(UiTheme.Canopy, 1.7f))
                    {
                        pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round; pen.LineJoin = LineJoin.Round;
                        g.DrawLines(pen, new[] { new PointF(cx - 3.2f, y + 11.2f), new PointF(cx - 0.8f, y + 13.5f), new PointF(cx + 3.6f, y + 8.6f) });
                    }
                }
                else if (it.Status == "waiting")
                {
                    using (var bg = new SolidBrush(UiTheme.SurfaceSunken)) g.FillEllipse(bg, gr);
                    using (var pen = new Pen(UiTheme.Hold, 2.0f)) g.DrawEllipse(pen, gr.X + 1.5f, gr.Y + 1.5f, 12f, 12f);
                }
                else if (it.Status == "active")
                {
                    using (var bg = new SolidBrush(UiTheme.CanopySoft)) g.FillEllipse(bg, gr);
                    using (var dot = new SolidBrush(UiTheme.Canopy)) g.FillEllipse(dot, cx - 3f, y + 8f, 6f, 6f);
                }
                else if (it.Status == "failed")
                {
                    using (var bg = new SolidBrush(UiTheme.CutawaySoft)) g.FillEllipse(bg, gr);
                    using (var pen = new Pen(UiTheme.Cutaway, 1.6f))
                    {
                        g.DrawLine(pen, cx - 2.6f, y + 8.4f, cx + 2.6f, y + 13.6f);
                        g.DrawLine(pen, cx + 2.6f, y + 8.4f, cx - 2.6f, y + 13.6f);
                    }
                }
                else
                {
                    using (var bg = new SolidBrush(UiTheme.SurfaceSunken)) g.FillEllipse(bg, gr);
                    using (var pen = new Pen(UiTheme.Ink3, 1.1f)) g.DrawEllipse(pen, gr.X + 1.5f, gr.Y + 1.5f, 12f, 12f);
                }

                bool strong = it.Status == "active" || it.Status == "waiting";
                Color tc = it.Status == "todo" ? UiTheme.Ink3 : UiTheme.Ink;
                using (var f = strong ? UiTheme.LabelFont : UiTheme.CalloutFont)
                using (var br = new SolidBrush(tc))
                    g.DrawString(it.Label ?? "", f, br, new RectangleF(24f, y + 1f, Width - 86f, 20f));

                if (!string.IsNullOrEmpty(it.Timing))
                {
                    Color mc = it.Status == "waiting" ? UiTheme.Hold : UiTheme.Ink3;
                    using (var br = new SolidBrush(mc))
                        g.DrawString(it.Timing, UiTheme.MonoFont, br, new RectangleF(Width - 68f, y, 66f, 21f), sfRight);
                }
            }
        }
    }

    /// <summary>
    /// Exact macOS confirmation pill (assets/freefall-app-confirm-light.png):
    /// circular countdown ring, action label, Cancel pill, and Canopy Now action.
    /// </summary>
    public class ConfirmPillForm : Form
    {
        private readonly string actionLabel;
        private int secondsLeft;
        private readonly int totalSeconds;
        private readonly Timer tickTimer;

        public ConfirmPillForm(string label, int seconds)
        {
            actionLabel = label ?? "Confirm action";
            totalSeconds = Math.Max(1, seconds);
            secondsLeft = totalSeconds;

            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterScreen;
            ShowInTaskbar = false;
            TopMost = true;
            DoubleBuffered = true;
            Size = new Size(390, 56);
            BackColor = UiTheme.Surface;
            UiTheme.ApplyWindowRoundRegion(this, 28);

            var btnCancel = new Button
            {
                Text = "Cancel",
                Location = new Point(236, 12),
                Size = new Size(72, 32),
                FlatStyle = FlatStyle.Flat,
                BackColor = UiTheme.SurfaceSunken,
                ForeColor = UiTheme.Ink,
                Font = UiTheme.LabelFont,
                Cursor = Cursors.Hand
            };
            btnCancel.FlatAppearance.BorderSize = 0;
            btnCancel.Click += (s, e) => { DialogResult = DialogResult.Cancel; Close(); };

            var btnNow = new Button
            {
                Text = "Now",
                Location = new Point(314, 12),
                Size = new Size(58, 32),
                FlatStyle = FlatStyle.Flat,
                BackColor = UiTheme.Surface,
                ForeColor = UiTheme.Canopy,
                Font = UiTheme.LabelFont,
                Cursor = Cursors.Hand
            };
            btnNow.FlatAppearance.BorderSize = 0;
            btnNow.Click += (s, e) => { DialogResult = DialogResult.OK; Close(); };

            Controls.Add(btnCancel);
            Controls.Add(btnNow);

            tickTimer = new Timer { Interval = 1000 };
            tickTimer.Tick += (s, e) =>
            {
                secondsLeft--;
                if (secondsLeft <= 0)
                {
                    tickTimer.Stop();
                    DialogResult = DialogResult.Cancel;
                    Close();
                }
                else Invalidate();
            };
            Shown += (s, e) => tickTimer.Start();
            FormClosing += (s, e) => tickTimer.Stop();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.Clear(UiTheme.Surface);
            using (var border = new Pen(UiTheme.HairlineStrong, 1.5f))
            using (var path = UiTheme.RoundedPath(new RectangleF(1f, 1f, Width - 2f, Height - 2f), 27f))
                g.DrawPath(border, path);

            // Countdown ring
            var ring = new RectangleF(14f, 13f, 30f, 30f);
            using (var track = new Pen(UiTheme.Hairline, 2.5f))
                g.DrawEllipse(track, ring);
            float sweep = 360f * (secondsLeft / (float)totalSeconds);
            using (var arc = new Pen(UiTheme.Hold, 2.6f))
                g.DrawArc(arc, ring, -90f, sweep);
            var sfC = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            using (var br = new SolidBrush(UiTheme.Ink))
                g.DrawString(secondsLeft.ToString(), UiTheme.LabelFont, br, ring, sfC);

            using (var br = new SolidBrush(UiTheme.Ink))
                g.DrawString(actionLabel, UiTheme.LabelFont, br, 54f, 19f);
            using (var br = new SolidBrush(UiTheme.Ink2))
                g.DrawString("in " + secondsLeft + " s", UiTheme.CalloutFont, br, 168f, 19f);
        }
    }

    /// <summary>
    /// Renders real Windows GDI+ / WinForms verification screenshots (--shot outdir)
    /// for side-by-side comparison with assets/freefall-app-*.png.
    /// </summary>
    public static class ShotRenderer
    {
        public static void RenderAll(string outDir)
        {
            Directory.CreateDirectory(outDir);

            // 1. Light & Dark popovers from the actual CompanionForm
            RenderPopover(Path.Combine(outDir, "win-popover-light.png"), "light");
            RenderPopover(Path.Combine(outDir, "win-popover-dark.png"), "dark");

            // 2. Onboarding light (altitude hero + chips + 6-dash progress)
            UiTheme.ApplyMode("light");
            using (var wiz = new OnboardingDialog())
            {
                SaveFormShot(wiz, Path.Combine(outDir, "win-onboarding-light.png"));
            }

            // 3. Confirmation pill
            UiTheme.ApplyMode("light");
            using (var pill = new ConfirmPillForm("Press Search", 30))
            {
                SaveFormShot(pill, Path.Combine(outDir, "win-confirm-light.png"));
            }

            // 4. 7-state Drop companion strip (matches assets/freefall-app-states-dark.png)
            RenderStatesStrip(Path.Combine(outDir, "win-states-dark.png"));
        }

        private static void RenderPopover(string path, string theme)
        {
            UiTheme.ApplyMode(theme);
            SettingsStore.ThemeMode = theme;
            using (var f = new CompanionForm(true))
            {
                f.ApplySamplePreviewState();
                SaveFormShot(f, path);
            }
        }

        private static void SaveFormShot(Form f, string path)
        {
            f.StartPosition = FormStartPosition.Manual;
            f.Location = new Point(-3000, -3000);
            f.CreateControl();
            f.Show();
            Application.DoEvents();
            using (var bmp = new Bitmap(f.Width, f.Height, PixelFormat.Format32bppArgb))
            {
                f.DrawToBitmap(bmp, new Rectangle(0, 0, f.Width, f.Height));
                bmp.Save(path, ImageFormat.Png);
            }
            f.Hide();
        }

        private static void RenderStatesStrip(string path)
        {
            string[] titles = { "Idle", "Listening", "Thinking", "Working", "Paused", "Error", "Done" };
            string[] subs = { "Follows your cursor", "Rings follow voice", "A light shimmer", "Flies, leaves trail", "Amber and still", "One shake, plain", "Landed, verified" };
            string[] pills = { "", "Listening", "Thinking", "Working", "Paused", "Can't find", "Done" };
            Color[] dots =
            {
                Color.Transparent,
                Color.FromArgb(0xFF, 0x72, 0x46),
                Color.FromArgb(0xFF, 0x72, 0x46),
                Color.FromArgb(0xFF, 0x72, 0x46),
                Color.FromArgb(0xFF, 0xBB, 0x2E),
                Color.FromArgb(0xFF, 0x55, 0x77),
                Color.FromArgb(0x38, 0xC9, 0x8B)
            };
            DropBuddyState[] states =
            {
                DropBuddyState.Idle, DropBuddyState.Listening, DropBuddyState.Thinking,
                DropBuddyState.Working, DropBuddyState.Paused, DropBuddyState.Error, DropBuddyState.Done
            };

            int cardW = 152, cardH = 196, gap = 10, pad = 16;
            int totalW = pad * 2 + cardW * 7 + gap * 6;
            int totalH = pad * 2 + cardH;

            using (var bmp = new Bitmap(totalW, totalH, PixelFormat.Format32bppArgb))
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                g.Clear(Color.FromArgb(0x13, 0x15, 0x1A));

                var sfC = new StringFormat(StringFormatFlags.NoWrap) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                for (int i = 0; i < 7; i++)
                {
                    int x = pad + i * (cardW + gap);
                    var card = new RectangleF(x, pad, cardW, cardH);
                    using (var cp = UiTheme.RoundedPath(card, 12f))
                    using (var cbg = new SolidBrush(Color.FromArgb(0x19, 0x1B, 0x22)))
                    using (var cbd = new Pen(Color.FromArgb(0x2A, 0x2D, 0x37), 1f))
                    {
                        g.FillPath(cbg, cp);
                        g.DrawPath(cbd, cp);
                    }

                    DropPainter.DrawDrop(g, new RectangleF(x + cardW / 2f - 22f, pad + 26f, 44f, 44f), states[i], 0.9f, true);

                    if (!string.IsNullOrEmpty(pills[i]))
                    {
                        int pw = i == 5 ? 116 : 98;
                        var pr = new RectangleF(x + cardW / 2f - pw / 2f, pad + 92f, pw, 24f);
                        using (var pp = UiTheme.RoundedPath(pr, 12f))
                        using (var pbg = new SolidBrush(Color.FromArgb(0x22, 0x25, 0x2E)))
                        using (var pbd = new Pen(Color.FromArgb(0x37, 0x3B, 0x47), 1f))
                        {
                            g.FillPath(pbg, pp);
                            g.DrawPath(pbd, pp);
                        }
                        using (var dbr = new SolidBrush(dots[i]))
                            g.FillEllipse(dbr, pr.X + 9f, pr.Y + 8.5f, 7f, 7f);
                        using (var tbr = new SolidBrush(Color.FromArgb(0xF3, 0xF4, 0xF7)))
                            g.DrawString(pills[i], new Font("Segoe UI Semibold", 7.8f), tbr, new RectangleF(pr.X + 18f, pr.Y, pw - 34f, pr.Height), sfC);
                        using (var sq = UiTheme.RoundedPath(new RectangleF(pr.Right - 14f, pr.Y + 9f, 6f, 6f), 1.5f))
                        using (var sbr = new SolidBrush(Color.FromArgb(0xF3, 0xF4, 0xF7)))
                            g.FillPath(sbr, sq);
                    }

                    using (var div = new Pen(Color.FromArgb(0x26, 0x29, 0x32), 1f))
                        g.DrawLine(div, x, pad + 132f, x + cardW, pad + 132f);
                    using (var tbr = new SolidBrush(Color.FromArgb(0xF3, 0xF4, 0xF7)))
                        g.DrawString(titles[i], new Font("Segoe UI Semibold", 9.8f), tbr, x + 12f, pad + 142f);
                    using (var sbr = new SolidBrush(Color.FromArgb(0x8C, 0x91, 0x9C)))
                        g.DrawString(subs[i], new Font("Segoe UI", 8.0f), sbr, x + 12f, pad + 164f);
                }

                bmp.Save(path, ImageFormat.Png);
            }
        }
    }
}
