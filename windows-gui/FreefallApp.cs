using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net.Sockets;
using System.Security.Cryptography;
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
            Application.Run(new MainForm());
        }
    }

    class ProviderPreset
    {
        public string DisplayName { get; set; }
        public string EnvKey { get; set; }
        public string DefaultModel { get; set; }
        public override string ToString() { return DisplayName; }
    }

    public class MainForm : Form
    {
        private static readonly Color BgDark = Color.FromArgb(18, 20, 26);
        private static readonly Color BgPanel = Color.FromArgb(26, 29, 38);
        private static readonly Color BgInput = Color.FromArgb(34, 38, 50);
        private static readonly Color Accent = Color.FromArgb(59, 130, 246);
        private static readonly Color AccentGreen = Color.FromArgb(34, 197, 94);
        private static readonly Color AccentAmber = Color.FromArgb(245, 158, 11);
        private static readonly Color AccentRed = Color.FromArgb(239, 68, 68);
        private static readonly Color TextPrimary = Color.FromArgb(241, 245, 249);
        private static readonly Color TextMuted = Color.FromArgb(148, 163, 184);

        private readonly string baseDir;
        private readonly string clientExe;
        private readonly string brainPython;
        private readonly int port = 8765;

        private string ownerToken;
        private Process brainProcess;
        private Process clientProcess;
        private bool isClosing;

        private Label statusDot;
        private Label statusLabel;
        private Label providerBadge;
        private Button btnSettings;
        private RichTextBox logBox;
        private Panel headerPanel;
        private Panel footerPanel;
        private TextBox taskInput;
        private Button btnRun;
        private Button btnStop;
        private bool consentedScreenShare;

        public MainForm()
        {
            baseDir = AppDomain.CurrentDomain.BaseDirectory;
            clientExe = Path.Combine(baseDir, "bin", "freefall-windows.exe");
            brainPython = Path.Combine(baseDir, "brain", "python", "python.exe");

            BuildUI();
            Shown += OnFormShown;
            FormClosing += OnFormClosing;
        }

        private void BuildUI()
        {
            Text = "Freefall";
            MinimumSize = new Size(760, 520);
            Size = new Size(920, 620);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = BgDark;
            ForeColor = TextPrimary;
            Font = new Font("Segoe UI", 9.5f, FontStyle.Regular);

            // Header panel
            headerPanel = new Panel
            {
                Dock = DockStyle.Top,
                Height = 64,
                BackColor = BgPanel,
                Padding = new Padding(16, 10, 16, 10)
            };
            var header = headerPanel;

            var title = new Label
            {
                Text = "Freefall",
                Font = new Font("Segoe UI", 16f, FontStyle.Bold),
                ForeColor = TextPrimary,
                AutoSize = true,
                Location = new Point(16, 10)
            };

            var subtitle = new Label
            {
                Text = "Windows Preview  •  Dry-run mode (plans tasks without clicking or typing)",
                Font = new Font("Segoe UI", 8.5f, FontStyle.Regular),
                ForeColor = TextMuted,
                AutoSize = true,
                Location = new Point(18, 38)
            };

            statusDot = new Label
            {
                Text = "●",
                Font = new Font("Segoe UI", 11f, FontStyle.Bold),
                ForeColor = AccentAmber,
                AutoSize = true,
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
                Location = new Point(560, 14)
            };

            statusLabel = new Label
            {
                Text = "Starting...",
                Font = new Font("Segoe UI", 9f, FontStyle.Bold),
                ForeColor = TextPrimary,
                AutoSize = false,
                Size = new Size(120, 20),
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
                Location = new Point(580, 15)
            };

            providerBadge = new Label
            {
                Text = "",
                Font = new Font("Segoe UI", 8f, FontStyle.Regular),
                ForeColor = TextMuted,
                AutoSize = false,
                Size = new Size(210, 18),
                TextAlign = ContentAlignment.MiddleRight,
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
                Location = new Point(560, 38)
            };

            btnSettings = new Button
            {
                Text = "Settings / API Key",
                Size = new Size(128, 34),
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
                Location = new Point(760, 15),
                FlatStyle = FlatStyle.Flat,
                BackColor = BgInput,
                ForeColor = TextPrimary,
                Cursor = Cursors.Hand
            };
            btnSettings.FlatAppearance.BorderColor = Color.FromArgb(60, 68, 86);
            btnSettings.Click += (s, e) => OpenSettings();

            header.Controls.Add(title);
            header.Controls.Add(subtitle);
            header.Controls.Add(statusDot);
            header.Controls.Add(statusLabel);
            header.Controls.Add(providerBadge);
            header.Controls.Add(btnSettings);

            // Footer input panel
            footerPanel = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = 68,
                BackColor = BgPanel,
                Padding = new Padding(16, 14, 16, 14)
            };
            var footer = footerPanel;

            taskInput = new TextBox
            {
                Location = new Point(16, 18),
                Size = new Size(500, 30),
                BackColor = BgInput,
                ForeColor = TextPrimary,
                BorderStyle = BorderStyle.FixedSingle,
                Font = new Font("Segoe UI", 10.5f, FontStyle.Regular)
            };
            taskInput.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter && !e.Shift)
                {
                    e.SuppressKeyPress = true;
                    RunTask();
                }
            };

            btnRun = new Button
            {
                Text = "Run",
                Size = new Size(80, 32),
                Location = new Point(528, 17),
                FlatStyle = FlatStyle.Flat,
                BackColor = Accent,
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
                Cursor = Cursors.Hand,
                Enabled = false
            };
            btnRun.FlatAppearance.BorderSize = 0;
            btnRun.Click += (s, e) => RunTask();

            btnStop = new Button
            {
                Text = "Stop",
                Size = new Size(76, 32),
                Location = new Point(616, 17),
                FlatStyle = FlatStyle.Flat,
                BackColor = BgInput,
                ForeColor = TextPrimary,
                Cursor = Cursors.Hand,
                Enabled = false
            };
            btnStop.FlatAppearance.BorderColor = Color.FromArgb(60, 68, 86);
            btnStop.Click += (s, e) => StopTask();

            footer.Controls.Add(taskInput);
            footer.Controls.Add(btnRun);
            footer.Controls.Add(btnStop);

            // Output log
            var logWrap = new Panel
            {
                Dock = DockStyle.Fill,
                Padding = new Padding(16, 12, 16, 12),
                BackColor = BgDark
            };

            logBox = new RichTextBox
            {
                Dock = DockStyle.Fill,
                BackColor = Color.FromArgb(13, 15, 20),
                ForeColor = TextPrimary,
                BorderStyle = BorderStyle.None,
                ReadOnly = true,
                Font = new Font("Consolas", 9.5f, FontStyle.Regular),
                ScrollBars = RichTextBoxScrollBars.Vertical
            };
            logWrap.Controls.Add(logBox);

            Controls.Add(logWrap);
            Controls.Add(footer);
            Controls.Add(header);

            Resize += (s, e) => { LayoutHeader(headerPanel); LayoutFooter(footerPanel); };
            headerPanel.Resize += (s, e) => LayoutHeader(headerPanel);
            footerPanel.Resize += (s, e) => LayoutFooter(footerPanel);
            LayoutHeader(headerPanel);
            LayoutFooter(footerPanel);
        }

        private void LayoutHeader(Panel header)
        {
            if (header == null) return;
            int right = header.ClientSize.Width - 16;
            btnSettings.Left = Math.Max(260, right - btnSettings.Width);
            providerBadge.Left = btnSettings.Left - providerBadge.Width - 12;
            statusLabel.Left = btnSettings.Left - 126;
            statusDot.Left = statusLabel.Left - 18;
        }

        private void LayoutFooter(Panel footer)
        {
            if (footer == null) return;
            int right = footer.ClientSize.Width - 16;
            btnStop.Left = right - btnStop.Width;
            btnRun.Left = btnStop.Left - btnRun.Width - 8;
            taskInput.Left = 16;
            taskInput.Width = Math.Max(120, btnRun.Left - 24);
        }

        private void OnFormShown(object sender, EventArgs e)
        {
            UpdateProviderBadge();
            AppendLine("Welcome to Freefall for Windows.", Accent);
            AppendLine("Type a task below and press Enter (Esc twice stops an active task).", TextMuted);
            AppendLine("", TextMuted);

            if (!HasAnyApiKey())
            {
                AppendLine("No API key is configured yet. Click 'Settings / API Key' to add your Google Gemini, OpenRouter, OpenAI, or Anthropic key.", AccentAmber);
                AppendLine("", TextMuted);
            }

            StartBrainAsync();
        }

        private void UpdateProviderBadge()
        {
            string p = GetUserEnv("FREEFALL_PROVIDER");
            if (string.IsNullOrWhiteSpace(p)) p = "openrouter:anthropic/claude-haiku-5.5";
            providerBadge.Text = p;
        }

        private static string GetUserEnv(string name)
        {
            string v = Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.User);
            if (!string.IsNullOrEmpty(v)) return v;
            return Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.Process) ?? "";
        }

        private static bool HasAnyApiKey()
        {
            string[] keys = { "GEMINI_API_KEY", "GOOGLE_API_KEY", "OPENROUTER_API_KEY", "OPENAI_API_KEY", "ANTHROPIC_API_KEY" };
            foreach (string k in keys)
            {
                if (!string.IsNullOrWhiteSpace(GetUserEnv(k))) return true;
            }
            return false;
        }

        private void SetStatus(string text, Color dotColor, bool canRun)
        {
            if (isClosing || IsDisposed) return;
            if (InvokeRequired)
            {
                BeginInvoke(new Action(() => SetStatus(text, dotColor, canRun)));
                return;
            }
            statusLabel.Text = text;
            statusDot.ForeColor = dotColor;
            btnRun.Enabled = canRun && clientProcess == null;
            btnStop.Enabled = clientProcess != null;
        }

        private void AppendLine(string line, Color color)
        {
            if (isClosing || IsDisposed) return;
            if (InvokeRequired)
            {
                BeginInvoke(new Action(() => AppendLine(line, color)));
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
            using (var rng = new RNGCryptoServiceProvider())
            {
                rng.GetBytes(buf);
            }
            var sb = new StringBuilder(64);
            foreach (byte b in buf) sb.Append(b.ToString("x2"));
            return sb.ToString();
        }

        private void StartBrainAsync()
        {
            if (!File.Exists(brainPython) || !File.Exists(clientExe))
            {
                SetStatus("Files missing", AccentRed, false);
                AppendLine("Error: Freefall files are missing from: " + baseDir, AccentRed);
                AppendLine("Please reinstall Freefall using Freefall-Setup-x64.exe.", TextMuted);
                return;
            }

            SetStatus("Starting brain...", AccentAmber, false);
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

                    // Copy latest User environment variables so newly saved keys work without rebooting.
                    string[] syncVars = { "GEMINI_API_KEY", "GOOGLE_API_KEY", "OPENROUTER_API_KEY", "OPENAI_API_KEY", "ANTHROPIC_API_KEY", "DEEPSEEK_API_KEY", "FREEFALL_PROVIDER", "FREEFALL_DECIDER", "FREEFALL_STT" };
                    foreach (string v in syncVars)
                    {
                        string val = GetUserEnv(v);
                        if (!string.IsNullOrEmpty(val))
                            psi.EnvironmentVariables[v] = val;
                    }
                    psi.EnvironmentVariables["FREEFALL_OWNER_TOKEN"] = ownerToken;
                    psi.EnvironmentVariables["FREEFALL_OWNER_BRAIN"] = "ws://127.0.0.1:" + port + "/v1/session";

                    var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
                    proc.OutputDataReceived += (s, ev) =>
                    {
                        if (!string.IsNullOrEmpty(ev.Data))
                        {
                            Color c = ev.Data.StartsWith("note:") ? AccentAmber : TextMuted;
                            AppendLine("[brain] " + ev.Data, c);
                        }
                    };
                    proc.ErrorDataReceived += (s, ev) =>
                    {
                        if (!string.IsNullOrEmpty(ev.Data))
                            AppendLine("[brain] " + ev.Data, AccentRed);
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
                        SetStatus("Ready", AccentGreen, true);
                        AppendLine("", TextMuted);
                        AppendLine("Freefall brain is ready.", AccentGreen);
                        AppendLine("", TextMuted);
                    }
                    else
                    {
                        SetStatus("Brain failed", AccentRed, false);
                        AppendLine("Error: Brain did not start listening on port " + port + ".", AccentRed);
                    }
                }
                catch (Exception ex)
                {
                    SetStatus("Error", AccentRed, false);
                    AppendLine("Error starting brain: " + ex.Message, AccentRed);
                }
            });
        }

        private void RunTask()
        {
            string task = taskInput.Text.Trim();
            if (string.IsNullOrEmpty(task) || clientProcess != null) return;
            if (!btnRun.Enabled) return;

            if (!consentedScreenShare)
            {
                string prov = string.IsNullOrWhiteSpace(providerBadge.Text) ? "your configured AI provider" : providerBadge.Text;
                var answer = MessageBox.Show(
                    this,
                    "Freefall will capture a screenshot of your screen and send it (along with your task text) to:\n\n" +
                    prov + "\n\nDo you allow Freefall to share your screen for tasks in this session?",
                    "Allow screen sharing?",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question
                );
                if (answer != DialogResult.Yes)
                {
                    AppendLine("Task cancelled (screen sharing not allowed).", AccentAmber);
                    return;
                }
                consentedScreenShare = true;
            }

            taskInput.Clear();
            AppendLine("> " + task, Accent);
            SetStatus("Running task...", AccentAmber, false);

            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    string safeTask = task.Replace("\"", "'");
                    var psi = new ProcessStartInfo
                    {
                        FileName = clientExe,
                        Arguments = "--yes --brain ws://127.0.0.1:" + port + "/v1/session --text \"" + safeTask + "\"",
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
                    BeginInvoke(new Action(() => { btnStop.Enabled = true; btnRun.Enabled = false; }));

                    proc.OutputDataReceived += (s, ev) =>
                    {
                        if (!string.IsNullOrEmpty(ev.Data))
                            AppendLine(ev.Data, TextPrimary);
                    };
                    proc.ErrorDataReceived += (s, ev) =>
                    {
                        if (!string.IsNullOrEmpty(ev.Data))
                            AppendLine(ev.Data, AccentRed);
                    };

                    proc.Start();
                    proc.BeginOutputReadLine();
                    proc.BeginErrorReadLine();
                    proc.WaitForExit();
                    AppendLine("", TextMuted);
                }
                catch (Exception ex)
                {
                    AppendLine("Error running task: " + ex.Message, AccentRed);
                }
                finally
                {
                    clientProcess = null;
                    SetStatus("Ready", AccentGreen, true);
                }
            });
        }

        private void StopTask()
        {
            try
            {
                if (clientProcess != null && !clientProcess.HasExited)
                {
                    clientProcess.Kill();
                    AppendLine("Task stopped.", AccentAmber);
                }
            }
            catch { }
        }

        private void OpenSettings()
        {
            using (var dlg = new SettingsDialog())
            {
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    UpdateProviderBadge();
                    AppendLine("Settings saved. Restarting brain with " + providerBadge.Text + "...", Accent);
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
            StopTask();
            StopBrain();
        }
    }

    public class SettingsDialog : Form
    {
        private readonly ComboBox cmbProvider;
        private readonly TextBox txtModel;
        private readonly TextBox txtApiKey;
        private readonly Label lblKeyHint;

        private readonly List<ProviderPreset> presets = new List<ProviderPreset>
        {
            new ProviderPreset { DisplayName = "Google Gemini", EnvKey = "GEMINI_API_KEY", DefaultModel = "gemini:gemini-3.1-flash-lite" },
            new ProviderPreset { DisplayName = "OpenRouter", EnvKey = "OPENROUTER_API_KEY", DefaultModel = "openrouter:anthropic/claude-haiku-5.5" },
            new ProviderPreset { DisplayName = "OpenAI", EnvKey = "OPENAI_API_KEY", DefaultModel = "openai:gpt-5.4-mini" },
            new ProviderPreset { DisplayName = "Anthropic", EnvKey = "ANTHROPIC_API_KEY", DefaultModel = "anthropic:claude-sonnet-4-5" }
        };

        public SettingsDialog()
        {
            Text = "Freefall Settings — API Key & Model";
            Size = new Size(490, 310);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Color.FromArgb(24, 27, 35);
            ForeColor = Color.FromArgb(241, 245, 249);
            Font = new Font("Segoe UI", 9.5f, FontStyle.Regular);

            var lblP = new Label { Text = "AI Provider", Location = new Point(20, 18), AutoSize = true };
            cmbProvider = new ComboBox
            {
                Location = new Point(20, 40),
                Size = new Size(430, 28),
                DropDownStyle = ComboBoxStyle.DropDownList,
                BackColor = Color.FromArgb(34, 38, 50),
                ForeColor = Color.White
            };
            foreach (var p in presets) cmbProvider.Items.Add(p);

            var lblM = new Label { Text = "Model ID", Location = new Point(20, 78), AutoSize = true };
            txtModel = new TextBox
            {
                Location = new Point(20, 100),
                Size = new Size(430, 26),
                BackColor = Color.FromArgb(34, 38, 50),
                ForeColor = Color.White,
                BorderStyle = BorderStyle.FixedSingle
            };

            lblKeyHint = new Label { Text = "API Key", Location = new Point(20, 138), AutoSize = true };
            txtApiKey = new TextBox
            {
                Location = new Point(20, 160),
                Size = new Size(430, 26),
                BackColor = Color.FromArgb(34, 38, 50),
                ForeColor = Color.White,
                BorderStyle = BorderStyle.FixedSingle,
                UseSystemPasswordChar = true
            };

            var chkShow = new CheckBox
            {
                Text = "Show key",
                Location = new Point(20, 192),
                AutoSize = true,
                ForeColor = Color.FromArgb(148, 163, 184)
            };
            chkShow.CheckedChanged += (s, e) => txtApiKey.UseSystemPasswordChar = !chkShow.Checked;

            var btnSave = new Button
            {
                Text = "Save & Restart Brain",
                Location = new Point(236, 226),
                Size = new Size(140, 32),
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
                Location = new Point(384, 226),
                Size = new Size(66, 32),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(34, 38, 50),
                ForeColor = Color.White,
                DialogResult = DialogResult.Cancel,
                Cursor = Cursors.Hand
            };
            btnCancel.FlatAppearance.BorderColor = Color.FromArgb(60, 68, 86);

            Controls.AddRange(new Control[] { lblP, cmbProvider, lblM, txtModel, lblKeyHint, txtApiKey, chkShow, btnSave, btnCancel });

            string currentProvider = Environment.GetEnvironmentVariable("FREEFALL_PROVIDER", EnvironmentVariableTarget.User) ?? "";
            int idx = 0;
            for (int i = 0; i < presets.Count; i++)
            {
                string prefix = presets[i].DefaultModel.Split(':')[0] + ":";
                if (currentProvider.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    idx = i;
                    break;
                }
            }
            cmbProvider.SelectedIndexChanged += (s, e) => LoadPreset(false);
            cmbProvider.SelectedIndex = idx;
            LoadPreset(true);
            if (!string.IsNullOrWhiteSpace(currentProvider))
                txtModel.Text = currentProvider;
        }

        private void LoadPreset(bool initial)
        {
            var preset = cmbProvider.SelectedItem as ProviderPreset;
            if (preset == null) return;
            lblKeyHint.Text = "API Key (" + preset.EnvKey + ")";
            if (!initial)
                txtModel.Text = preset.DefaultModel;
            string existing = Environment.GetEnvironmentVariable(preset.EnvKey, EnvironmentVariableTarget.User) ?? "";
            txtApiKey.Text = existing;
        }

        private void OnSave(object sender, EventArgs e)
        {
            var preset = cmbProvider.SelectedItem as ProviderPreset;
            if (preset == null) return;

            string model = txtModel.Text.Trim();
            string key = txtApiKey.Text.Trim();
            if (string.IsNullOrEmpty(model))
            {
                MessageBox.Show(this, "Please enter a model ID.", "Freefall", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (string.IsNullOrEmpty(key))
            {
                MessageBox.Show(this, "Please enter your " + preset.EnvKey + ".", "Freefall", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            Environment.SetEnvironmentVariable("FREEFALL_PROVIDER", model, EnvironmentVariableTarget.User);
            Environment.SetEnvironmentVariable(preset.EnvKey, key, EnvironmentVariableTarget.User);
            DialogResult = DialogResult.OK;
            Close();
        }
    }
}
