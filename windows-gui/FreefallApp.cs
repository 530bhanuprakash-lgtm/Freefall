using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Speech.Recognition;
using System.Speech.Synthesis;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

namespace FreefallGui
{
    static class Program
    {
        private static Mutex instanceMutex;

        [STAThread]
        static void Main(string[] args)
        {
            if (args != null && args.Length >= 2 && string.Equals(args[0], "--shot", StringComparison.OrdinalIgnoreCase))
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                ShotRenderer.RenderAll(args[1]);
                return;
            }
            bool createdNew;
            instanceMutex = new Mutex(true, @"Local\FreefallWindowsApp_SingleInstance", out createdNew);
            if (!createdNew)
            {
                MessageBox.Show("Freefall is already running. Check your system tray or press Ctrl+Space.", "Freefall", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new CompanionForm());
            GC.KeepAlive(instanceMutex);
        }
    }

    enum AgentMode
    {
        DryRun,
        Guide,
        Background,
        Drive
    }

    enum CompanionState
    {
        Starting,
        Ready,
        Listening,
        Thinking,
        Acting,
        Error
    }

    class ProviderPreset
    {
        public string DisplayName { get; set; }
        public string EnvKey { get; set; }
        public string DefaultModel { get; set; }
        public override string ToString() { return DisplayName; }
    }

    static class SettingsStore
    {
        private static readonly string Dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Freefall");
        private static readonly string FilePath = Path.Combine(Dir, "settings.dat");

