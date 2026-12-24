using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Speech.Recognition;
using System.Speech.Synthesis;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace FreefallGui
{
    static class Program
    {
        [STAThread]
        static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new CompanionForm());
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
        public static bool SpeakReplies = false;
        public static bool AlwaysOnTop = true;
        public static string PrivateApp = "";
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
            string[] known = { "GEMINI_API_KEY", "GOOGLE_API_KEY", "OPENROUTER_API_KEY", "OPENAI_API_KEY", "ANTHROPIC_API_KEY" };
            foreach (string k in known)
                if (!string.IsNullOrWhiteSpace(GetKey(k))) return true;
            return false;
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
        private Color badgeColor = Color.FromArgb(59, 130, 246);
        private float pulsePhase = 0f;

        public CursorBadgeForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            DoubleBuffered = true;
            BackColor = Color.Magenta;
            TransparencyKey = Color.Magenta;
            Size = new Size(192, 40);
            StartPosition = FormStartPosition.Manual;

            followTimer = new System.Windows.Forms.Timer { Interval = 20 };
            followTimer.Tick += (s, e) =>
            {
                Point p = Cursor.Position;
                // Rest offset from macOS Theme.Buddy.restOffset (24, 20)
                Location = new Point(p.X + 24, p.Y + 20);
                pulsePhase += 0.22f;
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
            badgeText = text;
            badgeColor = color;
            if (!Visible)
            {
                Point p = Cursor.Position;
                Location = new Point(p.X + 18, p.Y + 18);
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

            // DropMark teardrop buddy (macOS Theme.Buddy.size = 28)
            var dropRect = new RectangleF(4, 6, 26, 26);
            float pulse = (float)(Math.Sin(pulsePhase) * 2.5 + 2.5);
            using (var halo = new SolidBrush(Color.FromArgb(65, badgeColor)))
                g.FillEllipse(halo, dropRect.X - pulse, dropRect.Y - pulse, dropRect.Width + pulse * 2, dropRect.Height + pulse * 2);
            using (var dropPath = DropShapePath(dropRect))
            using (var grad = new LinearGradientBrush(dropRect, Color.FromArgb(0xFF, 0x9C, 0x73), badgeColor, 45f))
            using (var stroke = new Pen(Color.FromArgb(230, 255, 255, 255), 1.4f))
            {
                g.FillPath(grad, dropPath);
                g.DrawPath(stroke, dropPath);
            }

            // Status pill beside the DropMark
            var rect = new Rectangle(36, 6, Width - 39, 28);
            using (var path = RoundedRect(rect, 12))
            using (var bg = new SolidBrush(Color.FromArgb(238, 0x1D, 0x1F, 0x26)))
            using (var border = new Pen(Color.FromArgb(140, badgeColor), 1.2f))
            {
                g.FillPath(bg, path);
                g.DrawPath(border, path);
            }

            using (var font = new Font("Segoe UI", 8.5f, FontStyle.Bold))
            using (var brush = new SolidBrush(Color.FromArgb(0xF3, 0xF4, 0xF7)))
            {
                g.DrawString(badgeText, font, brush, 48, 12);
            }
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

    public class CompanionForm : Form
    {
        [DllImport("user32.dll")]
        private static extern bool ReleaseCapture();
        [DllImport("user32.dll")]
        private static extern int SendMessage(IntPtr hWnd, int msg, int wParam, int lParam);
        private const int WM_NCLBUTTONDOWN = 0xA1;
        private const int HT_CAPTION = 0x2;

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
        private readonly int port = 8765;

        private string ownerToken;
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
        private bool isListening;

        private CursorBadgeForm cursorBadge;
        private readonly List<string> recentTasks = new List<string>();

        // UI Controls
        private Panel headerPanel;
        private Label lblTitle;
        private Label lblStatusDot;
        private Label lblStatusText;
        private Button btnPin;
        private Button btnCollapse;
        private Button btnClose;

        private Panel bodyPanel;
        private Label lblProvider;
        private TextBox txtAsk;
        private Button btnMic;
        private Button btnSend;
        private Button btnStop;

        private Button btnModeDry;
        private Button btnModeGuide;
        private Button btnModeBg;
        private Button btnModeDrive;

        private Panel answerCard;
        private Label lblAnswerTitle;
        private Label lblAnswerBody;

        private Panel stepCard;
        private Label lblStepTitle;
        private Label lblStepBody;

        private ListBox lstRecent;
        private Button btnToggleLog;
        private Button btnSettings;
        private RichTextBox logBox;
        private Panel logPanel;

        public CompanionForm()
        {
            SettingsStore.Load();
            baseDir = AppDomain.CurrentDomain.BaseDirectory;
            clientExe = Path.Combine(baseDir, "bin", "freefall-windows.exe");
            brainPython = Path.Combine(baseDir, "brain", "python", "python.exe");
            cursorBadge = new CursorBadgeForm();

            try { synthesizer = new SpeechSynthesizer(); } catch { synthesizer = null; }

            BuildUI();
            ApplyModeButtons();
            PlaceNearTopRight();

            Shown += OnShown;
            FormClosing += OnFormClosing;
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
            Height = 520;
            BackColor = BgRoot;
            ForeColor = TextPrimary;
            Font = new Font("Segoe UI", 9.0f, FontStyle.Regular);
            TopMost = SettingsStore.AlwaysOnTop;
            ShowInTaskbar = true;

            // Header
            headerPanel = new Panel
            {
                Dock = DockStyle.Top,
                Height = 50,
                BackColor = BgCard
            };
            EnableDrag(headerPanel);

            var dropMark = new PictureBox
            {
                Location = new Point(14, 16),
                Size = new Size(18, 18),
                BackColor = BgCard
            };
            dropMark.Paint += (s, e) =>
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                var r = new RectangleF(1, 1, 15, 15);
                using (var p = CursorBadgeForm.DropShapePath(r))
                using (var g = new LinearGradientBrush(r, Color.FromArgb(0xFF, 0x9C, 0x73), Color.FromArgb(0xF0, 0x58, 0x2B), 45f))
                using (var st = new Pen(Color.FromArgb(230, 255, 255, 255), 1.0f))
                {
                    e.Graphics.FillPath(g, p);
                    e.Graphics.DrawPath(st, p);
                }
            };
            EnableDrag(dropMark);

            lblTitle = new Label
            {
                Text = "Freefall",
                Font = new Font("Segoe UI", 11.5f, FontStyle.Bold),
                ForeColor = TextPrimary,
                AutoSize = true,
                Location = new Point(36, 14)
            };
            EnableDrag(lblTitle);

            lblStatusDot = new Label
            {
                Text = "●",
                Font = new Font("Segoe UI", 8.5f, FontStyle.Bold),
                ForeColor = AccentAmber,
                AutoSize = true,
                Location = new Point(112, 17)
            };
            EnableDrag(lblStatusDot);

            lblStatusText = new Label
            {
                Text = "Starting...",
                Font = new Font("Segoe UI", 8.25f, FontStyle.Regular),
                ForeColor = TextMuted,
                AutoSize = false,
                Size = new Size(125, 18),
                Location = new Point(127, 17)
            };
            EnableDrag(lblStatusText);

            btnPin = MakeHeaderButton("Pin", 256, 38);
            btnPin.ForeColor = TopMost ? AccentBlue : TextMuted;
            btnPin.Click += (s, e) =>
            {
                TopMost = !TopMost;
                SettingsStore.AlwaysOnTop = TopMost;
                SettingsStore.Save();
                btnPin.ForeColor = TopMost ? AccentBlue : TextMuted;
            };

            btnCollapse = MakeHeaderButton("–", 296, 28);
            btnCollapse.Click += (s, e) => ToggleCollapse();

            btnClose = MakeHeaderButton("×", 326, 28);
            btnClose.Click += (s, e) => Close();

            headerPanel.Controls.AddRange(new Control[] { dropMark, lblTitle, lblStatusDot, lblStatusText, btnPin, btnCollapse, btnClose });

            // Main body
            bodyPanel = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = BgRoot,
                Padding = new Padding(12, 10, 12, 10)
            };

            lblProvider = new Label
            {
                Text = SettingsStore.Provider,
                Font = new Font("Segoe UI", 7.75f, FontStyle.Regular),
                ForeColor = TextMuted,
                Location = new Point(14, 8),
                Size = new Size(332, 16)
            };

            // Ask row: TextBox + Mic + Send (macOS 360px layout, 14px padding)
            txtAsk = new TextBox
            {
                Location = new Point(14, 28),
                Size = new Size(224, 28),
                BackColor = BgInput,
                ForeColor = TextPrimary,
                BorderStyle = BorderStyle.FixedSingle,
                Font = new Font("Segoe UI", 9.5f, FontStyle.Regular)
            };
            txtAsk.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter && !e.Shift)
                {
                    e.SuppressKeyPress = true;
                    RunTask(txtAsk.Text.Trim());
                }
            };

            btnMic = new Button
            {
                Text = "Mic",
                Location = new Point(244, 27),
                Size = new Size(46, 27),
                FlatStyle = FlatStyle.Flat,
                BackColor = BgInput,
                ForeColor = AccentBlue,
                Font = new Font("Segoe UI", 8.5f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            btnMic.FlatAppearance.BorderColor = AccentBlue;
            btnMic.Click += (s, e) => ToggleVoice();

            btnSend = new Button
            {
                Text = "Go",
                Location = new Point(296, 27),
                Size = new Size(50, 27),
                FlatStyle = FlatStyle.Flat,
                BackColor = AccentBlue,
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 8.5f, FontStyle.Bold),
                Cursor = Cursors.Hand,
                Enabled = false
            };
            btnSend.FlatAppearance.BorderSize = 0;
            btnSend.Click += (s, e) => RunTask(txtAsk.Text.Trim());

            btnStop = new Button
            {
                Text = "Stop (Esc ×2)",
                Location = new Point(14, 62),
                Size = new Size(332, 26),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(65, 28, 32),
                ForeColor = Color.FromArgb(255, 130, 150),
                Font = new Font("Segoe UI", 8.5f, FontStyle.Bold),
                Cursor = Cursors.Hand,
                Visible = false
            };
            btnStop.FlatAppearance.BorderColor = AccentRed;
            btnStop.Click += (s, e) => StopEverything();

            // Exact macOS ModeSegments order: Dry-run | Background | Drive | Guide
            btnModeDry = MakeModeButton("Dry-run", 14, 92, 74, () => SelectMode(AgentMode.DryRun));
            btnModeBg = MakeModeButton("Background", 92, 92, 98, () => SelectMode(AgentMode.Background));
            btnModeDrive = MakeModeButton("Drive", 194, 92, 74, () => SelectMode(AgentMode.Drive));
            btnModeGuide = MakeModeButton("Guide", 272, 92, 74, () => SelectMode(AgentMode.Guide));

            // Answer card
            answerCard = new Panel
            {
                Location = new Point(14, 128),
                Size = new Size(332, 94),
                BackColor = BgCard
            };
            lblAnswerTitle = new Label
            {
                Text = "Answer",
                Font = new Font("Segoe UI", 8f, FontStyle.Bold),
                ForeColor = TextMuted,
                Location = new Point(10, 7),
                AutoSize = true
            };
            var btnCopyAnswer = new Button
            {
                Text = "Copy",
                Location = new Point(276, 4),
                Size = new Size(46, 20),
                FlatStyle = FlatStyle.Flat,
                BackColor = BgCard,
                ForeColor = TextMuted,
                Font = new Font("Segoe UI", 7.5f, FontStyle.Regular),
                Cursor = Cursors.Hand
            };
            btnCopyAnswer.FlatAppearance.BorderSize = 0;
            btnCopyAnswer.Click += (s, e) => { try { Clipboard.SetText(lblAnswerBody.Text); } catch { } };
            lblAnswerBody = new Label
            {
                Text = "Type a request or click Mic to talk. Pick Drive mode for real mouse & keyboard control.",
                Font = new Font("Segoe UI", 8.8f, FontStyle.Regular),
                ForeColor = TextPrimary,
                Location = new Point(10, 26),
                Size = new Size(312, 60)
            };
            answerCard.Controls.AddRange(new Control[] { lblAnswerTitle, btnCopyAnswer, lblAnswerBody });

            // Current step card ("Now")
            stepCard = new Panel
            {
                Location = new Point(14, 230),
                Size = new Size(332, 68),
                BackColor = BgCard
            };
            lblStepTitle = new Label
            {
                Text = "Now",
                Font = new Font("Segoe UI", 8f, FontStyle.Bold),
                ForeColor = TextMuted,
                Location = new Point(10, 7),
                AutoSize = true
            };
            lblStepBody = new Label
            {
                Text = "Waiting for brain...",
                Font = new Font("Consolas", 8.0f, FontStyle.Regular),
                ForeColor = TextMuted,
                Location = new Point(10, 26),
                Size = new Size(312, 36)
            };
            stepCard.Controls.AddRange(new Control[] { lblStepTitle, lblStepBody });

            // Recent tasks
            var lblRecent = new Label
            {
                Text = "Recent",
                Font = new Font("Segoe UI", 8f, FontStyle.Bold),
                ForeColor = TextMuted,
                Location = new Point(14, 306),
                AutoSize = true
            };
            lstRecent = new ListBox
            {
                Location = new Point(14, 326),
                Size = new Size(332, 92),
                BackColor = BgCard,
                ForeColor = TextPrimary,
                BorderStyle = BorderStyle.None,
                Font = new Font("Segoe UI", 8.5f, FontStyle.Regular)
            };
            lstRecent.DoubleClick += (s, e) =>
            {
                if (lstRecent.SelectedItem != null)
                {
                    txtAsk.Text = lstRecent.SelectedItem.ToString();
                    RunTask(txtAsk.Text);
                }
            };

            // Footer controls
            btnSettings = new Button
            {
                Text = "Settings / API Key",
                Location = new Point(14, 428),
                Size = new Size(156, 30),
                FlatStyle = FlatStyle.Flat,
                BackColor = BgInput,
                ForeColor = TextPrimary,
                Cursor = Cursors.Hand
            };
            btnSettings.FlatAppearance.BorderColor = BorderSubtle;
            btnSettings.Click += (s, e) => OpenSettings();

            btnToggleLog = new Button
            {
                Text = "Show Brain Log",
                Location = new Point(206, 428),
                Size = new Size(140, 30),
                FlatStyle = FlatStyle.Flat,
                BackColor = BgInput,
                ForeColor = TextMuted,
                Cursor = Cursors.Hand
            };
            btnToggleLog.FlatAppearance.BorderColor = BorderSubtle;
            btnToggleLog.Click += (s, e) => ToggleLog();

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
                ForeColor = TextMuted,
                BorderStyle = BorderStyle.None,
                ReadOnly = true,
                Font = new Font("Consolas", 8f, FontStyle.Regular)
            };
            logPanel.Controls.Add(logBox);

            bodyPanel.Controls.AddRange(new Control[]
            {
                lblProvider, txtAsk, btnMic, btnSend, btnStop,
                btnModeDry, btnModeGuide, btnModeBg, btnModeDrive,
                answerCard, stepCard, lblRecent, lstRecent,
                btnSettings, btnToggleLog
            });

            Controls.Add(bodyPanel);
            Controls.Add(logPanel);
            Controls.Add(headerPanel);
        }

        private Button MakeHeaderButton(string text, int x, int w)
        {
            var b = new Button
            {
                Text = text,
                Location = new Point(x, 11),
                Size = new Size(w, 28),
                FlatStyle = FlatStyle.Flat,
                BackColor = BgCard,
                ForeColor = TextMuted,
                Font = new Font("Segoe UI", 8.5f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            b.FlatAppearance.BorderSize = 0;
            return b;
        }

        private Button MakeModeButton(string label, int x, int y, int w, Action onClick)
        {
            var b = new Button
            {
                Text = label,
                Location = new Point(x, y),
                Size = new Size(w, 28),
                FlatStyle = FlatStyle.Flat,
                BackColor = BgCard,
                ForeColor = TextMuted,
                Font = new Font("Segoe UI", 8.25f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            b.FlatAppearance.BorderColor = BorderSubtle;
            b.Click += (s, e) => onClick();
            return b;
        }

        private void SelectMode(AgentMode mode)
        {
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
            StyleModeBtn(btnModeDry, currentMode == AgentMode.DryRun, AccentBlue);
            StyleModeBtn(btnModeGuide, currentMode == AgentMode.Guide, AccentPurple);
            StyleModeBtn(btnModeBg, currentMode == AgentMode.Background, AccentGreen);
            StyleModeBtn(btnModeDrive, currentMode == AgentMode.Drive, AccentAmber);
        }

        private static void StyleModeBtn(Button b, bool active, Color activeColor)
        {
            b.BackColor = active ? Color.FromArgb(45, activeColor) : BgCard;
            b.ForeColor = active ? Color.White : TextMuted;
            b.FlatAppearance.BorderColor = active ? activeColor : BorderSubtle;
        }

        private void ToggleCollapse()
        {
            collapsed = !collapsed;
            bodyPanel.Visible = !collapsed;
            logPanel.Visible = !collapsed && detailsVisible;
            btnCollapse.Text = collapsed ? "+" : "–";
            Height = collapsed ? 50 : (detailsVisible ? 690 : 520);
        }

        private void ToggleLog()
        {
            detailsVisible = !detailsVisible;
            logPanel.Visible = detailsVisible && !collapsed;
            logPanel.Height = detailsVisible ? 170 : 0;
            btnToggleLog.Text = detailsVisible ? "Hide Brain Log" : "Show Brain Log";
            if (!collapsed) Height = detailsVisible ? 690 : 520;
        }

        private void OnShown(object sender, EventArgs e)
        {
            lblProvider.Text = SettingsStore.Provider;
            if (!SettingsStore.HasAnyKey())
            {
                SetAnswer("Welcome! Click 'Settings / API Key' below to add your Google Gemini, OpenRouter, OpenAI, or Anthropic key.");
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
            lblStatusText.Text = text;
            switch (state)
            {
                case CompanionState.Starting:
                    lblStatusDot.ForeColor = AccentAmber;
                    btnSend.Enabled = false;
                    btnStop.Visible = false;
                    cursorBadge.HideBadge();
                    break;
                case CompanionState.Ready:
                    lblStatusDot.ForeColor = AccentGreen;
                    btnSend.Enabled = clientProcess == null;
                    btnStop.Visible = false;
                    btnMic.Text = "Mic";
                    btnMic.BackColor = BgInput;
                    cursorBadge.HideBadge();
                    break;
                case CompanionState.Listening:
                    lblStatusDot.ForeColor = AccentPurple;
                    btnMic.Text = "Stop";
                    btnMic.BackColor = AccentPurple;
                    btnStop.Visible = true;
                    cursorBadge.ShowState("Listening...", AccentPurple);
                    break;
                case CompanionState.Thinking:
                    lblStatusDot.ForeColor = AccentBlue;
                    btnSend.Enabled = false;
                    btnStop.Visible = true;
                    cursorBadge.ShowState("Thinking...", AccentBlue);
                    break;
                case CompanionState.Acting:
                    lblStatusDot.ForeColor = AccentAmber;
                    btnSend.Enabled = false;
                    btnStop.Visible = true;
                    cursorBadge.ShowState("Freefall acting", AccentAmber);
                    break;
                case CompanionState.Error:
                    lblStatusDot.ForeColor = AccentRed;
                    btnSend.Enabled = brainProcess != null && !brainProcess.HasExited;
                    btnStop.Visible = false;
                    cursorBadge.HideBadge();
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
            if (!SettingsStore.SpeakReplies || synthesizer == null || string.IsNullOrWhiteSpace(text)) return;
            try
            {
                synthesizer.SpeakAsyncCancelAll();
                synthesizer.SpeakAsync(text);
            }
            catch { }
        }

        private void Log(string line, Color color)
        {
            if (isClosing || IsDisposed) return;
            if (InvokeRequired)
            {
                BeginInvoke(new Action(() => Log(line, color)));
                return;
            }
            logBox.SelectionStart = logBox.TextLength;
            logBox.SelectionLength = 0;
            logBox.SelectionColor = color;
            logBox.AppendText(line + Environment.NewLine);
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

                    proc.Start();
                    proc.BeginOutputReadLine();
                    proc.BeginErrorReadLine();
                    brainProcess = proc;

                    bool ready = false;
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
                                    ready = true;
                                    break;
                                }
                            }
                        }
                        catch { }
                        Thread.Sleep(500);
                    }

                    if (isClosing) return;
                    if (ready)
                    {
                        SetState(CompanionState.Ready, "Ready");
                        SetStep("Brain connected on 127.0.0.1:" + port);
                    }
                    else
                    {
                        SetState(CompanionState.Error, "Brain failed");
                        SetStep("Brain did not start. Click 'Show Brain Log'.");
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
            if (isListening)
            {
                StopVoice();
                return;
            }
            if (clientProcess != null)
            {
                StopEverything();
                return;
            }
            try
            {
                if (synthesizer != null) synthesizer.SpeakAsyncCancelAll();
                if (recognizer == null)
                {
                    recognizer = new SpeechRecognitionEngine();
                    recognizer.LoadGrammar(new DictationGrammar());
                    recognizer.SetInputToDefaultAudioDevice();
                    recognizer.SpeechRecognized += (s, ev) =>
                    {
                        string spoken = ev.Result != null ? ev.Result.Text.Trim() : "";
                        if (!string.IsNullOrEmpty(spoken))
                        {
                            BeginInvoke(new Action(() =>
                            {
                                StopVoice();
                                txtAsk.Text = spoken;
                                RunTask(spoken);
                            }));
                        }
                    };
                    recognizer.RecognizeCompleted += (s, ev) =>
                    {
                        if (isListening)
                        {
                            BeginInvoke(new Action(() =>
                            {
                                isListening = false;
                                SetState(CompanionState.Ready, "Ready");
                            }));
                        }
                    };
                }
                isListening = true;
                SetState(CompanionState.Listening, "Listening...");
                SetStep("Speak your command now...");
                recognizer.RecognizeAsync(RecognizeMode.Single);
            }
            catch (Exception ex)
            {
                isListening = false;
                SetState(CompanionState.Error, "Mic unavailable");
                SetAnswer("Microphone unavailable: " + ex.Message);
                Log("Voice error: " + ex.Message, AccentRed);
            }
        }

        private void StopVoice()
        {
            isListening = false;
            try { if (recognizer != null) recognizer.RecognizeAsyncCancel(); } catch { }
            if (clientProcess == null)
                SetState(CompanionState.Ready, "Ready");
        }

        private void RunTask(string task)
        {
            if (string.IsNullOrWhiteSpace(task) || clientProcess != null) return;
            StopVoice();

            if (!screenConsentAccepted)
            {
                var r = MessageBox.Show(
                    this,
                    "Freefall will capture your screen and send it with your request to:\n\n" +
                    SettingsStore.Provider + "\n\nAllow screen sharing for this session?",
                    "Allow Screen Sharing?",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question);
                if (r != DialogResult.Yes) return;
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

            string args = "--yes " + modeFlag +
                          " --seconds " + SettingsStore.TimeoutSeconds +
                          " --brain ws://127.0.0.1:" + port + "/v1/session" +
                          " --text \"" + task.Replace("\"", "'") + "\"";

            Log("> [" + currentMode + "] " + task, AccentBlue);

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
                        RedirectStandardOutput = true,
                        RedirectStandardError = true
                    };
                    psi.EnvironmentVariables["FREEFALL_OWNER_TOKEN"] = ownerToken;
                    psi.EnvironmentVariables["FREEFALL_OWNER_BRAIN"] = "ws://127.0.0.1:" + port + "/v1/session";

                    var proc = new Process { StartInfo = psi };
                    clientProcess = proc;

                    proc.OutputDataReceived += (s, ev) =>
                    {
                        if (string.IsNullOrEmpty(ev.Data)) return;
                        Log(ev.Data, TextPrimary);
                        if (ev.Data.StartsWith("say:"))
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

                    proc.Start();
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
                    clientProcess = null;
                    SetState(CompanionState.Ready, "Ready");
                }
            });
        }

        private void AddRecent(string task)
        {
            recentTasks.Remove(task);
            recentTasks.Insert(0, task);
            if (recentTasks.Count > 12) recentTasks.RemoveAt(recentTasks.Count - 1);
            lstRecent.Items.Clear();
            foreach (string t in recentTasks) lstRecent.Items.Add(t);
        }

        private void StopEverything()
        {
            StopVoice();
            try { if (synthesizer != null) synthesizer.SpeakAsyncCancelAll(); } catch { }
            try
            {
                if (clientProcess != null && !clientProcess.HasExited)
                    clientProcess.Kill();
            }
            catch { }
            SetStep("Stopped by user.");
            Log("Stopped by user.", AccentAmber);
            SetState(CompanionState.Ready, "Ready");
        }

        private void OpenSettings()
        {
            using (var dlg = new SettingsDialog())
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
            isClosing = true;
            StopEverything();
            StopBrain();
            try { if (recognizer != null) recognizer.Dispose(); } catch { }
            try { if (synthesizer != null) synthesizer.Dispose(); } catch { }
            try { if (cursorBadge != null) { cursorBadge.HideBadge(); cursorBadge.Dispose(); } } catch { }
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
        private readonly CheckBox chkSpeak;

        private readonly List<ProviderPreset> presets = new List<ProviderPreset>
        {
            new ProviderPreset { DisplayName = "Google Gemini", EnvKey = "GEMINI_API_KEY", DefaultModel = "gemini:gemini-3.1-flash-lite" },
            new ProviderPreset { DisplayName = "OpenRouter", EnvKey = "OPENROUTER_API_KEY", DefaultModel = "openrouter:anthropic/claude-haiku-5.5" },
            new ProviderPreset { DisplayName = "OpenAI", EnvKey = "OPENAI_API_KEY", DefaultModel = "openai:gpt-5.4-mini" },
            new ProviderPreset { DisplayName = "Anthropic", EnvKey = "ANTHROPIC_API_KEY", DefaultModel = "anthropic:claude-sonnet-4-5" }
        };

        public SettingsDialog()
        {
            Text = "Freefall Settings";
            Size = new Size(460, 415);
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

            var lblT = new Label { Text = "Task Timeout (seconds)", Location = new Point(20, 212), AutoSize = true };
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

            var lblBg = new Label { Text = "Background Target App (e.g. notepad)", Location = new Point(160, 212), AutoSize = true };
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
                Text = "Speak replies aloud (Windows TTS)",
                Location = new Point(20, 274),
                AutoSize = true,
                Checked = SettingsStore.SpeakReplies,
                ForeColor = Color.FromArgb(226, 232, 240)
            };

            var btnSave = new Button
            {
                Text = "Save & Restart Brain",
                Location = new Point(204, 324),
                Size = new Size(144, 32),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(59, 130, 246),
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 9f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            btnSave.FlatAppearance.BorderSize = 0;
            btnSave.Click += OnSave;

            var btnCancel = new Button
            {
                Text = "Cancel",
                Location = new Point(356, 324),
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
                lblT, numTimeout, lblBg, txtPrivateApp, chkSpeak, btnSave, btnCancel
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
                txtModel.Text = preset.DefaultModel;
            txtApiKey.Text = SettingsStore.GetKey(preset.EnvKey);
        }

        private void OnSave(object sender, EventArgs e)
        {
            var preset = cmbProvider.SelectedItem as ProviderPreset;
            if (preset == null) return;
            string model = txtModel.Text.Trim();
            string key = txtApiKey.Text.Trim();
            if (string.IsNullOrEmpty(model) || string.IsNullOrEmpty(key))
            {
                MessageBox.Show(this, "Please enter both a Model ID and API Key.", "Freefall", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            SettingsStore.Provider = model;
            SettingsStore.ActiveEnvKey = preset.EnvKey;
            SettingsStore.Keys[preset.EnvKey] = key;
            SettingsStore.TimeoutSeconds = (int)numTimeout.Value;
            SettingsStore.PrivateApp = txtPrivateApp.Text.Trim();
            SettingsStore.SpeakReplies = chkSpeak.Checked;
            SettingsStore.Save();
            DialogResult = DialogResult.OK;
            Close();
        }
    }
}
