using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace SoundpadApp
{
    public class MainForm : Form
    {
        private readonly string _baseDir;
        private readonly string _configPath;
        private readonly string _soundsDir;

        private SoundpadConfig _config;
        private readonly AudioEngine _audioEngine = new AudioEngine();
        private readonly SharedMemoryRingBuffer _sharedMicRing = new SharedMemoryRingBuffer();
        private readonly LiveAudioBridge _liveBridge = new LiveAudioBridge();
        private readonly MicRecorder _micRecorder = new MicRecorder();
        private readonly HotkeyManager _hotkeyManager = new HotkeyManager();

        // UI Controls
        private RoundedButton _btnAddFiles;
        private RoundedButton _btnAddFolder;
        private RoundedButton _btnRecord;
        private RoundedButton _btnStopAll;
        private ComboBox _cmbPlaybackMode;
        private CheckBox _chkBlockVoice;
        private CheckBox _chkOverlap;
        private TextBox _txtSearch;
        private ModernSlider _trkMasterVol;
        private Label _lblMasterVol;

        private ComboBox _cmbMonitor;
        private ComboBox _cmbSecondary;
        private ComboBox _cmbMic;
        private RoundedButton _btnRefreshDevices;
        private RoundedButton _btnAutoSetupMic;
        private RoundedButton _btnDiscordHelp;

        private RoundedButton _btnLiveToggle;
        private LiveMeterBar _liveMeter;
        private ModernSlider _trkLiveVol;
        private Label _lblLiveVol;
        private CheckBox _chkMixMic;
        private Label _lblLiveHint;

        private DoubleBufferedListBox _listFolders;
        private DoubleBufferedListBox _listSounds;
        private DoubleBufferedPanel _tableHeader;
        private DoubleBufferedPanel _selectedBar;
        private Label _lblSelectedInfo;
        private RoundedButton _btnPlaySelected;
        private RoundedButton _btnGoToFolder;
        private RoundedButton _btnSetNickname;
        private RoundedButton _btnMoveFolder;
        private Label _lblStatus;
        private Label _lblNowPlaying;
        private System.Windows.Forms.Timer _recTimer;
        private DateTime _recStartTime;

        private bool _suppressDeviceEvents = false;
        private bool _liveBridgeDesired = false;
        private int _hoverIndex = -1;
        private int _hoverFolderIndex = -1;
        private string _selectedFolder = "All Sounds";
        private string _currentlyPlayingName = null;

        private readonly Font _fontRowTitle = new Font("Segoe UI Semibold", 10f);
        private readonly Font _fontRowSub = new Font("Segoe UI", 9f);
        private readonly Font _fontBadge = new Font("Segoe UI Semibold", 8.25f);
        private readonly Font _fontHeader = new Font("Segoe UI Semibold", 8.25f);

        public MainForm()
        {
            _baseDir = AppDomain.CurrentDomain.BaseDirectory;
            _soundsDir = Path.Combine(_baseDir, "sounds");
            _configPath = ResolveWritableConfigPath(_baseDir);

            InitializeWindow();
            BuildLayout();
            LoadState();
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x02000000; // WS_EX_COMPOSITED
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ApplyDarkTitleBar();
        }

        private void ApplyDarkTitleBar()
        {
            try
            {
                int useDark = 1;
                if (DwmSetWindowAttribute(Handle, 20, ref useDark, sizeof(int)) != 0)
                    DwmSetWindowAttribute(Handle, 19, ref useDark, sizeof(int));

                // Windows 11+: explicitly set black caption & white title text (COLORREF = 0x00BBGGRR)
                int captionColor = 0x00141414;
                int textColor = 0x00FFFFFF;
                DwmSetWindowAttribute(Handle, 35, ref captionColor, sizeof(int));
                DwmSetWindowAttribute(Handle, 36, ref textColor, sizeof(int));
            }
            catch { }
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        private static string ResolveWritableConfigPath(string baseDir)
        {
            string localCfg = Path.Combine(baseDir, "soundpad_config.xml");
            try
            {
                string testFile = Path.Combine(baseDir, ".write_test_" + Guid.NewGuid().ToString("N"));
                File.WriteAllText(testFile, "");
                File.Delete(testFile);
                return localCfg;
            }
            catch
            {
                string appData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Soundpad");
                if (!Directory.Exists(appData)) Directory.CreateDirectory(appData);
                string appCfg = Path.Combine(appData, "soundpad_config.xml");
                if (!File.Exists(appCfg) && File.Exists(localCfg))
                {
                    try { File.Copy(localCfg, appCfg, false); } catch { }
                }
                return appCfg;
            }
        }

        private void InitializeWindow()
        {
            Text = "Soundpad — Voice Chat Soundboard";
            Size = new Size(1080, 700);
            MinimumSize = new Size(960, 580);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Theme.BgWindow;
            ForeColor = Theme.TextPrimary;
            Font = new Font("Segoe UI", 9.5f);
            AllowDrop = true;
            KeyPreview = true;
            DoubleBuffered = true;
            Icon = CreateAppIcon();

            DragEnter += MainForm_DragEnter;
            DragDrop += MainForm_DragDrop;
            FormClosing += MainForm_FormClosing;
        }

        internal static Icon CreateAppIcon()
        {
            using (Bitmap bmp = new Bitmap(32, 32))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Rectangle r = new Rectangle(1, 1, 30, 30);
                using (GraphicsPath p = Theme.CreateRoundedRect(r, 8))
                using (SolidBrush b = new SolidBrush(Theme.AccentBlue))
                    g.FillPath(b, p);

                Point[] tri = new Point[] { new Point(12, 9), new Point(12, 23), new Point(23, 16) };
                using (SolidBrush wb = new SolidBrush(Color.White))
                    g.FillPolygon(wb, tri);

                return Icon.FromHandle(bmp.GetHicon());
            }
        }

        private void BuildLayout()
        {
            // 1. Top Header Bar
            DoubleBufferedPanel headerBar = new DoubleBufferedPanel
            {
                Dock = DockStyle.Top,
                Height = 64,
                BackColor = Theme.BgCard,
                Padding = new Padding(16, 12, 16, 12)
            };
            headerBar.Paint += delegate(object s, PaintEventArgs e)
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                // App Logo Icon
                Rectangle logoRect = new Rectangle(16, 13, 38, 38);
                using (GraphicsPath lp = Theme.CreateRoundedRect(logoRect, 10))
                using (LinearGradientBrush lg = new LinearGradientBrush(logoRect, Theme.AccentBlue, Color.FromArgb(139, 92, 246), 45f))
                {
                    e.Graphics.FillPath(lg, lp);
                }
                Point[] tri = new Point[] { new Point(30, 23), new Point(30, 41), new Point(44, 32) };
                using (SolidBrush wb = new SolidBrush(Color.White))
                    e.Graphics.FillPolygon(wb, tri);

                // Bottom divider
                using (Pen p = new Pen(Theme.BorderSubtle, 1f))
                    e.Graphics.DrawLine(p, 0, headerBar.Height - 1, headerBar.Width, headerBar.Height - 1);
            };

            Label lblTitle = new Label
            {
                Text = "Soundpad",
                Font = new Font("Segoe UI Bold", 13.5f, FontStyle.Bold),
                ForeColor = Theme.TextPrimary,
                AutoSize = true,
                Location = new Point(64, 12)
            };

            Label lblSub = new Label
            {
                Text = "Voice Chat Soundboard  •  v" + AutoUpdater.CurrentVersion,
                Font = new Font("Segoe UI", 8.5f),
                ForeColor = Theme.TextSecondary,
                AutoSize = true,
                Location = new Point(65, 36)
            };

            // Search Pill Container
            DoubleBufferedPanel searchBox = new DoubleBufferedPanel
            {
                Location = new Point(240, 15),
                Size = new Size(210, 34),
                BackColor = Theme.BgElevated
            };
            searchBox.Paint += delegate(object s, PaintEventArgs e)
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (Pen p = new Pen(Theme.BorderSubtle, 1f))
                    e.Graphics.DrawRectangle(p, 0, 0, searchBox.Width - 1, searchBox.Height - 1);
            };
            Label lblSearchIcon = new Label
            {
                Text = "Search:",
                Font = new Font("Segoe UI Semibold", 8.5f),
                ForeColor = Theme.TextMuted,
                AutoSize = true,
                Location = new Point(10, 9)
            };
            _txtSearch = new TextBox
            {
                Location = new Point(62, 8),
                Width = 138,
                BackColor = Theme.BgElevated,
                ForeColor = Theme.TextPrimary,
                BorderStyle = BorderStyle.None,
                Font = new Font("Segoe UI", 9.5f)
            };
            _txtSearch.TextChanged += delegate { RefreshSoundList(); };
            searchBox.Controls.Add(lblSearchIcon);
            searchBox.Controls.Add(_txtSearch);

            // Overlap Toggle
            _chkOverlap = new CheckBox
            {
                Text = "Overlap Sounds",
                AutoSize = true,
                ForeColor = Theme.TextSecondary,
                Font = new Font("Segoe UI Semibold", 9f),
                Location = new Point(468, 22),
                Cursor = Cursors.Hand
            };
            _chkOverlap.CheckedChanged += delegate
            {
                _audioEngine.AllowOverlap = _chkOverlap.Checked;
                _config.AllowOverlap = _chkOverlap.Checked;
                SaveConfig();
            };

            // Master Volume
            _lblMasterVol = new Label
            {
                Text = "Master: 100%",
                AutoSize = true,
                ForeColor = Theme.TextSecondary,
                Font = new Font("Segoe UI Semibold", 9f),
                Location = new Point(602, 22)
            };

            _trkMasterVol = new ModernSlider
            {
                Location = new Point(698, 19),
                Size = new Size(140, 26),
                Minimum = 0,
                Maximum = 200,
                Value = 100
            };
            _trkMasterVol.ValueChanged += delegate
            {
                _lblMasterVol.Text = string.Format("Master: {0}%", _trkMasterVol.Value);
                _audioEngine.MasterVolume = _trkMasterVol.Value / 100.0f;
                _config.MasterVolumePercent = _trkMasterVol.Value;
                SaveConfig();
            };

            _btnDiscordHelp = new RoundedButton
            {
                Text = "? Guideline",
                BaseColor = Theme.AccentBlue,
                HoverColor = Theme.AccentBlueHover,
                Size = new Size(102, 34),
                Location = new Point(headerBar.ClientSize.Width - 118, 15),
                Anchor = AnchorStyles.Top | AnchorStyles.Right
            };
            _btnDiscordHelp.Click += delegate { ShowDiscordHelp(); };
            headerBar.Resize += delegate
            {
                _btnDiscordHelp.Location = new Point(headerBar.ClientSize.Width - _btnDiscordHelp.Width - 16, 15);
            };

            headerBar.Controls.AddRange(new Control[]
            {
                lblTitle, lblSub, searchBox, _chkOverlap, _lblMasterVol, _trkMasterVol, _btnDiscordHelp
            });

            // 2. Action & Routing Toolbar
            DoubleBufferedPanel actionBar = new DoubleBufferedPanel
            {
                Dock = DockStyle.Top,
                Height = 96,
                BackColor = Theme.BgWindow,
                Padding = new Padding(16, 10, 16, 6)
            };

            DoubleBufferedPanel actionCard = new DoubleBufferedPanel
            {
                Dock = DockStyle.Fill,
                BackColor = Theme.BgCard
            };
            actionCard.Paint += delegate(object s, PaintEventArgs e)
            {
                using (Pen p = new Pen(Theme.BorderSubtle, 1f))
                    e.Graphics.DrawRectangle(p, 0, 0, actionCard.Width - 1, actionCard.Height - 1);
            };

            // Row 1: Action Buttons
            _btnAddFiles = new RoundedButton
            {
                Text = "+ Add Sounds",
                BaseColor = Theme.AccentBlue,
                HoverColor = Theme.AccentBlueHover,
                Size = new Size(122, 32),
                Location = new Point(12, 10)
            };
            _btnAddFiles.Click += delegate { AddSoundFilesDialog(); };

            _btnAddFolder = new RoundedButton
            {
                Text = "+ Folder",
                BaseColor = Theme.BgElevated,
                HoverColor = Theme.BgHover,
                Size = new Size(92, 32),
                Location = new Point(142, 10)
            };
            _btnAddFolder.Click += delegate { AddFolderDialog(); };

            _btnRecord = new RoundedButton
            {
                Text = "Record Mic",
                BaseColor = Theme.BgElevated,
                HoverColor = Theme.BgHover,
                Size = new Size(116, 32),
                Location = new Point(242, 10)
            };
            _btnRecord.Click += delegate { ToggleRecording(); };

            _btnStopAll = new RoundedButton
            {
                Text = "Stop All (Esc)",
                BaseColor = Theme.AccentRed,
                HoverColor = Theme.AccentRedHover,
                Size = new Size(122, 32),
                Location = new Point(366, 10)
            };
            _btnStopAll.Click += delegate { _audioEngine.StopAll(); };

            _cmbPlaybackMode = CreateComboBox(498, 14, 134);
            _cmbPlaybackMode.Items.AddRange(new object[] { "Both (HP + Mic)", "Headphones Only", "Microphone Only" });
            _cmbPlaybackMode.SelectedIndex = 0;
            _cmbPlaybackMode.SelectedIndexChanged += delegate
            {
                if (_suppressDeviceEvents) return;
                ApplyPlaybackModeFromUi();
                SaveConfig();
            };

            _chkBlockVoice = new CheckBox
            {
                Text = "Block Voice",
                AutoSize = true,
                ForeColor = Theme.TextSecondary,
                Font = new Font("Segoe UI Semibold", 8.75f),
                Location = new Point(642, 17),
                Cursor = Cursors.Hand
            };
            _chkBlockVoice.CheckedChanged += delegate
            {
                if (_suppressDeviceEvents) return;
                ApplyBlockVoice(_chkBlockVoice.Checked);
                if (_config != null)
                {
                    _config.BlockVoice = _chkBlockVoice.Checked;
                    SaveConfig();
                }
            };

            Label lblTip = new Label
            {
                Text = "Tip: Drag & drop audio • Right-click for Hotkey",
                UseMnemonic = false,
                ForeColor = Theme.TextMuted,
                Font = new Font("Segoe UI", 8.25f),
                AutoSize = false,
                AutoEllipsis = true,
                Location = new Point(744, 17),
                Size = new Size(266, 20),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };

            // Row 2: Device Routing
            Label lblMon = new Label { Text = "SPEAKERS:", Font = _fontHeader, ForeColor = Theme.TextMuted, AutoSize = true, Location = new Point(12, 52) };
            _cmbMonitor = CreateComboBox(82, 47, 220);
            _cmbMonitor.SelectedIndexChanged += DeviceSelectionChanged;

            Label lblSec = new Label { Text = "VIRTUAL MIC:", Font = _fontHeader, ForeColor = Theme.TextMuted, AutoSize = true, Location = new Point(314, 52) };
            _cmbSecondary = CreateComboBox(400, 47, 220);
            _cmbSecondary.SelectedIndexChanged += DeviceSelectionChanged;

            Label lblMic = new Label { Text = "MIC INPUT:", Font = _fontHeader, ForeColor = Theme.TextMuted, AutoSize = true, Location = new Point(632, 52) };
            _cmbMic = CreateComboBox(702, 47, 175);
            _cmbMic.SelectedIndexChanged += DeviceSelectionChanged;

            _btnRefreshDevices = new RoundedButton
            {
                Text = "Refresh",
                BaseColor = Theme.BgElevated,
                HoverColor = Theme.BgHover,
                Size = new Size(76, 26),
                Location = new Point(884, 46),
                Font = new Font("Segoe UI Semibold", 8.5f)
            };
            _btnRefreshDevices.Click += delegate { PopulateAudioDevices(); SyncBridgeState(); };

            _btnAutoSetupMic = new RoundedButton
            {
                Text = "Auto Setup",
                BaseColor = Theme.AccentBlue,
                HoverColor = Theme.AccentBlueHover,
                Size = new Size(82, 26),
                Location = new Point(964, 46),
                Font = new Font("Segoe UI Semibold", 8.25f),
                Visible = false
            };
            _btnAutoSetupMic.Click += delegate { RunAutoSetupVirtualMic(); };

            actionCard.Controls.AddRange(new Control[]
            {
                _btnAddFiles, _btnAddFolder, _btnRecord, _btnStopAll, _cmbPlaybackMode, _chkBlockVoice, lblTip,
                lblMon, _cmbMonitor, lblSec, _cmbSecondary, lblMic, _cmbMic, _btnRefreshDevices, _btnAutoSetupMic
            });
            actionBar.Controls.Add(actionCard);

            // 2b. Live Online Audio Card (YouTube / TikTok / Browser -> Virtual Mic)
            DoubleBufferedPanel liveBar = new DoubleBufferedPanel
            {
                Dock = DockStyle.Top,
                Height = 72,
                BackColor = Theme.BgWindow,
                Padding = new Padding(16, 4, 16, 6)
            };

            DoubleBufferedPanel liveCard = new DoubleBufferedPanel
            {
                Dock = DockStyle.Fill,
                BackColor = Theme.BgCard
            };
            liveCard.Paint += delegate(object s, PaintEventArgs e)
            {
                using (Pen p = new Pen(Theme.BorderSubtle, 1f))
                    e.Graphics.DrawRectangle(p, 0, 0, liveCard.Width - 1, liveCard.Height - 1);
            };

            Label lblLiveTitle = new Label
            {
                Text = "LIVE ONLINE AUDIO (YouTube / TikTok / Browser)",
                Font = _fontHeader,
                ForeColor = Theme.AccentBlue,
                AutoSize = true,
                Location = new Point(12, 8)
            };

            _btnLiveToggle = new RoundedButton
            {
                Text = "● Go Live: OFF",
                BaseColor = Theme.BgElevated,
                HoverColor = Theme.BgHover,
                Size = new Size(138, 28),
                Location = new Point(12, 27),
                Font = new Font("Segoe UI Semibold", 8.75f)
            };
            _btnLiveToggle.Click += delegate { ToggleLiveBridge(); };

            Label lblMeter = new Label
            {
                Text = "LEVEL:",
                Font = _fontHeader,
                ForeColor = Theme.TextMuted,
                AutoSize = true,
                Location = new Point(162, 33)
            };

            _liveMeter = new LiveMeterBar
            {
                Location = new Point(210, 33),
                Size = new Size(140, 14)
            };

            _lblLiveVol = new Label
            {
                Text = "Live Vol: 100%",
                Font = new Font("Segoe UI Semibold", 8.5f),
                ForeColor = Theme.TextSecondary,
                AutoSize = true,
                Location = new Point(362, 32)
            };

            _trkLiveVol = new ModernSlider
            {
                Location = new Point(454, 28),
                Size = new Size(110, 24),
                Minimum = 0,
                Maximum = 200,
                Value = 100
            };
            _trkLiveVol.ValueChanged += delegate
            {
                _lblLiveVol.Text = string.Format("Live Vol: {0}%", _trkLiveVol.Value);
                _liveBridge.LiveVolume = _trkLiveVol.Value / 100.0f;
                if (!_suppressDeviceEvents && _config != null)
                {
                    _config.LiveVolumePercent = _trkLiveVol.Value;
                    SaveConfig();
                }
            };

            _chkMixMic = new CheckBox
            {
                Text = "Mic ON (Discord)",
                AutoSize = true,
                Checked = true,
                ForeColor = Theme.TextSecondary,
                Font = new Font("Segoe UI Semibold", 8.75f),
                Location = new Point(576, 31),
                Cursor = Cursors.Hand
            };
            _chkMixMic.CheckedChanged += delegate
            {
                if (_suppressDeviceEvents) return;
                if (_config != null)
                {
                    _config.MicPassthrough = _chkMixMic.Checked;
                    SaveConfig();
                }
                SyncBridgeState();
            };

            _lblLiveHint = new Label
            {
                Text = "Play YouTube/TikTok — friends hear it live!",
                Font = new Font("Segoe UI", 8.5f),
                ForeColor = Theme.TextMuted,
                AutoSize = false,
                AutoEllipsis = true,
                Location = new Point(706, 32),
                Size = new Size(302, 18),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };

            liveCard.Controls.AddRange(new Control[]
            {
                lblLiveTitle, _btnLiveToggle, lblMeter, _liveMeter,
                _lblLiveVol, _trkLiveVol, _chkMixMic, _lblLiveHint
            });
            liveBar.Controls.Add(liveCard);

            // 3. Bottom Status Bar
            DoubleBufferedPanel statusBar = new DoubleBufferedPanel
            {
                Dock = DockStyle.Bottom,
                Height = 36,
                BackColor = Theme.BgCard,
                Padding = new Padding(16, 0, 16, 0)
            };
            statusBar.Paint += delegate(object s, PaintEventArgs e)
            {
                using (Pen p = new Pen(Theme.BorderSubtle, 1f))
                    e.Graphics.DrawLine(p, 0, 0, statusBar.Width, 0);
            };

            _lblStatus = new Label
            {
                Text = "Ready",
                AutoSize = true,
                ForeColor = Theme.TextSecondary,
                Font = new Font("Segoe UI", 8.75f),
                Location = new Point(16, 10)
            };

            _lblNowPlaying = new Label
            {
                Text = "",
                AutoSize = true,
                ForeColor = Theme.AccentGreen,
                Font = new Font("Segoe UI Semibold", 9f),
                Location = new Point(620, 9),
                Anchor = AnchorStyles.Top | AnchorStyles.Right
            };

            statusBar.Controls.Add(_lblStatus);
            statusBar.Controls.Add(_lblNowPlaying);

            // 4. Sound Library Container (Left Folder Sidebar + Right Sound Table)
            DoubleBufferedPanel libraryContainer = new DoubleBufferedPanel
            {
                Dock = DockStyle.Fill,
                BackColor = Theme.BgWindow,
                Padding = new Padding(16, 6, 16, 10)
            };

            // 4a. Left Folder Sidebar Card
            DoubleBufferedPanel folderCard = new DoubleBufferedPanel
            {
                Dock = DockStyle.Left,
                Width = 200,
                BackColor = Theme.BgCard
            };
            folderCard.Paint += delegate(object s, PaintEventArgs e)
            {
                using (Pen p = new Pen(Theme.BorderSubtle, 1f))
                    e.Graphics.DrawRectangle(p, 0, 0, folderCard.Width - 1, folderCard.Height - 1);
            };

            DoubleBufferedPanel folderHeader = new DoubleBufferedPanel
            {
                Dock = DockStyle.Top,
                Height = 36,
                BackColor = Theme.BgElevated
            };
            folderHeader.Paint += delegate(object s, PaintEventArgs e)
            {
                using (Pen p = new Pen(Theme.BorderSubtle, 1f))
                    e.Graphics.DrawLine(p, 0, folderHeader.Height - 1, folderHeader.Width, folderHeader.Height - 1);
            };

            Label lblFoldersTitle = new Label
            {
                Text = "FOLDERS",
                Font = _fontHeader,
                ForeColor = Theme.TextMuted,
                AutoSize = true,
                Location = new Point(12, 10)
            };

            RoundedButton btnNewFolder = new RoundedButton
            {
                Text = "+ New",
                BaseColor = Theme.AccentBlue,
                HoverColor = Theme.AccentBlueHover,
                Size = new Size(58, 24),
                Location = new Point(132, 6),
                Font = new Font("Segoe UI Semibold", 8f)
            };
            btnNewFolder.Click += delegate { CreateFolderDialog(); };

            folderHeader.Controls.Add(lblFoldersTitle);
            folderHeader.Controls.Add(btnNewFolder);

            _listFolders = new DoubleBufferedListBox
            {
                Dock = DockStyle.Fill,
                DrawMode = DrawMode.OwnerDrawFixed,
                ItemHeight = 36,
                BackColor = Theme.BgCard,
                ForeColor = Theme.TextPrimary,
                BorderStyle = BorderStyle.None,
                IntegralHeight = false
            };
            _listFolders.DrawItem += ListFolders_DrawItem;
            _listFolders.SelectedIndexChanged += ListFolders_SelectedIndexChanged;
            _listFolders.MouseMove += ListFolders_MouseMove;
            _listFolders.MouseLeave += delegate
            {
                if (_hoverFolderIndex != -1)
                {
                    int old = _hoverFolderIndex;
                    _hoverFolderIndex = -1;
                    InvalidateFolderRow(old);
                }
            };
            _listFolders.MouseDown += delegate(object s, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Right)
                {
                    int idx = _listFolders.IndexFromPoint(e.Location);
                    if (idx >= 0) _listFolders.SelectedIndex = idx;
                }
            };
            _listFolders.ContextMenuStrip = BuildFolderContextMenu();

            folderCard.Controls.Add(_listFolders);
            folderCard.Controls.Add(folderHeader);

            DoubleBufferedPanel sidebarSpacer = new DoubleBufferedPanel
            {
                Dock = DockStyle.Left,
                Width = 10,
                BackColor = Theme.BgWindow
            };

            // 4b. Right Sound Table Card
            DoubleBufferedPanel libraryCard = new DoubleBufferedPanel
            {
                Dock = DockStyle.Fill,
                BackColor = Theme.BgCard
            };
            libraryCard.Paint += delegate(object s, PaintEventArgs e)
            {
                using (Pen p = new Pen(Theme.BorderSubtle, 1f))
                    e.Graphics.DrawRectangle(p, 0, 0, libraryCard.Width - 1, libraryCard.Height - 1);
            };

            _tableHeader = new DoubleBufferedPanel
            {
                Dock = DockStyle.Top,
                Height = 36,
                BackColor = Theme.BgElevated
            };
            _tableHeader.Paint += TableHeader_Paint;

            // Selected Voice Details Bar (shows Folder & Nickname actions when a voice is clicked)
            _selectedBar = new DoubleBufferedPanel
            {
                Dock = DockStyle.Bottom,
                Height = 40,
                BackColor = Theme.BgElevated
            };
            _selectedBar.Paint += delegate(object s, PaintEventArgs e)
            {
                using (Pen p = new Pen(Theme.BorderSubtle, 1f))
                    e.Graphics.DrawLine(p, 0, 0, _selectedBar.Width, 0);
            };

            _lblSelectedInfo = new Label
            {
                Text = "Click any voice to view its folder and options",
                Font = new Font("Segoe UI Semibold", 8.75f),
                ForeColor = Theme.TextSecondary,
                AutoSize = true,
                Location = new Point(12, 11)
            };

            _btnPlaySelected = new RoundedButton
            {
                Text = "▶ Play",
                BaseColor = Theme.AccentGreen,
                HoverColor = Color.FromArgb(21, 128, 61),
                Size = new Size(76, 26),
                Location = new Point(363, 7),
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
                Font = new Font("Segoe UI Semibold", 8.25f),
                Visible = false
            };
            _btnPlaySelected.Click += delegate { PlaySelectedSound(); };

            _btnGoToFolder = new RoundedButton
            {
                Text = "Go to Folder",
                BaseColor = Theme.AccentBlue,
                HoverColor = Theme.AccentBlueHover,
                Size = new Size(96, 26),
                Location = new Point(445, 7),
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
                Font = new Font("Segoe UI Semibold", 8.25f),
                Visible = false
            };
            _btnGoToFolder.Click += delegate { GoToSelectedVoiceFolder(); };

            _btnSetNickname = new RoundedButton
            {
                Text = "Set Nickname",
                BaseColor = Theme.BgCard,
                HoverColor = Theme.BgHover,
                Size = new Size(96, 26),
                Location = new Point(547, 7),
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
                Font = new Font("Segoe UI Semibold", 8.25f),
                Visible = false
            };
            _btnSetNickname.Click += delegate { RenameSelected(); };

            _btnMoveFolder = new RoundedButton
            {
                Text = "Move Folder",
                BaseColor = Theme.BgCard,
                HoverColor = Theme.BgHover,
                Size = new Size(92, 26),
                Location = new Point(649, 7),
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
                Font = new Font("Segoe UI Semibold", 8.25f),
                Visible = false
            };
            _btnMoveFolder.Click += delegate { MoveSelectedToFolderDialog(); };

            _selectedBar.Controls.AddRange(new Control[]
            {
                _lblSelectedInfo, _btnPlaySelected, _btnGoToFolder, _btnSetNickname, _btnMoveFolder
            });
            _selectedBar.Resize += delegate
            {
                int right = _selectedBar.ClientSize.Width - 10;
                _btnMoveFolder.Location = new Point(right - _btnMoveFolder.Width, 7);
                right -= _btnMoveFolder.Width + 6;
                _btnSetNickname.Location = new Point(right - _btnSetNickname.Width, 7);
                right -= _btnSetNickname.Width + 6;
                _btnGoToFolder.Location = new Point(right - _btnGoToFolder.Width, 7);
                right -= _btnGoToFolder.Width + 6;
                _btnPlaySelected.Location = new Point(right - _btnPlaySelected.Width, 7);
            };

            _listSounds = new DoubleBufferedListBox
            {
                Dock = DockStyle.Fill,
                DrawMode = DrawMode.OwnerDrawFixed,
                ItemHeight = 44,
                BackColor = Theme.BgCard,
                ForeColor = Theme.TextPrimary,
                BorderStyle = BorderStyle.None,
                IntegralHeight = false,
                SelectionMode = SelectionMode.One
            };
            _listSounds.DrawItem += ListSounds_DrawItem;
            _listSounds.SelectedIndexChanged += delegate { UpdateSelectedVoiceBar(); };
            _listSounds.KeyDown += ListSounds_KeyDown;
            _listSounds.MouseMove += ListSounds_MouseMove;
            _listSounds.MouseLeave += delegate
            {
                if (_hoverIndex != -1)
                {
                    int old = _hoverIndex;
                    _hoverIndex = -1;
                    InvalidateRow(old);
                }
            };
            _listSounds.MouseDown += ListSounds_MouseDown;
            _listSounds.ContextMenuStrip = BuildContextMenu();

            libraryCard.Controls.Add(_listSounds);
            libraryCard.Controls.Add(_tableHeader);
            libraryCard.Controls.Add(_selectedBar);

            libraryContainer.Controls.Add(libraryCard);
            libraryContainer.Controls.Add(sidebarSpacer);
            libraryContainer.Controls.Add(folderCard);

            Controls.Add(libraryContainer);
            Controls.Add(liveBar);
            Controls.Add(actionBar);
            Controls.Add(headerBar);
            Controls.Add(statusBar);

            _recTimer = new System.Windows.Forms.Timer { Interval = 250 };
            _recTimer.Tick += delegate
            {
                if (_micRecorder.IsRecording)
                {
                    TimeSpan elapsed = DateTime.Now - _recStartTime;
                    _btnRecord.Text = string.Format("Stop ({0:mm\\:ss})", elapsed);
                }
            };
        }

        private ComboBox CreateComboBox(int x, int y, int width)
        {
            return new ComboBox
            {
                Location = new Point(x, y),
                Width = width,
                DropDownStyle = ComboBoxStyle.DropDownList,
                BackColor = Theme.BgElevated,
                ForeColor = Theme.TextPrimary,
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 8.75f)
            };
        }

        private void TableHeader_Paint(object sender, PaintEventArgs e)
        {
            e.Graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            int w = _tableHeader.Width;

            TextRenderer.DrawText(e.Graphics, "#", _fontHeader, new Rectangle(16, 0, 36, 36), Theme.TextMuted, TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(e.Graphics, "NICKNAME / SOUND", _fontHeader, new Rectangle(54, 0, Math.Max(80, w - 530), 36), Theme.TextMuted, TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(e.Graphics, "FOLDER", _fontHeader, new Rectangle(w - 465, 0, 105, 36), Theme.TextMuted, TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(e.Graphics, "HOTKEY", _fontHeader, new Rectangle(w - 350, 0, 95, 36), Theme.TextMuted, TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(e.Graphics, "DURATION", _fontHeader, new Rectangle(w - 245, 0, 75, 36), Theme.TextMuted, TextFormatFlags.VerticalCenter | TextFormatFlags.Right);
            TextRenderer.DrawText(e.Graphics, "VOL", _fontHeader, new Rectangle(w - 160, 0, 65, 36), Theme.TextMuted, TextFormatFlags.VerticalCenter | TextFormatFlags.Right);
            TextRenderer.DrawText(e.Graphics, "FORMAT", _fontHeader, new Rectangle(w - 82, 0, 64, 36), Theme.TextMuted, TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter);

            using (Pen p = new Pen(Theme.BorderSubtle, 1f))
                e.Graphics.DrawLine(p, 0, 35, w, 35);
        }

        private void ListFolders_DrawItem(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= _listFolders.Items.Count) return;
            string folder = _listFolders.Items[e.Index].ToString();

            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            Rectangle b = e.Bounds;
            bool isSelected = (e.State & DrawItemState.Selected) == DrawItemState.Selected;
            bool isHover = (e.Index == _hoverFolderIndex);

            using (SolidBrush bgClear = new SolidBrush(Theme.BgCard))
                g.FillRectangle(bgClear, b);

            Rectangle rowRect = new Rectangle(b.X + 6, b.Y + 2, b.Width - 12, b.Height - 4);
            if (isSelected || isHover)
            {
                Color rowColor = isSelected ? Theme.BgSelected : Theme.BgHover;
                using (GraphicsPath rp = Theme.CreateRoundedRect(rowRect, 6))
                using (SolidBrush rb = new SolidBrush(rowColor))
                    g.FillPath(rb, rp);
            }

            Rectangle iconRect = new Rectangle(14, b.Y + 11, 14, 12);
            Color iconCol = isSelected ? Theme.AccentBlue : Theme.TextMuted;
            using (SolidBrush ib = new SolidBrush(iconCol))
            {
                g.FillRectangle(ib, iconRect.X, iconRect.Y + 2, 14, 10);
                g.FillRectangle(ib, iconRect.X, iconRect.Y, 6, 3);
            }

            int count = CountSoundsInFolder(folder);
            Color txtCol = isSelected ? Theme.AccentBlue : Theme.TextPrimary;
            TextRenderer.DrawText(g, folder, _fontRowTitle,
                new Rectangle(34, b.Y, b.Width - 76, b.Height), txtCol,
                TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);

            TextRenderer.DrawText(g, count.ToString(), _fontBadge,
                new Rectangle(b.Width - 42, b.Y, 28, b.Height), Theme.TextMuted,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Right);
        }

        private void ListFolders_MouseMove(object sender, MouseEventArgs e)
        {
            int idx = _listFolders.IndexFromPoint(e.Location);
            if (idx != _hoverFolderIndex)
            {
                int old = _hoverFolderIndex;
                _hoverFolderIndex = idx;
                InvalidateFolderRow(old);
                InvalidateFolderRow(_hoverFolderIndex);
            }
        }

        private void InvalidateFolderRow(int index)
        {
            if (index >= 0 && index < _listFolders.Items.Count)
                _listFolders.Invalidate(_listFolders.GetItemRectangle(index));
        }

        private void ListFolders_SelectedIndexChanged(object sender, EventArgs e)
        {
            if (_listFolders.SelectedItem != null)
            {
                _selectedFolder = _listFolders.SelectedItem.ToString();
                RefreshSoundList();
            }
        }

        private void ListSounds_DrawItem(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= _listSounds.Items.Count) return;

            SoundItem item = _listSounds.Items[e.Index] as SoundItem;
            if (item == null) return;

            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            Rectangle b = e.Bounds;
            bool isSelected = (e.State & DrawItemState.Selected) == DrawItemState.Selected;
            bool isHover = (e.Index == _hoverIndex);
            bool isPlaying = (!string.IsNullOrEmpty(_currentlyPlayingName) &&
                              string.Equals(item.Name, _currentlyPlayingName, StringComparison.Ordinal));

            using (SolidBrush bgClear = new SolidBrush(Theme.BgCard))
                g.FillRectangle(bgClear, b);

            Rectangle rowRect = new Rectangle(b.X + 6, b.Y + 2, b.Width - 12, b.Height - 4);
            Color rowColor = isSelected ? Theme.BgSelected : (isHover ? Theme.BgHover : Theme.BgCard);
            if (isSelected || isHover)
            {
                using (GraphicsPath rp = Theme.CreateRoundedRect(rowRect, 6))
                using (SolidBrush rb = new SolidBrush(rowColor))
                    g.FillPath(rb, rp);
            }
            else
            {
                using (Pen divPen = new Pen(Color.FromArgb(241, 245, 249), 1f))
                    g.DrawLine(divPen, b.X + 14, b.Bottom - 1, b.Right - 14, b.Bottom - 1);
            }

            int w = b.Width;

            // Index or Playing Dot
            if (isPlaying)
            {
                using (SolidBrush gb = new SolidBrush(Theme.AccentGreen))
                    g.FillEllipse(gb, 20, b.Y + 17, 10, 10);
            }
            else
            {
                TextRenderer.DrawText(g, (e.Index + 1).ToString(), _fontRowSub,
                    new Rectangle(16, b.Y, 36, b.Height), Theme.TextMuted, TextFormatFlags.VerticalCenter);
            }

            // Sound Name / Nickname
            Color nameColor = isPlaying ? Theme.AccentGreen : Theme.TextPrimary;
            TextRenderer.DrawText(g, item.Name ?? "", _fontRowTitle,
                new Rectangle(54, b.Y, Math.Max(80, w - 530), b.Height), nameColor,
                TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);

            // Folder Badge
            string fld = string.IsNullOrEmpty(item.FolderName) ? "General" : item.FolderName;
            Rectangle fldRect = new Rectangle(w - 465, b.Y + 11, 100, 22);
            using (GraphicsPath flp = Theme.CreateRoundedRect(fldRect, 6))
            using (SolidBrush flb = new SolidBrush(Theme.BgElevated))
            using (Pen flpen = new Pen(Theme.BorderSubtle, 1f))
            {
                g.FillPath(flb, flp);
                g.DrawPath(flpen, flp);
            }
            TextRenderer.DrawText(g, fld, _fontBadge, fldRect, Theme.TextSecondary,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);

            // Hotkey Keycap Pill
            if (!string.IsNullOrEmpty(item.Hotkey))
            {
                Size hkSize = TextRenderer.MeasureText(item.Hotkey, _fontBadge);
                int pillW = Math.Max(34, hkSize.Width + 14);
                Rectangle hkRect = new Rectangle(w - 350, b.Y + 10, pillW, 24);
                using (GraphicsPath hp = Theme.CreateRoundedRect(hkRect, 6))
                using (SolidBrush hb = new SolidBrush(Theme.BgElevated))
                using (Pen hpen = new Pen(Theme.BorderSubtle, 1f))
                {
                    g.FillPath(hb, hp);
                    g.DrawPath(hpen, hp);
                }
                TextRenderer.DrawText(g, item.Hotkey, _fontBadge, hkRect, Theme.TextPrimary,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
            else
            {
                TextRenderer.DrawText(g, "—", _fontRowSub, new Rectangle(w - 350, b.Y, 60, b.Height),
                    Theme.TextMuted, TextFormatFlags.VerticalCenter);
            }

            // Duration
            TextRenderer.DrawText(g, FormatDuration(item.DurationSeconds), _fontRowSub,
                new Rectangle(w - 245, b.Y, 75, b.Height), Theme.TextSecondary,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Right);

            // Volume
            TextRenderer.DrawText(g, string.Format("{0}%", item.VolumePercent), _fontRowSub,
                new Rectangle(w - 160, b.Y, 65, b.Height), Theme.TextSecondary,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Right);

            // Format Pill
            string fmt = string.IsNullOrEmpty(item.Format) ? "AUDIO" : item.Format;
            Rectangle fmtRect = new Rectangle(w - 74, b.Y + 11, 52, 22);
            using (GraphicsPath fp = Theme.CreateRoundedRect(fmtRect, 6))
            using (SolidBrush fb = new SolidBrush(Color.FromArgb(239, 246, 255)))
            using (Pen fpen = new Pen(Color.FromArgb(191, 219, 254), 1f))
            {
                g.FillPath(fb, fp);
                g.DrawPath(fpen, fp);
            }
            TextRenderer.DrawText(g, fmt, _fontBadge, fmtRect, Theme.AccentBlue,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }

        private void ListSounds_MouseMove(object sender, MouseEventArgs e)
        {
            int idx = _listSounds.IndexFromPoint(e.Location);
            if (idx != _hoverIndex)
            {
                int old = _hoverIndex;
                _hoverIndex = idx;
                InvalidateRow(old);
                InvalidateRow(_hoverIndex);
            }
        }

        private void InvalidateRow(int index)
        {
            if (index >= 0 && index < _listSounds.Items.Count)
            {
                Rectangle r = _listSounds.GetItemRectangle(index);
                _listSounds.Invalidate(r);
            }
        }

        private void ListSounds_MouseDown(object sender, MouseEventArgs e)
        {
            int idx = _listSounds.IndexFromPoint(e.Location);
            if (idx < 0) return;

            _listSounds.SelectedIndex = idx;
            if (e.Button == MouseButtons.Left)
            {
                PlaySelectedSound();
            }
        }

        private ContextMenuStrip BuildContextMenu()
        {
            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Renderer = new LightMenuRenderer();
            menu.BackColor = Theme.BgCard;
            menu.ForeColor = Theme.TextPrimary;
            menu.Items.Add("Play Sound", null, delegate { PlaySelectedSound(); });
            menu.Items.Add("Go to Folder", null, delegate { GoToSelectedVoiceFolder(); });
            menu.Items.Add("Set Nickname...", null, delegate { RenameSelected(); });
            menu.Items.Add("Move to Folder...", null, delegate { MoveSelectedToFolderDialog(); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Set Hotkey...", null, delegate { SetHotkeyForSelected(); });
            menu.Items.Add("Set Volume...", null, delegate { SetVolumeForSelected(); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Open File Location", null, delegate { OpenSelectedLocation(); });
            menu.Items.Add("Remove from List", null, delegate { RemoveSelectedSounds(); });
            return menu;
        }

        private ContextMenuStrip BuildFolderContextMenu()
        {
            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Renderer = new LightMenuRenderer();
            menu.BackColor = Theme.BgCard;
            menu.ForeColor = Theme.TextPrimary;
            menu.Items.Add("New Folder...", null, delegate { CreateFolderDialog(); });
            menu.Items.Add("Rename Folder...", null, delegate { RenameSelectedFolderDialog(); });
            menu.Items.Add("Delete Folder", null, delegate { DeleteSelectedFolder(); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Open Folder on Disk", null, delegate { OpenSelectedFolderOnDisk(); });
            return menu;
        }

        private void LoadState()
        {
            StarterSounds.EnsureStarterSounds(_soundsDir);
            _config = ConfigStore.Load(_configPath);

            if (_config.Folders.Count == 0)
                _config.Folders.Add("General");

            foreach (SoundItem s in _config.Sounds)
            {
                if (string.IsNullOrEmpty(s.FolderName))
                    s.FolderName = "General";
                if (!_config.Folders.Contains(s.FolderName))
                    _config.Folders.Add(s.FolderName);

                // Portable path fallback if moved to another PC or User folder
                if (!string.IsNullOrEmpty(s.FilePath) && !File.Exists(s.FilePath))
                {
                    string fileName = Path.GetFileName(s.FilePath);
                    string inRoot = Path.Combine(_soundsDir, fileName);
                    string inFolder = Path.Combine(_soundsDir, SanitizeFileName(s.FolderName), fileName);
                    if (File.Exists(inFolder)) s.FilePath = inFolder;
                    else if (File.Exists(inRoot)) s.FilePath = inRoot;
                }
            }

            if (_config.Sounds.Count == 0 && Directory.Exists(_soundsDir))
            {
                string[] files = Directory.GetFiles(_soundsDir, "*.wav");
                Array.Sort(files);
                for (int i = 0; i < files.Length; i++)
                {
                    string hk = (i < 4) ? string.Format("F{0}", i + 1) : string.Empty;
                    AddFileToConfig(files[i], hk, "General");
                }
                SaveConfig();
            }

            _chkOverlap.Checked = _config.AllowOverlap;
            int vol = Math.Max(0, Math.Min(200, _config.MasterVolumePercent));
            _trkMasterVol.Value = vol;
            _audioEngine.MasterVolume = vol / 100.0f;
            _audioEngine.AllowOverlap = _config.AllowOverlap;

            _audioEngine.SharedMicRing = _sharedMicRing;
            _liveBridge.SharedMicRing = _sharedMicRing;

            _suppressDeviceEvents = true;
            try
            {
                int liveVol = Math.Max(0, Math.Min(200, _config.LiveVolumePercent));
                _trkLiveVol.Value = liveVol;
                _liveBridge.LiveVolume = liveVol / 100.0f;
                _chkMixMic.Checked = _config.MicPassthrough;
                _chkBlockVoice.Checked = _config.BlockVoice;
                ApplyBlockVoice(_config.BlockVoice);

                if (string.Equals(_config.PlaybackMode, "Headphones", StringComparison.OrdinalIgnoreCase))
                    _cmbPlaybackMode.SelectedIndex = 1;
                else if (string.Equals(_config.PlaybackMode, "Microphone", StringComparison.OrdinalIgnoreCase))
                    _cmbPlaybackMode.SelectedIndex = 2;
                else
                    _cmbPlaybackMode.SelectedIndex = 0;
                ApplyPlaybackModeFromUi();
            }
            finally
            {
                _suppressDeviceEvents = false;
            }

            _audioEngine.PlaybackStarted += delegate(string name)
            {
                if (IsHandleCreated)
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        _currentlyPlayingName = name;
                        _lblNowPlaying.Text = "● Playing: " + name;
                        _listSounds.Invalidate();
                    });
                }
            };
            _audioEngine.PlaybackStopped += delegate
            {
                if (IsHandleCreated)
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        _currentlyPlayingName = null;
                        _lblNowPlaying.Text = "";
                        _listSounds.Invalidate();
                    });
                }
            };
            _audioEngine.PlaybackError += delegate(string err)
            {
                if (IsHandleCreated)
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        _lblNowPlaying.Text = "Error: " + err;
                    });
                }
            };

            _liveBridge.LevelChanged += delegate(float lvl)
            {
                if (IsHandleCreated)
                {
                    BeginInvoke((MethodInvoker)delegate { _liveMeter.Level = lvl; });
                }
            };
            _liveBridge.StatusError += delegate(string err)
            {
                if (IsHandleCreated)
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        bool wasLive = _liveBridgeDesired;
                        _liveBridgeDesired = false;
                        _audioEngine.SuppressSecondaryOutput = false;
                        _btnLiveToggle.BaseColor = Theme.BgElevated;
                        _btnLiveToggle.HoverColor = Theme.BgHover;
                        _btnLiveToggle.Text = "● Go Live: OFF";
                        _liveMeter.Level = 0f;

                        if (!wasLive)
                        {
                            _suppressDeviceEvents = true;
                            try { _chkMixMic.Checked = false; }
                            finally { _suppressDeviceEvents = false; }
                        }

                        UpdateLiveHint();
                        MessageBox.Show("Audio Bridge error:\n" + err, "Audio Bridge", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    });
                }
            };

            PopulateAudioDevices();
            RefreshFolderList();
            RefreshSoundList();
            RebuildHotkeyBindings();
            SyncBridgeState();

            ThreadPool.QueueUserWorkItem(delegate
            {
                ApoInstaller.EnsureInstalledIfPresent(delegate(string msg)
                {
                    if (IsHandleCreated)
                    {
                        BeginInvoke((MethodInvoker)delegate { _lblStatus.Text = msg; });
                    }
                });
            });

            if (!_config.PromptedVirtualMicSetup && _audioEngine.SecondaryDeviceId == -99)
            {
                _config.PromptedVirtualMicSetup = true;
                SaveConfig();
                BeginInvoke((MethodInvoker)delegate
                {
                    DialogResult ans = MessageBox.Show(
                        "Virtual Mic (VB-CABLE) is not installed on this PC yet.\n\n" +
                        "Would you like Soundpad to automatically download and install VB-CABLE now so Discord & Games can hear your sounds?",
                        "Automatic Virtual Mic Setup",
                        MessageBoxButtons.YesNo,
                        MessageBoxIcon.Question);
                    if (ans == DialogResult.Yes)
                    {
                        RunAutoSetupVirtualMic();
                    }
                });
            }

            StartBackgroundUpdateCheck();
        }

        private void PopulateAudioDevices()
        {
            _suppressDeviceEvents = true;
            try
            {
                List<AudioDeviceInfo> outDevs = AudioEngine.GetOutputDevices();

                _cmbMonitor.Items.Clear();
                _cmbMonitor.Items.Add(new AudioDeviceInfo { DeviceId = -99, Name = "Disabled (Muted)" });
                foreach (AudioDeviceInfo d in outDevs) _cmbMonitor.Items.Add(d);

                _cmbSecondary.Items.Clear();
                _cmbSecondary.Items.Add(new AudioDeviceInfo { DeviceId = -99, Name = "None (Disabled)" });
                int bestVirtualId = -99;
                int bestVirtualPriority = -1;
                string currentSecName = null;
                foreach (AudioDeviceInfo d in outDevs)
                {
                    _cmbSecondary.Items.Add(d);
                    if (d.DeviceId == _config.SecondaryDeviceId)
                        currentSecName = d.Name;

                    if (d.DeviceId >= 0)
                    {
                        int prio = GetVirtualAudioPriority(d.Name);
                        if (prio > bestVirtualPriority)
                        {
                            bestVirtualPriority = prio;
                            bestVirtualId = d.DeviceId;
                        }
                    }
                }

                // Auto-select best Virtual Mic (CABLE Input) if not configured, missing, or stuck on CABLE In 16ch
                bool currentIs16ch = !string.IsNullOrEmpty(currentSecName) && currentSecName.ToLowerInvariant().Contains("16ch");
                if ((_config.SecondaryDeviceId == -99 || currentSecName == null || (currentIs16ch && bestVirtualPriority >= 2)) && bestVirtualId != -99)
                {
                    _config.SecondaryDeviceId = bestVirtualId;
                }

                _btnAutoSetupMic.Visible = (bestVirtualId == -99);

                SelectDeviceInCombo(_cmbMonitor, _config.MonitorDeviceId);
                SelectDeviceInCombo(_cmbSecondary, _config.SecondaryDeviceId);

                _cmbMic.Items.Clear();
                foreach (AudioDeviceInfo d in MicRecorder.GetInputDevices()) _cmbMic.Items.Add(d);
                SelectDeviceInCombo(_cmbMic, _config.MicDeviceId);

                ApplySelectedDevices();
            }
            finally
            {
                _suppressDeviceEvents = false;
            }
        }

        private static int GetVirtualAudioPriority(string name)
        {
            if (string.IsNullOrEmpty(name)) return -1;
            string low = name.ToLowerInvariant();
            if (low.Contains("cable input") && !low.Contains("16ch")) return 3;
            if (low.Contains("voicemeeter")) return 2;
            if ((low.Contains("vb-audio") || low.Contains("virtual")) && !low.Contains("16ch")) return 1;
            if (low.Contains("cable") || low.Contains("16ch")) return 0;
            return -1;
        }

        private static void SelectDeviceInCombo(ComboBox cmb, int deviceId)
        {
            for (int i = 0; i < cmb.Items.Count; i++)
            {
                AudioDeviceInfo info = cmb.Items[i] as AudioDeviceInfo;
                if (info != null && info.DeviceId == deviceId)
                {
                    cmb.SelectedIndex = i;
                    return;
                }
            }
            if (cmb.Items.Count > 0) cmb.SelectedIndex = 0;
        }

        private void DeviceSelectionChanged(object sender, EventArgs e)
        {
            if (_suppressDeviceEvents) return;
            ApplySelectedDevices();
            SaveConfig();
            SyncBridgeState();
        }

        private void ApplySelectedDevices()
        {
            AudioDeviceInfo mon = _cmbMonitor.SelectedItem as AudioDeviceInfo;
            AudioDeviceInfo sec = _cmbSecondary.SelectedItem as AudioDeviceInfo;
            AudioDeviceInfo mic = _cmbMic.SelectedItem as AudioDeviceInfo;

            _audioEngine.MonitorDeviceId = (mon != null) ? mon.DeviceId : -1;
            _audioEngine.SecondaryDeviceId = (sec != null) ? sec.DeviceId : -99;

            _config.MonitorDeviceId = _audioEngine.MonitorDeviceId;
            _config.SecondaryDeviceId = _audioEngine.SecondaryDeviceId;
            _config.MicDeviceId = (mic != null) ? mic.DeviceId : -1;

            UpdateLiveHint();
        }

        private void ApplyPlaybackModeFromUi()
        {
            int idx = _cmbPlaybackMode.SelectedIndex;
            if (idx == 1)
            {
                _audioEngine.Mode = PlaybackMode.Headphones;
                if (_config != null) _config.PlaybackMode = "Headphones";
            }
            else if (idx == 2)
            {
                _audioEngine.Mode = PlaybackMode.Microphone;
                if (_config != null) _config.PlaybackMode = "Microphone";
            }
            else
            {
                _audioEngine.Mode = PlaybackMode.Both;
                if (_config != null) _config.PlaybackMode = "Both";
            }
        }

        private void ApplyBlockVoice(bool block)
        {
            _sharedMicRing.SetBlockVoice(block);
            _liveBridge.MicVolume = block ? 0.0f : 1.0f;
        }

        private void UpdateLiveHint()
        {
            if (_audioEngine.SecondaryDeviceId == -99)
                _lblLiveHint.Text = "Select 'CABLE Input' in VIRTUAL MIC so Discord hears you!";
            else if (_liveBridgeDesired)
                _lblLiveHint.Text = _chkMixMic.Checked
                    ? "LIVE ON: YouTube/TikTok + Your Mic -> Virtual Mic"
                    : "LIVE ON: YouTube/TikTok -> Virtual Mic (Mic muted)";
            else if (_chkMixMic.Checked)
                _lblLiveHint.Text = "Mic ON -> Virtual Mic (Discord hears your voice!)";
            else
                _lblLiveHint.Text = "Click Go Live for YouTube/TikTok, or check Mic ON for Discord";
        }

        private int CountSoundsInFolder(string folder)
        {
            if (string.Equals(folder, "All Sounds", StringComparison.OrdinalIgnoreCase))
                return _config.Sounds.Count;
            int cnt = 0;
            foreach (SoundItem item in _config.Sounds)
            {
                string f = string.IsNullOrEmpty(item.FolderName) ? "General" : item.FolderName;
                if (string.Equals(f, folder, StringComparison.OrdinalIgnoreCase)) cnt++;
            }
            return cnt;
        }

        private string GetTargetFolderForNewSounds()
        {
            if (!string.IsNullOrEmpty(_selectedFolder) && !string.Equals(_selectedFolder, "All Sounds", StringComparison.OrdinalIgnoreCase))
                return _selectedFolder;
            return _config.Folders.Count > 0 ? _config.Folders[0] : "General";
        }

        private void RefreshFolderList()
        {
            _listFolders.BeginUpdate();
            _listFolders.Items.Clear();
            _listFolders.Items.Add("All Sounds");
            foreach (string f in _config.Folders)
                _listFolders.Items.Add(f);

            int selIdx = _listFolders.Items.IndexOf(_selectedFolder);
            _listFolders.SelectedIndex = selIdx >= 0 ? selIdx : 0;
            _listFolders.EndUpdate();
        }

        private void RefreshSoundList()
        {
            string filter = (_txtSearch.Text ?? string.Empty).Trim().ToLowerInvariant();
            bool showAll = string.IsNullOrEmpty(_selectedFolder) || string.Equals(_selectedFolder, "All Sounds", StringComparison.OrdinalIgnoreCase);

            _listSounds.BeginUpdate();
            _listSounds.Items.Clear();

            foreach (SoundItem item in _config.Sounds)
            {
                string itemFolder = string.IsNullOrEmpty(item.FolderName) ? "General" : item.FolderName;
                if (!showAll && !string.Equals(itemFolder, _selectedFolder, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (!string.IsNullOrEmpty(filter))
                {
                    bool match = (item.Name ?? "").ToLowerInvariant().Contains(filter) ||
                                 (item.Hotkey ?? "").ToLowerInvariant().Contains(filter) ||
                                 itemFolder.ToLowerInvariant().Contains(filter);
                    if (!match) continue;
                }
                _listSounds.Items.Add(item);
            }

            _listSounds.EndUpdate();
            _lblStatus.Text = string.Format("{0} sound(s) shown  •  Folder: {1}  •  Esc = Stop All", _listSounds.Items.Count, _selectedFolder);
            UpdateSelectedVoiceBar();
        }

        private void UpdateSelectedVoiceBar()
        {
            SoundItem item = _listSounds.SelectedItem as SoundItem;
            if (item == null)
            {
                _lblSelectedInfo.Text = "Click any voice to view its folder and options";
                _btnPlaySelected.Visible = false;
                _btnGoToFolder.Visible = false;
                _btnSetNickname.Visible = false;
                _btnMoveFolder.Visible = false;
            }
            else
            {
                string fld = string.IsNullOrEmpty(item.FolderName) ? "General" : item.FolderName;
                _lblSelectedInfo.Text = string.Format("Voice: {0}   |   Saved in Folder: {1}", item.Name, fld);
                _btnPlaySelected.Visible = true;
                _btnGoToFolder.Visible = true;
                _btnSetNickname.Visible = true;
                _btnMoveFolder.Visible = true;
            }
        }

        private void GoToSelectedVoiceFolder()
        {
            SoundItem item = _listSounds.SelectedItem as SoundItem;
            if (item == null) return;
            string targetFolder = string.IsNullOrEmpty(item.FolderName) ? "General" : item.FolderName;
            _selectedFolder = targetFolder;
            RefreshFolderList();
            RefreshSoundList();
            int idx = _listSounds.Items.IndexOf(item);
            if (idx >= 0) _listSounds.SelectedIndex = idx;
        }

        private void CreateFolderDialog()
        {
            using (Form dlg = new Form())
            {
                dlg.Text = "Create Voice Folder";
                dlg.Size = new Size(340, 145);
                dlg.FormBorderStyle = FormBorderStyle.FixedDialog;
                dlg.StartPosition = FormStartPosition.CenterParent;
                dlg.MaximizeBox = false;
                dlg.MinimizeBox = false;
                dlg.BackColor = Theme.BgCard;
                dlg.ForeColor = Theme.TextPrimary;

                TextBox txt = new TextBox { Location = new Point(18, 20), Width = 288, BackColor = Theme.BgElevated, ForeColor = Theme.TextPrimary, Font = new Font("Segoe UI", 10f) };
                RoundedButton btnOk = new RoundedButton { Text = "Create", BaseColor = Theme.AccentBlue, HoverColor = Theme.AccentBlueHover, Location = new Point(226, 62), Size = new Size(80, 30) };
                btnOk.Click += delegate { dlg.DialogResult = DialogResult.OK; dlg.Close(); };
                dlg.Controls.AddRange(new Control[] { txt, btnOk });

                if (dlg.ShowDialog(this) == DialogResult.OK && !string.IsNullOrWhiteSpace(txt.Text))
                {
                    string name = txt.Text.Trim();
                    if (!string.Equals(name, "All Sounds", StringComparison.OrdinalIgnoreCase) && !_config.Folders.Contains(name))
                    {
                        _config.Folders.Add(name);
                        string diskDir = Path.Combine(_soundsDir, SanitizeFileName(name));
                        if (!Directory.Exists(diskDir)) Directory.CreateDirectory(diskDir);
                        _selectedFolder = name;
                        SaveConfig();
                        RefreshFolderList();
                        RefreshSoundList();
                    }
                }
            }
        }

        private void RenameSelectedFolderDialog()
        {
            if (string.IsNullOrEmpty(_selectedFolder) || string.Equals(_selectedFolder, "All Sounds", StringComparison.OrdinalIgnoreCase))
                return;

            string oldName = _selectedFolder;
            using (Form dlg = new Form())
            {
                dlg.Text = "Rename Folder";
                dlg.Size = new Size(340, 145);
                dlg.FormBorderStyle = FormBorderStyle.FixedDialog;
                dlg.StartPosition = FormStartPosition.CenterParent;
                dlg.MaximizeBox = false;
                dlg.MinimizeBox = false;
                dlg.BackColor = Theme.BgCard;
                dlg.ForeColor = Theme.TextPrimary;

                TextBox txt = new TextBox { Text = oldName, Location = new Point(18, 20), Width = 288, BackColor = Theme.BgElevated, ForeColor = Theme.TextPrimary, Font = new Font("Segoe UI", 10f) };
                RoundedButton btnOk = new RoundedButton { Text = "Save", BaseColor = Theme.AccentBlue, HoverColor = Theme.AccentBlueHover, Location = new Point(226, 62), Size = new Size(80, 30) };
                btnOk.Click += delegate { dlg.DialogResult = DialogResult.OK; dlg.Close(); };
                dlg.Controls.AddRange(new Control[] { txt, btnOk });

                if (dlg.ShowDialog(this) == DialogResult.OK && !string.IsNullOrWhiteSpace(txt.Text))
                {
                    string newName = txt.Text.Trim();
                    if (!string.Equals(newName, "All Sounds", StringComparison.OrdinalIgnoreCase) && !_config.Folders.Contains(newName))
                    {
                        int idx = _config.Folders.IndexOf(oldName);
                        if (idx >= 0) _config.Folders[idx] = newName;
                        foreach (SoundItem s in _config.Sounds)
                        {
                            if (string.Equals(s.FolderName, oldName, StringComparison.OrdinalIgnoreCase))
                                s.FolderName = newName;
                        }
                        _selectedFolder = newName;
                        SaveConfig();
                        RefreshFolderList();
                        RefreshSoundList();
                    }
                }
            }
        }

        private void DeleteSelectedFolder()
        {
            if (string.IsNullOrEmpty(_selectedFolder) || string.Equals(_selectedFolder, "All Sounds", StringComparison.OrdinalIgnoreCase) || string.Equals(_selectedFolder, "General", StringComparison.OrdinalIgnoreCase))
                return;

            string delName = _selectedFolder;
            _config.Folders.Remove(delName);
            foreach (SoundItem s in _config.Sounds)
            {
                if (string.Equals(s.FolderName, delName, StringComparison.OrdinalIgnoreCase))
                    s.FolderName = "General";
            }
            if (!_config.Folders.Contains("General")) _config.Folders.Insert(0, "General");
            _selectedFolder = "All Sounds";
            SaveConfig();
            RefreshFolderList();
            RefreshSoundList();
        }

        private void OpenSelectedFolderOnDisk()
        {
            string target = GetTargetFolderForNewSounds();
            string diskDir = Path.Combine(_soundsDir, SanitizeFileName(target));
            if (!Directory.Exists(diskDir)) diskDir = _soundsDir;
            if (Directory.Exists(diskDir))
                Process.Start("explorer.exe", "\"" + diskDir + "\"");
        }

        private void MoveSelectedToFolderDialog()
        {
            SoundItem item = _listSounds.SelectedItem as SoundItem;
            if (item == null) return;

            using (Form dlg = new Form())
            {
                dlg.Text = "Move to Folder";
                dlg.Size = new Size(340, 155);
                dlg.FormBorderStyle = FormBorderStyle.FixedDialog;
                dlg.StartPosition = FormStartPosition.CenterParent;
                dlg.MaximizeBox = false;
                dlg.MinimizeBox = false;
                dlg.BackColor = Theme.BgCard;
                dlg.ForeColor = Theme.TextPrimary;

                Label lbl = new Label { Text = "Select folder for: " + item.Name, Location = new Point(18, 16), Width = 290, AutoSize = false };
                ComboBox cmb = new ComboBox { Location = new Point(18, 44), Width = 288, DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Theme.BgElevated, ForeColor = Theme.TextPrimary };
                foreach (string f in _config.Folders) cmb.Items.Add(f);
                int idx = cmb.Items.IndexOf(item.FolderName ?? "General");
                cmb.SelectedIndex = idx >= 0 ? idx : 0;

                RoundedButton btnOk = new RoundedButton { Text = "Move", BaseColor = Theme.AccentBlue, HoverColor = Theme.AccentBlueHover, Location = new Point(226, 80), Size = new Size(80, 30) };
                btnOk.Click += delegate { dlg.DialogResult = DialogResult.OK; dlg.Close(); };
                dlg.Controls.AddRange(new Control[] { lbl, cmb, btnOk });

                if (dlg.ShowDialog(this) == DialogResult.OK && cmb.SelectedItem != null)
                {
                    item.FolderName = cmb.SelectedItem.ToString();
                    SaveConfig();
                    RefreshFolderList();
                    RefreshSoundList();
                }
            }
        }

        private static string SanitizeFileName(string name)
        {
            foreach (char c in Path.GetInvalidFileNameChars())
                name = name.Replace(c, '_');
            return name;
        }

        private static string FormatDuration(double secs)
        {
            if (secs <= 0) return "--:--";
            TimeSpan ts = TimeSpan.FromSeconds(secs);
            return string.Format("{0:00}:{1:00}.{2}", (int)ts.TotalMinutes, ts.Seconds, ts.Milliseconds / 100);
        }

        private void RebuildHotkeyBindings()
        {
            Dictionary<string, Action> map = new Dictionary<string, Action>(StringComparer.OrdinalIgnoreCase);

            map[_config.StopAllHotkey ?? "Escape"] = delegate
            {
                BeginInvoke((MethodInvoker)delegate { _audioEngine.StopAll(); });
            };

            foreach (SoundItem item in _config.Sounds)
            {
                if (!string.IsNullOrEmpty(item.Hotkey))
                {
                    SoundItem captured = item;
                    map[item.Hotkey] = delegate
                    {
                        BeginInvoke((MethodInvoker)delegate { PlaySound(captured); });
                    };
                }
            }

            _hotkeyManager.SetBindings(map);
        }

        private void PlaySelectedSound()
        {
            SoundItem item = _listSounds.SelectedItem as SoundItem;
            if (item != null) PlaySound(item);
        }

        private void PlaySound(SoundItem item)
        {
            if (item == null) return;
            if (!File.Exists(item.FilePath))
            {
                MessageBox.Show("File not found:\n" + item.FilePath, "Missing File", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    if (item.CachedAudio == null)
                    {
                        item.CachedAudio = AudioDecoder.DecodeFile(item.FilePath);
                        if (item.DurationSeconds <= 0 && item.CachedAudio != null)
                        {
                            item.DurationSeconds = item.CachedAudio.Duration.TotalSeconds;
                            SaveConfig();
                        }
                    }

                    float vol = Math.Max(0.0f, Math.Min(2.0f, item.VolumePercent / 100.0f));
                    _audioEngine.Play(item.CachedAudio, item.Name, vol);
                }
                catch (Exception ex)
                {
                    BeginInvoke((MethodInvoker)delegate
                    {
                        MessageBox.Show("Could not play sound:\n" + ex.Message, "Playback Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    });
                }
            });
        }

        private void AddSoundFilesDialog()
        {
            using (OpenFileDialog ofd = new OpenFileDialog())
            {
                ofd.Title = "Select Audio Files";
                ofd.Multiselect = true;
                ofd.Filter = "Audio Files|*.mp3;*.wav;*.m4a;*.wma;*.aac;*.flac|All Files|*.*";
                if (ofd.ShowDialog() == DialogResult.OK)
                {
                    ImportFiles(ofd.FileNames);
                }
            }
        }

        private void AddFolderDialog()
        {
            using (FolderBrowserDialog fbd = new FolderBrowserDialog())
            {
                fbd.Description = "Select a folder containing audio files";
                if (fbd.ShowDialog() == DialogResult.OK)
                {
                    ImportFiles(Directory.GetFiles(fbd.SelectedPath, "*.*", SearchOption.AllDirectories));
                }
            }
        }

        private void ImportFiles(string[] paths)
        {
            string[] supported = new string[] { ".mp3", ".wav", ".m4a", ".wma", ".aac", ".flac" };
            int added = 0;
            string targetFolder = GetTargetFolderForNewSounds();

            foreach (string p in paths)
            {
                if (Directory.Exists(p))
                {
                    try
                    {
                        foreach (string subFile in Directory.GetFiles(p, "*.*", SearchOption.AllDirectories))
                        {
                            string subExt = Path.GetExtension(subFile).ToLowerInvariant();
                            if (Array.IndexOf(supported, subExt) >= 0)
                            {
                                if (AddFileToConfig(subFile, string.Empty, targetFolder))
                                    added++;
                            }
                        }
                    }
                    catch { }
                    continue;
                }

                string ext = Path.GetExtension(p).ToLowerInvariant();
                if (Array.IndexOf(supported, ext) >= 0)
                {
                    if (AddFileToConfig(p, string.Empty, targetFolder))
                        added++;
                }
            }

            if (added > 0)
            {
                SaveConfig();
                RefreshFolderList();
                RefreshSoundList();
                RebuildHotkeyBindings();
                _lblStatus.Text = string.Format("Added {0} new voice/sound(s) to '{1}'", added, targetFolder);
            }
            else if (paths != null && paths.Length > 0)
            {
                _lblStatus.Text = "No new audio files added (already in list or unsupported format).";
            }
        }

        private bool AddFileToConfig(string filePath, string hotkey, string folderName)
        {
            foreach (SoundItem existing in _config.Sounds)
            {
                if (string.Equals(existing.FilePath, filePath, StringComparison.OrdinalIgnoreCase))
                    return false;
            }

            double duration = 0;
            try { duration = AudioDecoder.GetDuration(filePath).TotalSeconds; } catch { }

            SoundItem item = new SoundItem
            {
                Name = Path.GetFileNameWithoutExtension(filePath),
                FilePath = filePath,
                Hotkey = hotkey,
                VolumePercent = 100,
                DurationSeconds = duration,
                Format = Path.GetExtension(filePath).TrimStart('.').ToUpperInvariant(),
                FolderName = string.IsNullOrEmpty(folderName) ? "General" : folderName
            };
            _config.Sounds.Add(item);
            return true;
        }

        private void ToggleLiveBridge()
        {
            if (!_liveBridgeDesired)
            {
                bool hasApo = File.Exists(ApoInstaller.GetExpectedDllPath());
                if (_audioEngine.SecondaryDeviceId == -99 && !hasApo)
                {
                    MessageBox.Show(
                        "Please select 'CABLE Input' in the VIRTUAL MIC dropdown first (or install SoundpadApo.dll) so Discord/Games can hear Live Audio.",
                        "Virtual Mic Required",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Information);
                    return;
                }
                _liveBridgeDesired = true;
            }
            else
            {
                _liveBridgeDesired = false;
            }

            SyncBridgeState();
        }

        private void SyncBridgeState()
        {
            ApplySelectedDevices();

            bool hasApo = File.Exists(ApoInstaller.GetExpectedDllPath());
            bool needBridge = _liveBridgeDesired || (_audioEngine.SecondaryDeviceId != -99 && _chkMixMic.Checked);
            if (_audioEngine.SecondaryDeviceId == -99 && !hasApo && !_liveBridgeDesired)
                needBridge = false;
            int targetSecId = _audioEngine.SecondaryDeviceId;
            int targetMonId = _audioEngine.MonitorDeviceId;
            int targetMicId = _config.MicDeviceId;
            bool wantLive = _liveBridgeDesired;
            bool wantMic = _chkMixMic.Checked;

            if (_liveBridgeDesired)
            {
                _btnLiveToggle.BaseColor = Theme.AccentGreen;
                _btnLiveToggle.HoverColor = Color.FromArgb(56, 218, 125);
                _btnLiveToggle.Text = "■ LIVE ON (Stop)";
            }
            else
            {
                _btnLiveToggle.BaseColor = Theme.BgElevated;
                _btnLiveToggle.HoverColor = Theme.BgHover;
                _btnLiveToggle.Text = "● Go Live: OFF";
            }

            _audioEngine.SuppressSecondaryOutput = _liveBridgeDesired;

            if (!needBridge)
            {
                if (_liveBridge.IsRunning)
                    _liveBridge.Stop();
                _liveMeter.Level = 0f;
                UpdateLiveHint();
                return;
            }

            bool configChanged = !_liveBridge.IsRunning ||
                _liveBridge.TargetOutputDeviceId != targetSecId ||
                _liveBridge.MonitorDeviceId != targetMonId ||
                _liveBridge.MicInputDeviceId != targetMicId ||
                _liveBridge.EnableLiveAudio != wantLive ||
                _liveBridge.MixMicrophone != wantMic;

            _liveBridge.LiveVolume = _trkLiveVol.Value / 100.0f;

            if (configChanged)
            {
                if (_liveBridge.IsRunning)
                    _liveBridge.Stop();

                _liveBridge.TargetOutputDeviceId = targetSecId;
                _liveBridge.MonitorDeviceId = targetMonId;
                _liveBridge.MicInputDeviceId = targetMicId;
                _liveBridge.EnableLiveAudio = wantLive;
                _liveBridge.MixMicrophone = wantMic;
                _liveBridge.Start();
            }

            UpdateLiveHint();
        }

        private void ToggleRecording()
        {
            if (!_micRecorder.IsRecording)
            {
                string targetFolder = GetTargetFolderForNewSounds();
                string recDir = Path.Combine(_soundsDir, SanitizeFileName(targetFolder));
                if (!Directory.Exists(recDir)) Directory.CreateDirectory(recDir);

                string fileName = string.Format("Recording_{0:yyyyMMdd_HHmmss}.wav", DateTime.Now);
                string outPath = Path.Combine(recDir, fileName);

                AudioDeviceInfo mic = _cmbMic.SelectedItem as AudioDeviceInfo;
                int micId = (mic != null) ? mic.DeviceId : -1;

                _micRecorder.StartRecording(micId, outPath);
                _recStartTime = DateTime.Now;
                _btnRecord.BaseColor = Theme.AccentRed;
                _btnRecord.HoverColor = Theme.AccentRedHover;
                _btnRecord.Text = "Stop (00:00)";
                _recTimer.Start();
            }
            else
            {
                _recTimer.Stop();
                string savedPath = _micRecorder.StopRecording();
                _btnRecord.BaseColor = Theme.BgElevated;
                _btnRecord.HoverColor = Theme.BgHover;
                _btnRecord.Text = "Record Mic";

                if (!string.IsNullOrEmpty(savedPath) && File.Exists(savedPath))
                {
                    string targetFolder = GetTargetFolderForNewSounds();
                    AddFileToConfig(savedPath, string.Empty, targetFolder);
                    SaveConfig();
                    RefreshFolderList();
                    RefreshSoundList();
                    RebuildHotkeyBindings();
                    SoundItem addedItem = null;
                    foreach (SoundItem si in _config.Sounds)
                    {
                        if (string.Equals(si.FilePath, savedPath, StringComparison.OrdinalIgnoreCase))
                        {
                            addedItem = si;
                            break;
                        }
                    }
                    if (addedItem != null)
                    {
                        int idx = _listSounds.Items.IndexOf(addedItem);
                        if (idx >= 0)
                        {
                            _listSounds.SelectedIndex = idx;
                            RenameSelected();
                        }
                    }
                }
            }
        }

        private void SetHotkeyForSelected()
        {
            SoundItem item = _listSounds.SelectedItem as SoundItem;
            if (item == null) return;

            _hotkeyManager.Suspended = true;
            try
            {
                using (HotkeyCaptureDialog dlg = new HotkeyCaptureDialog(item.Name, item.Hotkey))
                {
                    if (dlg.ShowDialog(this) == DialogResult.OK)
                    {
                        item.Hotkey = dlg.SelectedHotkey;
                        SaveConfig();
                        RefreshSoundList();
                        RebuildHotkeyBindings();
                    }
                }
            }
            finally
            {
                _hotkeyManager.Suspended = false;
            }
        }

        private void SetVolumeForSelected()
        {
            SoundItem item = _listSounds.SelectedItem as SoundItem;
            if (item == null) return;

            using (Form dlg = new Form())
            {
                dlg.Text = "Volume — " + item.Name;
                dlg.Size = new Size(340, 150);
                dlg.FormBorderStyle = FormBorderStyle.FixedDialog;
                dlg.StartPosition = FormStartPosition.CenterParent;
                dlg.MaximizeBox = false;
                dlg.MinimizeBox = false;
                dlg.BackColor = Theme.BgCard;
                dlg.ForeColor = Theme.TextPrimary;

                Label lbl = new Label { Text = string.Format("Volume: {0}%", item.VolumePercent), Location = new Point(18, 16), AutoSize = true, Font = new Font("Segoe UI Semibold", 9.5f) };
                ModernSlider trk = new ModernSlider { Location = new Point(18, 44), Size = new Size(288, 26), Minimum = 10, Maximum = 200, Value = Math.Max(10, Math.Min(200, item.VolumePercent)) };
                trk.ValueChanged += delegate { lbl.Text = string.Format("Volume: {0}%", trk.Value); };

                RoundedButton btnOk = new RoundedButton { Text = "Save", BaseColor = Theme.AccentBlue, HoverColor = Theme.AccentBlueHover, Location = new Point(226, 78), Size = new Size(80, 30) };
                btnOk.Click += delegate { dlg.DialogResult = DialogResult.OK; dlg.Close(); };

                dlg.Controls.AddRange(new Control[] { lbl, trk, btnOk });

                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    item.VolumePercent = trk.Value;
                    SaveConfig();
                    RefreshSoundList();
                }
            }
        }

        private void RenameSelected()
        {
            SoundItem item = _listSounds.SelectedItem as SoundItem;
            if (item == null) return;

            using (Form dlg = new Form())
            {
                dlg.Text = "Rename Sound";
                dlg.Size = new Size(350, 145);
                dlg.FormBorderStyle = FormBorderStyle.FixedDialog;
                dlg.StartPosition = FormStartPosition.CenterParent;
                dlg.MaximizeBox = false;
                dlg.MinimizeBox = false;
                dlg.BackColor = Theme.BgCard;
                dlg.ForeColor = Theme.TextPrimary;

                TextBox txt = new TextBox { Text = item.Name, Location = new Point(18, 20), Width = 298, BackColor = Theme.BgElevated, ForeColor = Theme.TextPrimary, Font = new Font("Segoe UI", 10f) };
                RoundedButton btnOk = new RoundedButton { Text = "Save", BaseColor = Theme.AccentBlue, HoverColor = Theme.AccentBlueHover, Location = new Point(236, 62), Size = new Size(80, 30) };
                btnOk.Click += delegate { dlg.DialogResult = DialogResult.OK; dlg.Close(); };

                dlg.Controls.AddRange(new Control[] { txt, btnOk });

                if (dlg.ShowDialog(this) == DialogResult.OK && !string.IsNullOrWhiteSpace(txt.Text))
                {
                    item.Name = txt.Text.Trim();
                    SaveConfig();
                    RefreshSoundList();
                }
            }
        }

        private void OpenSelectedLocation()
        {
            SoundItem item = _listSounds.SelectedItem as SoundItem;
            if (item != null && File.Exists(item.FilePath))
            {
                Process.Start("explorer.exe", "/select,\"" + item.FilePath + "\"");
            }
        }

        private void RemoveSelectedSounds()
        {
            SoundItem item = _listSounds.SelectedItem as SoundItem;
            if (item == null) return;
            _config.Sounds.Remove(item);
            SaveConfig();
            RefreshFolderList();
            RefreshSoundList();
            RebuildHotkeyBindings();
        }

        private void ListSounds_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter)
            {
                PlaySelectedSound();
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.Delete)
            {
                RemoveSelectedSounds();
                e.Handled = true;
            }
        }

        private void MainForm_DragEnter(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
                e.Effect = DragDropEffects.Copy;
        }

        private void MainForm_DragDrop(object sender, DragEventArgs e)
        {
            string[] files = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (files != null && files.Length > 0)
            {
                ImportFiles(files);
            }
        }

        private void StartBackgroundUpdateCheck()
        {
            string url = _config.UpdateManifestUrl;
            if (string.IsNullOrWhiteSpace(url))
                url = AutoUpdater.DefaultManifestUrl;

            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    AutoUpdater.UpdateInfo info = AutoUpdater.CheckForUpdate(url);
                    if (info != null && IsHandleCreated)
                    {
                        BeginInvoke((MethodInvoker)delegate
                        {
                            _lblStatus.Text = string.Format("Updating to v{0}...", info.Version);
                        });
                        AutoUpdater.DownloadAndRestartWithNewExe(info.DownloadUrl);
                    }
                }
                catch
                {
                    // Silent background update check failure
                }
            });
        }

        private void RunAutoSetupVirtualMic()
        {
            _btnAutoSetupMic.Enabled = false;
            _btnAutoSetupMic.Text = "Setting up...";
            _lblStatus.Text = "Starting automatic Virtual Mic (VB-CABLE) setup...";

            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    bool needsReboot;
                    VirtualMicInstaller.DownloadAndInstall(delegate(string status)
                    {
                        if (IsHandleCreated)
                        {
                            BeginInvoke((MethodInvoker)delegate { _lblStatus.Text = status; });
                        }
                    }, out needsReboot);

                    if (IsHandleCreated)
                    {
                        BeginInvoke((MethodInvoker)delegate
                        {
                            _btnAutoSetupMic.Enabled = true;
                            _btnAutoSetupMic.Text = "Auto Setup";
                            PopulateAudioDevices();
                            SyncBridgeState();
                            if (needsReboot)
                            {
                                MessageBox.Show(
                                    "VB-CABLE setup finished!\n\nPlease restart your PC once so Windows registers 'CABLE Input' & 'CABLE Output'. After restarting, Soundpad will select it automatically.",
                                    "Setup Complete — Restart Recommended",
                                    MessageBoxButtons.OK,
                                    MessageBoxIcon.Information);
                            }
                        });
                    }
                }
                catch (Exception ex)
                {
                    if (IsHandleCreated)
                    {
                        BeginInvoke((MethodInvoker)delegate
                        {
                            _btnAutoSetupMic.Enabled = true;
                            _btnAutoSetupMic.Text = "Auto Setup";
                            _lblStatus.Text = "Auto Setup failed. Check internet connection.";
                            DialogResult r = MessageBox.Show(
                                "Automatic download/setup failed:\n" + ex.Message + "\n\nOpen the official VB-CABLE page in your browser?",
                                "Auto Setup",
                                MessageBoxButtons.YesNo,
                                MessageBoxIcon.Warning);
                            if (r == DialogResult.Yes)
                            {
                                try { Process.Start("https://vb-audio.com/Cable/"); } catch { }
                            }
                        });
                    }
                }
            });
        }

        private void ShowDiscordHelp()
        {
            using (GuideDialog dlg = new GuideDialog())
            {
                dlg.ShowDialog(this);
            }
        }

        private void SaveConfig()
        {
            ConfigStore.Save(_configPath, _config);
        }

        private void MainForm_FormClosing(object sender, FormClosingEventArgs e)
        {
            _hotkeyManager.Dispose();
            _liveBridge.Dispose();
            _micRecorder.Dispose();
            _audioEngine.Dispose();
            _sharedMicRing.Dispose();
            SaveConfig();
        }
    }

    public class GuideDialog : Form
    {
        public GuideDialog()
        {
            Text = "Soundpad — Guideline & Setup";
            Size = new Size(680, 560);
            MinimumSize = new Size(560, 440);
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Theme.BgWindow;
            ForeColor = Theme.TextPrimary;
            Font = new Font("Nirmala UI", 9.5f);
            Icon = MainForm.CreateAppIcon();

            DoubleBufferedPanel card = new DoubleBufferedPanel
            {
                Dock = DockStyle.Fill,
                BackColor = Theme.BgCard,
                Padding = new Padding(18, 14, 18, 14)
            };

            DoubleBufferedPanel outer = new DoubleBufferedPanel
            {
                Dock = DockStyle.Fill,
                BackColor = Theme.BgWindow,
                Padding = new Padding(14, 14, 14, 8)
            };
            outer.Controls.Add(card);

            RichTextBox rtb = new RichTextBox
            {
                Dock = DockStyle.Fill,
                ReadOnly = true,
                BorderStyle = BorderStyle.None,
                BackColor = Theme.BgCard,
                ForeColor = Theme.TextPrimary,
                Font = new Font("Nirmala UI", 10f),
                ScrollBars = RichTextBoxScrollBars.Vertical,
                DetectUrls = false,
                WordWrap = true
            };

            AppendSection(rtb, "১. Discord / গেমে সাউন্ড ও গান শোনানোর মূল সেটআপ",
                "• প্রথমে পিসিতে ফ্রি সফটওয়্যার VB-CABLE (Virtual Audio Device) ইনস্টল করুন এবং Soundpad-এ 'Refresh' বাটনে চাপ দিন।\n" +
                "• Soundpad-এর 'SPEAKERS' ড্রপডাউনে আপনার হেডফোন বা স্পিকার সিলেক্ট রাখুন (যাতে আপনি নিজে শুনতে পান)।\n" +
                "• 'VIRTUAL MIC' ড্রপডাউনে 'CABLE Input' সিলেক্ট করুন।\n" +
                "• Discord বা গেমের Voice Settings-এ গিয়ে Input Device (Mic) হিসেবে 'CABLE Output' সিলেক্ট করুন।\n");

            AppendSection(rtb, "২. নিজের কথা যেন ডিসকর্ডে শোনা যায় এবং ইকো না হয় (মাইক সেটিং)",
                "• Windows Control Panel → Sound → Recording ট্যাবে যান।\n" +
                "• আপনার আসল Microphone-এ রাইট-ক্লিক → Properties → Listen ট্যাবে গিয়ে 'Listen to this device' অবশ্যই আনটিক (OFF) রাখুন।\n" +
                "• Soundpad-এর 'MIC INPUT' ড্রপডাউনে আপনার আসল মাইক্রোফোন সিলেক্ট করুন এবং 'Mic ON (Discord)' টিক দিয়ে রাখুন।\n" +
                "• Discord-এ Input Device হিসেবে 'CABLE Output' সিলেক্ট রাখুন (তাহলে আপনার কথা + সাউন্ডবোর্ড + লাইভ অডিও সব একসাথে যাবে)।\n");

            AppendSection(rtb, "৩. YouTube / TikTok / ওয়েবসাইটের গান লাইভ শোনানো",
                "• 'LIVE ONLINE AUDIO' বক্সের '● Go Live: OFF' বাটনে ক্লিক করে '■ LIVE ON' করুন।\n" +
                "• কথা বলার পাশাপাশি গান শোনাতে 'Mic ON (Discord)' টিক দিয়ে রাখুন।\n" +
                "• এবার ব্রাউজারে YouTube, TikTok বা যেকোনো ওয়েবসাইটে গান চালালে আপনি এবং Discord/গেমের সবাই একসাথে শুনতে পাবে। LEVEL মিটারে সাউন্ডের সিগন্যাল দেখা যাবে।\n");

            AppendSection(rtb, "৪. ভয়েস ফোল্ডার, নিকনেম ও রেকর্ডার ব্যবহার",
                "• বাম পাশের 'FOLDERS' বক্সে '+ New' দিয়ে আলাদা ফোল্ডার বানাতে পারবেন।\n" +
                "• যেকোনো ফোল্ডার সিলেক্ট করে '+ Add Sounds', 'Record Mic' বা Drag & Drop করলে সাউন্ড ওই ফোল্ডারে সেভ হবে।\n" +
                "• 'Record Mic' দিয়ে ভয়েস রেকর্ড করে থামালে সাথে সাথে নিকনেম দেওয়ার অপশন আসবে।\n" +
                "• যেকোনো ভয়েসে ক্লিক করলে নিচে কোন ফোল্ডারে আছে তা দেখা যাবে এবং 'Go to Folder' দিয়ে সরাসরি সেই ফোল্ডারে যাওয়া যাবে।\n");

            AppendSection(rtb, "৫. কিবোর্ড শর্টকাট (Hotkeys)",
                "• যেকোনো সাউন্ডে রাইট-ক্লিক → 'Set Hotkey...' থেকে F1–F12, NumPad বা Ctrl+1 ইত্যাদি সেট করা যায়।\n" +
                "• গেম বা Discord চলাকালেও হটকি কাজ করবে। 'Esc' চাপলে সব সাউন্ড সাথে সাথে বন্ধ হয়ে যাবে।\n");

            rtb.SelectionStart = 0;
            rtb.SelectionLength = 0;
            card.Controls.Add(rtb);

            DoubleBufferedPanel footer = new DoubleBufferedPanel
            {
                Dock = DockStyle.Bottom,
                Height = 52,
                BackColor = Theme.BgWindow,
                Padding = new Padding(14, 6, 14, 12)
            };

            RoundedButton btnClose = new RoundedButton
            {
                Text = "Close",
                BaseColor = Theme.AccentBlue,
                HoverColor = Theme.AccentBlueHover,
                Size = new Size(96, 32),
                Dock = DockStyle.Right
            };
            btnClose.Click += delegate { Close(); };
            footer.Controls.Add(btnClose);

            Controls.Add(outer);
            Controls.Add(footer);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try
            {
                int useDark = 1;
                if (DwmSetWindowAttribute(Handle, 20, ref useDark, sizeof(int)) != 0)
                    DwmSetWindowAttribute(Handle, 19, ref useDark, sizeof(int));
                int captionColor = 0x00141414;
                int textColor = 0x00FFFFFF;
                DwmSetWindowAttribute(Handle, 35, ref captionColor, sizeof(int));
                DwmSetWindowAttribute(Handle, 36, ref textColor, sizeof(int));
            }
            catch { }
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        private static void AppendSection(RichTextBox rtb, string heading, string body)
        {
            rtb.SelectionFont = new Font("Nirmala UI", 10.5f, FontStyle.Bold);
            rtb.SelectionColor = Theme.AccentBlue;
            rtb.AppendText(heading + "\n");

            rtb.SelectionFont = new Font("Nirmala UI", 9.5f, FontStyle.Regular);
            rtb.SelectionColor = Theme.TextPrimary;
            rtb.AppendText(body + "\n");
        }
    }

    public class HotkeyCaptureDialog : Form
    {
        public string SelectedHotkey { get; private set; }
        private readonly Label _lblKey;

        public HotkeyCaptureDialog(string soundName, string currentHotkey)
        {
            SelectedHotkey = currentHotkey ?? string.Empty;

            Text = "Set Hotkey";
            Size = new Size(350, 185);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false;
            MinimizeBox = false;
            BackColor = Theme.BgCard;
            ForeColor = Theme.TextPrimary;
            KeyPreview = true;

            Label lblTitle = new Label
            {
                Text = "Press any key or combo for:\n" + soundName,
                Location = new Point(18, 14),
                Size = new Size(300, 38),
                Font = new Font("Segoe UI", 9.5f)
            };

            _lblKey = new Label
            {
                Text = string.IsNullOrEmpty(SelectedHotkey) ? "(None)" : SelectedHotkey,
                Location = new Point(18, 60),
                Size = new Size(298, 34),
                TextAlign = ContentAlignment.MiddleCenter,
                BackColor = Theme.BgElevated,
                Font = new Font("Segoe UI Semibold", 11f)
            };

            RoundedButton btnClear = new RoundedButton
            {
                Text = "Clear",
                BaseColor = Theme.BgElevated,
                HoverColor = Theme.BgHover,
                Location = new Point(18, 106),
                Size = new Size(80, 30)
            };
            btnClear.Click += delegate
            {
                SelectedHotkey = string.Empty;
                _lblKey.Text = "(None)";
            };

            RoundedButton btnOk = new RoundedButton
            {
                Text = "Save",
                BaseColor = Theme.AccentBlue,
                HoverColor = Theme.AccentBlueHover,
                Location = new Point(236, 106),
                Size = new Size(80, 30)
            };
            btnOk.Click += delegate { DialogResult = DialogResult.OK; Close(); };

            Controls.AddRange(new Control[] { lblTitle, _lblKey, btnClear, btnOk });
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            e.SuppressKeyPress = true;
            string formatted = HotkeyManager.FormatHotkey(e.KeyCode, e.Control, e.Alt, e.Shift);
            if (!string.IsNullOrEmpty(formatted))
            {
                SelectedHotkey = formatted;
                _lblKey.Text = formatted;
            }
            base.OnKeyDown(e);
        }
    }
}