        public static string Provider = "gemini:gemini-3.1-flash-lite";
        public static string ActiveEnvKey = "GEMINI_API_KEY";
        public static int TimeoutSeconds = 120;
        public static bool SpeakReplies = true;
        public static bool AlwaysOnTop = true;
        public static string PrivateApp = "";
        public static string VoiceLanguage = ""; // "", "en", "hi", "te"
        public static string MicInput = "Windows default";
        public static string SttEngine = "auto"; // auto, gemini, windows or parakeet
        public static int TtsRate = 0; // -4..+4
        public static int TtsVolume = 100; // 0..100
        public static bool WindowsFallback;
        public static bool PreferPiper = true;
        public static string TtsVoice = "";
        public static bool ContinuousVoice = false;
        public static bool StartWithWindows = false;
        public static bool OnboardingDone = false;
        public static string ThemeMode = "light"; // "light", "dark", "system"
        public static Dictionary<string, string> Models = new Dictionary<string, string>();
        public static Dictionary<string, string> Keys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public static void Load()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    byte[] enc = File.ReadAllBytes(FilePath);
                    byte[] raw = ProtectedData.Unprotect(enc, null, DataProtectionScope.CurrentUser);
                    string text = Encoding.UTF8.GetString(raw);
                    foreach (string line in text.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        int eq = line.IndexOf('=');
                        if (eq <= 0) continue;
                        string k = line.Substring(0, eq).Trim();
                        string v = line.Substring(eq + 1).Trim();
                        if (k == "PROVIDER" && !string.IsNullOrEmpty(v)) Provider = v;
                        else if (k == "ACTIVE_ENV_KEY" && !string.IsNullOrEmpty(v)) ActiveEnvKey = v;
                        else if (k == "TIMEOUT_SECONDS") { int t; if (int.TryParse(v, out t) && t >= 15 && t <= 900) TimeoutSeconds = t; }
                        else if (k == "SPEAK_REPLIES") SpeakReplies = v == "1";
                        else if (k == "ALWAYS_ON_TOP") AlwaysOnTop = v != "0";
                        else if (k == "PRIVATE_APP") PrivateApp = v;
                        else if (k == "VOICE_LANG") VoiceLanguage = v;
                        else if (k == "MIC_INPUT") MicInput = v;
                        else if (k == "STT_FALLBACK") WindowsFallback = v == "windows";
                        else if (k == "STT_ENGINE" && !string.IsNullOrEmpty(v)) SttEngine = v;
                        else if (k == "TTS_RATE") { int r; if (int.TryParse(v, out r) && r >= -4 && r <= 4) TtsRate = r; }
                        else if (k == "TTS_VOL") { int vol; if (int.TryParse(v, out vol) && vol >= 0 && vol <= 100) TtsVolume = vol; }
                        else if (k == "TTS_ENGINE") PreferPiper = v == "piper";
                        else if (k == "TTS_VOICE") TtsVoice = v;
                        else if (k == "CONTINUOUS_VOICE") ContinuousVoice = v == "1";
                        else if (k == "START_WITH_WIN") StartWithWindows = v == "1";
                        else if (k == "ONBOARDING_DONE") OnboardingDone = v == "1";
                        else if (k == "THEME_MODE" && !string.IsNullOrEmpty(v)) ThemeMode = v;
                        else if (k.StartsWith("MODEL:")) Models[k.Substring(6)] = v;
                        else if (k.StartsWith("KEY:")) Keys[k.Substring(4)] = v;
                    }
                }
            }
            catch { }

            // Fallback to existing Windows User environment variables so preconfigured keys work immediately.
            string envProv = GetEnvFallback("FREEFALL_PROVIDER");
            if (!string.IsNullOrWhiteSpace(envProv) && !File.Exists(FilePath))
                Provider = envProv;

            string[] known = { "GEMINI_API_KEY", "GOOGLE_API_KEY", "OPENROUTER_API_KEY", "OPENAI_API_KEY", "ANTHROPIC_API_KEY", "DEEPSEEK_API_KEY" };
            foreach (string name in known)
            {
                if (!Keys.ContainsKey(name) || string.IsNullOrWhiteSpace(Keys[name]))
                {
                    string val = GetEnvFallback(name);
                    if (!string.IsNullOrWhiteSpace(val))
                        Keys[name] = val;
                }
            }
        }

        public static void Save()
        {
            try
            {
                if (!Directory.Exists(Dir)) Directory.CreateDirectory(Dir);
                var sb = new StringBuilder();
                sb.Append("PROVIDER=").Append(Provider ?? "").Append('\n');
                sb.Append("ACTIVE_ENV_KEY=").Append(ActiveEnvKey ?? "").Append('\n');
                sb.Append("TIMEOUT_SECONDS=").Append(TimeoutSeconds).Append('\n');
                sb.Append("SPEAK_REPLIES=").Append(SpeakReplies ? "1" : "0").Append('\n');
                sb.Append("ALWAYS_ON_TOP=").Append(AlwaysOnTop ? "1" : "0").Append('\n');
                sb.Append("PRIVATE_APP=").Append(PrivateApp ?? "").Append('\n');
                sb.Append("VOICE_LANG=").Append(VoiceLanguage ?? "").Append('\n');
                sb.Append("MIC_INPUT=").Append(MicInput).Append('\n');
                sb.Append("STT_FALLBACK=").Append(WindowsFallback ? "windows" : "none").Append('\n');
                sb.Append("STT_ENGINE=").Append(SttEngine ?? "auto").Append('\n');
                sb.Append("TTS_RATE=").Append(TtsRate).Append('\n');
                sb.Append("TTS_VOL=").Append(TtsVolume).Append('\n');
                sb.Append("TTS_ENGINE=").Append(PreferPiper ? "piper" : "windows").Append('\n');
                sb.Append("TTS_VOICE=").Append(TtsVoice ?? "").Append('\n');
                sb.Append("CONTINUOUS_VOICE=").Append(ContinuousVoice ? "1" : "0").Append('\n');
                sb.Append("START_WITH_WIN=").Append(StartWithWindows ? "1" : "0").Append('\n');
                sb.Append("ONBOARDING_DONE=").Append(OnboardingDone ? "1" : "0").Append('\n');
                sb.Append("THEME_MODE=").Append(ThemeMode ?? "light").Append('\n');
                foreach (var model in Models)
                    sb.Append("MODEL:").Append(model.Key).Append('=').Append(model.Value).Append('\n');
                foreach (var kv in Keys)
                {
                    if (!string.IsNullOrWhiteSpace(kv.Value))
                        sb.Append("KEY:").Append(kv.Key).Append('=').Append(kv.Value).Append('\n');
                }
                byte[] raw = Encoding.UTF8.GetBytes(sb.ToString());
                byte[] enc = ProtectedData.Protect(raw, null, DataProtectionScope.CurrentUser);
                File.WriteAllBytes(FilePath, enc);
            }
            catch { }
        }

        public static string GetKey(string envName)
        {
            string v;
            if (Keys.TryGetValue(envName, out v) && !string.IsNullOrWhiteSpace(v)) return v;
            return GetEnvFallback(envName);
        }

        public static bool HasAnyKey()
        {
            string[] known = { "GEMINI_API_KEY", "GOOGLE_API_KEY", "OPENROUTER_API_KEY", "OPENAI_API_KEY", "ANTHROPIC_API_KEY", "DEEPSEEK_API_KEY" };
            foreach (string k in known)
                if (!string.IsNullOrWhiteSpace(GetKey(k))) return true;
            return false;
        }

        public static void ApplyStartupRegistry(bool enable)
        {
            try
            {
                using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Run", true))
                {
                    if (key == null) return;
                    if (enable)
                        key.SetValue("Freefall", "\"" + Application.ExecutablePath + "\"");
                    else
                        key.DeleteValue("Freefall", false);
                }
            }
            catch { }
        }

        public static bool LooksLikeSecret(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            string t = text.Trim();
            foreach (var kv in Keys)
            {
                if (!string.IsNullOrWhiteSpace(kv.Value) && kv.Value.Length >= 16 && t.Contains(kv.Value))
                    return true;
            }
            return Regex.IsMatch(t, @"(^|\s)(AIza[0-9A-Za-z\-_]{25,}|AQ\.[0-9A-Za-z\-_]{20,}|sk-[0-9A-Za-z\-_]{20,}|gsk_[0-9A-Za-z\-_]{20,}|xai-[0-9A-Za-z\-_]{20,})(\s|$)");
        }

        public static string Redact(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            string result = text;
            foreach (var kv in Keys)
            {
                if (!string.IsNullOrWhiteSpace(kv.Value) && kv.Value.Length >= 12)
                    result = result.Replace(kv.Value, "[REDACTED_KEY]");
            }
            return Regex.Replace(result, @"(AIza[0-9A-Za-z\-_]{20,}|AQ\.[0-9A-Za-z\-_]{20,}|sk-[0-9A-Za-z\-_]{20,}|gsk_[0-9A-Za-z\-_]{20,}|xai-[0-9A-Za-z\-_]{20,})", "[REDACTED_KEY]");
        }

        private static string GetEnvFallback(string name)
        {
            string v = Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.User);
            if (!string.IsNullOrEmpty(v)) return v;
            return Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.Process) ?? "";
        }
    }

    /// <summary>
    /// Click-through floating badge near the real Windows cursor that shows
    /// when Freefall is Listening, Thinking, or actively controlling the desktop.
    /// </summary>
    public class CursorBadgeForm : Form
    {
        private const int WS_EX_LAYERED = 0x80000;
        private const int WS_EX_TRANSPARENT = 0x20;
        private const int WS_EX_TOOLWINDOW = 0x80;
        private const int WS_EX_NOACTIVATE = 0x08000000;

        private readonly System.Windows.Forms.Timer followTimer;
        private string badgeText = "";
        private Color badgeColor = Color.FromArgb(0xFF, 0x72, 0x46);
        private float pulsePhase = 0f;
        private DropBuddyState buddyState = DropBuddyState.Working;

        public CursorBadgeForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            DoubleBuffered = true;
            BackColor = Color.Magenta;
            TransparencyKey = Color.Magenta;
            Size = new Size(192, 68);
            StartPosition = FormStartPosition.Manual;

            followTimer = new System.Windows.Forms.Timer { Interval = 24 };
            followTimer.Tick += (s, e) =>
            {
                Point p = Cursor.Position;
                // Rest offset from macOS Theme.Buddy.restOffset (24, 20)
                Location = new Point(p.X + 20, p.Y + 18);
                pulsePhase += 0.24f;
                Invalidate();
            };
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
                return cp;
            }
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        public void ShowState(string text, Color color)
        {
            badgeText = text ?? "";
            badgeColor = color;
            string low = badgeText.ToLowerInvariant();
            if (low.Contains("listen")) buddyState = DropBuddyState.Listening;
            else if (low.Contains("think")) buddyState = DropBuddyState.Thinking;
            else if (low.Contains("pause") || low.Contains("wait")) buddyState = DropBuddyState.Paused;
            else if (low.Contains("error") || low.Contains("fail") || low.Contains("can't")) buddyState = DropBuddyState.Error;
            else if (low.Contains("done")) buddyState = DropBuddyState.Done;
            else buddyState = DropBuddyState.Working;
            if (!Visible)
            {
                Point p = Cursor.Position;
                Location = new Point(p.X + 20, p.Y + 18);
                Show();
            }
            if (!followTimer.Enabled) followTimer.Start();
            Invalidate();
        }

        public void HideBadge()
        {
            followTimer.Stop();
            if (Visible) Hide();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Magenta);

            // DropMark teardrop buddy centered above floating pill (macOS states-dark.png)
            var dropRect = new RectangleF(Width / 2f - 14f, 6f, 28f, 28f);
            DropPainter.DrawDrop(g, dropRect, buddyState, pulsePhase, true);

            // Floating dark rounded status pill beneath the Drop
            int pillW = Math.Min(Width - 8, Math.Max(94, badgeText.Length * 7 + 44));
            var pr = new RectangleF(Width / 2f - pillW / 2f, 40f, pillW, 24f);
            using (var pp = UiTheme.RoundedPath(pr, 12f))
            using (var bg = new SolidBrush(Color.FromArgb(242, 0x1D, 0x1F, 0x26)))
            using (var border = new Pen(Color.FromArgb(145, 0x3E, 0x42, 0x50), 1f))
            {
                g.FillPath(bg, pp);
                g.DrawPath(border, pp);
            }

            using (var dbr = new SolidBrush(badgeColor))
                g.FillEllipse(dbr, pr.X + 9f, pr.Y + 8.5f, 7f, 7f);

            var sfC = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            using (var font = new Font("Segoe UI Semibold", 7.8f))
            using (var brush = new SolidBrush(Color.FromArgb(0xF3, 0xF4, 0xF7)))
                g.DrawString(badgeText, font, brush, new RectangleF(pr.X + 18f, pr.Y, pillW - 34f, pr.Height), sfC);

            // Small stop square on right edge of pill (matches macOS companion)
            using (var sq = UiTheme.RoundedPath(new RectangleF(pr.Right - 14f, pr.Y + 9f, 6f, 6f), 1.5f))
            using (var sbr = new SolidBrush(Color.FromArgb(0xF3, 0xF4, 0xF7)))
                g.FillPath(sbr, sq);
        }

        public static GraphicsPath DropShapePath(RectangleF b)
        {
            var path = new GraphicsPath();
            float x = b.X, y = b.Y, w = b.Width, h = b.Height;
            path.AddBezier(
                x + w * 0.14f, y + h * 0.14f,
                x + w * 0.55f, y + h * 0.02f,
                x + w * 0.98f, y + h * 0.35f,
                x + w * 0.86f, y + h * 0.72f);
            path.AddBezier(
                x + w * 0.86f, y + h * 0.72f,
                x + w * 0.72f, y + h * 1.02f,
                x + w * 0.25f, y + h * 0.96f,
                x + w * 0.14f, y + h * 0.62f);
            path.AddBezier(
                x + w * 0.14f, y + h * 0.62f,
                x + w * 0.05f, y + h * 0.40f,
                x + w * 0.02f, y + h * 0.22f,
                x + w * 0.14f, y + h * 0.14f);
            path.CloseFigure();
            return path;
        }

        private static GraphicsPath RoundedRect(Rectangle bounds, int radius)
        {
            int d = radius * 2;
            var path = new GraphicsPath();
            path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
            path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
            path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }

    /// <summary>
    /// Full virtual-desktop click-through vector ink overlay for Guide Mode
    /// (circle, arrow, highlight, point, clear). Never intercepts mouse clicks.
    /// </summary>
    public class AnnotationOverlayForm : Form
    {
        private const int WS_EX_LAYERED = 0x80000;
        private const int WS_EX_TRANSPARENT = 0x20;
        private const int WS_EX_TOOLWINDOW = 0x80;
        private const int WS_EX_NOACTIVATE = 0x08000000;

        private class InkShape
        {
            public string Kind;
            public int X1, Y1, X2, Y2, R;
            public string Label;
        }

        private readonly List<InkShape> shapes = new List<InkShape>();
        private readonly System.Windows.Forms.Timer clearTimer;

        public AnnotationOverlayForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            DoubleBuffered = true;
            BackColor = Color.Magenta;
            TransparencyKey = Color.Magenta;
            StartPosition = FormStartPosition.Manual;
            Bounds = SystemInformation.VirtualScreen;

            clearTimer = new System.Windows.Forms.Timer { Interval = 8000 };
            clearTimer.Tick += (s, e) => ClearAll();
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
                return cp;
            }
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        public bool TryHandleLine(string line)
        {
            if (string.IsNullOrWhiteSpace(line)) return false;
            string t = line.Trim();
            if (string.Equals(t, "clear", StringComparison.OrdinalIgnoreCase))
            {
                ClearAll();
                return true;
            }
            var mc = Regex.Match(t, @"^circle\s+(-?\d{1,6})\s+(-?\d{1,6})\s+(\d{1,6})$", RegexOptions.IgnoreCase);
            if (mc.Success)
            {
                Add(new InkShape { Kind = "circle", X1 = int.Parse(mc.Groups[1].Value), Y1 = int.Parse(mc.Groups[2].Value), R = int.Parse(mc.Groups[3].Value) });
                return true;
            }
            var ma = Regex.Match(t, @"^arrow\s+(-?\d{1,6})\s+(-?\d{1,6})\s+(-?\d{1,6})\s+(-?\d{1,6})", RegexOptions.IgnoreCase);
            if (ma.Success)
            {
                Add(new InkShape { Kind = "arrow", X1 = int.Parse(ma.Groups[1].Value), Y1 = int.Parse(ma.Groups[2].Value), X2 = int.Parse(ma.Groups[3].Value), Y2 = int.Parse(ma.Groups[4].Value) });
                return true;
            }
            var mh = Regex.Match(t, @"^highlight\s+(-?\d{1,6})\s+(-?\d{1,6})\s+(\d{1,6})\s+(\d{1,6})$", RegexOptions.IgnoreCase);
            if (mh.Success)
            {
                Add(new InkShape { Kind = "highlight", X1 = int.Parse(mh.Groups[1].Value), Y1 = int.Parse(mh.Groups[2].Value), X2 = int.Parse(mh.Groups[3].Value), Y2 = int.Parse(mh.Groups[4].Value) });
                return true;
            }
            var mp = Regex.Match(t, @"^point\s+(-?\d{1,6})\s+(-?\d{1,6})(?:\s+""([^""]*)"")?", RegexOptions.IgnoreCase);
            if (mp.Success)
            {
                Add(new InkShape { Kind = "point", X1 = int.Parse(mp.Groups[1].Value), Y1 = int.Parse(mp.Groups[2].Value), Label = mp.Groups[3].Success ? mp.Groups[3].Value : "" });
                return true;
            }
            return false;
        }

        private void Add(InkShape s)
        {
            if (InvokeRequired) { BeginInvoke(new Action(() => Add(s))); return; }
            Bounds = SystemInformation.VirtualScreen;
            shapes.Add(s);
            if (!Visible) Show();
            clearTimer.Stop();
            clearTimer.Start();
            Invalidate();
        }

        public void ClearAll()
        {
            if (InvokeRequired) { BeginInvoke(new Action(ClearAll)); return; }
            clearTimer.Stop();
            shapes.Clear();
            if (Visible) Hide();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Magenta);
            int ox = Bounds.Left, oy = Bounds.Top;
            var canopy = Color.FromArgb(0xFF, 0x72, 0x46);
            using (var pen = new Pen(canopy, 3.5f))
            using (var fill = new SolidBrush(Color.FromArgb(55, canopy)))
            using (var pillBg = new SolidBrush(Color.FromArgb(235, 0x1D, 0x1F, 0x26)))
            using (var font = new Font("Segoe UI", 9f, FontStyle.Bold))
            using (var textBrush = new SolidBrush(Color.White))
            {
                foreach (var s in shapes)
                {
                    if (s.Kind == "circle")
                    {
                        g.DrawEllipse(pen, s.X1 - s.R - ox, s.Y1 - s.R - oy, s.R * 2, s.R * 2);
                    }
                    else if (s.Kind == "highlight")
                    {
                        var r = new Rectangle(s.X1 - ox, s.Y1 - oy, s.X2, s.Y2);
                        g.FillRectangle(fill, r);
                        g.DrawRectangle(pen, r);
                    }
                    else if (s.Kind == "arrow")
                    {
                        using (var ap = new Pen(canopy, 4f))
                        {
                            ap.EndCap = LineCap.ArrowAnchor;
                            g.DrawLine(ap, s.X1 - ox, s.Y1 - oy, s.X2 - ox, s.Y2 - oy);
                        }
                    }
                    else if (s.Kind == "point")
                    {
                        int px = s.X1 - ox, py = s.Y1 - oy;
                        g.FillEllipse(fill, px - 16, py - 16, 32, 32);
                        g.DrawEllipse(pen, px - 10, py - 10, 20, 20);
                        if (!string.IsNullOrEmpty(s.Label))
                        {
                            SizeF sz = g.MeasureString(s.Label, font);
                            var pr = new RectangleF(px + 14, py - 14, sz.Width + 14, sz.Height + 6);
                            g.FillRectangle(pillBg, pr);
                            g.DrawRectangle(pen, pr.X, pr.Y, pr.Width, pr.Height);
                            g.DrawString(s.Label, font, textBrush, pr.X + 7, pr.Y + 3);
                        }
                    }
                }
            }
        }
    }

    /// <summary>
    /// Thread-safe persistent JSON-lines worker wrapping local_voice_setup.py serve.
    /// Keeps Parakeet and Piper models loaded in memory across requests (~275ms warm STT)
    /// with request IDs, timeouts, crash recovery, and clean shutdown.
    /// </summary>
    public static class Proc
    {
        public class Result
        {
            public int ExitCode;
            public string Stdout;
            public string Stderr;
            public bool TimedOut;
        }

        public static Result Run(string fileName, string args, int timeoutMs)
        {
            return Run(fileName, args, timeoutMs, null);
        }

        public static Result Run(string fileName, string args, int timeoutMs, Dictionary<string, string> env)
        {
            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = args,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            if (env != null)
            {
                foreach (var kv in env)
                    psi.EnvironmentVariables[kv.Key] = kv.Value;
            }
            var outBuf = new StringBuilder();
            var errBuf = new StringBuilder();
            var outLock = new object();
            var errLock = new object();
            var res = new Result();
            using (var p = new Process { StartInfo = psi })
            {
                p.OutputDataReceived += (s, ev) =>
                {
                    if (ev.Data != null)
                        lock (outLock) outBuf.AppendLine(ev.Data);
                };
                p.ErrorDataReceived += (s, ev) =>
                {
                    if (ev.Data != null)
                        lock (errLock) errBuf.AppendLine(ev.Data);
                };
                p.Start();
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                if (!p.WaitForExit(timeoutMs))
                {
                    res.TimedOut = true;
                    try { p.Kill(); } catch { }
                    try { p.WaitForExit(2000); } catch { }
                }
                else
                {
                    // Flush async stdout/stderr callbacks before reading buffers.
                    p.WaitForExit();
                    res.ExitCode = p.ExitCode;
                }
            }
            res.Stdout = outBuf.ToString();
            res.Stderr = errBuf.ToString();
            return res;
        }
    }

    public class LocalVoiceWorker : IDisposable
    {
        private readonly string pythonExe;
        private readonly string helperPath;
        private readonly object sync = new object();
        private Process proc;
        private int nextId = 1;
        private bool disposed;

        public LocalVoiceWorker(string pythonExe, string helperPath)
        {
            this.pythonExe = pythonExe;
            this.helperPath = helperPath;
        }

        private void EnsureStarted()
        {
            if (disposed) throw new ObjectDisposedException("LocalVoiceWorker");
            if (proc != null && !proc.HasExited) return;
            StopUnlocked();
            if (!File.Exists(pythonExe))
                throw new InvalidOperationException("Bundled Python brain not found at " + pythonExe);
            if (!File.Exists(helperPath))
                throw new InvalidOperationException("local_voice_setup.py not found at " + helperPath);

            var psi = new ProcessStartInfo
            {
                FileName = pythonExe,
                Arguments = "-I -B -u \"" + helperPath + "\" serve",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            proc = Process.Start(psi);
            if (proc == null)
                throw new InvalidOperationException("Failed to start persistent local voice worker.");
            // Drain stderr asynchronously so it never blocks the worker pipe.
            proc.ErrorDataReceived += (s, ev) => { };
            proc.BeginErrorReadLine();
        }

        private string SendRaw(string jsonPayload, int reqId, int timeoutMs)
        {
            lock (sync)
            {
                EnsureStarted();
                try
                {
                    proc.StandardInput.WriteLine(jsonPayload);
                    proc.StandardInput.Flush();
                }
                catch
                {
                    // One automatic restart on broken pipe / crashed worker.
                    StopUnlocked();
                    EnsureStarted();
                    proc.StandardInput.WriteLine(jsonPayload);
                    proc.StandardInput.Flush();
                }

                var task = proc.StandardOutput.ReadLineAsync();
                if (!task.Wait(timeoutMs))
                {
                    StopUnlocked();
                    throw new TimeoutException("Local voice worker timed out after " + (timeoutMs / 1000) + "s.");
                }
                string line = task.Result;
                if (string.IsNullOrEmpty(line))
                {
                    StopUnlocked();
                    throw new InvalidOperationException("Local voice worker exited unexpectedly.");
                }
                if (!Regex.IsMatch(line, "^\\s*\\{\\s*\"id\"\\s*:\\s*" + reqId + "\\s*[,}]"))
                {
                    StopUnlocked();
                    throw new InvalidDataException("Voice worker returned an unexpected request ID.");
                }
                return line;
            }
        }

        public string Transcribe(string wavPath, int timeoutMs)
        {
            int id = Interlocked.Increment(ref nextId);
            string payload = "{\"id\":" + id + ",\"cmd\":\"transcribe\",\"wav\":\"" + JsonEsc(wavPath) + "\"}";
            string resp = SendRaw(payload, id, timeoutMs);
            if (Regex.IsMatch(resp, "\"ok\"\\s*:\\s*true"))
            {
                var m = Regex.Match(resp, "\"text\"\\s*:\\s*\"((?:\\\\.|[^\"\\\\])*)\"");
                return m.Success ? Regex.Unescape(m.Groups[1].Value).Trim() : "";
            }
            var err = Regex.Match(resp, "\"error\"\\s*:\\s*\"((?:\\\\.|[^\"\\\\])*)\"");
            throw new InvalidOperationException(err.Success ? Regex.Unescape(err.Groups[1].Value) : resp);
        }

        public bool Speak(string text, string outWav, double lengthScale, int volumePct, int timeoutMs, out string error)
        {
            error = "";
            try
            {
                int id = Interlocked.Increment(ref nextId);
                string payload =
                    "{\"id\":" + id +
                    ",\"cmd\":\"speak\",\"text\":\"" + JsonEsc(text) +
                    "\",\"out\":\"" + JsonEsc(outWav) +
                    "\",\"length_scale\":" + lengthScale.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) +
                    ",\"volume\":" + Math.Max(0, Math.Min(100, volumePct)) + "}";
                string resp = SendRaw(payload, id, timeoutMs);
                if (Regex.IsMatch(resp, "\"ok\"\\s*:\\s*true"))
                    return File.Exists(outWav);
                var err = Regex.Match(resp, "\"error\"\\s*:\\s*\"((?:\\\\.|[^\"\\\\])*)\"");
                error = err.Success ? Regex.Unescape(err.Groups[1].Value) : resp;
                return false;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private static string JsonEsc(string s)
        {
            return (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", " ").Replace("\n", " ");
        }

        private void StopUnlocked()
        {
            if (proc == null) return;
            try
            {
                if (!proc.HasExited)
                {
                    try
                    {
                        proc.StandardInput.WriteLine("{\"id\":0,\"cmd\":\"quit\"}");
                        proc.StandardInput.Flush();
                    }
                    catch { }
                    if (!proc.WaitForExit(1200))
                    {
                        try { proc.Kill(); proc.WaitForExit(1000); } catch { }
                    }
                }
            }
            catch { }
            try { proc.Dispose(); } catch { }
            proc = null;
        }

        public void Dispose()
        {
            lock (sync)
            {
                disposed = true;
                StopUnlocked();
            }
        }
    }

    public class CompanionForm : Form
    {
        [DllImport("user32.dll")]
        private static extern bool ReleaseCapture();
        [DllImport("user32.dll")]
        private static extern int SendMessage(IntPtr hWnd, int msg, int wParam, int lParam);
        [DllImport("user32.dll")]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
        [DllImport("user32.dll")]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
        private const int WM_NCLBUTTONDOWN = 0xA1;
        private const int HT_CAPTION = 0x2;
        private const int WM_HOTKEY = 0x0312;
        private const int HOTKEY_ID = 9001;
        private const uint MOD_CONTROL = 0x0002;
        private const uint VK_SPACE = 0x20;
        private NotifyIcon trayIcon;
        private bool allowExit;
        private bool hotkeyRegistered;

        // Exact macOS Theme.Palette dark tokens (app/Sources/FreefallClient/UI/Theme.swift).
        private static readonly Color BgRoot = Color.FromArgb(0x1D, 0x1F, 0x26);        // surface
        private static readonly Color BgCard = Color.FromArgb(0x15, 0x17, 0x1C);        // surfaceSunken
        private static readonly Color BgInput = Color.FromArgb(0x15, 0x17, 0x1C);       // surfaceSunken
        private static readonly Color BorderSubtle = Color.FromArgb(0x36, 0x3A, 0x45);  // hairlineStrong approx
        private static readonly Color AccentBlue = Color.FromArgb(0xFF, 0x72, 0x46);    // canopy
        private static readonly Color AccentGreen = Color.FromArgb(0x38, 0xC9, 0x8B);   // landed
        private static readonly Color AccentAmber = Color.FromArgb(0xFF, 0xBB, 0x2E);   // hold
        private static readonly Color AccentRed = Color.FromArgb(0xFF, 0x55, 0x77);     // cutaway
        private static readonly Color AccentPurple = Color.FromArgb(0xFF, 0x9C, 0x73);  // canopyHi
        private static readonly Color TextPrimary = Color.FromArgb(0xF3, 0xF4, 0xF7);   // ink
        private static readonly Color TextMuted = Color.FromArgb(0xA4, 0xA9, 0xB5);     // ink2

        private readonly string baseDir;
        private readonly string clientExe;
        private readonly string brainPython;
        private int port = 8765;

        private string ownerToken;
        private string stopFilePath;
        private Process brainProcess;
        private Process clientProcess;
        private bool isClosing;
        private bool driveAuthorized;
        private bool screenConsentAccepted;
        private bool collapsed;
        private bool detailsVisible;
        private AgentMode currentMode = AgentMode.DryRun;

        private SpeechRecognitionEngine recognizer;
        private SpeechSynthesizer synthesizer;
        private System.Media.SoundPlayer piperPlayer;
        private bool isListening;
        private bool isRecordingWav;
        private volatile bool isSpeaking;
        private int speechId;
        private string wavPath;
        private MicCapture capture;
        private volatile bool taskPending;
        private volatile int generation;
        private string recordingEngine;
        private long lastSignal;
        private readonly Stopwatch elapsedRecording = new Stopwatch();

        private CursorBadgeForm cursorBadge;
        private AnnotationOverlayForm annotationOverlay;
        private System.Windows.Forms.Timer continuousTimer;
        private System.Windows.Forms.Timer wavTimer;
        private LocalVoiceWorker voiceWorker;
        private readonly List<string> recentTasks = new List<string>();

        // UI Controls (macOS Freefall PopoverView parity)
        private Panel headerPanel;
        private PictureBox dropMarkBox;
        private Label lblTitle;
        private Label lblStatusDot;
        private Label lblStatusText;
        private Button btnTheme;
        private Button btnGear;
        private Button btnCollapse;
        private Button btnClose;

        private Panel bodyPanel;
        private Label lblProvider;
        private AskInputBar askBar;
        private TextBox txtAsk;
        private StopCapsuleButton btnStop;
        private ModeSegmentsControl modeSegments;
        private Label lblModeNote;

        private RoundedCardPanel answerCard;
        private Label lblAnswerTitle;
        private Button btnCopyAnswer;
        private Label lblAnswerBody;

        private RoundedCardPanel stepCard;
        private Label lblStepTitle;
        private Label lblTaskName;
        private Label lblElapsed;
        private StepTimelinePanel stepTimeline;
        private Label lblStepBody;

        private Label lblRecent;
        private ListBox lstRecent;
        private Panel footerPanel;
        private Button btnVoiceMgr;
        private Button btnDiagBtn;
        private Button btnToggleLog;
        private Button btnPin;
        private Button btnSettings;
        private RichTextBox logBox;
        private Panel logPanel;
        private bool previewMode;
        private bool sendEnabled = true;

        public CompanionForm() : this(false) { }

        public CompanionForm(bool isPreview)
        {
            previewMode = isPreview;
            if (!isPreview)
                SettingsStore.Load();
            UiTheme.ApplyMode(SettingsStore.ThemeMode);
            baseDir = AppDomain.CurrentDomain.BaseDirectory;
            clientExe = Path.Combine(baseDir, "bin", "freefall-windows.exe");
            brainPython = Path.Combine(baseDir, "brain", "python", "python.exe");
            cursorBadge = new CursorBadgeForm();
            annotationOverlay = new AnnotationOverlayForm();
            if (!isPreview)
                voiceWorker = new LocalVoiceWorker(brainPython, Path.Combine(baseDir, "local_voice_setup.py"));
            continuousTimer = new System.Windows.Forms.Timer { Interval = 650 };
            continuousTimer.Tick += (s, e) =>
            {
                continuousTimer.Stop();
                if (SettingsStore.ContinuousVoice && !isClosing && clientProcess != null) { continuousTimer.Start(); return; }
                if (SettingsStore.ContinuousVoice && !isClosing && !isListening && !isRecordingWav && !isSpeaking && clientProcess == null)
                    ToggleVoice();
            };

            if (!isPreview)
            {
                try
                {
                    synthesizer = new SpeechSynthesizer();
                    synthesizer.SpeakStarted += (s, e) => { isSpeaking = true; };
                    synthesizer.SpeakCompleted += (s, e) =>
                    {
                        if (e.Cancelled) return;
                        isSpeaking = false;
                        if (clientProcess == null) SetState(CompanionState.Ready, "Ready");
                        if (SettingsStore.ContinuousVoice && !isClosing)
                            BeginInvoke(new Action(() => { continuousTimer.Stop(); continuousTimer.Start(); }));
                    };
                }
                catch { synthesizer = null; }
            }

            BuildUI();
            if (!isPreview)
                InitTray();
            ApplyTheme();
            ApplyModeButtons();
            PlaceNearTopRight();

            if (!isPreview)
            {
                Shown += OnShown;
                FormClosing += OnFormClosing;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            hotkeyRegistered = RegisterHotKey(Handle, HOTKEY_ID, MOD_CONTROL, VK_SPACE);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_HOTKEY && m.WParam.ToInt32() == HOTKEY_ID)
            {
                ShowFromTray();
                return;
            }
            base.WndProc(ref m);
        }

        private void InitTray()
        {
            Icon appIcon = SystemIcons.Application;
            try
            {
                using (var bmp = new Bitmap(32, 32))
                using (var g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.Clear(Color.Transparent);
                    var r = new RectangleF(3, 3, 26, 26);
                    using (var p = CursorBadgeForm.DropShapePath(r))
                    using (var br = new LinearGradientBrush(r, Color.FromArgb(0xFF, 0x9C, 0x73), Color.FromArgb(0xF0, 0x58, 0x2B), 45f))
                        g.FillPath(br, p);
                    appIcon = Icon.FromHandle(bmp.GetHicon());
                }
            }
            catch { }

            var menu = new ContextMenuStrip();
            menu.Items.Add("Open Freefall (Ctrl+Space)", null, (s, e) => ShowFromTray());
            menu.Items.Add("Settings / API Key", null, (s, e) => { ShowFromTray(); OpenSettings(); });
            menu.Items.Add("Stop Current Task", null, (s, e) => StopEverything());
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Quit Freefall", null, (s, e) => { allowExit = true; Close(); });

            trayIcon = new NotifyIcon
            {
                Icon = appIcon,
                Text = "Freefall (Ctrl+Space)",
                ContextMenuStrip = menu,
                Visible = true
            };
            trayIcon.DoubleClick += (s, e) => ShowFromTray();
        }

        private void ShowFromTray()
        {
            if (collapsed) ToggleCollapse();
            Show();
            WindowState = FormWindowState.Normal;
            Activate();
            txtAsk.Focus();
        }

        private void PlaceNearTopRight()
        {
            Rectangle area = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(area.Right - Width - 20, area.Top + 20);
        }

        private void EnableDrag(Control c)
        {
            c.MouseDown += (s, e) =>
            {
                if (e.Button == MouseButtons.Left)
                {
                    ReleaseCapture();
                    SendMessage(Handle, WM_NCLBUTTONDOWN, HT_CAPTION, 0);
                }
            };
        }

        private void BuildUI()
        {
            Text = "Freefall";
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            Width = 360; // Exact macOS PopoverView width (360)
            Height = 528;
            BackColor = UiTheme.Surface;
            ForeColor = UiTheme.Ink;
            Font = UiTheme.BodyFont;
            TopMost = SettingsStore.AlwaysOnTop;
            ShowInTaskbar = true;
            DoubleBuffered = true;
            UiTheme.ApplyWindowRoundRegion(this, 14);

            // Header (48px)
            headerPanel = new Panel
            {
                Dock = DockStyle.Top,
                Height = 48,
                BackColor = UiTheme.Surface
            };
            EnableDrag(headerPanel);

            dropMarkBox = new PictureBox
            {
                Location = new Point(14, 15),
                Size = new Size(18, 18),
                BackColor = UiTheme.Surface
            };
            dropMarkBox.Paint += (s, e) =>
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                DropPainter.DrawDrop(e.Graphics, new RectangleF(1, 1, 16, 16), DropBuddyState.Idle, 0f, true);
            };
            EnableDrag(dropMarkBox);

            lblTitle = new Label
            {
                Text = "Freefall",
                Font = UiTheme.HeadlineFont,
                ForeColor = UiTheme.Ink,
                AutoSize = true,
                Location = new Point(38, 15)
            };
            EnableDrag(lblTitle);

            lblStatusDot = new Label
            {
                Text = "●",
                Font = new Font("Segoe UI", 8.0f, FontStyle.Bold),
                ForeColor = UiTheme.Hold,
                AutoSize = true,
                Location = new Point(158, 17)
            };
            EnableDrag(lblStatusDot);

            lblStatusText = new Label
            {
                Text = "Starting...",
                Font = UiTheme.CaptionFont,
                ForeColor = UiTheme.Ink2,
                AutoSize = false,
                TextAlign = ContentAlignment.MiddleLeft,
                Size = new Size(106, 18),
                Location = new Point(172, 16)
            };
            EnableDrag(lblStatusText);

            btnTheme = MakeHeaderButton(UiTheme.IsDark ? "☀" : "☾", 274, 24);
            btnTheme.Click += (s, e) =>
            {
                SettingsStore.ThemeMode = UiTheme.IsDark ? "light" : "dark";
                if (!previewMode) SettingsStore.Save();
                UiTheme.ApplyMode(SettingsStore.ThemeMode);
                ApplyTheme();
            };

            btnGear = MakeHeaderButton("⚙", 298, 24);
            btnGear.Click += (s, e) => OpenSettings();

            btnCollapse = MakeHeaderButton("–", 322, 18);
            btnCollapse.Click += (s, e) => ToggleCollapse();

            btnClose = MakeHeaderButton("×", 340, 18);
            btnClose.Click += (s, e) => Close();

            headerPanel.Controls.AddRange(new Control[] { dropMarkBox, lblTitle, lblStatusDot, lblStatusText, btnTheme, btnGear, btnCollapse, btnClose });

            // Main body
            bodyPanel = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = UiTheme.Surface
            };
            bodyPanel.Paint += (s, e) =>
            {
                using (var pen = new Pen(UiTheme.Hairline, 1f))
                {
                    e.Graphics.DrawLine(pen, 0, 118, bodyPanel.Width, 118);
                    e.Graphics.DrawLine(pen, 0, bodyPanel.Height - 1, bodyPanel.Width, bodyPanel.Height - 1);
                }
            };

            // Ask field (exact macOS 42px rounded sunken bar with circular mic + live waveform + ^Space keycap)
            askBar = new AskInputBar
            {
                Location = new Point(14, 4),
                Size = new Size(332, 42)
            };
            txtAsk = askBar.Input;
            askBar.MicClicked += () => ToggleVoice();
            askBar.SubmitRequested += () =>
            {
                if (sendEnabled && !string.IsNullOrWhiteSpace(txtAsk.Text))
                    RunTask(txtAsk.Text.Trim());
            };

            lblProvider = new Label
            {
                Text = SettingsStore.Provider,
                Font = UiTheme.CaptionFont,
                ForeColor = UiTheme.Ink3,
                Location = new Point(16, 48),
                Size = new Size(328, 16)
            };

            // Segmented mode selector (exact macOS ModeSegments)
            modeSegments = new ModeSegmentsControl
            {
                Location = new Point(14, 67),
                Size = new Size(332, 30)
            };
            modeSegments.ModeSelected += (idx) =>
            {
                if (idx == 0) SelectMode(AgentMode.DryRun);
                else if (idx == 1) SelectMode(AgentMode.Background);
                else if (idx == 2) SelectMode(AgentMode.Drive);
                else SelectMode(AgentMode.Guide);
            };

            lblModeNote = new Label
            {
                Text = "Shows what it would do. Nothing is clicked.",
                Font = UiTheme.CaptionFont,
                ForeColor = UiTheme.Ink2,
                Location = new Point(16, 100),
                Size = new Size(328, 16)
            };

            // Now card (task title, elapsed timer, capsule ■ Stop, connected step timeline)
            lblStepTitle = new Label
            {
                Text = "Now",
                Font = UiTheme.CaptionFont,
                ForeColor = UiTheme.Ink3,
                Location = new Point(14, 126),
                AutoSize = true
            };
            stepCard = new RoundedCardPanel
            {
                Location = new Point(14, 144),
                Size = new Size(332, 124),
                CornerRadius = 10,
                UseSunken = true,
                DrawBorder = true
            };
            lblTaskName = new Label
            {
                Text = "Ready for your request",
                Font = UiTheme.HeadlineFont,
                ForeColor = UiTheme.Ink,
                Location = new Point(12, 10),
                Size = new Size(204, 20)
            };
            lblElapsed = new Label
            {
                Text = "0:00",
                Font = UiTheme.MonoFont,
                ForeColor = UiTheme.Ink2,
                TextAlign = ContentAlignment.MiddleRight,
                Location = new Point(214, 10),
                Size = new Size(40, 20)
            };
            btnStop = new StopCapsuleButton
            {
                Location = new Point(258, 8),
                Size = new Size(64, 24),
                Text = "Stop",
                Visible = false
            };
            btnStop.Click += (s, e) => { if (isRecordingWav) FinishWavRecordingAndTranscribe(); else StopEverything(); };

            stepTimeline = new StepTimelinePanel
            {
                Location = new Point(10, 36),
                Size = new Size(312, 76),
                Visible = false
            };

            lblStepBody = new Label
            {
                Text = "Waiting for brain...",
                Font = UiTheme.CalloutFont,
                ForeColor = UiTheme.Ink2,
                Location = new Point(12, 36),
                Size = new Size(308, 72)
            };
            stepCard.Controls.AddRange(new Control[] { lblTaskName, lblElapsed, btnStop, stepTimeline, lblStepBody });

            // Answer card
            lblAnswerTitle = new Label
            {
                Text = "Answer",
                Font = UiTheme.CaptionFont,
                ForeColor = UiTheme.Ink3,
                Location = new Point(14, 276),
                AutoSize = true
            };
            answerCard = new RoundedCardPanel
            {
                Location = new Point(14, 294),
                Size = new Size(332, 74),
                CornerRadius = 10,
                UseSunken = true,
                DrawBorder = true
            };
            btnCopyAnswer = new Button
            {
                Text = "Copy",
                Location = new Point(296, 271),
                Size = new Size(50, 20),
                Padding = Padding.Empty,
                FlatStyle = FlatStyle.Flat,
                ForeColor = UiTheme.Ink2,
                BackColor = UiTheme.Surface,
                Font = UiTheme.CaptionFont,
                TextAlign = ContentAlignment.MiddleRight,
                Cursor = Cursors.Hand
            };
            btnCopyAnswer.Paint += (s, e) =>
            {
                e.Graphics.Clear(UiTheme.Surface);
                TextRenderer.DrawText(e.Graphics, btnCopyAnswer.Text, btnCopyAnswer.Font,
                    new Rectangle(0, 0, btnCopyAnswer.Width, btnCopyAnswer.Height), btnCopyAnswer.ForeColor,
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            };
            btnCopyAnswer.FlatAppearance.BorderSize = 0;
            btnCopyAnswer.Click += (s, e) => { try { Clipboard.SetText(lblAnswerBody.Text); } catch { } };
            lblAnswerBody = new Label
            {
                Text = "Ask anything by voice or text. Pick Drive mode for real mouse & keyboard control.",
                Font = UiTheme.CalloutFont,
                ForeColor = UiTheme.Ink,
                Location = new Point(12, 12),
                Size = new Size(308, 52)
            };
            answerCard.Controls.Add(lblAnswerBody);

            // Recent tasks
            lblRecent = new Label
            {
                Text = "Recent",
                Font = UiTheme.CaptionFont,
                ForeColor = UiTheme.Ink3,
                Location = new Point(14, 376),
                AutoSize = true
            };
            lstRecent = new ListBox
            {
                Location = new Point(14, 394),
                Size = new Size(332, 46),
                BorderStyle = BorderStyle.None,
                Font = UiTheme.CalloutFont
            };
            lstRecent.DoubleClick += (s, e) =>
            {
                if (lstRecent.SelectedItem != null)
                {
                    txtAsk.Text = lstRecent.SelectedItem.ToString();
                    RunTask(txtAsk.Text);
                }
            };

            // Minimal macOS-style footer
            footerPanel = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = 36,
                BackColor = UiTheme.Surface
            };
            footerPanel.Paint += (s, e) =>
            {
                using (var pen = new Pen(UiTheme.Hairline, 1f))
                    e.Graphics.DrawLine(pen, 0, 0, footerPanel.Width, 0);
            };
            btnSettings = MakeFooterLink("Settings", 14, 66, () => OpenSettings());
            btnVoiceMgr = MakeFooterLink("Voice", 80, 50, () => { using (var vm = new VoiceManagerDialog()) vm.ShowDialog(this); });
            btnDiagBtn = MakeFooterLink("Diagnostics", 130, 88, () => { using (var d = new DiagnosticDialog()) d.ShowDialog(this); });
            btnToggleLog = MakeFooterLink("Log", 254, 46, () => ToggleLog());
            btnPin = MakeFooterLink("Pin", 304, 44, () =>
            {
                TopMost = !TopMost;
                SettingsStore.AlwaysOnTop = TopMost;
                if (!previewMode) SettingsStore.Save();
                btnPin.ForeColor = TopMost ? UiTheme.Canopy : UiTheme.Ink2;
            });
            footerPanel.Controls.AddRange(new Control[] { btnSettings, btnVoiceMgr, btnDiagBtn, btnToggleLog, btnPin });

            // Collapsible log drawer
            logPanel = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = 0,
                BackColor = Color.FromArgb(12, 14, 19),
                Visible = false
            };
            logBox = new RichTextBox
            {
                Dock = DockStyle.Fill,
                BackColor = Color.FromArgb(12, 14, 19),
                ForeColor = Color.FromArgb(0xA4, 0xA9, 0xB5),
                BorderStyle = BorderStyle.None,
                ReadOnly = true,
                Font = UiTheme.MonoFont
            };
            logPanel.Controls.Add(logBox);

            bodyPanel.Controls.AddRange(new Control[]
            {
                askBar, lblProvider, modeSegments, lblModeNote,
                lblStepTitle, stepCard, lblAnswerTitle, btnCopyAnswer, answerCard,
                lblRecent, lstRecent
            });

            Controls.Add(bodyPanel);
            Controls.Add(footerPanel);
            Controls.Add(logPanel);
            Controls.Add(headerPanel);
        }

        private Button MakeHeaderButton(string text, int x, int w)
        {
            var b = new Button
            {
                Text = text,
                Location = new Point(x, 12),
                Size = new Size(w, 24),
                FlatStyle = FlatStyle.Flat,
                BackColor = UiTheme.Surface,
                ForeColor = UiTheme.Ink2,
                Font = new Font("Segoe UI", 9.0f, FontStyle.Regular),
                Cursor = Cursors.Hand
            };
            b.FlatAppearance.BorderSize = 0;
            return b;
        }

        private Button MakeFooterLink(string text, int x, int w, Action onClick)
        {
            var b = new Button
            {
                Text = text,
                Location = new Point(x, 6),
                Size = new Size(w, 24),
                FlatStyle = FlatStyle.Flat,
                BackColor = UiTheme.Surface,
                ForeColor = UiTheme.Ink2,
                Font = UiTheme.CalloutFont,
                TextAlign = ContentAlignment.MiddleLeft,
                Cursor = Cursors.Hand
            };
            b.Paint += (s, e) =>
            {
                var g = e.Graphics;
                g.Clear(UiTheme.Surface);
                TextRenderer.DrawText(g, b.Text, b.Font, new Rectangle(0, 0, b.Width, b.Height), b.ForeColor,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            };
            b.FlatAppearance.BorderSize = 0;
            b.Click += (s, e) => onClick();
            return b;
        }

        private void ApplyTheme()
        {
            BackColor = UiTheme.Surface;
            ForeColor = UiTheme.Ink;
            headerPanel.BackColor = UiTheme.Surface;
            dropMarkBox.BackColor = UiTheme.Surface;
            dropMarkBox.Invalidate();
            lblTitle.ForeColor = UiTheme.Ink;
            lblStatusText.ForeColor = UiTheme.Ink2;
            btnTheme.Text = UiTheme.IsDark ? "☀" : "☾";
            btnTheme.BackColor = UiTheme.Surface;
            btnTheme.ForeColor = UiTheme.Ink2;
            btnGear.BackColor = UiTheme.Surface;
            btnGear.ForeColor = UiTheme.Ink2;
            btnCollapse.BackColor = UiTheme.Surface;
            btnCollapse.ForeColor = UiTheme.Ink2;
            btnClose.BackColor = UiTheme.Surface;
            btnClose.ForeColor = UiTheme.Ink2;

            bodyPanel.BackColor = UiTheme.Surface;
            bodyPanel.Invalidate();
            askBar.ApplyTheme();
            lblProvider.ForeColor = UiTheme.Ink3;
            modeSegments.Invalidate();
            lblModeNote.ForeColor = UiTheme.Ink2;

            lblStepTitle.ForeColor = UiTheme.Ink3;
            stepCard.Invalidate();
            lblTaskName.BackColor = UiTheme.SurfaceSunken;
            lblTaskName.ForeColor = UiTheme.Ink;
            lblElapsed.BackColor = UiTheme.SurfaceSunken;
            lblElapsed.ForeColor = UiTheme.Ink2;
            btnStop.Invalidate();
            stepTimeline.BackColor = UiTheme.SurfaceSunken;
            stepTimeline.Invalidate();
            lblStepBody.BackColor = UiTheme.SurfaceSunken;
            lblStepBody.ForeColor = UiTheme.Ink2;

            lblAnswerTitle.ForeColor = UiTheme.Ink3;
            answerCard.Invalidate();
            btnCopyAnswer.BackColor = UiTheme.Surface;
            btnCopyAnswer.ForeColor = UiTheme.Ink2;
            lblAnswerBody.BackColor = UiTheme.SurfaceSunken;
            lblAnswerBody.ForeColor = UiTheme.Ink;

            lblRecent.ForeColor = UiTheme.Ink3;
            lstRecent.BackColor = UiTheme.Surface;
            lstRecent.ForeColor = UiTheme.Ink;

            footerPanel.BackColor = UiTheme.Surface;
            footerPanel.Invalidate();
            btnSettings.BackColor = UiTheme.Surface;
            btnSettings.ForeColor = UiTheme.Ink2;
            btnVoiceMgr.BackColor = UiTheme.Surface;
            btnVoiceMgr.ForeColor = UiTheme.Ink2;
            btnDiagBtn.BackColor = UiTheme.Surface;
            btnDiagBtn.ForeColor = UiTheme.Ink2;
            btnToggleLog.BackColor = UiTheme.Surface;
            btnToggleLog.ForeColor = UiTheme.Ink2;
            btnPin.BackColor = UiTheme.Surface;
            btnPin.ForeColor = TopMost ? UiTheme.Canopy : UiTheme.Ink2;
        }

        public void ApplySamplePreviewState()
        {
            currentMode = AgentMode.Background;
            ApplyModeButtons();
            lblStatusDot.ForeColor = UiTheme.Hold;
            lblStatusText.Text = "Waiting for you";
            lblTaskName.Text = "Search for Jev";
            lblElapsed.Text = "0:07";
            btnStop.Visible = true;
            lblStepBody.Visible = false;
            stepTimeline.Visible = true;
            stepTimeline.SetSteps(new List<StepRowItem>
            {
                new StepRowItem { Status = "done", Label = "Heard \"search for Jev\"", Timing = "0.9 s" },
                new StepRowItem { Status = "done", Label = "Clicked the search field", Timing = "1.1 s" },
                new StepRowItem { Status = "waiting", Label = "Press Search", Timing = "in 3 s" }
            });
            lblAnswerBody.Text = "Found Jev in Directory. Waiting for your confirmation before pressing Search.";
            askBar.ShowPlaceholderForShot();
            lstRecent.Items.Clear();
            lstRecent.Items.Add("Open Notepad and write meeting notes   1.4 s");
            lstRecent.Items.Add("Summarize what is on my screen         2.1 s");
        }

        private void SelectMode(AgentMode mode)
        {
            if (taskPending || clientProcess != null) { SetStep("Stop the active task before switching modes."); return; }
            if (mode == AgentMode.Drive && !driveAuthorized)
            {
                var r = MessageBox.Show(
                    this,
                    "Drive mode gives Freefall real control of your mouse and keyboard on Windows.\n\n" +
                    "• Freefall will move your cursor, click, scroll, and type on your screen.\n" +
                    "• Press Esc twice (or click Stop) at any time to stop immediately.\n" +
                    "• Moving your mouse or typing takes control back.\n\n" +
                    "Enable Drive mode for this session?",
                    "Authorize Drive Mode",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning);
                if (r != DialogResult.Yes) return;
                driveAuthorized = true;
            }
            if (mode == AgentMode.Background && string.IsNullOrWhiteSpace(SettingsStore.PrivateApp))
            {
                MessageBox.Show(
                    this,
                    "Background mode acts on one target app (for example: notepad).\n\n" +
                    "Open Settings / API Key and set 'Background Target App', or switch to Drive mode.",
                    "Freefall Background Mode",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
                OpenSettings();
                if (string.IsNullOrWhiteSpace(SettingsStore.PrivateApp)) return;
            }
            currentMode = mode;
            ApplyModeButtons();
            Log("Mode switched to: " + mode, AccentBlue);
        }

        private void ApplyModeButtons()
        {
            int idx = currentMode == AgentMode.DryRun ? 0 :
                      currentMode == AgentMode.Background ? 1 :
                      currentMode == AgentMode.Drive ? 2 : 3;
            modeSegments.SelectedIndex = idx;
            lblModeNote.Text = currentMode == AgentMode.DryRun ? "Shows what it would do. Nothing is clicked." :
                               currentMode == AgentMode.Background ? "Works inside the target app. Your pointer stays put." :
                               currentMode == AgentMode.Drive ? "Uses your real mouse and keyboard. Move to take over." :
                               "Explains, points and draws. You do the clicking.";
        }

        private void ToggleCollapse()
        {
            collapsed = !collapsed;
            bodyPanel.Visible = !collapsed;
            footerPanel.Visible = !collapsed;
            logPanel.Visible = !collapsed && detailsVisible;
            btnCollapse.Text = collapsed ? "+" : "–";
            Height = collapsed ? 48 : (detailsVisible ? 698 : 528);
            UiTheme.ApplyWindowRoundRegion(this, 14);
        }

        private void ToggleLog()
        {
            detailsVisible = !detailsVisible;
            logPanel.Visible = detailsVisible && !collapsed;
            logPanel.Height = detailsVisible ? 170 : 0;
            btnToggleLog.Text = detailsVisible ? "Hide Log" : "Log";
            if (!collapsed)
            {
                Height = detailsVisible ? 698 : 528;
                UiTheme.ApplyWindowRoundRegion(this, 14);
            }
        }

        private void OnShown(object sender, EventArgs e)
        {
            lblProvider.Text = SettingsStore.Provider;
            if (!hotkeyRegistered)
                Log("Note: Ctrl+Space is already used by another app. You can open Freefall from the system tray.", AccentAmber);
            if (!SettingsStore.HasAnyKey())
            {
                SetAnswer("Welcome! Let's add your API key (no PowerShell needed).");
                if (!SettingsStore.OnboardingDone)
                {
                    SettingsStore.OnboardingDone = true;
                    SettingsStore.Save();
                    using (var wiz = new OnboardingDialog())
                    {
                        if (wiz.ShowDialog(this) == DialogResult.OK)
                        {
                            lblProvider.Text = SettingsStore.Provider;
                            screenConsentAccepted = false;
                        }
                    }
                }
            }
            StartBrainAsync();
        }

        private void SetState(CompanionState state, string text)
        {
            if (isClosing || IsDisposed) return;
            if (InvokeRequired)
            {
                BeginInvoke(new Action(() => SetState(state, text)));
                return;
            }
            if (state == CompanionState.Ready && isSpeaking)
            {
                sendEnabled = false;
                askBar.SetListening(false);
                lblStatusText.Text = "Speaking";
                cursorBadge.ShowState("Speaking", UiTheme.Canopy);
                btnStop.Visible = true;
                btnStop.Text = "Stop";
                return;
            }
            lblStatusText.Text = text;
            switch (state)
            {
                case CompanionState.Starting:
                    lblStatusDot.ForeColor = UiTheme.Hold;
                    sendEnabled = false;
                    btnStop.Visible = false;
                    askBar.SetListening(false);
                    cursorBadge.HideBadge();
                    break;
                case CompanionState.Ready:
                    lblStatusDot.ForeColor = UiTheme.Landed;
                    sendEnabled = clientProcess == null;
                    btnStop.Visible = false;
                    askBar.SetListening(false);
                    cursorBadge.HideBadge();
                    break;
                case CompanionState.Listening:
                    lblStatusDot.ForeColor = UiTheme.Canopy;
                    btnStop.Text = isRecordingWav ? "Finish" : "Stop";
                    btnStop.Visible = true;
                    askBar.SetListening(true);
                    cursorBadge.ShowState("Listening", UiTheme.Canopy);
                    break;
                case CompanionState.Thinking:
                    lblStatusDot.ForeColor = UiTheme.Sky;
                    sendEnabled = false;
                    btnStop.Text = "Stop";
                    btnStop.Visible = true;
                    askBar.SetListening(false);
                    cursorBadge.ShowState(text.StartsWith("Transcrib") ? "Transcribing" : currentMode == AgentMode.Guide ? "Guiding" : "Thinking", UiTheme.Canopy);
                    break;
                case CompanionState.Acting:
                    lblStatusDot.ForeColor = UiTheme.Hold;
                    sendEnabled = false;
                    btnStop.Text = "Stop";
                    btnStop.Visible = true;
                    askBar.SetListening(false);
                    cursorBadge.ShowState("Executing", UiTheme.Canopy);
                    break;
                case CompanionState.Error:
                    lblStatusDot.ForeColor = UiTheme.Cutaway;
                    sendEnabled = brainProcess != null && !brainProcess.HasExited;
                    btnStop.Visible = false;
                    askBar.SetListening(false);
                    cursorBadge.ShowState("Error", UiTheme.Cutaway);
                    break;
            }
        }

        private void SetAnswer(string text)
        {
            if (isClosing || IsDisposed) return;
            if (InvokeRequired)
            {
                BeginInvoke(new Action(() => SetAnswer(text)));
                return;
            }
            lblAnswerBody.Text = text;
        }

        private void SetStep(string text)
        {
            if (isClosing || IsDisposed) return;
            if (InvokeRequired)
            {
                BeginInvoke(new Action(() => SetStep(text)));
                return;
            }
            lblStepBody.Text = text;
        }

        private void SpeakAsync(string text)
        {
            if (!SettingsStore.SpeakReplies || string.IsNullOrWhiteSpace(text)) return;
            if (InvokeRequired) { BeginInvoke(new Action(() => SpeakAsync(text))); return; }
            continuousTimer.Stop();
            int id = Interlocked.Increment(ref speechId);
            string safe = SettingsStore.Redact(text);
            // Echo guard: never record while speaking aloud.
            if (isListening || isRecordingWav) StopVoice();
            try { if (synthesizer != null) synthesizer.SpeakAsyncCancelAll(); } catch { }
            try { if (piperPlayer != null) piperPlayer.Stop(); } catch { }

            isSpeaking = true;
            SetState(CompanionState.Ready, "Speaking");
            string helper = Path.Combine(baseDir, "local_voice_setup.py");
            string piperModel = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Freefall", "piper", "voices", "en_US-lessac-medium.onnx");
            if (SettingsStore.PreferPiper && File.Exists(brainPython) && File.Exists(helper) && File.Exists(piperModel))
            {
                isSpeaking = true;
                double scale = Math.Max(0.6, Math.Min(1.6, 1.0 - (SettingsStore.TtsRate * 0.1)));
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    string outWav = Path.Combine(Path.GetTempPath(), "freefall_tts_" + Guid.NewGuid().ToString("N") + ".wav");
                    try
                    {
                        int vol = Math.Max(0, Math.Min(100, SettingsStore.TtsVolume));
                        string piperErr = "";
                        bool ok = voiceWorker != null && voiceWorker.Speak(safe, outWav, scale, vol, 30000, out piperErr);
                        if (!ok && !string.IsNullOrEmpty(piperErr))
                            Log("Piper TTS fallback (" + piperErr + ")", AccentAmber);
                        if (id != speechId || isClosing) return;
                        if (ok)
                        {
                            piperPlayer = new System.Media.SoundPlayer(outWav);
                            if (id == speechId) piperPlayer.PlaySync();
                        }
                        else throw new IOException("Piper unavailable");
                    }
                    catch (Exception ex)
                    {
                        Log("Using Windows speech: " + ex.Message, AccentAmber);
                        if (!isClosing) BeginInvoke(new Action(() => { if (id == speechId) SpeakWindows(safe); }));
                        return;
                    }
                    finally { try { File.Delete(outWav); } catch { } }
                    if (!isClosing) BeginInvoke(new Action(() =>
                    {
                        if (id != speechId) return;
                        isSpeaking = false;
                        if (clientProcess == null) SetState(CompanionState.Ready, "Ready");
                        if (SettingsStore.ContinuousVoice) continuousTimer.Start();
                    }));
                });
                return;
            }
            SpeakWindows(safe);
        }

        private void SpeakWindows(string safe)
        {
            if (synthesizer == null) { isSpeaking = false; SetState(CompanionState.Ready, "No voice available"); return; }
            try
            {
                synthesizer.Rate = SettingsStore.TtsRate;
                synthesizer.Volume = Math.Max(0, Math.Min(100, SettingsStore.TtsVolume));
                if (!string.IsNullOrWhiteSpace(SettingsStore.TtsVoice))
                {
                    try { synthesizer.SelectVoice(SettingsStore.TtsVoice); } catch { }
                }
                isSpeaking = true;
                synthesizer.SpeakAsync(safe);
            }
            catch { isSpeaking = false; SetState(CompanionState.Ready, "Playback failed"); }
        }

        private void Log(string line, Color color)
        {
            if (isClosing || IsDisposed) return;
            string safe = SettingsStore.Redact(line);
            if (InvokeRequired)
            {
                BeginInvoke(new Action(() => Log(safe, color)));
                return;
            }
            logBox.SelectionStart = logBox.TextLength;
            logBox.SelectionLength = 0;
            logBox.SelectionColor = color;
            logBox.AppendText(safe + Environment.NewLine);
            logBox.ScrollToCaret();
        }

        private static string GenerateToken()
        {
            byte[] buf = new byte[32];
            using (var rng = new RNGCryptoServiceProvider()) rng.GetBytes(buf);
            var sb = new StringBuilder(64);
            foreach (byte b in buf) sb.Append(b.ToString("x2"));
            return sb.ToString();
        }

        private static int FindFreePort(int preferred)
        {
            try
            {
                var l = new TcpListener(IPAddress.Loopback, preferred);
                l.Start();
                int p = ((IPEndPoint)l.LocalEndpoint).Port;
                l.Stop();
                return p;
            }
            catch
            {
                var l = new TcpListener(IPAddress.Loopback, 0);
                l.Start();
                int p = ((IPEndPoint)l.LocalEndpoint).Port;
                l.Stop();
                return p;
            }
        }

        private void StartBrainAsync()
        {
            if (!File.Exists(brainPython) || !File.Exists(clientExe))
            {
                SetState(CompanionState.Error, "Files missing");
                SetStep("Missing Freefall files in " + baseDir);
                return;
            }

            SetState(CompanionState.Starting, "Starting brain...");
            SetStep("Starting local Freefall brain...");
            StopBrain();
            port = FindFreePort(8765);
            ownerToken = GenerateToken();

            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = brainPython,
                        Arguments = "-I -B -m freefall.cli serve --only-named-hosted --port " + port,
                        WorkingDirectory = baseDir,
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true
                    };

                    string[] envNames = { "GEMINI_API_KEY", "GOOGLE_API_KEY", "OPENROUTER_API_KEY", "OPENAI_API_KEY", "ANTHROPIC_API_KEY", "DEEPSEEK_API_KEY" };
                    foreach (string name in envNames)
                    {
                        string val = SettingsStore.GetKey(name);
                        if (!string.IsNullOrWhiteSpace(val))
                            psi.EnvironmentVariables[name] = val;
                    }
                    if (!string.IsNullOrWhiteSpace(SettingsStore.Provider))
                        psi.EnvironmentVariables["FREEFALL_PROVIDER"] = SettingsStore.Provider;
                    psi.EnvironmentVariables["FREEFALL_OWNER_TOKEN"] = ownerToken;
                    psi.EnvironmentVariables["FREEFALL_OWNER_BRAIN"] = "ws://127.0.0.1:" + port + "/v1/session";

                    var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
                    proc.OutputDataReceived += (s, ev) =>
                    {
                        if (!string.IsNullOrEmpty(ev.Data))
                            Log("[brain] " + ev.Data, ev.Data.StartsWith("note:") ? AccentAmber : TextMuted);
                    };
                    proc.ErrorDataReceived += (s, ev) =>
                    {
                        if (!string.IsNullOrEmpty(ev.Data))
                            Log("[brain] " + ev.Data, AccentRed);
                    };
                    proc.Exited += (s, ev) =>
                    {
                        if (isClosing || brainProcess != proc) return;
                        int code = -1;
                        try { code = proc.ExitCode; } catch { }
                        Log("[brain] exited unexpectedly (code " + code + ")", AccentRed);
                        SetState(CompanionState.Error, "Brain stopped");
                        SetStep("Brain exited unexpectedly. Send a task to restart.");
                    };

                    proc.Start();
                    proc.BeginOutputReadLine();
                    proc.BeginErrorReadLine();
                    brainProcess = proc;

                    bool portOpen = false;
                    for (int i = 0; i < 60 && !isClosing; i++)
                    {
                        if (proc.HasExited) break;
                        try
                        {
                            using (var tcp = new TcpClient())
                            {
                                var ar = tcp.BeginConnect("127.0.0.1", port, null, null);
                                if (ar.AsyncWaitHandle.WaitOne(250) && tcp.Connected)
                                {
                                    portOpen = true;
                                    break;
                                }
                            }
                        }
                        catch { }
                        Thread.Sleep(500);
                    }

                    bool ready = false;
                    if (portOpen && !isClosing && !proc.HasExited)
                    {
                        var env = new Dictionary<string, string>();
                        env["FREEFALL_OWNER_TOKEN"] = ownerToken;
                        env["FREEFALL_OWNER_BRAIN"] = "ws://127.0.0.1:" + port + "/v1/session";
                        var probe = Proc.Run(
                            clientExe,
                            "--fake --brain ws://127.0.0.1:" + port + "/v1/session",
                            8000,
                            env);
                        if (!probe.TimedOut && probe.ExitCode == 0)
                        {
                            ready = true;
                            string hint = (probe.Stdout ?? "").Trim();
                            if (!string.IsNullOrEmpty(hint))
                                Log("[probe] " + hint, AccentAmber);
                        }
                        else
                        {
                            string err = (probe.Stderr ?? probe.Stdout ?? "").Trim();
                            Log("[probe] handshake failed: " + err, AccentRed);
                        }
                    }

                    if (isClosing) return;
                    if (ready)
                    {
                        SetState(CompanionState.Ready, "Ready");
                        SetStep("Brain verified on 127.0.0.1:" + port);
                    }
                    else
                    {
                        SetState(CompanionState.Error, "Brain failed");
                        SetStep("Brain handshake failed. Click 'Show Brain Log'.");
                    }
                }
                catch (Exception ex)
                {
                    SetState(CompanionState.Error, "Error");
                    SetStep(ex.Message);
                    Log("Brain error: " + ex.Message, AccentRed);
                }
            });
        }

        private void ToggleVoice()
        {
            generation++;
            if (isRecordingWav)
            {
                FinishWavRecordingAndTranscribe();
                return;
            }
            if (isListening)
            {
                StopVoice();
                return;
            }
            if (taskPending || clientProcess != null)
            {
                StopEverything();
                return;
            }

            // Echo guard: cancel any spoken output before opening the microphone.
            if (isSpeaking)
            {
                Interlocked.Increment(ref speechId);
                if (piperPlayer != null) piperPlayer.Stop();
                try { if (synthesizer != null) synthesizer.SpeakAsyncCancelAll(); } catch { }
                isSpeaking = false;
            }

            string geminiKey = SettingsStore.GetKey("GEMINI_API_KEY");
            if (SettingsStore.SttEngine == "parakeet")
            {
                StartWavRecording();
                return;
            }
            if (SettingsStore.SttEngine == "gemini" && string.IsNullOrWhiteSpace(geminiKey))
            {
                SetAnswer("Gemini speech requires a Gemini API key. Select Parakeet for local recognition.");
                return;
            }
            bool useGemini = (SettingsStore.SttEngine == "gemini" || SettingsStore.SttEngine == "auto")
                             && !string.IsNullOrWhiteSpace(geminiKey);
            if (useGemini)
            {
                StartWavRecording();
                return;
            }

            // Fallback to built-in Windows speech recognition when no Gemini key is configured.
            try
            {
                if (recognizer == null)
                {
                    recognizer = new SpeechRecognitionEngine();
                    recognizer.BabbleTimeout = TimeSpan.FromSeconds(2);
                    recognizer.InitialSilenceTimeout = TimeSpan.FromSeconds(6);
                    recognizer.EndSilenceTimeout = TimeSpan.FromSeconds(1.2);
                    recognizer.LoadGrammar(new DictationGrammar());
                    recognizer.SetInputToDefaultAudioDevice();
                    recognizer.SpeechRecognized += (s, ev) =>
                    {
                        string spoken = ev.Result != null ? ev.Result.Text.Trim() : "";
                        if (!string.IsNullOrEmpty(spoken))
                        {
                            BeginInvoke(new Action(() =>
                            {
                                if (!isListening || isRecordingWav || isClosing) return;
                                StopVoice();
                                txtAsk.Text = spoken;
                                RunTask(spoken);
                            }));
                        }
                    };
                    recognizer.RecognizeCompleted += (s, ev) =>
                    {
                        BeginInvoke(new Action(() =>
                        {
                            if (!isListening) return;
                            isListening = false;
                            if (ev.Error != null)
                            {
                                Log("Windows STT error: " + ev.Error.Message, AccentRed);
                                SetAnswer("Speech recognition failed: " + ev.Error.Message);
                                SetState(CompanionState.Ready, "Mic error");
                            }
                            else if (ev.InitialSilenceTimeout || ev.BabbleTimeout || ev.Result == null)
                            {
                                SetStep("No speech detected. Try again.");
                                if (clientProcess == null)
                                    SetState(CompanionState.Ready, "Ready");
                            }
                            else if (clientProcess == null)
                            {
                                SetState(CompanionState.Ready, "Ready");
                            }
                        }));
                    };
                }
                isListening = true;
                SetState(CompanionState.Listening, "Listening...");
                SetStep("Speak your command now (Windows STT)...");
                recognizer.RecognizeAsync(RecognizeMode.Single);
            }
            catch (Exception ex)
            {
                isListening = false;
                SetState(CompanionState.Ready, "Mic unavailable");
                SetAnswer("Microphone unavailable: " + ex.Message);
                Log("Voice error: " + ex.Message, AccentRed);
            }
        }

        private void StartWavRecording()
        {
            try
            {
                wavPath = Path.Combine(Path.GetTempPath(), "freefall_mic_" + Guid.NewGuid().ToString("N") + ".wav");
                recordingEngine = SettingsStore.SttEngine == "parakeet" ? "Parakeet" : "Gemini";
                capture = new MicCapture(SettingsStore.MicInput);
                lastSignal = 0;
                elapsedRecording.Restart();
                isRecordingWav = true;
                isListening = true;
                if (wavTimer == null)
                {
                    wavTimer = new System.Windows.Forms.Timer { Interval = 100 };
                    wavTimer.Tick += (s, ev) =>
                    {
                        if (!isRecordingWav) return;
                        try
                        {
                            int level = capture.Poll();
                            SetStep(recordingEngine + " input " + level + "% | Click Finish when done (20s max)");
                            long now = elapsedRecording.ElapsedMilliseconds;
                            if (level >= 12) lastSignal = now;
                            if (now >= 20000 || (SettingsStore.ContinuousVoice && lastSignal > 0 &&
                                now > 2000 && now - lastSignal > 1500)) FinishWavRecordingAndTranscribe();
                        }
                        catch (Exception ex) { StopVoice(); SetAnswer(ex.Message); }
                    };
                }
                wavTimer.Stop();
                wavTimer.Start();
                SetState(CompanionState.Listening, "Listening...");
                SetStep("Recording — click Finish when done (auto-stops at 20s).");
            }
            catch (Exception ex)
            {
                isRecordingWav = false;
                isListening = false;
                SetState(CompanionState.Ready, "Mic unavailable");
                SetAnswer("Microphone unavailable: " + ex.Message);
                Log("Mic record error: " + ex.Message, AccentRed);
            }
        }

        private void FinishWavRecordingAndTranscribe()
        {
            if (wavTimer != null) wavTimer.Stop();
            string localWav = wavPath;
            isRecordingWav = false;
            isListening = false;
            SetState(CompanionState.Thinking, "Transcribing...");
            int request = ++generation;
            bool fallback = SettingsStore.WindowsFallback;
            string engine = recordingEngine;
            SetStep("Transcribing with " + engine + "...");
            try
            {
                byte[] audio = capture.Finish();
                Log("Input " + capture.Summary, AccentBlue);
                if (capture.Rms < 0.0001) throw new IOException("Very low input. Check Settings > Microphone. " + capture.Summary);
                File.WriteAllBytes(localWav, audio);
            }
            catch (Exception ex)
            {
                try { File.Delete(localWav); } catch { }
                SetAnswer("Recording failed: " + ex.Message);
                SetState(CompanionState.Ready, "Ready");
                return;
            }

            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    if (string.IsNullOrEmpty(localWav) || !File.Exists(localWav))
                    {
                        SetState(CompanionState.Ready, "Ready");
                        SetStep("No audio recorded.");
                        return;
                    }
                    byte[] wavBytes = File.ReadAllBytes(localWav);
                    if (wavBytes.Length < 1000)
                    {
                        SetState(CompanionState.Ready, "Ready");
                        SetStep("Recording was too short. Try again.");
                        return;
                    }
                    string text;
                    if (engine == "Parakeet")
                    {
                        try { text = TranscribeWithParakeet(localWav); }
                        catch (Exception localError)
                        {
                            if (!fallback || request != generation) throw;
                            Log("Parakeet failed: " + localError.Message, AccentAmber);
                            engine = "Windows";
                            SetStep("Transcribing locally with Windows fallback...");
                            using (var local = new SpeechRecognitionEngine())
                            {
                                local.LoadGrammar(new DictationGrammar());
                                local.SetInputToWaveFile(localWav);
                                var recognized = local.Recognize();
                                text = recognized == null ? "" : recognized.Text;
                            }
                        }
                    }
                    else
                        text = TranscribeWithGemini(wavBytes);
                    if (request != generation) return;
                    if (string.IsNullOrWhiteSpace(text))
                    {
                        SetState(CompanionState.Ready, "Ready");
                        SetStep("No speech detected. Try again.");
                        return;
                    }
                    BeginInvoke(new Action(() =>
                    {
                        if (request != generation || isClosing) return;
                        if (SettingsStore.LooksLikeSecret(text))
                        {
                            SetAnswer("Refused potential API key text in voice transcript.");
                            SetState(CompanionState.Ready, "Ready");
                            return;
                        }
                        txtAsk.Text = text;
                        RunTask(text);
                    }));
                }
                catch (Exception ex)
                {
                    if (request != generation) return;
                    Log(engine + " STT error: " + ex.Message, AccentRed);
                    SetAnswer("Voice transcription failed: " + ex.Message);
                    SetState(CompanionState.Ready, "Ready");
                }
                finally
                {
                    try { if (!string.IsNullOrEmpty(localWav) && File.Exists(localWav)) File.Delete(localWav); } catch { }
                }
            });
        }

        private string TranscribeWithParakeet(string localWavPath)
        {
            if (voiceWorker == null)
                throw new InvalidOperationException("Persistent local voice worker is not initialized.");
            return voiceWorker.Transcribe(localWavPath, 120000);
        }

        private string TranscribeWithGemini(byte[] wavBytes)
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            string key = SettingsStore.GetKey("GEMINI_API_KEY");
            string model = "gemini-3.1-flash-lite";
            if (SettingsStore.Provider.StartsWith("gemini:", StringComparison.OrdinalIgnoreCase))
            {
                string m = SettingsStore.Provider.Substring("gemini:".Length).Trim();
                if (!string.IsNullOrEmpty(m)) model = m;
            }
            string langPrefix = "";
            if (SettingsStore.VoiceLanguage == "en") langPrefix = "The speaker uses English. ";
            else if (SettingsStore.VoiceLanguage == "hi") langPrefix = "The speaker uses Hindi. ";
            else if (SettingsStore.VoiceLanguage == "te") langPrefix = "The speaker uses Telugu. ";

            string prompt = langPrefix + "Transcribe this audio verbatim. Return only the spoken words, or an empty string if there is no speech.";
            string b64 = Convert.ToBase64String(wavBytes);
            string json = "{\"contents\":[{\"role\":\"user\",\"parts\":[{\"inline_data\":{\"mime_type\":\"audio/wav\",\"data\":\"" + b64 + "\"}},{\"text\":\"" + JsonEscape(prompt) + "\"}]}],\"generationConfig\":{\"temperature\":0.0,\"maxOutputTokens\":256}}";

            string url = "https://generativelanguage.googleapis.com/v1beta/models/" + Uri.EscapeDataString(model) + ":generateContent";
            byte[] body = Encoding.UTF8.GetBytes(json);
            int[] backoffMs = { 800, 1800, 3500 };
            var rng = new Random();
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    var req = (HttpWebRequest)WebRequest.Create(url);
                    req.Method = "POST";
                    req.ContentType = "application/json";
                    req.Headers["x-goog-api-key"] = key;
                    req.Timeout = 30000;
                    req.ContentLength = body.Length;
                    using (var s = req.GetRequestStream()) s.Write(body, 0, body.Length);

                    using (var resp = (HttpWebResponse)req.GetResponse())
                    using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                    {
                        string raw = sr.ReadToEnd();
                        return ExtractGeminiText(raw);
                    }
                }
                catch (WebException wex)
                {
                    var hr = wex.Response as HttpWebResponse;
                    int code = hr != null ? (int)hr.StatusCode : 0;
                    bool transient = code == 429 || code == 500 || code == 502 || code == 503 || code == 504;
                    if (!transient || attempt >= backoffMs.Length || isClosing)
                        throw;
                    int delayMs = backoffMs[attempt] + rng.Next(0, 250);
                    if (hr != null)
                    {
                        int raSec;
                        string ra = hr.Headers["Retry-After"];
                        if (!string.IsNullOrEmpty(ra) && int.TryParse(ra.Trim(), out raSec) && raSec > 0)
                            delayMs = Math.Min(10000, raSec * 1000);
                    }
                    Thread.Sleep(delayMs);
                }
            }
        }

        private static int MatchBracket(string s, int openIdx, char openCh, char closeCh)
        {
            int depth = 0;
            bool inStr = false;
            for (int i = openIdx; i < s.Length; i++)
            {
                char c = s[i];
                if (inStr)
                {
                    if (c == '\\') i++;
                    else if (c == '"') inStr = false;
                    continue;
                }
                if (c == '"') inStr = true;
                else if (c == openCh) depth++;
                else if (c == closeCh)
                {
                    depth--;
                    if (depth == 0) return i;
                }
            }
            return -1;
        }

        private static string ExtractGeminiText(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            int cIdx = raw.IndexOf("\"candidates\"", StringComparison.Ordinal);
            if (cIdx < 0) return "";
            int arrOpen = raw.IndexOf('[', cIdx);
            if (arrOpen < 0) return "";
            int arrClose = MatchBracket(raw, arrOpen, '[', ']');
            if (arrClose < 0) return "";
            string cands = raw.Substring(arrOpen, arrClose - arrOpen + 1);
            int pIdx = cands.IndexOf("\"parts\"", StringComparison.Ordinal);
            if (pIdx < 0) return "";
            int pOpen = cands.IndexOf('[', pIdx);
            if (pOpen < 0) return "";
            int pClose = MatchBracket(cands, pOpen, '[', ']');
            if (pClose < 0) return "";
            int pos = pOpen + 1;
            var sb = new StringBuilder();
            while (pos < pClose)
            {
                int objOpen = cands.IndexOf('{', pos);
                if (objOpen < 0 || objOpen > pClose) break;
                int objClose = MatchBracket(cands, objOpen, '{', '}');
                if (objClose < 0) break;
                string part = cands.Substring(objOpen, objClose - objOpen + 1);
                pos = objClose + 1;
                if (Regex.IsMatch(part, "\"thought\"\\s*:\\s*true")) continue;
                var m = Regex.Match(part, "\"text\"\\s*:\\s*\"((?:\\\\.|[^\"\\\\])*)\"");
                if (m.Success)
                    sb.Append(Regex.Unescape(m.Groups[1].Value));
            }
            return sb.ToString().Trim();
        }

        private static string JsonEscape(string s)
        {
            return (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", " ").Replace("\n", " ");
        }

        private void StopVoice()
        {
            if (wavTimer != null) wavTimer.Stop();
            isListening = false;
            if (isRecordingWav)
            {
                isRecordingWav = false;
                if (capture != null) capture.Dispose();
            }
            try { if (recognizer != null) recognizer.RecognizeAsyncCancel(); } catch { }
            if (clientProcess == null)
                SetState(CompanionState.Ready, "Ready");
        }

        private async void RunTask(string task)
        {
            if (string.IsNullOrWhiteSpace(task) || taskPending || clientProcess != null) return;
            generation++;
            StopVoice();

            if (brainProcess == null || brainProcess.HasExited)
            {
                SetAnswer("The Freefall brain was stopped. Restarting it now — please try again once Ready.");
                StartBrainAsync();
                return;
            }

            // Security guard: never submit, log, or remember API keys typed into the task box.
            if (SettingsStore.LooksLikeSecret(task))
            {
                txtAsk.Clear();
                SetAnswer("That looks like an API key! Please paste it inside Settings / API Key (DPAPI encrypted), not in the task box.");
                SetStep("Blocked secret from being sent or saved in Recent.");
                Log("Security guard: blocked potential API key from task box.", AccentAmber);
                return;
            }

            if (currentMode == AgentMode.Guide &&
                Regex.IsMatch(task.Trim(), @"^(open|click|type|press|scroll|drag|close|double)\b", RegexOptions.IgnoreCase))
            {
                Log("Note: Guide mode only explains. Switch to Drive mode to click/type.", AccentAmber);
            }

            string app = RegisteredApp.Match(task);
            if (app != "" && currentMode == AgentMode.Drive && driveAuthorized)
            {
                if (MessageBox.Show(this, "Open " + app + " using Windows?", "Confirm Drive action",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                {
                    SetState(CompanionState.Ready, "Ready");
                    return;
                }
                int action = ++generation;
                txtAsk.Clear();
                AddRecent(task);
                SetState(CompanionState.Acting, "Opening " + app);
                SetStep("Checking the foreground window...");
                string result;
                try
                {
                    result = await RegisteredApp.Launch(app) ? app + " is in the foreground." :
                        "Could not verify " + app + " in the foreground. Check the Start menu registration.";
                }
                catch (Exception ex) { result = "Launch failed: " + ex.Message; }
                if (isClosing || action != generation) return;
                SetState(CompanionState.Ready, "Ready");
                SetStep(result);
                SetAnswer(result);
                SpeakAsync(result);
                return;
            }

            if (!screenConsentAccepted)
            {
                var r = MessageBox.Show(
                    this,
                    "Freefall will capture your screen and send it with your request to:\n\n" +
                    SettingsStore.Provider + "\n\nAllow screen sharing for this session?",
                    "Allow Screen Sharing?",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question);
                if (r != DialogResult.Yes) { SetState(CompanionState.Ready, "Ready"); return; }
                screenConsentAccepted = true;
            }

            if (currentMode == AgentMode.Drive && !driveAuthorized)
            {
                SelectMode(AgentMode.Drive);
                if (!driveAuthorized) return;
            }

            txtAsk.Clear();
            AddRecent(task);
            SetAnswer("Working on: " + task);
            SetStep("Connecting to brain (" + currentMode + ")...");
            SetState(currentMode == AgentMode.Drive ? CompanionState.Acting : CompanionState.Thinking,
                currentMode == AgentMode.Drive ? "Driving desktop..." : "Thinking...");

            string modeFlag;
            switch (currentMode)
            {
                case AgentMode.Guide: modeFlag = "--mode guide"; break;
                case AgentMode.Background: modeFlag = "--mode background --private \"" + SettingsStore.PrivateApp.Replace("\"", "") + "\""; break;
                case AgentMode.Drive: modeFlag = "--mode drive --allow-drive"; break;
                default: modeFlag = "--mode dry-run"; break;
            }

            stopFilePath = Path.Combine(Path.GetTempPath(), "freefall_stop_" + Guid.NewGuid().ToString("N") + ".flag");
            string args = "--yes " + modeFlag +
                          " --confirm-ask" +
                          " --stop-file \"" + stopFilePath + "\"" +
                          " --seconds " + SettingsStore.TimeoutSeconds +
                          " --brain ws://127.0.0.1:" + port + "/v1/session" +
                          " --text \"" + task.Replace("\"", "'") + "\"";

            Log("> [" + currentMode + "] " + task, AccentBlue);

            taskPending = true;
            int taskGeneration = generation;
            AgentMode taskMode = currentMode;
            string localStopFile = stopFilePath;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                string lastSay = "";
                try
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = clientExe,
                        Arguments = args,
                        WorkingDirectory = baseDir,
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardInput = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true
                    };
                    psi.EnvironmentVariables["FREEFALL_OWNER_TOKEN"] = ownerToken;
                    psi.EnvironmentVariables["FREEFALL_OWNER_BRAIN"] = "ws://127.0.0.1:" + port + "/v1/session";

                    var proc = new Process { StartInfo = psi };
                    clientProcess = proc;
                    if (taskGeneration != generation || isClosing) return;

                    proc.OutputDataReceived += (s, ev) =>
                    {
                        if (string.IsNullOrEmpty(ev.Data)) return;
                        if (ev.Data.StartsWith("confirm? "))
                        {
                            string promptText = ev.Data.Substring("confirm? ".Length).Trim();
                            bool yes = false;
                            try
                            {
                                Invoke(new Action(() =>
                                {
                                    var dr = MessageBox.Show(
                                        this,
                                        "Freefall asks permission before running:\n\n" + promptText + "\n\nAllow this action?",
                                        "Confirm Action",
                                        MessageBoxButtons.YesNo,
                                        MessageBoxIcon.Warning,
                                        MessageBoxDefaultButton.Button2);
                                    yes = dr == DialogResult.Yes && taskGeneration == generation && !isClosing;
                                }));
                            }
                            catch { yes = false; }
                            try
                            {
                                proc.StandardInput.WriteLine(yes ? "y" : "n");
                                proc.StandardInput.Flush();
                            }
                            catch { }
                            Log("confirm " + (yes ? "approved" : "denied") + ": " + promptText, yes ? AccentAmber : TextMuted);
                            return;
                        }
                        Log(ev.Data, TextPrimary);
                        if (taskMode == AgentMode.Guide && annotationOverlay != null)
                            BeginInvoke(new Action(() =>
                            {
                                if (!isClosing && currentMode == taskMode && generation == taskGeneration)
                                    annotationOverlay.TryHandleLine(ev.Data);
                            }));
                        if (taskGeneration == generation && ev.Data.StartsWith("say:"))
                        {
                            string msg = ev.Data.Substring(4).Trim();
                            lastSay = msg;
                            SetAnswer(msg);
                            SpeakAsync(msg);
                        }
                        else if (ev.Data.Contains("ok=true") || ev.Data.Contains("ok=false"))
                        {
                            SetStep(ev.Data);
                        }
                    };
                    proc.ErrorDataReceived += (s, ev) =>
                    {
                        if (string.IsNullOrEmpty(ev.Data)) return;
                        Log(ev.Data, AccentRed);
                        SetStep(ev.Data);
                    };

                    if (taskGeneration != generation || isClosing) return;
                    proc.Start();
                    if (taskGeneration != generation || isClosing) File.WriteAllText(localStopFile, "stop");
                    proc.BeginOutputReadLine();
                    proc.BeginErrorReadLine();
                    proc.WaitForExit();

                    if (proc.ExitCode == 0)
                    {
                        SetStep("Done.");
                        if (string.IsNullOrEmpty(lastSay))
                            SetAnswer("Task finished. Click 'Show Brain Log' for step details.");
                    }
                    else
                    {
                        SetStep("Stopped (exit " + proc.ExitCode + "). See Brain Log.");
                    }
                }
                catch (Exception ex)
                {
                    Log("Run error: " + ex.Message, AccentRed);
                    SetAnswer("Error: " + ex.Message);
                }
                finally
                {
                    try { if (!string.IsNullOrEmpty(localStopFile) && File.Exists(localStopFile)) File.Delete(localStopFile); } catch { }
                    clientProcess = null;
                    taskPending = false;
                    SetState(CompanionState.Ready, "Ready");
                }
            });
        }

        private void AddRecent(string task)
        {
            if (SettingsStore.LooksLikeSecret(task)) return;
            recentTasks.Remove(task);
            recentTasks.Insert(0, task);
            if (recentTasks.Count > 12) recentTasks.RemoveAt(recentTasks.Count - 1);
            lstRecent.Items.Clear();
            foreach (string t in recentTasks) lstRecent.Items.Add(t);
        }

        private void StopEverything()
        {
            generation++;
            Interlocked.Increment(ref speechId);
            isSpeaking = false;
            if (continuousTimer != null) continuousTimer.Stop();
            StopVoice();
            try { if (annotationOverlay != null) annotationOverlay.ClearAll(); } catch { }
            try { if (piperPlayer != null) piperPlayer.Stop(); } catch { }
            try { if (synthesizer != null) synthesizer.SpeakAsyncCancelAll(); } catch { }
            var procToStop = clientProcess;
            string flag = stopFilePath;
            if (procToStop != null)
            {
                try
                {
                    if (!procToStop.HasExited && !string.IsNullOrEmpty(flag))
                        File.WriteAllText(flag, "stop");
                }
                catch { }
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    try
                    {
                        if (!procToStop.HasExited && !procToStop.WaitForExit(1500))
                            procToStop.Kill();
                    }
                    catch { }
                });
            }
            SetStep("Stopped by user.");
            Log("Stopped by user.", AccentAmber);
            SetState(CompanionState.Ready, "Ready");
        }

        private void OpenSettings()
        {
            if (taskPending) { SetStep("Stop the task before changing settings."); return; }
            using (var dlg = new SettingsDialog(voiceWorker))
            {
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    lblProvider.Text = SettingsStore.Provider;
                    screenConsentAccepted = false;
                    Log("Settings saved (DPAPI encrypted). Restarting brain...", AccentBlue);
                    StartBrainAsync();
                }
            }
        }

        private void StopBrain()
        {
            try
            {
                if (brainProcess != null && !brainProcess.HasExited)
                {
                    brainProcess.Kill();
                    brainProcess.WaitForExit(1500);
                }
            }
            catch { }
            brainProcess = null;
        }

        private void OnFormClosing(object sender, FormClosingEventArgs e)
        {
            if (!allowExit && e.CloseReason == CloseReason.UserClosing && trayIcon != null)
            {
                e.Cancel = true;
                Hide();
                try
                {
                    trayIcon.ShowBalloonTip(1800, "Freefall is still running",
                        "Press Ctrl+Space anytime to open, or right-click the tray icon to quit.", ToolTipIcon.Info);
                }
                catch { }
                return;
            }
            isClosing = true;
            try { if (hotkeyRegistered) UnregisterHotKey(Handle, HOTKEY_ID); } catch { }
            try { if (trayIcon != null) { trayIcon.Visible = false; trayIcon.Dispose(); } } catch { }
            StopEverything();
            StopBrain();
            try { if (recognizer != null) recognizer.Dispose(); } catch { }
            try { if (synthesizer != null) synthesizer.Dispose(); } catch { }
            try { if (voiceWorker != null) voiceWorker.Dispose(); } catch { }
            try { if (cursorBadge != null) { cursorBadge.HideBadge(); cursorBadge.Dispose(); } } catch { }
            try { if (annotationOverlay != null) { annotationOverlay.ClearAll(); annotationOverlay.Dispose(); } } catch { }
            try { if (continuousTimer != null) { continuousTimer.Stop(); continuousTimer.Dispose(); } } catch { }
            try { if (wavTimer != null) { wavTimer.Stop(); wavTimer.Dispose(); } } catch { }
        }
    }

    public class SettingsDialog : Form
    {
        private readonly ComboBox cmbProvider;
        private readonly TextBox txtModel;
        private readonly TextBox txtApiKey;
        private readonly Label lblKeyHint;
        private readonly NumericUpDown numTimeout;
        private readonly TextBox txtPrivateApp;
        private readonly ComboBox cmbLang;
        private readonly ComboBox cmbStt;
        private readonly NumericUpDown numTtsRate;
        private readonly NumericUpDown numTtsVol;
        private readonly ComboBox cmbVoice;
        private readonly CheckBox chkSpeak;
        private readonly CheckBox chkContinuous;
        private readonly CheckBox chkStartup;


        private readonly List<ProviderPreset> presets = new List<ProviderPreset>
        {
            new ProviderPreset { DisplayName = "Google Gemini", EnvKey = "GEMINI_API_KEY", DefaultModel = "gemini:gemini-3.1-flash-lite" },
            new ProviderPreset { DisplayName = "OpenRouter", EnvKey = "OPENROUTER_API_KEY", DefaultModel = "openrouter:anthropic/claude-haiku-5.5" },
            new ProviderPreset { DisplayName = "OpenAI", EnvKey = "OPENAI_API_KEY", DefaultModel = "openai:gpt-5.4-mini" },
            new ProviderPreset { DisplayName = "DeepSeek (Flash vision)", EnvKey = "DEEPSEEK_API_KEY", DefaultModel = "deepseek:deepseek-flash" },
            new ProviderPreset { DisplayName = "Anthropic", EnvKey = "ANTHROPIC_API_KEY", DefaultModel = "anthropic:claude-sonnet-4-5" }
        };

        public SettingsDialog(LocalVoiceWorker worker)
        {
            Text = "Freefall Settings";
            Size = new Size(460, 620);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Color.FromArgb(24, 27, 35);
            ForeColor = Color.FromArgb(241, 245, 249);
            Font = new Font("Segoe UI", 9.0f, FontStyle.Regular);

            var lblP = new Label { Text = "AI Provider", Location = new Point(20, 16), AutoSize = true };
            cmbProvider = new ComboBox
            {
                Location = new Point(20, 36),
                Size = new Size(404, 26),
                DropDownStyle = ComboBoxStyle.DropDownList,
                BackColor = Color.FromArgb(34, 38, 50),
                ForeColor = Color.White
            };
            foreach (var p in presets) cmbProvider.Items.Add(p);

            var lblM = new Label { Text = "Model ID", Location = new Point(20, 72), AutoSize = true };
            txtModel = new TextBox
            {
                Location = new Point(20, 92),
                Size = new Size(404, 25),
                BackColor = Color.FromArgb(34, 38, 50),
                ForeColor = Color.White,
                BorderStyle = BorderStyle.FixedSingle
            };

            lblKeyHint = new Label { Text = "API Key (encrypted locally with Windows DPAPI)", Location = new Point(20, 128), AutoSize = true };
            txtApiKey = new TextBox
            {
                Location = new Point(20, 148),
                Size = new Size(404, 25),
                BackColor = Color.FromArgb(34, 38, 50),
                ForeColor = Color.White,
                BorderStyle = BorderStyle.FixedSingle,
                UseSystemPasswordChar = true
            };

            var chkShow = new CheckBox
            {
                Text = "Show key",
                Location = new Point(20, 178),
                AutoSize = true,
                ForeColor = Color.FromArgb(148, 163, 184)
            };
            chkShow.CheckedChanged += (s, e) => txtApiKey.UseSystemPasswordChar = !chkShow.Checked;

            var check = new Button { Text = "Test Connection", Location = new Point(260, 175), Size = new Size(164, 28), FlatStyle = FlatStyle.Flat };
            Controls.Add(check);
            check.Click += async (sender, args) =>
            {
                var preset = (ProviderPreset)cmbProvider.SelectedItem;
                string model = txtModel.Text.Trim();
                string key = txtApiKey.Text.Trim();
                if (!ValidModel(preset, model)) return;
                if (key.Length == 0) { MessageBox.Show(this, "Enter an API key to test."); return; }
                check.Enabled = false;
                check.Text = "Testing...";
                try
                {
                    string root = AppDomain.CurrentDomain.BaseDirectory;
                    var env = new Dictionary<string,string> { { preset.EnvKey, key }, { "FREEFALL_TEST_MODEL", model } };
                    var result = await System.Threading.Tasks.Task.Run(() => Proc.Run(
                        Path.Combine(root, "brain", "python", "python.exe"),
                        "-I -B \"" + Path.Combine(root, "local_voice_setup.py") + "\" test-provider", 35000, env));
                    if (!IsDisposed) MessageBox.Show(this, result.TimedOut ? "Connection timed out" :
                        (string.IsNullOrWhiteSpace(result.Stdout) ? "Provider probe failed to start" : result.Stdout.Trim()), model);
                }
                catch (Exception) { if (!IsDisposed) MessageBox.Show(this, "Could not start the bundled provider probe."); }
                finally { if (!IsDisposed) { check.Enabled = true; check.Text = "Test Connection"; } }
            };

            var lblT = new Label { Text = "Timeout (sec)", Location = new Point(20, 212), AutoSize = true };
            numTimeout = new NumericUpDown
            {
                Location = new Point(20, 232),
                Size = new Size(120, 25),
                Minimum = 15,
                Maximum = 900,
                Value = Math.Max(15, Math.Min(900, SettingsStore.TimeoutSeconds)),
                BackColor = Color.FromArgb(34, 38, 50),
                ForeColor = Color.White
            };

            var lblBg = new Label { Text = "Background app (e.g. notepad)", Location = new Point(160, 212), AutoSize = true };
            txtPrivateApp = new TextBox
            {
                Location = new Point(160, 232),
                Size = new Size(264, 25),
                Text = SettingsStore.PrivateApp,
                BackColor = Color.FromArgb(34, 38, 50),
                ForeColor = Color.White,
                BorderStyle = BorderStyle.FixedSingle
            };

            chkSpeak = new CheckBox
            {
                Text = "Speak replies aloud",
                Location = new Point(20, 266),
                AutoSize = true,
                Checked = SettingsStore.SpeakReplies,
                ForeColor = Color.FromArgb(226, 232, 240)
            };

            var lblLang = new Label { Text = "Gemini language", Location = new Point(20, 296), AutoSize = true };
            cmbLang = new ComboBox
            {
                Location = new Point(214, 292),
                Size = new Size(210, 24),
                DropDownStyle = ComboBoxStyle.DropDownList,
                BackColor = Color.FromArgb(34, 38, 50),
                ForeColor = Color.White
            };
            cmbLang.Items.AddRange(new object[] { "Auto-detect", "English (en)", "Hindi (hi)", "Telugu (te)" });
            cmbLang.SelectedIndex = SettingsStore.VoiceLanguage == "en" ? 1 :
                                    SettingsStore.VoiceLanguage == "hi" ? 2 :
                                    SettingsStore.VoiceLanguage == "te" ? 3 : 0;

            var btnTestMic = new Button
            {
                Text = "Microphone",
                Location = new Point(20, 326),
                Size = new Size(125, 26),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(34, 38, 50),
                ForeColor = Color.White,
                Cursor = Cursors.Hand
            };
            btnTestMic.FlatAppearance.BorderColor = Color.FromArgb(60, 68, 86);
            btnTestMic.Click += (s, e) => { using (var dialog = new MicDialog(worker)) dialog.ShowDialog(this); };

            var btnTestSpk = new Button
            {
                Text = "Test Speaker",
                Location = new Point(155, 326),
                Size = new Size(125, 26),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(34, 38, 50),
                ForeColor = Color.White,
                Cursor = Cursors.Hand
            };
            btnTestSpk.FlatAppearance.BorderColor = Color.FromArgb(60, 68, 86);
            btnTestSpk.Click += async (s, e) =>
            {
                try
                {
                    btnTestSpk.Enabled = false;
                    int rate = (int)numTtsRate.Value, volume = (int)numTtsVol.Value;
                    bool piper = cmbVoice.SelectedIndex == cmbVoice.Items.Count - 1;
                    string voice = cmbVoice.SelectedIndex > 0 ? cmbVoice.Text : "";
                    await System.Threading.Tasks.Task.Run(() =>
                    {
                        const string phrase = "Freefall voice output is working.";
                        if (piper)
                        {
                            string file = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".wav");
                            try
                            {
                                string error = "Worker unavailable";
                                if (worker == null || !worker.Speak(phrase, file, 1 - rate * 0.1, volume, 30000, out error))
                                    throw new IOException(error);
                                using (var player = new System.Media.SoundPlayer(file)) player.PlaySync();
                            }
                            finally { try { File.Delete(file); } catch (IOException) {} }
                        }
                        else using (var synth = new SpeechSynthesizer())
                        {
                            if (voice != "") synth.SelectVoice(voice);
                            synth.Volume = volume;
                            synth.Rate = rate;
                            synth.Speak(phrase);
                        }
                    });
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, "Speaker test failed: " + ex.Message, "Freefall Speaker Test", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
                finally { if (!IsDisposed) btnTestSpk.Enabled = true; }
            };

            var btnPrivacy = new Button
            {
                Text = "Mic Privacy",
                Location = new Point(290, 326),
                Size = new Size(134, 26),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(34, 38, 50),
                ForeColor = Color.White,
                Cursor = Cursors.Hand
            };
            btnPrivacy.FlatAppearance.BorderColor = Color.FromArgb(60, 68, 86);
            btnPrivacy.Click += (s, e) => { try { Process.Start("ms-settings:privacy-microphone"); } catch { } };

            var lblStt = new Label { Text = "Speech input", Location = new Point(20, 366), AutoSize = true };
            cmbStt = new ComboBox
            {
                Location = new Point(130, 362),
                Size = new Size(180, 24),
                DropDownStyle = ComboBoxStyle.DropDownList,
                BackColor = Color.FromArgb(34, 38, 50),
                ForeColor = Color.White
            };
            cmbStt.Items.AddRange(new object[] { "Auto (Gemini → Win)", "Gemini STT", "Windows STT (local)", "Parakeet (local)", "Parakeet + Windows" });
            cmbStt.SelectedIndex = SettingsStore.SttEngine == "gemini" ? 1 :
                                   SettingsStore.SttEngine == "windows" ? 2 :
                                   SettingsStore.SttEngine == "parakeet" ? (SettingsStore.WindowsFallback ? 4 : 3) : 0;

            var lblRate = new Label { Text = "Rate", Location = new Point(317, 366), AutoSize = true };
            numTtsRate = new NumericUpDown
            {
                Location = new Point(368, 362),
                Size = new Size(56, 24),
                Minimum = -4,
                Maximum = 4,
                Value = Math.Max(-4, Math.Min(4, SettingsStore.TtsRate)),
                BackColor = Color.FromArgb(34, 38, 50),
                ForeColor = Color.White
            };

            var lblVol = new Label { Text = "Vol", Location = new Point(20, 404), AutoSize = true };
            numTtsVol = new NumericUpDown
            {
                Location = new Point(52, 400),
                Size = new Size(60, 24),
                Minimum = 0,
                Maximum = 100,
                Value = Math.Max(0, Math.Min(100, SettingsStore.TtsVolume)),
                BackColor = Color.FromArgb(34, 38, 50),
                ForeColor = Color.White
            };

            var lblVoice = new Label { Text = "Voice", Location = new Point(119, 404), AutoSize = true };
            cmbVoice = new ComboBox
            {
                Location = new Point(164, 400),
                Size = new Size(260, 24),
                DropDownStyle = ComboBoxStyle.DropDownList,
                BackColor = Color.FromArgb(34, 38, 50),
                ForeColor = Color.White
            };
            cmbVoice.Items.Add("Windows (default)");
            int selectedVoice = 0;
            try
            {
                using (var synth = new SpeechSynthesizer())
                {
                    foreach (var v in synth.GetInstalledVoices())
                    {
                        if (!v.Enabled) continue;
                        cmbVoice.Items.Add(v.VoiceInfo.Name);
                        if (string.Equals(v.VoiceInfo.Name, SettingsStore.TtsVoice, StringComparison.OrdinalIgnoreCase))
                            selectedVoice = cmbVoice.Items.Count - 1;
                    }
                }
            }
            catch { }
            cmbVoice.Items.Add("Piper (Windows fallback)");
            cmbVoice.SelectedIndex = SettingsStore.PreferPiper ? cmbVoice.Items.Count - 1 : selectedVoice;

            chkContinuous = new CheckBox
            {
                Text = "Listen again after each spoken reply",
                Location = new Point(20, 434),
                AutoSize = true,
                Checked = SettingsStore.ContinuousVoice,
                ForeColor = Color.FromArgb(226, 232, 240)
            };

            chkStartup = new CheckBox
            {
                Text = "Start Freefall with Windows",
                Location = new Point(20, 462),
                AutoSize = true,
                Checked = SettingsStore.StartWithWindows,
                ForeColor = Color.FromArgb(226, 232, 240)
            };

            var btnParakeet = new Button
            {
                Text = "Voice Manager",
                Location = new Point(20, 494),
                Size = new Size(124, 28),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(34, 38, 50),
                ForeColor = Color.White,
                Cursor = Cursors.Hand
            };
            btnParakeet.FlatAppearance.BorderColor = Color.FromArgb(60, 68, 86);
            btnParakeet.Click += (s, e) =>
            {
                using (var vm = new VoiceManagerDialog())
                    vm.ShowDialog(this);
            };

            var btnDiag = new Button
            {
                Text = "Diagnostics",
                Location = new Point(152, 494),
                Size = new Size(124, 28),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(34, 38, 50),
                ForeColor = Color.White,
                Cursor = Cursors.Hand
            };
            btnDiag.FlatAppearance.BorderColor = Color.FromArgb(60, 68, 86);
            btnDiag.Click += (s, e) =>
            {
                using (var dd = new DiagnosticDialog())
                    dd.ShowDialog(this);
            };

            var btnWizard = new Button
            {
                Text = "Setup Wizard",
                Location = new Point(284, 494),
                Size = new Size(140, 28),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(34, 38, 50),
                ForeColor = Color.White,
                Cursor = Cursors.Hand
            };
            btnWizard.FlatAppearance.BorderColor = Color.FromArgb(60, 68, 86);
            btnWizard.Click += (s, e) =>
            {
                using (var wiz = new OnboardingDialog())
                {
                    if (wiz.ShowDialog(this) == DialogResult.OK)
                    {
                        LoadPreset(true);
                        chkStartup.Checked = SettingsStore.StartWithWindows;
                    }
                }
            };

            var btnSave = new Button
            {
                Text = "Save settings",
                Location = new Point(204, 534),
                Size = new Size(144, 32),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(0xFF, 0x72, 0x46),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 9f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            btnSave.FlatAppearance.BorderSize = 0;
            btnSave.Click += OnSave;

            var btnCancel = new Button
            {
                Text = "Cancel",
                Location = new Point(356, 534),
                Size = new Size(68, 32),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(34, 38, 50),
                ForeColor = Color.White,
                DialogResult = DialogResult.Cancel,
                Cursor = Cursors.Hand
            };
            btnCancel.FlatAppearance.BorderColor = Color.FromArgb(60, 68, 86);

            Controls.AddRange(new Control[]
            {
                lblP, cmbProvider, lblM, txtModel, lblKeyHint, txtApiKey, chkShow,
                lblT, numTimeout, lblBg, txtPrivateApp, chkSpeak, lblLang, cmbLang,
                btnTestMic, btnTestSpk, btnPrivacy, lblStt, cmbStt, lblRate, numTtsRate,
                lblVol, numTtsVol, lblVoice, cmbVoice, chkContinuous, chkStartup,
                btnParakeet, btnDiag, btnWizard, btnSave, btnCancel
            });

            int idx = 0;
            for (int i = 0; i < presets.Count; i++)
            {
                string prefix = presets[i].DefaultModel.Split(':')[0] + ":";
                if (SettingsStore.Provider.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    idx = i;
                    break;
                }
            }
            foreach (Control control in Controls)
            {
                if (control is ComboBox)
                {
                    var combo = (ComboBox)control;
                    combo.FlatStyle = FlatStyle.Flat;
                    combo.DrawMode = DrawMode.OwnerDrawFixed;
                    combo.ItemHeight = Math.Max(18, combo.Font.Height + 3);
                    combo.DrawItem += (sender, args) =>
                    {
                        args.DrawBackground();
                        string caption = args.Index < 0 ? combo.Text : combo.GetItemText(combo.Items[args.Index]);
                        TextRenderer.DrawText(args.Graphics, caption, combo.Font, args.Bounds, args.ForeColor,
                            TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                        args.DrawFocusRectangle();
                    };
                    ((ComboBox)control).DropDownWidth = Math.Max(240, control.Width);
                }
            }
            cmbProvider.SelectedIndexChanged += (s, e) => LoadPreset(false);
            cmbProvider.SelectedIndex = idx;
            LoadPreset(true);
            if (!string.IsNullOrWhiteSpace(SettingsStore.Provider))
                txtModel.Text = SettingsStore.Provider;
        }

        private void LoadPreset(bool initial)
        {
            var preset = cmbProvider.SelectedItem as ProviderPreset;
            if (preset == null) return;
            lblKeyHint.Text = "API Key (" + preset.EnvKey + ", encrypted with DPAPI)";
            if (!initial)
                txtModel.Text = SettingsStore.Models.ContainsKey(preset.EnvKey) ? SettingsStore.Models[preset.EnvKey] : preset.DefaultModel;
            txtApiKey.Text = SettingsStore.GetKey(preset.EnvKey);
        }

        private bool ValidModel(ProviderPreset preset, string model)
        {
            if (!model.StartsWith(preset.DefaultModel.Split(':')[0] + ":", StringComparison.Ordinal) || model.EndsWith(":"))
            {
                MessageBox.Show(this, "Use the selected provider prefix, for example " + preset.DefaultModel);
                return false;
            }
            if (preset.EnvKey == "DEEPSEEK_API_KEY" && model != preset.DefaultModel)
            {
                MessageBox.Show(this, "For screen tasks use deepseek:deepseek-flash. DeepSeek V4 Pro is text-only.");
                return false;
            }
            return true;
        }

        private void OnSave(object sender, EventArgs e)
        {
            var preset = cmbProvider.SelectedItem as ProviderPreset;
            if (preset == null) return;
            string model = txtModel.Text.Trim();
            string key = txtApiKey.Text.Trim();
            if (string.IsNullOrEmpty(model))
            {
                MessageBox.Show(this, "Please enter a Model ID. Local voice tests need no API key.", "Freefall", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (!ValidModel(preset, model)) return;
            SettingsStore.Models[preset.EnvKey] = model;
            SettingsStore.Provider = model;
            SettingsStore.ActiveEnvKey = preset.EnvKey;
            SettingsStore.Keys[preset.EnvKey] = key;
            SettingsStore.TimeoutSeconds = (int)numTimeout.Value;
            SettingsStore.PrivateApp = txtPrivateApp.Text.Trim();
            SettingsStore.SpeakReplies = chkSpeak.Checked;
            SettingsStore.VoiceLanguage = cmbLang.SelectedIndex == 1 ? "en" :
                                          cmbLang.SelectedIndex == 2 ? "hi" :
                                          cmbLang.SelectedIndex == 3 ? "te" : "";
            SettingsStore.SttEngine = cmbStt.SelectedIndex == 1 ? "gemini" :
                                      cmbStt.SelectedIndex == 2 ? "windows" :
                                      cmbStt.SelectedIndex >= 3 ? "parakeet" : "auto";
            SettingsStore.WindowsFallback = cmbStt.SelectedIndex == 4;
            SettingsStore.TtsRate = (int)numTtsRate.Value;
            SettingsStore.TtsVolume = (int)numTtsVol.Value;
            SettingsStore.PreferPiper = cmbVoice.SelectedIndex == cmbVoice.Items.Count - 1;
            if (!SettingsStore.PreferPiper) SettingsStore.TtsVoice = cmbVoice.SelectedIndex > 0 ? cmbVoice.SelectedItem.ToString() : "";
            SettingsStore.ContinuousVoice = chkContinuous.Checked;
            SettingsStore.StartWithWindows = chkStartup.Checked;
            SettingsStore.ApplyStartupRegistry(SettingsStore.StartWithWindows);
            SettingsStore.Save();
            DialogResult = DialogResult.OK;
            Close();
        }

        private static void RunHelper(string py, string helper, string arg)
        {
            var r = Proc.Run(py, "-I -B \"" + helper + "\" " + arg, 180000);
            if (r.TimedOut)
                throw new TimeoutException("Voice helper timed out after 180s.");
            if (r.ExitCode != 0)
                throw new InvalidOperationException(string.IsNullOrWhiteSpace(r.Stderr) ? r.Stdout : r.Stderr);
        }
    }

    public class OnboardingDialog : Form
    {
        private int step = 3; // Opens cleanly at step 4 of 6 preview or 0 on real launch
        private readonly Panel heroPanel;
        private readonly Panel progressPanel;
        private readonly Label lblStepMeta;
        private readonly Label lblTitle;
        private readonly Label lblBody;
        private readonly ComboBox cmbProvider;
        private readonly TextBox txtKey;
        private readonly Label lblSubNote;
        private readonly CheckBox chkStart;
        private readonly Button btnBack;
        private readonly Button btnNext;
        private readonly Button btnAction;

        public OnboardingDialog() : this(0) { }

        public OnboardingDialog(int initialStep)
        {
            step = Math.Max(0, Math.Min(5, initialStep));
            Text = "Freefall Setup";
            Size = new Size(460, 400);
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Color.White;
            ForeColor = Color.FromArgb(0x15, 0x17, 0x1C);
            Font = new Font("Segoe UI", 9.25f, FontStyle.Regular);
            DoubleBuffered = true;
            UiTheme.ApplyWindowRoundRegion(this, 16);

            // Altitude sky-to-peach hero matching assets/freefall-app-onboarding-light.png
            heroPanel = new Panel { Dock = DockStyle.Top, Height = 152 };
            heroPanel.Paint += (s, e) =>
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
                UiTheme.PaintAltitudeGradient(g, new Rectangle(0, 0, heroPanel.Width, heroPanel.Height));

                // Floating provider pills
                DrawChip(g, "Local", 198, 12, 64);
                DrawChip(g, "OpenRouter", 62, 42, 92);
                DrawChip(g, "Anthropic", 242, 42, 82);
                DrawChip(g, "OpenAI", 150, 74, 68);
                DrawChip(g, "Gemini", 330, 74, 68);

                // Large tilted Drop mark
                DropPainter.DrawDrop(g, new RectangleF(heroPanel.Width / 2f - 22f, 98f, 44f, 44f), DropBuddyState.Idle, 0f, true);
            };

            // 6-dash segmented progress bar
            progressPanel = new Panel { Location = new Point(26, 174), Size = new Size(124, 8), BackColor = Color.White };
            progressPanel.Paint += (s, e) =>
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.White);
                for (int i = 0; i < 6; i++)
                {
                    Color c = (i == step) ? Color.FromArgb(0xFF, 0x62, 0x33) :
                              (i < step) ? Color.FromArgb(0xFF, 0xA8, 0x8A) :
                              Color.FromArgb(0xE2, 0xE5, 0xEB);
                    using (var p = UiTheme.RoundedPath(new RectangleF(i * 20f, 1f, 14f, 3.5f), 1.8f))
                    using (var br = new SolidBrush(c))
                        g.FillPath(br, p);
                }
            };

            lblStepMeta = new Label
            {
                Location = new Point(152, 168),
                Size = new Size(120, 18),
                Font = new Font("Segoe UI", 8.25f),
                ForeColor = Color.FromArgb(0x8C, 0x91, 0x9C)
            };

            lblTitle = new Label
            {
                Location = new Point(26, 194),
                Size = new Size(408, 34),
                Font = new Font("Segoe UI", 18f, FontStyle.Bold),
                ForeColor = Color.FromArgb(0x15, 0x17, 0x1C)
            };

            lblBody = new Label
            {
                Location = new Point(26, 232),
                Size = new Size(408, 44),
                Font = new Font("Segoe UI", 9.5f),
                ForeColor = Color.FromArgb(0x5A, 0x60, 0x6C)
            };

            cmbProvider = new ComboBox
            {
                Location = new Point(26, 282),
                Size = new Size(126, 28),
                DropDownStyle = ComboBoxStyle.DropDownList,
                Font = new Font("Segoe UI", 9.25f),
                Visible = false
            };
            cmbProvider.Items.AddRange(new object[] { "Gemini", "OpenRouter", "OpenAI", "Anthropic", "DeepSeek" });
            cmbProvider.SelectedIndex = 0;

            txtKey = new TextBox
            {
                Location = new Point(160, 284),
                Size = new Size(274, 24),
                BackColor = Color.FromArgb(0xF7, 0xF8, 0xFA),
                ForeColor = Color.FromArgb(0x15, 0x17, 0x1C),
                BorderStyle = BorderStyle.FixedSingle,
                UseSystemPasswordChar = true,
                Visible = false
            };

            lblSubNote = new Label
            {
                Location = new Point(26, 314),
                Size = new Size(408, 20),
                Font = new Font("Segoe UI", 8.25f),
                ForeColor = Color.FromArgb(0x8C, 0x91, 0x9C),
                Text = "Encrypted locally with Windows DPAPI — zero PowerShell required."
            };

            chkStart = new CheckBox
            {
                Text = "Start Freefall automatically when I sign in to Windows",
                Location = new Point(26, 284),
                AutoSize = true,
                Checked = SettingsStore.StartWithWindows,
                Visible = false
            };

            btnAction = new Button
            {
                Text = "Open Microphone Privacy",
                Location = new Point(26, 282),
                Size = new Size(210, 30),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(0xF2, 0xF3, 0xF5),
                ForeColor = Color.FromArgb(0x15, 0x17, 0x1C),
                Cursor = Cursors.Hand,
                Visible = false
            };
            btnAction.FlatAppearance.BorderColor = Color.FromArgb(0xD2, 0xD5, 0xDC);
            btnAction.Click += (s, e) => OnAction();

            btnBack = new Button
            {
                Text = "Back",
                Location = new Point(122, 344),
                Size = new Size(76, 34),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.White,
                ForeColor = Color.FromArgb(0x5A, 0x60, 0x6C),
                Font = new Font("Segoe UI", 9f),
                Cursor = Cursors.Hand
            };
            btnBack.FlatAppearance.BorderSize = 0;
            btnBack.Click += (s, e) => { if (step > 0) { step--; Render(); } };

            btnNext = new Button
            {
                Text = "Continue",
                Location = new Point(26, 344),
                Size = new Size(92, 34),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(0xFF, 0x62, 0x33),
                ForeColor = Color.White,
                Font = new Font("Segoe UI Semibold", 9.25f),
                Cursor = Cursors.Hand
            };
            btnNext.FlatAppearance.BorderSize = 0;
            btnNext.Click += (s, e) => OnNext();

            var btnCloseWiz = new Button
            {
                Text = "×",
                Location = new Point(424, 8),
                Size = new Size(28, 24),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.Transparent,
                ForeColor = Color.FromArgb(0x3B, 0x4A, 0x66),
                Cursor = Cursors.Hand
            };
            btnCloseWiz.FlatAppearance.BorderSize = 0;
            btnCloseWiz.Click += (s, e) => { DialogResult = DialogResult.Cancel; Close(); };
            heroPanel.Controls.Add(btnCloseWiz);

            Controls.AddRange(new Control[] { heroPanel, progressPanel, lblStepMeta, lblTitle, lblBody, cmbProvider, txtKey, lblSubNote, chkStart, btnAction, btnNext, btnBack });
            Render();
        }

        private static void DrawChip(Graphics g, string text, int x, int y, int w)
        {
            var r = new RectangleF(x, y, w, 24);
            using (var p = UiTheme.RoundedPath(r, 12f))
            using (var br = new SolidBrush(Color.FromArgb(232, 255, 255, 255)))
                g.FillPath(br, p);
            var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            using (var br = new SolidBrush(Color.FromArgb(0x28, 0x2C, 0x34)))
                g.DrawString(text, new Font("Segoe UI Semibold", 8.25f), br, r, sf);
        }

        private void Render()
        {
            cmbProvider.Visible = false;
            txtKey.Visible = false;
            chkStart.Visible = false;
            btnAction.Visible = false;
            btnBack.Visible = step > 0;
            progressPanel.Invalidate();
            lblStepMeta.Text = "Step " + (step + 1) + " of 6";
            btnNext.Text = step == 5 ? "Finish" : "Continue";

            if (step == 0)
            {
                lblTitle.Text = "Meet Freefall";
                lblBody.Text = "Talk, it clicks. A voice-and-screen companion that operates Windows with your permission.";
                lblSubNote.Text = "Press Ctrl+Space anytime. Press Esc twice to stop.";
            }
            else if (step == 1)
            {
                lblTitle.Text = "Microphone access";
                lblBody.Text = "Allow Microphone access in Windows Privacy Settings so Freefall can hear your voice.";
                btnAction.Text = "Open Microphone Privacy";
                btnAction.Visible = true;
                lblSubNote.Text = "You can also type requests anytime.";
            }
            else if (step == 2)
            {
                lblTitle.Text = "Modes you control";
                lblBody.Text = "Dry-run plans without clicking. Background acts silently. Drive uses your mouse. Guide draws arrows.";
                lblSubNote.Text = "Dry-run is the default mode.";
            }
            else if (step == 3)
            {
                lblTitle.Text = "Pick a model";
                lblBody.Text = "Any provider works. Your key is encrypted with Windows DPAPI and handed only to the local brain.";
                cmbProvider.Visible = true;
                txtKey.Text = SettingsStore.GetKey("GEMINI_API_KEY");
                txtKey.Visible = true;
                lblSubNote.Text = "Recommended: Google Gemini (gemini:gemini-3.1-flash-lite)";
            }
            else if (step == 4)
            {
                lblTitle.Text = "Local voice ready";
                lblBody.Text = "Install optional offline Parakeet STT and Piper neural TTS later from Voice Manager in the footer.";
                lblSubNote.Text = "No PowerShell or Python setup needed.";
            }
            else
            {
                lblTitle.Text = "Ready to fly";
                lblBody.Text = "Freefall stays quietly in your system tray when closed and listens for Ctrl+Space.";
                chkStart.Visible = true;
                lblSubNote.Text = "Drive mode always asks before controlling your desktop.";
            }
        }

        private void OnAction()
        {
            try { Process.Start("ms-settings:privacy-microphone"); } catch { }
        }

        private void OnNext()
        {
            if (step == 3)
            {
                string key = txtKey.Text.Trim();
                if (!string.IsNullOrEmpty(key))
                {
                    string envKey = cmbProvider.SelectedIndex == 1 ? "OPENROUTER_API_KEY" :
                                    cmbProvider.SelectedIndex == 2 ? "OPENAI_API_KEY" :
                                    cmbProvider.SelectedIndex == 3 ? "ANTHROPIC_API_KEY" : cmbProvider.SelectedIndex == 4 ? "DEEPSEEK_API_KEY" : "GEMINI_API_KEY";
                    string defModel = cmbProvider.SelectedIndex == 1 ? "openrouter:anthropic/claude-haiku-5.5" :
                                      cmbProvider.SelectedIndex == 2 ? "openai:gpt-5.4-mini" :
                                      cmbProvider.SelectedIndex == 3 ? "anthropic:claude-sonnet-4-5" : cmbProvider.SelectedIndex == 4 ? "deepseek:deepseek-flash" : "gemini:gemini-3.1-flash-lite";
                    SettingsStore.Keys[envKey] = key;
                    SettingsStore.ActiveEnvKey = envKey;
                    if (string.IsNullOrWhiteSpace(SettingsStore.Provider) || cmbProvider.SelectedIndex >= 0)
                        SettingsStore.Provider = defModel;
                }
            }
            if (step < 5)
            {
                step++;
                Render();
                return;
            }
            SettingsStore.StartWithWindows = chkStart.Checked;
            SettingsStore.ApplyStartupRegistry(SettingsStore.StartWithWindows);
            SettingsStore.OnboardingDone = true;
            SettingsStore.Save();
            DialogResult = DialogResult.OK;
            Close();
        }
    }

    public class VoiceManagerDialog : Form
    {
        private readonly Label lblStatus;
        private readonly Label lblDisk;
        private readonly ProgressBar bar;
        private readonly TextBox txtLog;
        private readonly Button btnInstallAll;
        private readonly Button btnInstallPiper;
        private readonly Button btnRemoveParakeet;
        private readonly Button btnCancelOp;
        private readonly string pyExe;
        private readonly string helperPath;
        private Process activeProc;
        private volatile bool cancelRequested;

        public VoiceManagerDialog()
        {
            pyExe = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "brain", "python", "python.exe");
            helperPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "local_voice_setup.py");

            Text = "Local Voice Component Manager";
            Size = new Size(500, 400);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Color.FromArgb(0x1D, 0x1F, 0x26);
            ForeColor = Color.FromArgb(0xF3, 0xF4, 0xF7);
            Font = new Font("Segoe UI", 9.0f, FontStyle.Regular);

            lblStatus = new Label { Location = new Point(16, 14), Size = new Size(452, 42), Text = "Checking local voice components..." };
            lblDisk = new Label { Location = new Point(16, 58), Size = new Size(452, 20), ForeColor = Color.FromArgb(0xA4, 0xA9, 0xB5) };
            bar = new ProgressBar { Location = new Point(16, 84), Size = new Size(452, 18), Minimum = 0, Maximum = 100 };
            txtLog = new TextBox
            {
                Location = new Point(16, 110),
                Size = new Size(452, 188),
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                BackColor = Color.FromArgb(0x15, 0x17, 0x1C),
                ForeColor = Color.FromArgb(0xE2, 0xE8, 0xF0),
                Font = new Font("Consolas", 8.25f)
            };

            btnInstallAll = MakeBtn("Install / Repair All", 16, 312, 140, Color.FromArgb(0xFF, 0x72, 0x46));
            btnInstallAll.Click += (s, e) => RunSequence(new[] { "install-piper", "install-parakeet-model" }, 1200L * 1024 * 1024);

            btnInstallPiper = MakeBtn("Piper Only", 164, 312, 92, Color.FromArgb(34, 38, 50));
            btnInstallPiper.Click += (s, e) => RunSequence(new[] { "install-piper" }, 300L * 1024 * 1024);

            btnRemoveParakeet = MakeBtn("Remove Parakeet", 264, 312, 118, Color.FromArgb(34, 38, 50));
            btnRemoveParakeet.Click += (s, e) => RunSequence(new[] { "remove-parakeet-model" }, 0);

            btnCancelOp = MakeBtn("Cancel", 390, 312, 78, Color.FromArgb(65, 28, 32));
            btnCancelOp.Enabled = false;
            btnCancelOp.Click += (s, e) => CancelActive();

            Controls.AddRange(new Control[] { lblStatus, lblDisk, bar, txtLog, btnInstallAll, btnInstallPiper, btnRemoveParakeet, btnCancelOp });
            Shown += (s, e) => RefreshStatus();
            FormClosing += (s, e) => CancelActive();
        }

        private static Button MakeBtn(string text, int x, int y, int w, Color bg)
        {
            var b = new Button { Text = text, Location = new Point(x, y), Size = new Size(w, 30), FlatStyle = FlatStyle.Flat, BackColor = bg, ForeColor = Color.White, Cursor = Cursors.Hand };
            b.FlatAppearance.BorderColor = Color.FromArgb(60, 68, 86);
            return b;
        }

        private void AppendLog(string line)
        {
            if (IsDisposed) return;
            if (InvokeRequired) { BeginInvoke(new Action(() => AppendLog(line))); return; }
            txtLog.AppendText(SettingsStore.Redact(line) + Environment.NewLine);
            var pm = Regex.Match(line, @"progress\s+\S+\s+(\d+)%");
            if (pm.Success)
            {
                int pct;
                if (int.TryParse(pm.Groups[1].Value, out pct))
                    bar.Value = Math.Max(0, Math.Min(100, pct));
            }
        }

        private void RefreshStatus()
        {
            try
            {
                string root = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
                var di = new DriveInfo(root);
                lblDisk.Text = "Free disk on " + root + ": " + (di.AvailableFreeSpace / (1024 * 1024)) + " MB (Piper: ~300 MB, Parakeet+Piper: ~1200 MB)";
            }
            catch { lblDisk.Text = "Disk space check unavailable."; }

            if (!File.Exists(pyExe) || !File.Exists(helperPath))
            {
                lblStatus.Text = "Bundled Python or local_voice_setup.py not found in application folder.";
                btnInstallAll.Enabled = false;
                btnInstallPiper.Enabled = false;
                btnRemoveParakeet.Enabled = false;
                return;
            }
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    var r = Proc.Run(pyExe, "-I -B \"" + helperPath + "\" status", 15000);
                    string o = (r.Stdout ?? "").Trim();
                    bool pkRt = o.Contains("\"parakeet_runtime\": true");
                    bool pkMd = o.Contains("\"parakeet_model\": true");
                    bool ppOk = o.Contains("\"piper_ready\": true");
                    BeginInvoke(new Action(() =>
                    {
                        lblStatus.Text =
                            "Parakeet Runtime: " + (pkRt ? "Ready" : "Missing") +
                            "   |   Parakeet Model: " + (pkMd ? "Verified" : "Missing") +
                            "\nPiper Neural TTS: " + (ppOk ? "Ready (en_US-lessac-medium)" : "Not installed");
                    }));
                }
                catch (Exception ex) { AppendLog("Status error: " + ex.Message); }
            });
        }

        private void RunSequence(string[] cmds, long needBytes)
        {
            if (needBytes > 0)
            {
                try
                {
                    string root = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
                    var di = new DriveInfo(root);
                    if (di.AvailableFreeSpace < needBytes)
                    {
                        MessageBox.Show(this, "Insufficient free disk space on " + root + ".", "Voice Manager", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }
                }
                catch { }
            }
            cancelRequested = false;
            SetBusy(true);
            bar.Value = 0;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    foreach (string cmd in cmds)
                    {
                        if (cancelRequested) break;
                        AppendLog("=== Running: " + cmd + " ===");
                        var psi = new ProcessStartInfo
                        {
                            FileName = pyExe,
                            Arguments = "-I -B -u \"" + helperPath + "\" " + cmd,
                            UseShellExecute = false,
                            CreateNoWindow = true,
                            RedirectStandardOutput = true,
                            RedirectStandardError = true
                        };
                        using (var p = Process.Start(psi))
                        {
                            activeProc = p;
                            p.OutputDataReceived += (s, ev) => { if (!string.IsNullOrEmpty(ev.Data)) AppendLog(ev.Data); };
                            p.ErrorDataReceived += (s, ev) => { if (!string.IsNullOrEmpty(ev.Data)) AppendLog("ERR: " + ev.Data); };
                            p.BeginOutputReadLine();
                            p.BeginErrorReadLine();
                            p.WaitForExit();
                            activeProc = null;
                            if (cancelRequested) { AppendLog("Cancelled by user."); break; }
                            if (p.ExitCode != 0) throw new InvalidOperationException(cmd + " failed (exit " + p.ExitCode + ").");
                        }
                    }
                    if (!cancelRequested)
                    {
                        BeginInvoke(new Action(() => bar.Value = 100));
                        AppendLog("Completed successfully.");
                    }
                }
                catch (Exception ex) { AppendLog("ERROR: " + ex.Message); }
                finally
                {
                    activeProc = null;
                    BeginInvoke(new Action(() => { SetBusy(false); RefreshStatus(); }));
                }
            });
        }

        private void SetBusy(bool busy)
        {
            btnInstallAll.Enabled = !busy;
            btnInstallPiper.Enabled = !busy;
            btnRemoveParakeet.Enabled = !busy;
            btnCancelOp.Enabled = busy;
        }

        private void CancelActive()
        {
            cancelRequested = true;
            try
            {
                var p = activeProc;
                if (p != null && !p.HasExited) p.Kill();
            }
            catch { }
        }
    }

    public class DiagnosticDialog : Form
    {

        private readonly TextBox txtReport;
        private readonly Button btnRun;
        private readonly Button btnOverlay;
        private readonly Button btnExport;

        public DiagnosticDialog()
        {
            Text = "Freefall Graphical Diagnostics";
            Size = new Size(520, 420);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Color.FromArgb(0x1D, 0x1F, 0x26);
            ForeColor = Color.FromArgb(0xF3, 0xF4, 0xF7);
            Font = new Font("Segoe UI", 9.0f, FontStyle.Regular);

            txtReport = new TextBox
            {
                Location = new Point(16, 16),
                Size = new Size(472, 304),
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                BackColor = Color.FromArgb(0x15, 0x17, 0x1C),
                ForeColor = Color.FromArgb(0xE2, 0xE8, 0xF0),
                Font = new Font("Consolas", 8.5f)
            };

            btnRun = new Button { Text = "Run Self-Test", Location = new Point(16, 332), Size = new Size(130, 32), FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(0xFF, 0x72, 0x46), ForeColor = Color.White, Cursor = Cursors.Hand };
            btnRun.FlatAppearance.BorderSize = 0;
            btnRun.Click += (s, e) => RunTests();

            btnOverlay = new Button { Text = "Test Overlay", Location = new Point(156, 332), Size = new Size(116, 32), FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(34, 38, 50), ForeColor = Color.White, Cursor = Cursors.Hand };
            btnOverlay.FlatAppearance.BorderColor = Color.FromArgb(60, 68, 86);
            btnOverlay.Click += (s, e) =>
            {
                using (var ov = new AnnotationOverlayForm())
                {
                    ov.TryHandleLine("circle 260 220 50");
                    ov.TryHandleLine("arrow 120 120 240 200");
                    ov.TryHandleLine("point 260 220 \"Guide OK\"");
                    MessageBox.Show(this, "Look for the orange circle, arrow, and 'Guide OK' pill near the top-left of your screen.", "Guide Overlay Test", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            };

            btnExport = new Button { Text = "Export Report", Location = new Point(282, 332), Size = new Size(116, 32), FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(34, 38, 50), ForeColor = Color.White, Cursor = Cursors.Hand };
            btnExport.FlatAppearance.BorderColor = Color.FromArgb(60, 68, 86);
            btnExport.Click += (s, e) =>
            {
                using (var sfd = new SaveFileDialog { Filter = "Text file|*.txt", FileName = "freefall-diagnostics.txt" })
                {
                    if (sfd.ShowDialog(this) == DialogResult.OK)
                    {
                        File.WriteAllText(sfd.FileName, SettingsStore.Redact(txtReport.Text), Encoding.UTF8);
                        MessageBox.Show(this, "Sanitized diagnostic report saved.", "Diagnostics", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    }
                }
            };

            var btnClose = new Button { Text = "Close", Location = new Point(408, 332), Size = new Size(80, 32), FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(34, 38, 50), ForeColor = Color.White, DialogResult = DialogResult.Cancel, Cursor = Cursors.Hand };
            btnClose.FlatAppearance.BorderColor = Color.FromArgb(60, 68, 86);

            Controls.AddRange(new Control[] { txtReport, btnRun, btnOverlay, btnExport, btnClose });
        }

        private void Add(string line)
        {
            if (IsDisposed) return;
            if (InvokeRequired) { BeginInvoke(new Action(() => Add(line))); return; }
            txtReport.AppendText(SettingsStore.Redact(line) + Environment.NewLine);
        }

        private void RunTests()
        {
            btnRun.Enabled = false;
            txtReport.Clear();
            Add("Freefall Diagnostics — " + DateTime.Now.ToString("s"));
            Add("Provider: " + SettingsStore.Provider);
            Add("STT Engine: " + SettingsStore.SttEngine + " | Voice Lang: " + (string.IsNullOrEmpty(SettingsStore.VoiceLanguage) ? "auto" : SettingsStore.VoiceLanguage));
            Add("[INFO] Selected key " + (string.IsNullOrWhiteSpace(SettingsStore.GetKey(SettingsStore.ActiveEnvKey)) ? "missing" : "available") + ". Use Test Connection to verify authentication.");
            Add("[MANUAL] Double Escape, desktop actions, AI Guide and continuous conversation not exercised.");
            Add("[MANUAL] Use Microphone > Play and Test Parakeet for live speech.");
            Add("");

            ThreadPool.QueueUserWorkItem(_ =>
            {
                // 1. Screen capture check
                try
                {
                    Rectangle b = Screen.PrimaryScreen.Bounds;
                    using (var bmp = new Bitmap(b.Width, b.Height))
                    using (var g = Graphics.FromImage(bmp))
                    {
                        g.CopyFromScreen(b.Location, Point.Empty, b.Size);
                        Add("[AUTO] Screen capture returned: " + b.Width + "x" + b.Height);
                    }
                }
                catch (Exception ex) { Add("[FAIL] Screen Capture: " + ex.Message); }

                // 2. Cursor position read + harmless nudge + restore
                try
                {
                    Point orig = Cursor.Position;
                    Cursor.Position = new Point(orig.X + 4, orig.Y);
                    Thread.Sleep(40);
                    bool moved = Cursor.Position.X != orig.X;
                    Cursor.Position = orig;
                    Add((moved ? "[PASS]" : "[WARN]") + " Cursor Control: nudge & restore (" + orig.X + "," + orig.Y + ")");
                }
                catch (Exception ex) { Add("[FAIL] Cursor Control: " + ex.Message); }

                // 3. Windows TTS check
                try
                {
                    using (var synth = new SpeechSynthesizer())
                    {
                        synth.Volume = Math.Max(0, Math.Min(100, SettingsStore.TtsVolume));
                        synth.Rate = SettingsStore.TtsRate;
                        synth.Speak("Freefall diagnostic speaker test.");
                        Add("[AUTO] Windows synthesis completed. Audibility unverified.");
                    }
                }
                catch (Exception ex) { Add("[FAIL] Windows TTS: " + ex.Message); }

                try
                {
                    using (var mic = new MicCapture(SettingsStore.MicInput))
                    {
                        Thread.Sleep(1000);
                        mic.Finish();
                        Add((mic.Rms < 0.0001 ? "[WARN] Very low input " : "[INFO] Signal only ") + mic.Summary + " | speech unverified");
                    }
                }
                catch (Exception ex) { Add("[FAIL] Microphone Capture: " + ex.Message); }

                // 5. Bundled Python + local_voice_setup.py status
                string py = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "brain", "python", "python.exe");
                string helper = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "local_voice_setup.py");
                if (File.Exists(py) && File.Exists(helper))
                {
                    try
                    {
                        var r = Proc.Run(py, "-I -B \"" + helper + "\" status", 15000);
                        string o = (r.Stdout ?? "").Trim();
                        Add((!r.TimedOut && r.ExitCode == 0 ? "[INFO]" : "[WARN]") + " Local Voice Status: " + o);
                        if (o.Contains("\"piper_ready\": true") && o.Contains("\"parakeet_model\": true"))
                        {
                            string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".wav");
                            try
                            {
                                using (var worker = new LocalVoiceWorker(py, helper))
                                {
                                    string error;
                                    if (!worker.Speak("Open the blue notebook.", path, 1, 80, 60000, out error))
                                        throw new IOException(error);
                                    string words = worker.Transcribe(path, 120000).TrimEnd('.', '!', '?');
                                    Add((words.Equals("Open the blue notebook", StringComparison.OrdinalIgnoreCase) ?
                                        "[AUTO] Matched" : "[WARN] Mismatch") + " Piper WAV to Parakeet: " + words);
                                }
                            }
                            finally { try { File.Delete(path); } catch (IOException) {} }
                        }
                        else Add("[SKIP] Local round trip requires both models.");
                    }
                    catch (Exception ex) { Add("[FAIL] Local Voice Status: " + ex.Message); }
                }
                else
                {
                    Add("[WARN] Bundled Python or local_voice_setup.py not found in " + AppDomain.CurrentDomain.BaseDirectory);
                }

                Add("");
                Add("Diagnostics finished.");
                BeginInvoke(new Action(() => btnRun.Enabled = true));
            });
        }
    }
}
