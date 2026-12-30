// © 2026 Y Hoysala Patel. All rights reserved.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Media;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Automation;
using System.Windows.Forms;

namespace BreakRoomBrawlDesktop
{
    static class Program
    {
        [DllImport("user32.dll")]
        static extern bool SetProcessDPIAware();

        private static Mutex _singleInstanceMutex;

        [STAThread]
        static void Main()
        {
            bool createdNew;
            _singleInstanceMutex = new Mutex(true, "BreakRoomBrawlDesktopSingleton", out createdNew);
            if (!createdNew) return;

            try { SetProcessDPIAware(); } catch { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new OverlayForm());
            GC.KeepAlive(_singleInstanceMutex);
        }
    }

    // Pure in-memory procedural WAV synthesizer — zero external audio files!
    static class SynthSfx
    {
        private static Dictionary<string, byte[]> _clips = new Dictionary<string, byte[]>();
        private static bool _initialized;

        public static bool Enabled = true;

        public static void Init()
        {
            if (_initialized) return;
            _initialized = true;
            _clips["jab"] = MakeTone(210, 80, 0.075f, 0.16f, "noise_mix");
            _clips["kick"] = MakeTone(145, 52, 0.12f, 0.22f, "noise_mix");
            _clips["block"] = MakeTone(580, 380, 0.07f, 0.13f, "square");
            _clips["parry"] = MakeTone(920, 1280, 0.14f, 0.18f, "sine");
            _clips["throw"] = MakeTone(360, 680, 0.09f, 0.11f, "noise_mix");
            _clips["airplane"] = MakeTone(520, 340, 0.11f, 0.09f, "sine");
            _clips["dash"] = MakeTone(280, 520, 0.08f, 0.09f, "noise");
            _clips["samosa"] = MakeChord(new double[] { 523.25, 659.25, 783.99 }, 0.18f, 0.14f);
            _clips["ko"] = MakeTone(165, 42, 0.26f, 0.22f, "noise_mix");
            _clips["clash"] = MakeTone(760, 1140, 0.11f, 0.16f, "square");
            _clips["event"] = MakeChord(new double[] { 440, 554.37, 659.25 }, 0.20f, 0.10f);
            _clips["bounce"] = MakeTone(220, 110, 0.08f, 0.12f, "sine");
        }

        public static void Play(string name)
        {
            if (!Enabled || !_clips.ContainsKey(name)) return;
            try
            {
                var data = _clips[name];
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    try
                    {
                        using (var ms = new MemoryStream(data))
                        using (var sp = new SoundPlayer(ms))
                        {
                            sp.PlaySync();
                        }
                    }
                    catch { }
                });
            }
            catch { }
        }

        private static byte[] MakeTone(double fStart, double fEnd, float duration, float vol, string mode)
        {
            int sr = 22050;
            int samples = Math.Max(64, (int)(sr * duration));
            var pcm = new short[samples];
            var rng = new Random((int)(fStart * 31 + fEnd * 7));
            double phase = 0;

            for (int i = 0; i < samples; i++)
            {
                float t = (float)i / samples;
                double freq = fStart + (fEnd - fStart) * t;
                phase += (2.0 * Math.PI * freq) / sr;
                float env = (float)Math.Pow(1.0 - t, 1.8) * Math.Min(1f, i / 40f);
                double s;
                if (mode == "square") s = Math.Sin(phase) >= 0 ? 0.65 : -0.65;
                else if (mode == "noise") s = rng.NextDouble() * 2.0 - 1.0;
                else if (mode == "noise_mix") s = Math.Sin(phase) * 0.62 + (rng.NextDouble() * 2.0 - 1.0) * 0.38;
                else s = Math.Sin(phase);
                pcm[i] = (short)Math.Max(-32000, Math.Min(32000, s * env * vol * 32767));
            }
            return WrapWav(pcm, sr);
        }

        private static byte[] MakeChord(double[] freqs, float duration, float vol)
        {
            int sr = 22050;
            int samples = Math.Max(64, (int)(sr * duration));
            var pcm = new short[samples];
            for (int i = 0; i < samples; i++)
            {
                float t = (float)i / samples;
                float env = (float)Math.Pow(1.0 - t, 1.4) * Math.Min(1f, i / 80f);
                double sum = 0;
                for (int k = 0; k < freqs.Length; k++)
                {
                    double startAt = k * 0.14;
                    if (t >= startAt)
                        sum += Math.Sin(2.0 * Math.PI * freqs[k] * i / sr);
                }
                pcm[i] = (short)Math.Max(-32000, Math.Min(32000, (sum / freqs.Length) * env * vol * 32767));
            }
            return WrapWav(pcm, sr);
        }

        private static byte[] WrapWav(short[] pcm, int sr)
        {
            using (var ms = new MemoryStream())
            using (var bw = new BinaryWriter(ms))
            {
                int dataLen = pcm.Length * 2;
                bw.Write(Encoding.ASCII.GetBytes("RIFF"));
                bw.Write(36 + dataLen);
                bw.Write(Encoding.ASCII.GetBytes("WAVE"));
                bw.Write(Encoding.ASCII.GetBytes("fmt "));
                bw.Write(16);
                bw.Write((short)1);
                bw.Write((short)1);
                bw.Write(sr);
                bw.Write(sr * 2);
                bw.Write((short)2);
                bw.Write((short)16);
                bw.Write(Encoding.ASCII.GetBytes("data"));
                bw.Write(dataLen);
                for (int i = 0; i < pcm.Length; i++) bw.Write(pcm[i]);
                return ms.ToArray();
            }
        }
    }

    // Source type: 0 = window edge, 1 = inner UI element, 2 = desktop icon, 3 = visual contrast edge
    struct Ledge { public int X1, X2, Y, Kind; }
    // Visible vertical side edge of an open window (for wall-jumps & wall-bounces!)
    struct Wall { public int X, Y1, Y2; }

    class Particle
    {
        public float X, Y, Vx, Vy, Size, Life, MaxLife, Grav;
        public bool IsLine;
        public Color Col;
    }

    class ShockRing
    {
        public float X, Y, R, MaxR, Life, MaxLife;
        public Color Col;
    }

    class Afterimage
    {
        public float X, Y, Life, MaxLife, Tilt;
        public int Facing;
        public Color Col;
    }

    class Projectile
    {
        public int Owner;
        public string Kind; // "stapler" | "airplane" | "rubber" | "coffee"
        public float X, Y, Vx, Vy, Angle, Life, Dmg, BlkDmg, KbX, KbY, Stun;
        public int BouncesLeft;
    }

    class Samosa
    {
        public float X, Y, Vy, Age;
        public bool Landed;
    }

    class InputState
    {
        public bool Left, Right, Jump, Jet, Block, Dash, Jab, Kick, Special;
    }

    class Fighter
    {
        public int Slot;
        public float X, Y, Vx, Vy;
        public int Facing;
        public Color Col;
        public string Weapon = "stapler"; // "stapler" | "airplane" | "rubber" | "coffee"
        public bool Grounded, OnPlatform;
        public float DropTimer, HoldDownTime, AirTime;
        public float CoyoteTimer, JumpBufferTimer;
        public float JetFuel;
        public bool JetActive;
        public float Hp;
        public bool ThrowReady;
        public float ThrowCooldown, ThrowMaxCooldown = 5.0f;
        public bool Blocking;
        public float BlockTime;
        public float DashTimer, DashCooldown;
        public int DashDir;
        public float InvulnTimer;
        public float StunTimer, SlowTimer, HitFlash;
        public float SquashX = 1f, SquashY = 1f;
        public float KoAngle, KoSpin;
        public bool KoBounced;
        public float WallCooldown;
        public int Wins;
        public string AttackType;
        public float AttackTimer;
        public bool AttackDone;
        public string Action = "idle";
        public float AnimTime;
        public bool PrevJump, PrevDash, PrevSpecial, PrevJab, PrevKick;
    }

    class BotAI
    {
        public string Diff = "normal";
        public float Timer, Drop;
        public int Dir;
        public bool Blk, Jump, Jet, Climbing, Release;
        public string Act;
    }

    class TapDetector
    {
        private readonly float _windowSec;
        private float _timer;
        private bool _pending;
        public bool QueuedJab;
        public bool QueuedKick;

        public TapDetector(float windowSec = 0.19f) { _windowSec = windowSec; }

        public void Press()
        {
            if (_pending) { _pending = false; _timer = 0f; QueuedKick = true; }
            else { _pending = true; _timer = _windowSec; }
        }

        public void Update(float dt)
        {
            if (!_pending) return;
            _timer -= dt;
            if (_timer <= 0f) { _pending = false; QueuedJab = true; }
        }

        public void Reset() { _pending = false; _timer = 0f; QueuedJab = false; QueuedKick = false; }
    }

    class OverlayForm : Form
    {
        const int WS_EX_LAYERED = 0x00080000;
        const int WS_EX_TRANSPARENT = 0x00000020;
        const int WS_EX_TOPMOST = 0x00000008;
        const int WS_EX_TOOLWINDOW = 0x00000080;
        const int WS_EX_NOACTIVATE = 0x08000000;
        const int GWL_EXSTYLE = -20;
        const int WM_HOTKEY = 0x0312;
        const int HOTKEY_ID = 0x4242;
        const uint MOD_ALT = 0x0001;
        const uint MOD_NOREPEAT = 0x4000;
        const int ULW_ALPHA = 2;
        const byte AC_SRC_OVER = 0;
        const byte AC_SRC_ALPHA = 1;
        const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
        const int DWMWA_CLOAKED = 14;
        static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        const uint SWP_NOSIZE = 0x0001;
        const uint SWP_NOMOVE = 0x0002;
        const uint SWP_NOACTIVATE = 0x0010;

        delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] struct SIZE { public int CX, CY; }
        [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }

        [DllImport("user32.dll", SetLastError = true)]
        static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize, IntPtr hdcSrc, ref POINT pprSrc, int crKey, ref BLENDFUNCTION pblend, int dwFlags);
        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hWnd);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr hDC);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr hDC);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr hDC, IntPtr hObject);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr hObject);
        [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
        [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hWnd, int id);
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vKey);
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hWnd);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll", CharSet = CharSet.Auto)] static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);
        [DllImport("user32.dll", CharSet = CharSet.Auto)] static extern IntPtr FindWindowEx(IntPtr hwndParent, IntPtr hwndChildAfter, string lpszClass, string lpszWindow);
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr hWnd, int nIndex);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hWnd, int dwAttribute, out RECT pvAttribute, int cbAttribute);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hWnd, int dwAttribute, out int pvAttribute, int cbAttribute);

        const float DT = 1f / 60f;
        const float BASE_GRAVITY = 1720f;
        const float BASE_MOVE_SPEED = 310f;
        const float JUMP_VY = -660f;
        const float COYOTE_SEC = 0.10f;
        const float JUMP_BUF_SEC = 0.12f;
        const float PARRY_WINDOW_SEC = 0.16f;
        const float JET_MAX_FUEL = 2.0f;
        const float JET_THRUST = 2950f;
        const float JET_MAX_RISE = -560f;
        const float JET_REFILL = 2.4f;
        const float DASH_SPEED = 690f;
        const float DASH_DUR = 0.14f;
        const float DASH_CD = 0.85f;
        const float DROP_HOLD_SEC = 0.22f;
        const float HALF_W = 10f;
        const float HEIGHT = 48f;
        const float SAMOSA_INTERVAL = 20f;
        const float CHAOS_INTERVAL = 28f;

        static readonly string[] PALETTE_NAMES = { "Muted Red", "Slate Grey", "Muted Blue", "Muted Green", "Muted Amber", "Light Chalk" };
        static readonly string[] PALETTE_HEX = { "#b83232", "#7c858e", "#3282b8", "#4c8f6f", "#b5883c", "#c8cdd4" };

        private readonly Color _amber = ColorTranslator.FromHtml("#d4a84f");
        private readonly Color _chalk = ColorTranslator.FromHtml("#c8cdd4");
        private readonly Color _healGreen = ColorTranslator.FromHtml("#5a9a76");
        private readonly Color _coffee = ColorTranslator.FromHtml("#7a4b2a");

        private string _dataDir;
        private string _settingsPath;
        private string _statsPath;

        // Persistent settings
        private string _mode = "bot"; // "bot" | "local" | "demo"
        private string _diff = "normal";
        private string _p1Hex = "#b83232";
        private string _p2Hex = "#7c858e";
        private string _p1Weapon = "stapler";
        private string _p2Weapon = "stapler";
        private byte _opacity = 255;
        private bool _soundOn = true;
        private bool _chaosOn = true;
        private bool _autoHideFs = false; // Opt-in so maximized browsers/editors stay playable!
        private bool _showLedges = false;
        private bool _scanInsideApps = true;
        private bool _visualScan = false; // Optional local-RAM contrast scan for PDFs/canvas apps (OFF by default for privacy)
        private bool _showScore = true;
        private int _monitorIdx = 0;

        // Persistent stats
        private int _statRounds, _statParries, _statSamosas, _statThrows, _statClashes;

        private Bitmap _frameBmp;
        private Graphics _g;
        private Font _noteFont;
        private System.Windows.Forms.Timer _gameTimer;
        private System.Windows.Forms.Timer _scanTimer;
        private NotifyIcon _tray;
        private ToolStripMenuItem _toggleItem, _ledgesItem, _insideItem, _visualItem, _soundItem, _chaosItem, _autoFsItem, _scoreItem;
        private ToolStripMenuItem _modeBotItem, _mode2pItem, _modeDemoItem;

        private bool _active = true;
        private bool _hiddenByFullscreen = false;
        private volatile bool _exiting = false;
        private volatile List<Ledge> _innerLedges = new List<Ledge>();
        private Thread _uiaThread;
        private int _screenX, _screenY, _sw, _sh, _leftBound, _rightBound, _topBound, _floorY;
        private int _zRefreshTick = 0;

        private List<Ledge> _ledges = new List<Ledge>();
        private List<Wall> _walls = new List<Wall>();
        private string _lastWinSig = "";
        private Fighter[] _fighters = new Fighter[2];
        private BotAI _bot0 = new BotAI();
        private BotAI _bot1 = new BotAI();
        private List<Projectile> _projectiles = new List<Projectile>();
        private List<Particle> _particles = new List<Particle>();
        private List<ShockRing> _rings = new List<ShockRing>();
        private List<Afterimage> _afterimages = new List<Afterimage>();
        private Samosa _samosa;
        private float _samosaTimer = SAMOSA_INTERVAL * 0.55f;

        // Subtle chaos event state
        private string _activeChaos = null; // null | "lowgrav" | "turbo"
        private float _chaosActiveTimer = 0f;
        private float _chaosNextTimer = CHAOS_INTERVAL;
        private string _subtleToast = null;
        private float _toastTimer = 0f;

        private Random _rng = new Random();
        private float _hitstopTimer = 0f;
        private float _resetDelay = 0f;
        private int _tick = 0;

        private bool _prevSpace, _prevC, _prevEsc;
        private TapDetector _p1Space = new TapDetector(0.19f);
        private TapDetector _p2C = new TapDetector(0.19f);

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
                return cp;
            }
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        public OverlayForm()
        {
            _dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BreakRoomBrawl");
            _settingsPath = Path.Combine(_dataDir, "settings.txt");
            _statsPath = Path.Combine(_dataDir, "stats.txt");
            LoadSettingsAndStats();

            SynthSfx.Init();
            SynthSfx.Enabled = _soundOn;

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            _noteFont = new Font("Segoe UI", 9f, FontStyle.Regular);

            ApplyMonitorBounds();
            InitFighters();
            BuildTrayMenu();
            ScanOpenWindows();

            RegisterHotKey(Handle, HOTKEY_ID, MOD_ALT | MOD_NOREPEAT, (uint)Keys.B);

            _gameTimer = new System.Windows.Forms.Timer { Interval = 16 };
            _gameTimer.Tick += OnGameTick;
            _gameTimer.Start();

            _scanTimer = new System.Windows.Forms.Timer { Interval = 320 };
            _scanTimer.Tick += (s, e) =>
            {
                CheckFullscreenAutoHide();
                if (_active && !_hiddenByFullscreen) ScanOpenWindows();
            };
            _scanTimer.Start();

            // Background UI Automation thread scans buttons, tabs, bars & content INSIDE the active window!
            _uiaThread = new Thread(UiaScanLoop) { IsBackground = true, Priority = ThreadPriority.BelowNormal };
            _uiaThread.Start();
        }

        private void ApplyMonitorBounds()
        {
            Screen[] screens = Screen.AllScreens;
            if (_monitorIdx < 0 || _monitorIdx >= screens.Length) _monitorIdx = 0;
            Screen sc = screens[_monitorIdx];
            Rectangle bounds = sc.Bounds;
            Rectangle work = sc.WorkingArea;

            _screenX = bounds.X;
            _screenY = bounds.Y;
            _sw = bounds.Width;
            _sh = bounds.Height;
            Bounds = bounds;

            _leftBound = work.Left - _screenX;
            _rightBound = work.Right - _screenX;
            _topBound = work.Top - _screenY;
            _floorY = work.Bottom - _screenY - 2;

            if (_g != null) _g.Dispose();
            if (_frameBmp != null) _frameBmp.Dispose();
            _frameBmp = new Bitmap(_sw, _sh, PixelFormat.Format32bppPArgb);
            _g = Graphics.FromImage(_frameBmp);
            _g.SmoothingMode = SmoothingMode.AntiAlias;
        }

        private void LoadSettingsAndStats()
        {
            try
            {
                if (File.Exists(_settingsPath))
                {
                    foreach (var line in File.ReadAllLines(_settingsPath))
                    {
                        var kv = line.Split(new[] { '=' }, 2);
                        if (kv.Length != 2) continue;
                        string k = kv[0].Trim(), v = kv[1].Trim();
                        if (k == "mode") _mode = v;
                        else if (k == "diff") _diff = v;
                        else if (k == "p1Hex") _p1Hex = v;
                        else if (k == "p2Hex") _p2Hex = v;
                        else if (k == "p1Weapon") _p1Weapon = v;
                        else if (k == "p2Weapon") _p2Weapon = v;
                        else if (k == "opacity") { byte op; if (byte.TryParse(v, out op)) _opacity = op; }
                        else if (k == "sound") _soundOn = v == "1";
                        else if (k == "chaos") _chaosOn = v == "1";
                        else if (k == "autoFs") _autoHideFs = v == "1";
                        else if (k == "inside") _scanInsideApps = v == "1";
                        else if (k == "visual") _visualScan = v == "1";
                        else if (k == "score") _showScore = v == "1";
                        else if (k == "monitor") { int m; if (int.TryParse(v, out m)) _monitorIdx = m; }
                    }
                }
                if (File.Exists(_statsPath))
                {
                    foreach (var line in File.ReadAllLines(_statsPath))
                    {
                        var kv = line.Split(new[] { '=' }, 2);
                        if (kv.Length != 2) continue;
                        int val;
                        if (!int.TryParse(kv[1], out val)) continue;
                        if (kv[0] == "rounds") _statRounds = val;
                        else if (kv[0] == "parries") _statParries = val;
                        else if (kv[0] == "samosas") _statSamosas = val;
                        else if (kv[0] == "throws") _statThrows = val;
                        else if (kv[0] == "clashes") _statClashes = val;
                    }
                }
            }
            catch { }
        }

        private void SaveSettings()
        {
            try
            {
                Directory.CreateDirectory(_dataDir);
                File.WriteAllText(_settingsPath,
                    "mode=" + _mode + "\n" +
                    "diff=" + _diff + "\n" +
                    "p1Hex=" + _p1Hex + "\n" +
                    "p2Hex=" + _p2Hex + "\n" +
                    "p1Weapon=" + _p1Weapon + "\n" +
                    "p2Weapon=" + _p2Weapon + "\n" +
                    "opacity=" + _opacity + "\n" +
                    "sound=" + (_soundOn ? "1" : "0") + "\n" +
                    "chaos=" + (_chaosOn ? "1" : "0") + "\n" +
                    "autoFs=" + (_autoHideFs ? "1" : "0") + "\n" +
                    "inside=" + (_scanInsideApps ? "1" : "0") + "\n" +
                    "visual=" + (_visualScan ? "1" : "0") + "\n" +
                    "score=" + (_showScore ? "1" : "0") + "\n" +
                    "monitor=" + _monitorIdx + "\n");
            }
            catch { }
        }

        private void SaveStats()
        {
            try
            {
                Directory.CreateDirectory(_dataDir);
                File.WriteAllText(_statsPath,
                    "rounds=" + _statRounds + "\n" +
                    "parries=" + _statParries + "\n" +
                    "samosas=" + _statSamosas + "\n" +
                    "throws=" + _statThrows + "\n" +
                    "clashes=" + _statClashes + "\n");
            }
            catch { }
        }

        private static float GetWeaponCooldown(string w)
        {
            if (w == "airplane") return 3.5f;
            if (w == "rubber") return 3.0f;
            if (w == "coffee") return 5.0f;
            return 5.0f;
        }

        private void InitFighters()
        {
            _fighters[0] = MakeFighter(0, _leftBound + (_rightBound - _leftBound) * 0.3f, _floorY, ColorTranslator.FromHtml(_p1Hex), _p1Weapon, 1);
            _fighters[1] = MakeFighter(1, _leftBound + (_rightBound - _leftBound) * 0.7f, _floorY, ColorTranslator.FromHtml(_p2Hex), _p2Weapon, -1);
            _projectiles.Clear();
            _particles.Clear();
            _rings.Clear();
            _afterimages.Clear();
            _samosa = null;
            _samosaTimer = SAMOSA_INTERVAL * 0.55f;
            _activeChaos = null;
            _chaosActiveTimer = 0f;
            _chaosNextTimer = CHAOS_INTERVAL;
            _subtleToast = null;
            _toastTimer = 0f;
            _hitstopTimer = 0f;
            _resetDelay = 0f;
            _bot0 = new BotAI { Diff = _diff };
            _bot1 = new BotAI { Diff = _diff };
            _p1Space.Reset();
            _p2C.Reset();
        }

        private Fighter MakeFighter(int slot, float x, float y, Color col, string weapon, int facing)
        {
            return new Fighter
            {
                Slot = slot, X = x, Y = y, Col = col, Weapon = weapon, Facing = facing,
                Grounded = true, JetFuel = JET_MAX_FUEL, Hp = 100f,
                ThrowReady = true, ThrowCooldown = 0f, ThrowMaxCooldown = GetWeaponCooldown(weapon),
                SquashX = 1f, SquashY = 1f
            };
        }

        private void ResetRound()
        {
            float span = _rightBound - _leftBound;
            float[] xs = { _leftBound + span * 0.3f, _leftBound + span * 0.7f };
            for (int i = 0; i < 2; i++)
            {
                var f = _fighters[i];
                f.X = xs[i]; f.Y = _floorY; f.Vx = 0; f.Vy = 0;
                f.Facing = i == 0 ? 1 : -1;
                f.Grounded = true; f.OnPlatform = false;
                f.DropTimer = 0; f.HoldDownTime = 0; f.AirTime = 0;
                f.CoyoteTimer = 0; f.JumpBufferTimer = 0;
                f.JetFuel = JET_MAX_FUEL; f.JetActive = false;
                f.Hp = 100f;
                f.ThrowMaxCooldown = GetWeaponCooldown(f.Weapon);
                f.ThrowReady = true; f.ThrowCooldown = 0f;
                f.Blocking = false; f.BlockTime = 0;
                f.DashTimer = 0; f.DashCooldown = 0; f.InvulnTimer = 0;
                f.StunTimer = 0; f.SlowTimer = 0; f.HitFlash = 0; f.AttackType = null;
                f.SquashX = 1f; f.SquashY = 1f;
                f.KoAngle = 0; f.KoSpin = 0; f.KoBounced = false;
                f.WallCooldown = 0; f.Action = "idle";
            }
            _projectiles.Clear();
            _rings.Clear();
            _afterimages.Clear();
            _samosa = null;
            _samosaTimer = SAMOSA_INTERVAL * 0.55f;
            _activeChaos = null;
            _chaosActiveTimer = 0f;
            _hitstopTimer = 0f;
            _resetDelay = 0f;
            _bot0.Climbing = false; _bot1.Climbing = false;
            _bot0.Drop = 0; _bot1.Drop = 0;
            _p1Space.Reset(); _p2C.Reset();
        }

        private void ShowNote(string text, float sec = 1.6f)
        {
            _subtleToast = text;
            _toastTimer = sec;
        }

        private void BuildTrayMenu()
        {
            var menu = new ContextMenuStrip();
            _toggleItem = new ToolStripMenuItem("Hide Overlay (Alt+B)", null, (s, e) => ToggleActive());
            menu.Items.Add(_toggleItem);
            menu.Items.Add(new ToolStripSeparator());

            var modeMenu = new ToolStripMenuItem("Mode");
            _modeBotItem = new ToolStripMenuItem("Play vs Bot", null, (s, e) => SetMode("bot"));
            _mode2pItem = new ToolStripMenuItem("Local 2P", null, (s, e) => SetMode("local"));
            _modeDemoItem = new ToolStripMenuItem("Demo (Bot vs Bot)", null, (s, e) => SetMode("demo"));
            modeMenu.DropDownItems.AddRange(new ToolStripItem[] { _modeBotItem, _mode2pItem, _modeDemoItem });
            menu.Items.Add(modeMenu);

            var diffMenu = new ToolStripMenuItem("Bot Level");
            diffMenu.DropDownItems.Add("Easy", null, (s, e) => SetDiff("easy"));
            diffMenu.DropDownItems.Add("Normal", null, (s, e) => SetDiff("normal"));
            diffMenu.DropDownItems.Add("Boss", null, (s, e) => SetDiff("hard"));
            menu.Items.Add(diffMenu);

            var w1Menu = new ToolStripMenuItem("P1 Weapon");
            var w2Menu = new ToolStripMenuItem("P2 Weapon");
            string[] wIds = { "stapler", "airplane", "rubber", "coffee" };
            string[] wLabels = { "Stapler (16 dmg, 5s)", "Paper Airplane (11 dmg, 3.5s)", "Rubber Band (10 dmg, bounces, 3s)", "Coffee Splash (3x6 dmg, slows, 5s)" };
            for (int i = 0; i < wIds.Length; i++)
            {
                string wid = wIds[i];
                w1Menu.DropDownItems.Add(wLabels[i], null, (s, e) => { _p1Weapon = wid; _fighters[0].Weapon = wid; _fighters[0].ThrowMaxCooldown = GetWeaponCooldown(wid); _fighters[0].ThrowReady = true; _fighters[0].ThrowCooldown = 0; SaveSettings(); ShowNote("P1: " + wid); });
                w2Menu.DropDownItems.Add(wLabels[i], null, (s, e) => { _p2Weapon = wid; _fighters[1].Weapon = wid; _fighters[1].ThrowMaxCooldown = GetWeaponCooldown(wid); _fighters[1].ThrowReady = true; _fighters[1].ThrowCooldown = 0; SaveSettings(); ShowNote("P2: " + wid); });
            }
            menu.Items.Add(w1Menu);
            menu.Items.Add(w2Menu);

            var c1Menu = new ToolStripMenuItem("P1 Color");
            var c2Menu = new ToolStripMenuItem("P2 Color");
            for (int i = 0; i < PALETTE_HEX.Length; i++)
            {
                string hx = PALETTE_HEX[i];
                string nm = PALETTE_NAMES[i] + " (" + hx + ")";
                c1Menu.DropDownItems.Add(nm, null, (s, e) => { _p1Hex = hx; _fighters[0].Col = ColorTranslator.FromHtml(hx); SaveSettings(); });
                c2Menu.DropDownItems.Add(nm, null, (s, e) => { _p2Hex = hx; _fighters[1].Col = ColorTranslator.FromHtml(hx); SaveSettings(); });
            }
            menu.Items.Add(c1Menu);
            menu.Items.Add(c2Menu);

            if (Screen.AllScreens.Length > 1)
            {
                var monMenu = new ToolStripMenuItem("Monitor");
                for (int i = 0; i < Screen.AllScreens.Length; i++)
                {
                    int idx = i;
                    monMenu.DropDownItems.Add("Monitor " + (i + 1), null, (s, e) =>
                    {
                        _monitorIdx = idx;
                        ApplyMonitorBounds();
                        ResetRound();
                        ScanOpenWindows();
                        SaveSettings();
                    });
                }
                menu.Items.Add(monMenu);
            }

            menu.Items.Add(new ToolStripSeparator());

            var opMenu = new ToolStripMenuItem("Opacity");
            opMenu.DropDownItems.Add("100%", null, (s, e) => { _opacity = 255; SaveSettings(); });
            opMenu.DropDownItems.Add("75%", null, (s, e) => { _opacity = 191; SaveSettings(); });
            opMenu.DropDownItems.Add("50%", null, (s, e) => { _opacity = 128; SaveSettings(); });
            opMenu.DropDownItems.Add("30%", null, (s, e) => { _opacity = 77; SaveSettings(); });
            menu.Items.Add(opMenu);

            _soundItem = new ToolStripMenuItem("Sound Effects", null, (s, e) =>
            {
                _soundOn = !_soundOn;
                SynthSfx.Enabled = _soundOn;
                _soundItem.Checked = _soundOn;
                SaveSettings();
            }) { Checked = _soundOn };
            menu.Items.Add(_soundItem);

            _chaosItem = new ToolStripMenuItem("Chaos Events", null, (s, e) =>
            {
                _chaosOn = !_chaosOn;
                _chaosItem.Checked = _chaosOn;
                if (!_chaosOn) { _activeChaos = null; _chaosActiveTimer = 0; }
                SaveSettings();
            }) { Checked = _chaosOn };
            menu.Items.Add(_chaosItem);

            _scoreItem = new ToolStripMenuItem("Show Score Dots", null, (s, e) =>
            {
                _showScore = !_showScore;
                _scoreItem.Checked = _showScore;
                SaveSettings();
            }) { Checked = _showScore };
            menu.Items.Add(_scoreItem);

            _autoFsItem = new ToolStripMenuItem("Auto-Hide on Fullscreen", null, (s, e) =>
            {
                _autoHideFs = !_autoHideFs;
                _autoFsItem.Checked = _autoHideFs;
                SaveSettings();
            }) { Checked = _autoHideFs };
            menu.Items.Add(_autoFsItem);

            _insideItem = new ToolStripMenuItem("Scan Inside Apps", null, (s, e) =>
            {
                _scanInsideApps = !_scanInsideApps;
                _insideItem.Checked = _scanInsideApps;
                if (!_scanInsideApps) _innerLedges = new List<Ledge>();
                SaveSettings();
            }) { Checked = _scanInsideApps };
            menu.Items.Add(_insideItem);

            _visualItem = new ToolStripMenuItem("Visual Edge Scan (PDF/Canvas)", null, (s, e) =>
            {
                _visualScan = !_visualScan;
                _visualItem.Checked = _visualScan;
                SaveSettings();
            }) { Checked = _visualScan };
            menu.Items.Add(_visualItem);

            _ledgesItem = new ToolStripMenuItem("Show Window Ledges", null, (s, e) =>
            {
                _showLedges = !_showLedges;
                _ledgesItem.Checked = _showLedges;
            });
            menu.Items.Add(_ledgesItem);

            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Reset Round", null, (s, e) => { _fighters[0].Wins = 0; _fighters[1].Wins = 0; ResetRound(); });
            menu.Items.Add("Stats", null, (s, e) =>
                MessageBox.Show(
                    "Rounds played: " + _statRounds + "\n" +
                    "Perfect parries: " + _statParries + "\n" +
                    "Weapons thrown: " + _statThrows + "\n" +
                    "Projectile clashes: " + _statClashes + "\n" +
                    "Samosas grabbed: " + _statSamosas + "\n\n" +
                    "Saved locally in %AppData%\\BreakRoomBrawl",
                    "Break Room Brawl — Stats", MessageBoxButtons.OK, MessageBoxIcon.Information));

            menu.Items.Add("Controls", null, (s, e) =>
                MessageBox.Show(
                    "Alt + B : Show / Hide\n" +
                    "Esc : Instant Hide\n\n" +
                    "P1\n  A / D : Move\n  W : Jump (hold for Jet, tap at edge for Wall-Jump)\n  S : Block (tap on hit = Parry! hold on ledge to drop)\n  Left Shift : Dash (dodge frames)\n  Space : x1 Jab / x2 Kick\n  E : Throw Weapon\n\n" +
                    "P2 (2P mode)\n  Left / Right : Move\n  Up : Jump (hold for Jet)\n  Down : Block / Parry / Hold to drop\n  Right Shift : Dash\n  C : x1 Jab / x2 Kick\n  / : Throw Weapon",
                    "Break Room Brawl — Controls", MessageBoxButtons.OK, MessageBoxIcon.Information));

            menu.Items.Add("Exit", null, (s, e) => ExitApp());

            var bmp = new Bitmap(16, 16);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                using (var br = new SolidBrush(ColorTranslator.FromHtml(_p1Hex))) g.FillEllipse(br, 2, 2, 12, 12);
                using (var pen = new Pen(_chalk, 1.4f)) g.DrawEllipse(pen, 2, 2, 12, 12);
            }

            _tray = new NotifyIcon
            {
                Icon = Icon.FromHandle(bmp.GetHicon()),
                Text = "Break Room Brawl (Alt+B)",
                ContextMenuStrip = menu,
                Visible = true
            };
            _tray.DoubleClick += (s, e) => ToggleActive();
            UpdateModeChecks();
        }

        private void UpdateModeChecks()
        {
            _modeBotItem.Checked = _mode == "bot";
            _mode2pItem.Checked = _mode == "local";
            _modeDemoItem.Checked = _mode == "demo";
        }

        private void SetMode(string mode)
        {
            _mode = mode;
            UpdateModeChecks();
            SaveSettings();
            ResetRound();
            ShowNote(mode == "demo" ? "demo mode" : mode == "local" ? "2p mode" : "vs bot");
        }

        private void SetDiff(string diff)
        {
            _diff = diff;
            _bot0.Diff = diff;
            _bot1.Diff = diff;
            SaveSettings();
            ShowNote("bot: " + diff);
        }

        private void ToggleActive()
        {
            _active = !_active;
            _toggleItem.Text = _active ? "Hide Overlay (Alt+B)" : "Show Overlay (Alt+B)";
            if (_active && !_hiddenByFullscreen)
            {
                ScanOpenWindows();
                Show();
            }
            else
            {
                _g.Clear(Color.Transparent);
                PushLayeredFrame();
                Hide();
            }
        }

        private void CheckFullscreenAutoHide()
        {
            if (!_autoHideFs)
            {
                if (_hiddenByFullscreen)
                {
                    _hiddenByFullscreen = false;
                    if (_active) Show();
                }
                return;
            }

            IntPtr fg = GetForegroundWindow();
            if (fg == IntPtr.Zero || fg == Handle) return;

            var sb = new StringBuilder(64);
            GetClassName(fg, sb, sb.Capacity);
            string cls = sb.ToString();
            if (cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd")
            {
                if (_hiddenByFullscreen) { _hiddenByFullscreen = false; if (_active) Show(); }
                return;
            }

            RECT r;
            if (!GetWindowRect(fg, out r)) return;
            bool coversMonitor =
                r.Left <= _screenX + 2 && r.Top <= _screenY + 2 &&
                r.Right >= _screenX + _sw - 2 && r.Bottom >= _screenY + _sh - 2;

            if (coversMonitor && !_hiddenByFullscreen)
            {
                _hiddenByFullscreen = true;
                _g.Clear(Color.Transparent);
                PushLayeredFrame();
                Hide();
            }
            else if (!coversMonitor && _hiddenByFullscreen)
            {
                _hiddenByFullscreen = false;
                if (_active) { ScanOpenWindows(); Show(); }
            }
        }

        private void ExitApp()
        {
            _exiting = true;
            SaveSettings();
            SaveStats();
            UnregisterHotKey(Handle, HOTKEY_ID);
            _gameTimer.Stop();
            _scanTimer.Stop();
            _tray.Visible = false;
            _tray.Dispose();
            Application.Exit();
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_HOTKEY && m.WParam.ToInt32() == HOTKEY_ID)
            {
                ToggleActive();
                return;
            }
            base.WndProc(ref m);
        }

        private bool IsKeyDown(int vk) { return (GetAsyncKeyState(vk) & 0x8000) != 0; }

        // Clip a horizontal segment [x1, x2] at y against a list of front-window occluders
        private List<int[]> ClipHorizontalSegment(int x1, int x2, int y, List<RECT> occluders, int minLen)
        {
            var segs = new List<int[]> { new int[] { x1, x2 } };
            for (int o = 0; o < occluders.Count && segs.Count > 0; o++)
            {
                var occ = occluders[o];
                if (occ.Top <= y + 6 && occ.Bottom >= y - 2)
                {
                    var next = new List<int[]>();
                    for (int s = 0; s < segs.Count; s++)
                    {
                        var seg = segs[s];
                        if (occ.Right <= seg[0] || occ.Left >= seg[1]) next.Add(seg);
                        else
                        {
                            if (occ.Left - seg[0] >= minLen) next.Add(new int[] { seg[0], occ.Left });
                            if (seg[1] - occ.Right >= minLen) next.Add(new int[] { occ.Right, seg[1] });
                        }
                    }
                    segs = next;
                }
            }
            return segs;
        }

        // Clip a vertical segment [y1, y2] at x against a list of front-window occluders
        private List<int[]> ClipVerticalSegment(int x, int y1, int y2, List<RECT> occluders, int minLen)
        {
            var segs = new List<int[]> { new int[] { y1, y2 } };
            for (int o = 0; o < occluders.Count && segs.Count > 0; o++)
            {
                var occ = occluders[o];
                if (occ.Left <= x + 6 && occ.Right >= x - 6)
                {
                    var next = new List<int[]>();
                    for (int s = 0; s < segs.Count; s++)
                    {
                        var seg = segs[s];
                        if (occ.Bottom <= seg[0] || occ.Top >= seg[1]) next.Add(seg);
                        else
                        {
                            if (occ.Top - seg[0] >= minLen) next.Add(new int[] { seg[0], occ.Top });
                            if (seg[1] - occ.Bottom >= minLen) next.Add(new int[] { occ.Bottom, seg[1] });
                        }
                    }
                    segs = next;
                }
            }
            return segs;
        }

        // Optional local-RAM horizontal contrast scan (finer step=3, lower threshold=20 for dark UIs & PDFs)
        // (e.g. PDFs, canvas apps, image viewers). Nothing is ever saved or transmitted.
        private void ScanVisualEdges(RECT tr, List<RECT> frontOccs, List<Ledge> found, int minY, int maxY)
        {
            try
            {
                int x = Math.Max(_leftBound, tr.Left);
                int y = Math.Max(minY, tr.Top + 34);
                int w = Math.Min(_rightBound, tr.Right) - x;
                int h = Math.Min(maxY, tr.Bottom - 8) - y;
                if (w < 160 || h < 120) return;

                int scale = 3;
                int sw = Math.Max(1, w / scale);
                int sh = Math.Max(1, h / scale);
                using (var bmp = new Bitmap(w, h, PixelFormat.Format24bppRgb))
                using (var g = Graphics.FromImage(bmp))
                {
                    g.CopyFromScreen(_screenX + x, _screenY + y, 0, 0, new Size(w, h));
                    var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
                    try
                    {
                        int stride = data.Stride;
                        byte[] buf = new byte[stride * h];
                        Marshal.Copy(data.Scan0, buf, 0, buf.Length);

                        int added = 0;
                        int lastEdgeY = -999;
                        for (int sy = 2; sy < sh - 2 && added < 22 && found.Count < 155; sy++)
                        {
                            int py = sy * scale;
                            if (py - lastEdgeY < 22) continue;
                            int rowAbove = (py - 2) * stride;
                            int rowBelow = (py + 2) * stride;

                            int runStart = -1;
                            for (int sx = 0; sx < sw; sx++)
                            {
                                int px = sx * scale * 3;
                                int lumA = (buf[rowAbove + px] + buf[rowAbove + px + 1] + buf[rowAbove + px + 2]) / 3;
                                int lumB = (buf[rowBelow + px] + buf[rowBelow + px + 1] + buf[rowBelow + px + 2]) / 3;
                                bool edge = Math.Abs(lumA - lumB) >= 20;
                                if (edge && runStart < 0) runStart = sx;
                                if ((!edge || sx == sw - 1) && runStart >= 0)
                                {
                                    int runEnd = edge ? sx : sx - 1;
                                    int segLen = (runEnd - runStart) * scale;
                                    if (segLen >= 72)
                                    {
                                        int ex1 = x + runStart * scale;
                                        int ex2 = x + runEnd * scale;
                                        int ey = y + py;
                                        var clipped = ClipHorizontalSegment(ex1, ex2, ey, frontOccs, 64);
                                        foreach (var cs in clipped)
                                        {
                                            bool dup = false;
                                            for (int k = 0; k < found.Count; k++)
                                                if (Math.Abs(found[k].Y - ey) <= 18 && found[k].X1 < cs[1] + 6 && found[k].X2 > cs[0] - 6) { dup = true; break; }
                                            if (!dup) { found.Add(new Ledge { X1 = cs[0], X2 = cs[1], Y = ey, Kind = 3 }); added++; lastEdgeY = py; }
                                        }
                                    }
                                    runStart = -1;
                                }
                            }
                        }
                    }
                    finally { bmp.UnlockBits(data); }
                }
            }
            catch { }
        }

        // Advanced background scanner:
        // 1. Batched UIA CacheRequest (4-5x fewer IPC calls per element!)
        // 2. All visible app windows in front-to-back Z-order
        // 3. Exact horizontal interval clipping against front windows
        // 4. Desktop icons scan (SHELLDLL_DefView -> SysListView32)
        // 5. Optional local-RAM horizontal visual edge scan for PDFs / canvas apps
        private void UiaScanLoop()
        {
            var wantedTypes = new HashSet<ControlType>
            {
                ControlType.Button,
                ControlType.SplitButton,
                ControlType.Tab,
                ControlType.TabItem,
                ControlType.Edit,
                ControlType.ComboBox,
                ControlType.ToolBar,
                ControlType.StatusBar,
                ControlType.MenuBar,
                ControlType.MenuItem,
                ControlType.Hyperlink,
                ControlType.ListItem,
                ControlType.DataItem,
                ControlType.TreeItem,
                ControlType.Header,
                ControlType.HeaderItem,
                ControlType.CheckBox,
                ControlType.RadioButton,
                ControlType.Slider,
                ControlType.ProgressBar,
                ControlType.Table,
                ControlType.Document,
                ControlType.Group,
                ControlType.Image,
            };

            var interactiveCond = new OrCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.SplitButton),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Tab),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TabItem),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ComboBox),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ToolBar),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.StatusBar),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuBar),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuItem),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Hyperlink),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.DataItem),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TreeItem),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Header),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.HeaderItem),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.CheckBox),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.RadioButton),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Slider),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ProgressBar),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document)
            );

            var cacheReq = new CacheRequest
            {
                TreeScope = TreeScope.Element,
                AutomationElementMode = AutomationElementMode.None,
            };
            cacheReq.Add(AutomationElement.BoundingRectangleProperty);
            cacheReq.Add(AutomationElement.ControlTypeProperty);
            cacheReq.Add(AutomationElement.IsOffscreenProperty);

            var desktopIconCond = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem);

            IntPtr lastFg = IntPtr.Zero;
            string lastSeenSig = "";

            while (!_exiting)
            {
                try
                {
                    if (!_active || _hiddenByFullscreen || !_scanInsideApps)
                    {
                        Thread.Sleep(500);
                        continue;
                    }

                    var targetHwnds = new List<IntPtr>();
                    var targetRects = new List<RECT>();
                    IntPtr desktopHwnd = IntPtr.Zero;
                    IntPtr fg = GetForegroundWindow();
                    var csb = new StringBuilder(64);

                    EnumWindows((hWnd, lParam) =>
                    {
                        if (hWnd == Handle || !IsWindowVisible(hWnd) || IsIconic(hWnd)) return true;
                        csb.Clear();
                        GetClassName(hWnd, csb, csb.Capacity);
                        string cls = csb.ToString();

                        // Capture desktop container for icon scanning!
                        if ((cls == "Progman" || cls == "WorkerW") && desktopHwnd == IntPtr.Zero)
                        {
                            IntPtr defView = FindWindowEx(hWnd, IntPtr.Zero, "SHELLDLL_DefView", null);
                            if (defView != IntPtr.Zero)
                            {
                                IntPtr lv = FindWindowEx(defView, IntPtr.Zero, "SysListView32", null);
                                if (lv != IntPtr.Zero) desktopHwnd = lv;
                            }
                            return true;
                        }

                        int cloaked = 0;
                        if (DwmGetWindowAttribute(hWnd, DWMWA_CLOAKED, out cloaked, 4) == 0 && cloaked != 0)
                            return true;
                        int exStyle = GetWindowLong(hWnd, GWL_EXSTYLE);
                        if ((exStyle & WS_EX_TOOLWINDOW) != 0 || (exStyle & WS_EX_TRANSPARENT) != 0) return true;
                        if (cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd" || cls == "Windows.UI.Core.CoreWindow")
                            return true;

                        RECT wr;
                        if (DwmGetWindowAttribute(hWnd, DWMWA_EXTENDED_FRAME_BOUNDS, out wr, Marshal.SizeOf(typeof(RECT))) != 0)
                            GetWindowRect(hWnd, out wr);
                        RECT lr = new RECT
                        {
                            Left = wr.Left - _screenX,
                            Right = wr.Right - _screenX,
                            Top = wr.Top - _screenY,
                            Bottom = wr.Bottom - _screenY
                        };
                        if (lr.Right - lr.Left < 120 || lr.Bottom - lr.Top < 80) return true;
                        if (lr.Right <= _leftBound || lr.Left >= _rightBound) return true;

                        if (targetHwnds.Count < 10)
                        {
                            targetHwnds.Add(hWnd);
                            targetRects.Add(lr);
                        }
                        return true;
                    }, IntPtr.Zero);

                    string curSig = _lastWinSig;
                    bool windowChanged = fg != lastFg || curSig != lastSeenSig;
                    lastFg = fg;
                    lastSeenSig = curSig;

                    int sx = _screenX, sy = _screenY;
                    int minX = _leftBound + 4, maxX = _rightBound - 4;
                    int minY = _topBound + 54, maxY = _floorY - 34;
                    int maxW = (int)((_rightBound - _leftBound) * 0.96);

                    var found = new List<Ledge>();
                    var frontOccs = new List<RECT>();
                    var sw = System.Diagnostics.Stopwatch.StartNew();

                    Action<AutomationElement, int> tryAddCached = (el, kind) =>
                    {
                        try
                        {
                            var cac = el.Cached;
                            if (cac.IsOffscreen) return;
                            var ct = cac.ControlType;
                            if (!wantedTypes.Contains(ct)) return;
                            var rr = cac.BoundingRectangle;
                            if (rr.IsEmpty || rr.Width < 28 || rr.Height < 14 || rr.Width > maxW) return;

                            int x1 = Math.Max(minX, (int)Math.Round(rr.Left) - sx);
                            int x2 = Math.Min(maxX, (int)Math.Round(rr.Right) - sx);
                            int y = (int)Math.Round(rr.Top) - sy;
                            int h = (int)Math.Round(rr.Height);

                            if (x2 - x1 < 28 || y < minY || y > maxY || h > 420) return;
                            if (ct == ControlType.Group && (x2 - x1) > maxW * 0.8 && h > 150) return;

                            // Exact horizontal interval clipping against all windows in front!
                            var segs = frontOccs.Count > 0 ? ClipHorizontalSegment(x1, x2, y, frontOccs, 28) : new List<int[]> { new int[] { x1, x2 } };
                            for (int si = 0; si < segs.Count; si++)
                            {
                                int sx1 = segs[si][0], sx2 = segs[si][1];
                                bool merged = false;
                                for (int i = 0; i < found.Count; i++)
                                {
                                    var k = found[i];
                                    if (Math.Abs(k.Y - y) <= 9 && sx1 <= k.X2 + 16 && sx2 >= k.X1 - 16)
                                    {
                                        found[i] = new Ledge { X1 = Math.Min(k.X1, sx1), X2 = Math.Max(k.X2, sx2), Y = Math.Min(k.Y, y), Kind = Math.Min(k.Kind, kind) };
                                        merged = true;
                                        break;
                                    }
                                }
                                if (!merged && found.Count < 160)
                                    found.Add(new Ledge { X1 = sx1, X2 = sx2, Y = y, Kind = kind });
                            }
                        }
                        catch { }
                    };

                    // Scan all visible app windows front-to-back using batched CacheRequest!
                    using (cacheReq.Activate())
                    {
                        for (int ti = 0; ti < targetHwnds.Count; ti++)
                        {
                            var target = targetHwnds[ti];
                            var tr = targetRects[ti];

                            bool fullyHidden = false;
                            for (int oi = 0; oi < frontOccs.Count; oi++)
                            {
                                var o = frontOccs[oi];
                                if (o.Left <= tr.Left && o.Top <= tr.Top && o.Right >= tr.Right && o.Bottom >= tr.Bottom)
                                { fullyHidden = true; break; }
                            }
                            if (fullyHidden) continue;

                            if (sw.ElapsedMilliseconds >= 720 || found.Count >= 155) break;
                            int beforeCount = found.Count;

                            try
                            {
                                var root = AutomationElement.FromHandle(target);
                                if (root != null)
                                {
                                    var hits = root.FindAll(TreeScope.Descendants, interactiveCond);
                                    int limit = Math.Min(hits.Count, 580);
                                    for (int hi = 0; hi < limit && sw.ElapsedMilliseconds < 680 && found.Count < 155; hi++)
                                        tryAddCached(hits[hi], 1);
                                }
                            }
                            catch { }

                            // Deep fallback: also capture headings / text blocks / cards if few interactive controls found
                            if (found.Count - beforeCount < 14 && sw.ElapsedMilliseconds < 640)
                            {
                                try
                                {
                                    var root = AutomationElement.FromHandle(target);
                                    if (root != null)
                                    {
                                        var txtHits = root.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text));
                                        int tLim = Math.Min(txtHits.Count, 120);
                                        for (int tx = 0; tx < tLim && sw.ElapsedMilliseconds < 700 && found.Count < 155; tx++)
                                        {
                                            var tc = txtHits[tx].Cached;
                                            if (tc.IsOffscreen) continue;
                                            var trr = tc.BoundingRectangle;
                                            if (trr.IsEmpty || trr.Width < 52 || trr.Width > maxW * 0.9 || trr.Height < 14 || trr.Height > 140) continue;
                                            int tx1 = Math.Max(minX, (int)Math.Round(trr.Left) - sx);
                                            int tx2 = Math.Min(maxX, (int)Math.Round(trr.Right) - sx);
                                            int ty = (int)Math.Round(trr.Top) - sy;
                                            if (tx2 - tx1 < 52 || ty < minY || ty > maxY) continue;
                                            var segs = frontOccs.Count > 0 ? ClipHorizontalSegment(tx1, tx2, ty, frontOccs, 48) : new List<int[]> { new int[] { tx1, tx2 } };
                                            foreach (var sg in segs)
                                            {
                                                bool dup = false;
                                                for (int k = 0; k < found.Count; k++)
                                                    if (Math.Abs(found[k].Y - ty) <= 18 && found[k].X1 < sg[1] + 6 && found[k].X2 > sg[0] - 6) { dup = true; break; }
                                                if (!dup && found.Count < 155) found.Add(new Ledge { X1 = sg[0], X2 = sg[1], Y = ty, Kind = 1 });
                                            }
                                        }
                                    }
                                }
                                catch { }
                            }

                            // Optional local-RAM horizontal visual edge supplement (PDFs, canvas apps, video players)
                            if (_visualScan && found.Count - beforeCount < 12 && sw.ElapsedMilliseconds < 680)
                                ScanVisualEdges(tr, frontOccs, found, minY, maxY);

                            frontOccs.Add(tr);
                        }

                        // Scan visible desktop shortcut/folder icons (unclipped parts only!)
                        if (desktopHwnd != IntPtr.Zero && sw.ElapsedMilliseconds < 760 && found.Count < 160)
                        {
                            try
                            {
                                var dRoot = AutomationElement.FromHandle(desktopHwnd);
                                if (dRoot != null)
                                {
                                    var icons = dRoot.FindAll(TreeScope.Children, desktopIconCond);
                                    int iLimit = Math.Min(icons.Count, 55);
                                    for (int ii = 0; ii < iLimit && found.Count < 160; ii++)
                                        tryAddCached(icons[ii], 2);
                                }
                            }
                            catch { }
                        }
                    }

                    found.Sort((a, b) => a.Y.CompareTo(b.Y));
                    _innerLedges = found;

                    Thread.Sleep(windowChanged ? 240 : 750);
                }
                catch
                {
                    Thread.Sleep(600);
                }
            }
        }

        private void ScanOpenWindows()
        {
            var found = new List<Ledge>();
            var walls = new List<Wall>();
            var occluders = new List<RECT>();
            var sigSb = new StringBuilder(256);
            IntPtr selfHwnd = Handle;
            var sb = new StringBuilder(128);
            int minY = _topBound + 56;
            int maxY = _floorY - 40;

            EnumWindows((hWnd, lParam) =>
            {
                if (hWnd == selfHwnd || !IsWindowVisible(hWnd) || IsIconic(hWnd)) return true;

                int cloaked = 0;
                if (DwmGetWindowAttribute(hWnd, DWMWA_CLOAKED, out cloaked, 4) == 0 && cloaked != 0)
                    return true;

                int exStyle = GetWindowLong(hWnd, GWL_EXSTYLE);
                if ((exStyle & WS_EX_TOOLWINDOW) != 0) return true;

                sb.Clear();
                GetClassName(hWnd, sb, sb.Capacity);
                string cls = sb.ToString();
                if (cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd" ||
                    cls == "Shell_SecondaryTrayWnd" || cls == "Windows.UI.Core.CoreWindow")
                    return true;

                RECT wr;
                if (DwmGetWindowAttribute(hWnd, DWMWA_EXTENDED_FRAME_BOUNDS, out wr, Marshal.SizeOf(typeof(RECT))) != 0)
                    GetWindowRect(hWnd, out wr);

                RECT r = new RECT
                {
                    Left = wr.Left - _screenX,
                    Right = wr.Right - _screenX,
                    Top = wr.Top - _screenY,
                    Bottom = wr.Bottom - _screenY
                };

                int w = r.Right - r.Left;
                int h = r.Bottom - r.Top;
                if (w < 90 || h < 50) return true;
                if (r.Right <= _leftBound || r.Left >= _rightBound) return true;

                if (sigSb.Length < 220) sigSb.Append(r.Left).Append(',').Append(r.Top).Append(',').Append(r.Right).Append(';');

                Action<int> addClippedEdge = (edgeY) =>
                {
                    if (edgeY < minY || edgeY > maxY) return;
                    var segments = ClipHorizontalSegment(Math.Max(_leftBound + 4, r.Left), Math.Min(_rightBound - 4, r.Right), edgeY, occluders, 56);
                    foreach (var seg in segments)
                    {
                        bool dup = false;
                        for (int i = 0; i < found.Count; i++)
                            if (Math.Abs(found[i].Y - edgeY) <= 14 && found[i].X1 < seg[1] && found[i].X2 > seg[0]) { dup = true; break; }
                        if (!dup && found.Count < 40) found.Add(new Ledge { X1 = seg[0], X2 = seg[1], Y = edgeY, Kind = 0 });
                    }
                };

                Action<int> addClippedWall = (wallX) =>
                {
                    if (wallX <= _leftBound + 18 || wallX >= _rightBound - 18) return;
                    var segs = ClipVerticalSegment(wallX, Math.Max(_topBound + 40, r.Top), Math.Min(_floorY - 10, r.Bottom), occluders, 72);
                    foreach (var sg in segs)
                        if (walls.Count < 18) walls.Add(new Wall { X = wallX, Y1 = sg[0], Y2 = sg[1] });
                };

                addClippedEdge(r.Top);
                addClippedEdge(r.Bottom);
                addClippedWall(r.Left);
                addClippedWall(r.Right);

                if ((exStyle & WS_EX_TRANSPARENT) == 0 && w >= 120 && h >= 80) occluders.Add(r);
                return found.Count < 40;
            }, IntPtr.Zero);

            _lastWinSig = sigSb.ToString();

            // Merge outer window edges + deep inner UI Automation controls (up to 165 total ledges!)
            if (_scanInsideApps)
            {
                var inner = _innerLedges;
                if (inner != null)
                {
                    for (int i = 0; i < inner.Count && found.Count < 165; i++)
                    {
                        var l = inner[i];
                        bool dup = false;
                        for (int j = 0; j < found.Count; j++)
                        {
                            if (Math.Abs(found[j].Y - l.Y) <= 9 && found[j].X1 < l.X2 + 6 && found[j].X2 > l.X1 - 6)
                            { dup = true; break; }
                        }
                        if (!dup) found.Add(l);
                    }
                }
            }

            found.Sort((a, b) => a.Y.CompareTo(b.Y));
            _ledges = found;
            _walls = walls;
        }

        private void OnGameTick(object sender, EventArgs e)
        {
            if (!_active || _hiddenByFullscreen) return;

            Screen sc = Screen.AllScreens[_monitorIdx < Screen.AllScreens.Length ? _monitorIdx : 0];
            Rectangle work = sc.WorkingArea;
            _leftBound = work.Left - _screenX;
            _rightBound = work.Right - _screenX;
            _topBound = work.Top - _screenY;
            _floorY = work.Bottom - _screenY - 2;

            if (++_zRefreshTick >= 180)
            {
                _zRefreshTick = 0;
                SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            }

            if (_mode != "demo")
            {
                bool escDown = IsKeyDown(0x1B);
                if (escDown && !_prevEsc) { _prevEsc = true; ToggleActive(); return; }
                _prevEsc = escDown;
            }

            InputState in0, in1;
            if (_mode == "demo")
            {
                in0 = GetBotInput(_bot0, 0);
                in1 = GetBotInput(_bot1, 1);
            }
            else
            {
                bool spaceDown = IsKeyDown(0x20);
                if (spaceDown && !_prevSpace) _p1Space.Press();
                _prevSpace = spaceDown;
                _p1Space.Update(DT);

                in0 = new InputState
                {
                    Left = IsKeyDown(0x41), Right = IsKeyDown(0x44),
                    Jump = IsKeyDown(0x57), Block = IsKeyDown(0x53),
                    Dash = IsKeyDown(0xA0),
                    Jab = _p1Space.QueuedJab, Kick = _p1Space.QueuedKick,
                    Special = IsKeyDown(0x45),
                };
                _p1Space.QueuedJab = false; _p1Space.QueuedKick = false;

                if (_mode == "local")
                {
                    bool cDown = IsKeyDown(0x43);
                    if (cDown && !_prevC) _p2C.Press();
                    _prevC = cDown;
                    _p2C.Update(DT);

                    in1 = new InputState
                    {
                        Left = IsKeyDown(0x25), Right = IsKeyDown(0x27),
                        Jump = IsKeyDown(0x26), Block = IsKeyDown(0x28),
                        Dash = IsKeyDown(0xA1),
                        Jab = _p2C.QueuedJab, Kick = _p2C.QueuedKick,
                        Special = IsKeyDown(0xBF),
                    };
                    _p2C.QueuedJab = false; _p2C.QueuedKick = false;
                }
                else in1 = GetBotInput(_bot1, 1);
            }

            StepSimulation(in0, in1);
            RenderFrame();
            PushLayeredFrame();
        }

        private InputState GetBotInput(BotAI bot, int slot)
        {
            var inp = new InputState();
            if (_resetDelay > 0) { bot.Climbing = false; bot.Drop = 0; return inp; }

            float jetChance = bot.Diff == "hard" ? 0.98f : bot.Diff == "easy" ? 0.65f : 0.9f;
            float agg = bot.Diff == "hard" ? 0.85f : bot.Diff == "easy" ? 0.42f : 0.66f;
            float blk = bot.Diff == "hard" ? 0.68f : bot.Diff == "easy" ? 0.2f : 0.42f;
            float interval = bot.Diff == "hard" ? 0.08f : bot.Diff == "easy" ? 0.26f : 0.14f;

            var self = _fighters[slot];
            var opp = _fighters[1 - slot];
            float dx = opp.X - self.X;
            float dist = Math.Abs(dx);
            int toward = dx >= 0 ? 1 : -1;

            for (int i = 0; i < _projectiles.Count; i++)
            {
                var pr = _projectiles[i];
                if (pr.Owner != slot && Math.Sign(pr.Vx) == Math.Sign(self.X - pr.X) && Math.Abs(pr.X - self.X) < 120 && Math.Abs(pr.Y - (self.Y - 26)) < 38)
                {
                    if (self.Grounded && _rng.NextDouble() < blk) { inp.Block = true; return inp; }
                    if (self.Grounded && _rng.NextDouble() < 0.5) { inp.Jump = true; return inp; }
                }
            }

            if (bot.Climbing)
            {
                if (self.Y <= opp.Y - 10 || self.JetFuel <= 0.02f || (self.Grounded && Math.Abs(opp.Y - self.Y) <= 28))
                    bot.Climbing = false;
                else
                {
                    inp.Left = toward < 0; inp.Right = toward > 0;
                    if (self.Grounded && !bot.Release) { inp.Jump = true; bot.Release = true; }
                    else { bot.Release = false; inp.Jet = true; }
                    return inp;
                }
            }

            if (bot.Release)
            {
                bot.Release = false;
                inp.Left = bot.Dir < 0; inp.Right = bot.Dir > 0; inp.Block = bot.Blk; inp.Jet = bot.Jet;
                return inp;
            }

            bot.Timer -= DT;
            if (bot.Timer <= 0f)
            {
                bot.Timer = interval * (0.7f + (float)_rng.NextDouble() * 0.6f);
                bot.Blk = false; bot.Act = null; bot.Jump = false; bot.Jet = false;

                if (_samosa != null && _samosa.Landed && self.Hp < 86 && Math.Abs(_samosa.X - self.X) < 320 && Math.Abs(_samosa.Y - self.Y) < 90)
                {
                    bot.Dir = _samosa.X >= self.X ? 1 : -1;
                }
                else if (opp.Y < self.Y - 36 && self.JetFuel > 0.35f && _rng.NextDouble() < jetChance)
                {
                    bot.Climbing = true; bot.Dir = toward;
                    if (self.Grounded) { inp.Jump = true; bot.Release = true; }
                    else inp.Jet = true;
                    inp.Left = toward < 0; inp.Right = toward > 0;
                    return inp;
                }
                else if (self.Grounded && self.OnPlatform && opp.Y > self.Y + 40 && _rng.NextDouble() < 0.78)
                {
                    bot.Drop = 0.28f; bot.Dir = toward;
                }
                else if (self.ThrowReady && dist > 65 && dist < (self.Weapon == "coffee" ? 280 : 520) && Math.Abs(opp.Y - self.Y) < (self.Weapon == "coffee" ? 90 : 48))
                {
                    bot.Act = "special"; bot.Dir = 0;
                }
                else if (opp.AttackType != null && dist < 68 && _rng.NextDouble() < blk)
                {
                    bot.Blk = true; bot.Dir = 0;
                }
                else if (dist > 54)
                {
                    bot.Dir = toward;
                    if (dist > 150 && self.DashCooldown <= 0 && _rng.NextDouble() < 0.16) bot.Act = "dash";
                }
                else
                {
                    double r = _rng.NextDouble();
                    if (r < agg) bot.Act = r < agg * 0.58 ? "jab" : "kick";
                    else if (r < agg + 0.2) bot.Blk = true;
                    else bot.Dir = -toward;
                }
            }

            inp.Left = bot.Dir < 0; inp.Right = bot.Dir > 0; inp.Block = bot.Blk;
            if (bot.Drop > 0)
            {
                inp.Block = true; bot.Drop = Math.Max(0f, bot.Drop - DT);
                if (!self.OnPlatform) bot.Drop = 0f;
            }
            else if (bot.Jump) { inp.Jump = true; bot.Jump = false; bot.Release = true; }

            if (bot.Act == "jab") { inp.Jab = true; bot.Act = null; bot.Release = true; }
            else if (bot.Act == "kick") { inp.Kick = true; bot.Act = null; bot.Release = true; }
            else if (bot.Act == "special") { inp.Special = true; bot.Act = null; bot.Release = true; }
            else if (bot.Act == "dash") { inp.Dash = true; bot.Act = null; bot.Release = true; }

            return inp;
        }

        private void UpdateChaosEvents()
        {
            if (!_chaosOn) return;
            if (_activeChaos != null)
            {
                _chaosActiveTimer -= DT;
                if (_chaosActiveTimer <= 0f) { _activeChaos = null; }
                return;
            }
            _chaosNextTimer -= DT;
            if (_chaosNextTimer <= 0f)
            {
                _chaosNextTimer = CHAOS_INTERVAL;
                int pick = _rng.Next(3);
                if (pick == 0) { _activeChaos = "lowgrav"; _chaosActiveTimer = 6.5f; ShowNote("low gravity"); }
                else if (pick == 1) { _activeChaos = "turbo"; _chaosActiveTimer = 6.0f; ShowNote("speed surge"); }
                else
                {
                    _fighters[0].ThrowReady = true; _fighters[0].ThrowCooldown = 0;
                    _fighters[1].ThrowReady = true; _fighters[1].ThrowCooldown = 0;
                    ShowNote("double refill");
                }
                SynthSfx.Play("event");
            }
        }

        private void StepSimulation(InputState in0, InputState in1)
        {
            _tick++;
            if (_toastTimer > 0f) _toastTimer = Math.Max(0f, _toastTimer - DT);

            for (int i = _particles.Count - 1; i >= 0; i--)
            {
                var p = _particles[i];
                p.Life += DT;
                if (p.Life >= p.MaxLife) { _particles.RemoveAt(i); continue; }
                p.Vy += p.Grav * DT; p.X += p.Vx * DT; p.Y += p.Vy * DT;
            }
            for (int i = _rings.Count - 1; i >= 0; i--)
            {
                var rg = _rings[i];
                rg.Life += DT;
                if (rg.Life >= rg.MaxLife) { _rings.RemoveAt(i); continue; }
                rg.R = rg.MaxR * (rg.Life / rg.MaxLife);
            }
            for (int i = _afterimages.Count - 1; i >= 0; i--)
            {
                _afterimages[i].Life += DT;
                if (_afterimages[i].Life >= _afterimages[i].MaxLife) _afterimages.RemoveAt(i);
            }

            if (_hitstopTimer > 0f) { _hitstopTimer = Math.Max(0f, _hitstopTimer - DT); return; }

            if (_resetDelay > 0f)
            {
                for (int i = 0; i < 2; i++)
                {
                    var f = _fighters[i];
                    if (f.Hp <= 0)
                    {
                        f.Vy += BASE_GRAVITY * DT; f.X += f.Vx * DT; f.Y += f.Vy * DT; f.KoAngle += f.KoSpin * DT;
                        if (f.Y >= _floorY)
                        {
                            f.Y = _floorY;
                            if (!f.KoBounced && Math.Abs(f.Vy) > 120)
                            {
                                f.Vy = -f.Vy * 0.36f; f.Vx *= 0.6f; f.KoSpin *= 0.45f; f.KoBounced = true;
                                SpawnPuffs(f.X, _floorY, 5, ColorTranslator.FromHtml(_p2Hex), 70f, -20f, 1.5f);
                                SynthSfx.Play("bounce");
                            }
                            else { f.Vy = 0; f.Vx *= 0.85f; f.KoSpin = 0; f.KoAngle = -88f; }
                        }
                    }
                }
                _resetDelay -= DT;
                if (_resetDelay <= 0f) ResetRound();
                return;
            }

            UpdateChaosEvents();
            UpdateFighter(_fighters[0], _fighters[1], in0);
            UpdateFighter(_fighters[1], _fighters[0], in1);

            var f0 = _fighters[0]; var f1 = _fighters[1];
            if (Math.Abs(f0.Y - f1.Y) < 30f)
            {
                float dx = f1.X - f0.X;
                float adx = Math.Abs(dx);
                if (adx < 18f)
                {
                    float push = (18f - adx) * 0.5f;
                    float s = dx == 0f ? 1f : Math.Sign(dx);
                    f0.X -= s * push; f1.X += s * push;
                }
            }

            // Projectile clash
            for (int i = _projectiles.Count - 1; i >= 0; i--)
            {
                var p1 = _projectiles[i];
                bool removed = false;
                for (int j = i - 1; j >= 0; j--)
                {
                    var p2 = _projectiles[j];
                    if (p1.Owner != p2.Owner && Math.Abs(p1.X - p2.X) < 16 && Math.Abs(p1.Y - p2.Y) < 16)
                    {
                        float mx = (p1.X + p2.X) * 0.5f, my = (p1.Y + p2.Y) * 0.5f;
                        SpawnSparks(mx, my, 10, _chalk);
                        _rings.Add(new ShockRing { X = mx, Y = my, MaxR = 26, MaxLife = 0.24f, Col = _chalk });
                        _hitstopTimer = 0.045f;
                        _statClashes++;
                        SynthSfx.Play("clash");
                        _projectiles.RemoveAt(i); _projectiles.RemoveAt(j);
                        i--; removed = true; break;
                    }
                }
                if (removed) continue;
            }

            // Update projectiles (Stapler, Paper Airplane, Rubber Band bounce, Coffee Splash arc)
            for (int i = _projectiles.Count - 1; i >= 0; i--)
            {
                var pr = _projectiles[i];
                if (pr.Kind == "coffee") pr.Vy += 680f * DT;
                else if (pr.Kind == "airplane")
                {
                    var tgt = _fighters[1 - pr.Owner];
                    float dy = (tgt.Y - 26) - pr.Y;
                    pr.Vy += Math.Sign(dy) * 190f * DT;
                    pr.Vy = Math.Max(-140f, Math.Min(140f, pr.Vy));
                }

                pr.X += pr.Vx * DT;
                pr.Y += pr.Vy * DT;
                if (pr.Kind == "stapler") pr.Angle += Math.Sign(pr.Vx) * 16f * DT;
                pr.Life -= DT;

                // Wall bounce for Rubber Band!
                if (pr.BouncesLeft > 0 && (pr.X <= _leftBound + 6 || pr.X >= _rightBound - 6))
                {
                    pr.Vx = -pr.Vx;
                    pr.BouncesLeft--;
                    SpawnSparks(pr.X, pr.Y, 4, _chalk);
                    SynthSfx.Play("bounce");
                }

                if (pr.Life <= 0 || pr.X < _leftBound - 30 || pr.X > _rightBound + 30 || pr.Y > _floorY + 12)
                {
                    _projectiles.RemoveAt(i); continue;
                }

                var def = _fighters[1 - pr.Owner];
                if (def.InvulnTimer > 0) continue;
                if (pr.X + 9 > def.X - HALF_W && pr.X - 9 < def.X + HALF_W && pr.Y + 9 > def.Y - HEIGHT && pr.Y - 9 < def.Y)
                {
                    if (def.Blocking && def.BlockTime <= PARRY_WINDOW_SEC && def.StunTimer <= 0)
                    {
                        pr.Owner = def.Slot;
                        pr.Vx = -pr.Vx * 1.15f;
                        pr.Life = 2.0f;
                        _rings.Add(new ShockRing { X = def.X, Y = pr.Y, MaxR = 28, MaxLife = 0.22f, Col = _amber });
                        SpawnSparks(def.X, pr.Y, 8, _amber);
                        _hitstopTimer = 0.055f;
                        _statParries++;
                        SynthSfx.Play("parry");
                    }
                    else
                    {
                        var atk = _fighters[1 - def.Slot];
                        ApplyHit(atk, def, pr.Dmg, pr.BlkDmg, pr.X, pr.Y, pr.KbX, pr.KbY, pr.Stun, pr.Kind == "coffee" ? 0.02f : 0.06f);
                        if (pr.Kind == "coffee") def.SlowTimer = 2.0f;
                        _projectiles.RemoveAt(i);
                    }
                }
            }

            UpdateSamosa();

            if (f0.Hp <= 0 || f1.Hp <= 0)
            {
                _resetDelay = 1.45f;
                _hitstopTimer = 0.085f;
                var winner = f0.Hp <= 0 ? f1 : f0;
                var loser = f0.Hp <= 0 ? f0 : f1;
                winner.Wins = (winner.Wins + 1) % 3;
                if (winner.Wins == 0) { f0.Wins = 0; f1.Wins = 0; ShowNote("match reset"); }
                _statRounds++;
                SaveStats();
                SynthSfx.Play("ko");
                loser.KoSpin = loser.Vx >= 0 ? 480f : -480f;
                loser.Vy = -340f; loser.KoAngle = 0f; loser.KoBounced = false;
                _rings.Add(new ShockRing { X = loser.X, Y = loser.Y - 24, MaxR = 38, MaxLife = 0.35f, Col = loser.Col });
            }
        }

        private void UpdateSamosa()
        {
            if (_samosa == null)
            {
                _samosaTimer -= DT;
                if (_samosaTimer <= 0f)
                {
                    _samosaTimer = SAMOSA_INTERVAL;
                    float span = Math.Max(100, _rightBound - _leftBound - 180);
                    _samosa = new Samosa { X = _leftBound + 90 + (float)_rng.NextDouble() * span, Y = _topBound + 40f, Vy = 58f };
                }
                return;
            }
            _samosa.Age += DT;
            if (!_samosa.Landed)
            {
                float prevY = _samosa.Y;
                _samosa.Y += _samosa.Vy * DT;
                _samosa.X += (float)Math.Sin(_samosa.Age * 3.0) * 20f * DT;
                for (int i = 0; i < _ledges.Count; i++)
                {
                    var l = _ledges[i];
                    if (_samosa.X >= l.X1 + 12 && _samosa.X <= l.X2 - 12 && prevY <= l.Y - 6 && _samosa.Y >= l.Y - 6)
                    { _samosa.Y = l.Y - 6; _samosa.Landed = true; break; }
                }
                if (!_samosa.Landed && _samosa.Y >= _floorY - 6) { _samosa.Y = _floorY - 6; _samosa.Landed = true; }
            }
            for (int i = 0; i < 2; i++)
            {
                var f = _fighters[i];
                if (f.Hp > 0 && Math.Abs(f.X - _samosa.X) < 18 && Math.Abs((f.Y - 18) - _samosa.Y) < 28)
                {
                    f.Hp = Math.Min(100f, f.Hp + 15f);
                    SpawnPuffs(_samosa.X, _samosa.Y, 9, _healGreen, 90f, -45f, 1.8f);
                    _rings.Add(new ShockRing { X = _samosa.X, Y = _samosa.Y, MaxR = 22, MaxLife = 0.25f, Col = _healGreen });
                    _statSamosas++;
                    SynthSfx.Play("samosa");
                    _samosa = null;
                    break;
                }
            }
        }

        private void FireWeapon(Fighter f)
        {
            float sx = f.X + f.Facing * 16;
            float sy = f.Y - 26;
            _statThrows++;
            f.ThrowReady = false;
            f.ThrowMaxCooldown = GetWeaponCooldown(f.Weapon);
            f.ThrowCooldown = f.ThrowMaxCooldown;

            if (f.Weapon == "airplane")
            {
                _projectiles.Add(new Projectile { Owner = f.Slot, Kind = "airplane", X = sx, Y = sy, Vx = f.Facing * 520f, Vy = -35f, Life = 2.6f, Dmg = 11f, BlkDmg = 2f, KbX = 250f, KbY = -140f, Stun = 0.22f });
                SynthSfx.Play("airplane");
            }
            else if (f.Weapon == "rubber")
            {
                _projectiles.Add(new Projectile { Owner = f.Slot, Kind = "rubber", X = sx, Y = sy, Vx = f.Facing * 780f, Vy = 0f, Life = 2.2f, Dmg = 10f, BlkDmg = 2f, KbX = 220f, KbY = -110f, Stun = 0.2f, BouncesLeft = 1 });
                SynthSfx.Play("throw");
            }
            else if (f.Weapon == "coffee")
            {
                float[] vxs = { 240f, 310f, 380f };
                float[] vys = { -220f, -260f, -200f };
                for (int k = 0; k < 3; k++)
                    _projectiles.Add(new Projectile { Owner = f.Slot, Kind = "coffee", X = sx, Y = sy, Vx = f.Facing * vxs[k], Vy = vys[k], Life = 2.0f, Dmg = 6f, BlkDmg = 1f, KbX = 120f, KbY = -80f, Stun = 0.14f });
                SynthSfx.Play("throw");
            }
            else
            {
                _projectiles.Add(new Projectile { Owner = f.Slot, Kind = "stapler", X = sx, Y = sy, Vx = f.Facing * 640f, Vy = 0f, Life = 2.0f, Dmg = 16f, BlkDmg = 3f, KbX = 380f, KbY = -195f, Stun = 0.3f });
                SynthSfx.Play("throw");
            }
            SpawnPuffs(sx, sy, 4, f.Weapon == "coffee" ? _coffee : _chalk, 75f, -10f, 1.5f);
            f.Vx -= f.Facing * 65f;
        }

        private float Approach(float cur, float target, float delta)
        {
            if (cur < target) return Math.Min(cur + delta, target);
            if (cur > target) return Math.Max(cur - delta, target);
            return target;
        }

        private void SpawnPuffs(float x, float y, int count, Color col, float speed = 80f, float vyBias = -30f, float size = 1.8f)
        {
            for (int i = 0; i < count; i++)
            {
                double ang = _rng.NextDouble() * Math.PI * 2;
                float spd = 20f + (float)_rng.NextDouble() * speed;
                _particles.Add(new Particle
                {
                    X = x, Y = y, Vx = (float)Math.Cos(ang) * spd, Vy = (float)Math.Sin(ang) * spd + vyBias,
                    Size = size * (0.6f + (float)_rng.NextDouble() * 0.7f), Grav = 420f, Col = col, Life = 0f, MaxLife = 0.24f + (float)_rng.NextDouble() * 0.22f
                });
            }
        }

        private void SpawnSparks(float x, float y, int count, Color col)
        {
            for (int i = 0; i < count; i++)
            {
                double ang = _rng.NextDouble() * Math.PI * 2;
                float spd = 90f + (float)_rng.NextDouble() * 210f;
                _particles.Add(new Particle
                {
                    X = x, Y = y, Vx = (float)Math.Cos(ang) * spd, Vy = (float)Math.Sin(ang) * spd,
                    Size = 5f + (float)_rng.NextDouble() * 5f, Grav = 120f, Col = col, Life = 0f, MaxLife = 0.14f + (float)_rng.NextDouble() * 0.12f, IsLine = true
                });
            }
        }

        private void ApplyHit(Fighter atk, Fighter def, float dmg, float blkDmg, float hitX, float hitY, float kbX, float kbY, float stun, float hitstop)
        {
            if (def.InvulnTimer > 0) return;
            bool blocked = def.Blocking && def.StunTimer <= 0 && def.Grounded;
            int dir = hitX <= def.X ? 1 : -1;

            if (blocked)
            {
                if (def.BlockTime <= PARRY_WINDOW_SEC)
                {
                    if (atk != null) { atk.Vx = -dir * 220f; atk.StunTimer = 0.18f; }
                    _rings.Add(new ShockRing { X = def.X + def.Facing * 8, Y = hitY, MaxR = 26, MaxLife = 0.22f, Col = _amber });
                    SpawnSparks(def.X + def.Facing * 8, hitY, 8, _amber);
                    _hitstopTimer = Math.Max(_hitstopTimer, 0.055f);
                    _statParries++;
                    SynthSfx.Play("parry");
                }
                else
                {
                    def.Hp = Math.Max(0, def.Hp - blkDmg);
                    def.Vx = dir * kbX * 0.45f; def.StunTimer = 0.09f;
                    SpawnPuffs(def.X, hitY, 4, Color.FromArgb(156, 163, 175), 70f, -20f, 1.5f);
                    _hitstopTimer = Math.Max(_hitstopTimer, hitstop * 0.5f);
                    SynthSfx.Play("block");
                }
            }
            else
            {
                def.Hp = Math.Max(0, def.Hp - dmg);
                float juggleVy = !def.Grounded ? Math.Min(kbY, -240f) : kbY;
                def.Vx = dir * kbX; def.Vy = juggleVy;
                def.Grounded = false; def.OnPlatform = false;
                def.AttackType = null; def.Blocking = false; def.DashTimer = 0;
                def.StunTimer = stun; def.HitFlash = 0.13f;
                def.SquashX = 1.24f; def.SquashY = 0.8f;
                SpawnSparks(hitX, hitY, dmg >= 11 ? 9 : 5, _chalk);
                _hitstopTimer = Math.Max(_hitstopTimer, hitstop);
                SynthSfx.Play(dmg >= 11 ? "kick" : "jab");
            }
        }

        private void UpdateFighter(Fighter f, Fighter opp, InputState inp)
        {
            float grav = _activeChaos == "lowgrav" ? BASE_GRAVITY * 0.52f : BASE_GRAVITY;
            float speedMult = (_activeChaos == "turbo" ? 1.38f : 1.0f) * (f.SlowTimer > 0 ? 0.62f : 1.0f);
            float moveSpeed = BASE_MOVE_SPEED * speedMult;

            bool pJump = inp.Jump && !f.PrevJump;
            bool pDash = inp.Dash && !f.PrevDash;
            bool pSpec = inp.Special && !f.PrevSpecial;
            bool pJab = inp.Jab && !f.PrevJab;
            bool pKick = inp.Kick && !f.PrevKick;

            f.AnimTime += DT;
            f.DashCooldown = Math.Max(0, f.DashCooldown - DT);
            f.DropTimer = Math.Max(0, f.DropTimer - DT);
            f.HitFlash = Math.Max(0, f.HitFlash - DT);
            f.InvulnTimer = Math.Max(0, f.InvulnTimer - DT);
            f.WallCooldown = Math.Max(0, f.WallCooldown - DT);
            if (f.SlowTimer > 0) f.SlowTimer = Math.Max(0, f.SlowTimer - DT);
            if (f.StunTimer > 0) f.StunTimer = Math.Max(0, f.StunTimer - DT);
            if (f.ThrowCooldown > 0)
            {
                f.ThrowCooldown = Math.Max(0, f.ThrowCooldown - DT);
                if (f.ThrowCooldown == 0) f.ThrowReady = true;
            }
            f.JetActive = false;

            f.SquashX += (1f - f.SquashX) * 0.24f;
            f.SquashY += (1f - f.SquashY) * 0.24f;

            if (f.Grounded) f.CoyoteTimer = COYOTE_SEC;
            else f.CoyoteTimer = Math.Max(0, f.CoyoteTimer - DT);
            if (pJump) f.JumpBufferTimer = JUMP_BUF_SEC;
            else f.JumpBufferTimer = Math.Max(0, f.JumpBufferTimer - DT);

            if (f.AttackType == null && f.DashTimer <= 0 && f.StunTimer <= 0 && Math.Abs(opp.X - f.X) > 3)
                f.Facing = opp.X >= f.X ? 1 : -1;

            int move = (inp.Right ? 1 : 0) - (inp.Left ? 1 : 0);
            bool canAct = f.StunTimer <= 0 && f.DashTimer <= 0;

            if (canAct && f.Grounded && f.OnPlatform && inp.Block) f.HoldDownTime += DT;
            else f.HoldDownTime = 0;

            if (canAct && f.Grounded && f.OnPlatform && f.HoldDownTime >= DROP_HOLD_SEC)
            {
                f.Grounded = false; f.OnPlatform = false; f.CoyoteTimer = 0;
                f.HoldDownTime = 0; f.DropTimer = 0.26f; f.Vy = 165f; f.Blocking = false;
            }
            else if (canAct && f.AttackType == null && pDash && f.DashCooldown <= 0)
            {
                f.DashDir = move != 0 ? move : f.Facing;
                f.DashTimer = DASH_DUR; f.DashCooldown = _activeChaos == "turbo" ? DASH_CD * 0.65f : DASH_CD;
                f.InvulnTimer = 0.11f; f.Blocking = false; f.Vx = f.DashDir * DASH_SPEED * (_activeChaos == "turbo" ? 1.15f : 1f);
                f.SquashX = 1.28f; f.SquashY = 0.78f;
                SpawnPuffs(f.X, f.Y - 6, 4, ColorTranslator.FromHtml(_p2Hex), 65f, -10f, 1.5f);
                SynthSfx.Play("dash");
            }

            if (canAct && f.AttackType == null)
            {
                if (pSpec && f.ThrowReady) { f.Blocking = false; f.AttackType = "stapler"; f.AttackTimer = 0; f.AttackDone = false; }
                else if (pKick) { f.Blocking = false; f.AttackType = "kick"; f.AttackTimer = 0; f.AttackDone = false; }
                else if (pJab) { f.Blocking = false; f.AttackType = "jab"; f.AttackTimer = 0; f.AttackDone = false; }
            }

            bool wasBlocking = f.Blocking;
            f.Blocking = inp.Block && f.Grounded && f.AttackType == null && canAct;
            f.BlockTime = f.Blocking ? (wasBlocking ? f.BlockTime + DT : 0f) : 0f;

            if (canAct && f.AttackType == null && !f.Blocking && f.JumpBufferTimer > 0)
            {
                if (f.CoyoteTimer > 0)
                {
                    f.Vy = JUMP_VY; f.Grounded = false; f.OnPlatform = false;
                    f.CoyoteTimer = 0; f.JumpBufferTimer = 0; f.AirTime = 0;
                    f.SquashX = 0.78f; f.SquashY = 1.28f;
                    SpawnPuffs(f.X, f.Y, 4, ColorTranslator.FromHtml(_p2Hex), 55f, -20f, 1.4f);
                }
                else if (f.WallCooldown <= 0)
                {
                    // Wall-jump off monitor edges OR any visible open window vertical side wall!
                    int wallDir = 0;
                    if (f.X <= _leftBound + HALF_W + 14) wallDir = 1;
                    else if (f.X >= _rightBound - HALF_W - 14) wallDir = -1;
                    else
                    {
                        for (int wi = 0; wi < _walls.Count; wi++)
                        {
                            var wl = _walls[wi];
                            if (f.Y >= wl.Y1 + 10 && f.Y - HEIGHT <= wl.Y2 && Math.Abs(f.X - wl.X) <= HALF_W + 12)
                            {
                                wallDir = f.X >= wl.X ? 1 : -1;
                                break;
                            }
                        }
                    }
                    if (wallDir != 0)
                    {
                        f.Vy = JUMP_VY * 0.96f; f.Vx = wallDir * 340f;
                        f.Facing = wallDir; f.WallCooldown = 0.22f; f.JumpBufferTimer = 0;
                        f.SquashX = 0.8f; f.SquashY = 1.25f;
                        SpawnSparks(f.X - wallDir * 6, f.Y - 18, 5, _chalk);
                        SynthSfx.Play("bounce");
                    }
                }
            }

            if (!f.Grounded)
            {
                f.AirTime += DT;
                bool wantsJet = canAct && !f.Blocking && (inp.Jet || (inp.Jump && f.AirTime > 0.16f));
                if (wantsJet && f.JetFuel > 0)
                {
                    f.JetActive = true;
                    f.JetFuel = Math.Max(0, f.JetFuel - DT);
                    f.Vy = Math.Max(JET_MAX_RISE, f.Vy - JET_THRUST * DT);
                    if (_tick % 2 == 0) SpawnPuffs(f.X, f.Y, 1, Color.FromArgb(156, 163, 175), 32f, 90f, 1.7f);
                }
            }
            else { f.AirTime = 0; f.JetFuel = Math.Min(JET_MAX_FUEL, f.JetFuel + DT * JET_REFILL); }

            if (f.DashTimer > 0)
            {
                f.DashTimer = Math.Max(0, f.DashTimer - DT);
                f.Vx = f.DashDir * DASH_SPEED * (_activeChaos == "turbo" ? 1.15f : 1f);
                if (_tick % 2 == 0)
                    _afterimages.Add(new Afterimage { X = f.X, Y = f.Y, Facing = f.Facing, Tilt = 16f, Col = f.Col, MaxLife = 0.18f });
                if (f.DashTimer == 0) f.Vx *= 0.42f;
            }
            else if (f.StunTimer > 0 || f.AttackType != null || f.Blocking)
                f.Vx = Approach(f.Vx, 0, (f.Grounded ? 1950f : 280f) * DT);
            else if (move != 0)
                f.Vx = Approach(f.Vx, move * moveSpeed, (f.Grounded ? 3200f : 1950f) * DT);
            else
                f.Vx = Approach(f.Vx, 0, (f.Grounded ? 2600f : 280f) * DT);

            float prevY = f.Y, prevVy = f.Vy;
            f.Vy += grav * DT; f.X += f.Vx * DT; f.Y += f.Vy * DT;

            bool wasAirborne = !f.Grounded;
            bool landedPlat = false;
            // Wider swept landing tolerance (16px) so fast falls never tunnel through thin file rows!
            if (f.Vy >= 0 && f.DropTimer <= 0)
            {
                for (int i = 0; i < _ledges.Count; i++)
                {
                    var p = _ledges[i];
                    if (f.X + 8 >= p.X1 && f.X - 8 <= p.X2 && prevY <= p.Y + 16 && f.Y >= p.Y - 1)
                    { f.Y = p.Y; f.Vy = 0; f.Grounded = true; f.OnPlatform = true; landedPlat = true; break; }
                }
            }
            if (!landedPlat && f.Grounded && f.OnPlatform)
            {
                bool found = false;
                for (int i = 0; i < _ledges.Count; i++)
                {
                    var p = _ledges[i];
                    if (Math.Abs(f.Y - p.Y) <= 18 && f.X + 8 >= p.X1 && f.X - 8 <= p.X2)
                    { f.Y = p.Y; found = true; break; }
                }
                if (!found) { f.Grounded = false; f.OnPlatform = false; }
            }
            if (f.Y >= _floorY) { f.Y = _floorY; f.Vy = 0; f.Grounded = true; f.OnPlatform = false; }

            if (wasAirborne && f.Grounded && prevVy > 220f)
            {
                float amt = Math.Min(0.28f, prevVy / 2200f);
                f.SquashX = 1f + amt; f.SquashY = 1f - amt;
                SpawnPuffs(f.X, f.Y, 3, ColorTranslator.FromHtml(_p2Hex), 50f, -15f, 1.3f);
            }

            if (f.Y < _topBound + HEIGHT + 8) { f.Y = _topBound + HEIGHT + 8; if (f.Vy < 0) f.Vy = 0; }

            float minX = _leftBound + HALF_W + 4;
            float maxX = _rightBound - HALF_W - 4;
            if (f.X < minX)
            {
                f.X = minX;
                if (f.StunTimer > 0 && f.Vx < -220f)
                {
                    f.Vx = -f.Vx * 0.58f; f.Vy = Math.Min(f.Vy, -180f);
                    SpawnSparks(_leftBound + 4, f.Y - 22, 6, _chalk);
                    _rings.Add(new ShockRing { X = _leftBound + 6, Y = f.Y - 22, MaxR = 20, MaxLife = 0.2f, Col = _chalk });
                    _hitstopTimer = 0.04f; SynthSfx.Play("bounce");
                }
                else if (f.Vx < 0) f.Vx = 0;
            }
            if (f.X > maxX)
            {
                f.X = maxX;
                if (f.StunTimer > 0 && f.Vx > 220f)
                {
                    f.Vx = -f.Vx * 0.58f; f.Vy = Math.Min(f.Vy, -180f);
                    SpawnSparks(_rightBound - 4, f.Y - 22, 6, _chalk);
                    _rings.Add(new ShockRing { X = _rightBound - 6, Y = f.Y - 22, MaxR = 20, MaxLife = 0.2f, Col = _chalk });
                    _hitstopTimer = 0.04f; SynthSfx.Play("bounce");
                }
                else if (f.Vx > 0) f.Vx = 0;
            }

            if (f.AttackType != null)
            {
                f.AttackTimer += DT;
                if (f.AttackType == "stapler")
                {
                    if (!f.AttackDone && f.AttackTimer >= 0.03f) { f.AttackDone = true; FireWeapon(f); }
                    if (f.AttackTimer >= 0.20f) f.AttackType = null;
                }
                else
                {
                    bool isKick = f.AttackType == "kick";
                    float start = isKick ? 0.10f : 0.045f, end = isKick ? 0.23f : 0.14f, total = isKick ? 0.40f : 0.23f, reach = isKick ? 56f : 42f;
                    if (!f.AttackDone && f.AttackTimer >= start && f.AttackTimer <= end)
                    {
                        float left = f.Facing == 1 ? f.X + 2 : f.X - reach;
                        float right = f.Facing == 1 ? f.X + reach : f.X - 2;
                        if (opp.X + HALF_W > left && opp.X - HALF_W < right && opp.Y > f.Y - HEIGHT - 8 && opp.Y - HEIGHT < f.Y + 4)
                        {
                            f.AttackDone = true;
                            ApplyHit(f, opp, isKick ? 11f : 6f, isKick ? 2f : 1f, f.X + f.Facing * reach * 0.65f, f.Y - 26, isKick ? 320f : 165f, isKick ? -190f : -85f, isKick ? 0.26f : 0.17f, isKick ? 0.055f : 0.028f);
                        }
                    }
                    if (f.AttackTimer >= total) f.AttackType = null;
                }
            }

            if (f.Hp <= 0) f.Action = "ko";
            else if (f.StunTimer > 0) f.Action = "hit";
            else if (f.DashTimer > 0) f.Action = "dash";
            else if (f.AttackType != null) f.Action = f.AttackType;
            else if (f.Blocking) f.Action = "block";
            else if (!f.Grounded) f.Action = f.JetActive ? "jet" : "jump";
            else if (Math.Abs(f.Vx) > 20) f.Action = "walk";
            else f.Action = "idle";

            f.PrevJump = inp.Jump; f.PrevDash = inp.Dash; f.PrevSpecial = inp.Special; f.PrevJab = inp.Jab; f.PrevKick = inp.Kick;
        }

        private void DrawLimb(Pen pen, float x0, float y0, float x1, float y1, float bendX, float bendY)
        {
            float mx = (x0 + x1) * 0.5f + bendX;
            float my = (y0 + y1) * 0.5f + bendY;
            _g.DrawLine(pen, x0, y0, mx, my);
            _g.DrawLine(pen, mx, my, x1, y1);
        }

        private void RenderFrame()
        {
            _g.Clear(Color.Transparent);

            if (_showLedges)
            {
                int cWin = 0, cUi = 0, cIcon = 0, cVis = 0;
                using (var winPen = new Pen(Color.FromArgb(185, 200, 205, 212), 1.3f) { DashPattern = new[] { 4f, 3f } })
                using (var uiPen = new Pen(Color.FromArgb(165, 110, 168, 200), 1.15f) { DashPattern = new[] { 3f, 3f } })
                using (var iconPen = new Pen(Color.FromArgb(180, 90, 154, 118), 1.25f) { DashPattern = new[] { 3f, 2f } })
                using (var visPen = new Pen(Color.FromArgb(175, 212, 168, 79), 1.25f) { DashPattern = new[] { 2f, 2f } })
                using (var cap = new SolidBrush(Color.FromArgb(210, 184, 50, 50)))
                {
                    foreach (var p in _ledges)
                    {
                        Pen pen = p.Kind == 0 ? winPen : p.Kind == 2 ? iconPen : p.Kind == 3 ? visPen : uiPen;
                        if (p.Kind == 0) cWin++;
                        else if (p.Kind == 2) cIcon++;
                        else if (p.Kind == 3) cVis++;
                        else cUi++;
                        _g.DrawLine(pen, p.X1, p.Y, p.X2, p.Y);
                        _g.FillRectangle(cap, p.X1, p.Y - 2, 2, 4);
                        _g.FillRectangle(cap, p.X2 - 2, p.Y - 2, 2, 4);
                    }
                    using (var wallPen = new Pen(Color.FromArgb(140, 184, 50, 50), 1.1f) { DashPattern = new[] { 3f, 4f } })
                    {
                        foreach (var w in _walls)
                            _g.DrawLine(wallPen, w.X, w.Y1, w.X, w.Y2);
                    }
                    using (var bg = new SolidBrush(Color.FromArgb(175, 16, 18, 22)))
                    using (var tb = new SolidBrush(Color.FromArgb(225, 226, 232, 240)))
                    {
                        string stats = "ledges: " + _ledges.Count + "  (win:" + cWin + " ui:" + cUi + " icons:" + cIcon + " vis:" + cVis + ")  walls:" + _walls.Count;
                        var sz = _g.MeasureString(stats, _noteFont);
                        _g.FillRectangle(bg, _leftBound + 8, _topBound + 8, sz.Width + 12, sz.Height + 4);
                        _g.DrawString(stats, _noteFont, tb, _leftBound + 14, _topBound + 10);
                    }
                }
            }

            if (_samosa != null)
            {
                float hover = _samosa.Landed ? (float)Math.Sin(_samosa.Age * 4) * 1.5f : 0f;
                var st = _g.Save();
                _g.TranslateTransform(_samosa.X, _samosa.Y + hover);
                if (!_samosa.Landed)
                {
                    using (var sp = new Pen(Color.FromArgb(160, 200, 205, 212), 1f))
                    {
                        _g.DrawLine(sp, -5, -4, -9, -15);
                        _g.DrawLine(sp, 5, -4, 9, -15);
                        _g.DrawArc(sp, -10, -21, 20, 12, 180, 180);
                    }
                }
                PointF[] tri = { new PointF(0, -8), new PointF(8, 6), new PointF(-8, 6) };
                using (var fb = new SolidBrush(_amber))
                using (var fp = new Pen(Color.FromArgb(130, 95, 42), 1.4f))
                { _g.FillPolygon(fb, tri); _g.DrawPolygon(fp, tri); }
                _g.Restore(st);
            }

            foreach (var a in _afterimages)
            {
                int al = (int)(85 * Math.Max(0f, 1f - a.Life / a.MaxLife));
                var st = _g.Save();
                _g.TranslateTransform(a.X, a.Y); _g.ScaleTransform(a.Facing, 1f);
                _g.TranslateTransform(0, -18); _g.RotateTransform(a.Tilt); _g.TranslateTransform(0, 18);
                using (var ap = new Pen(Color.FromArgb(al, a.Col), 1.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                { _g.DrawLine(ap, 0, -18, 0, -33); _g.DrawEllipse(ap, -5f, -44.5f, 10f, 10f); }
                _g.Restore(st);
            }

            foreach (var rg in _rings)
            {
                int al = (int)(180 * Math.Max(0f, 1f - rg.Life / rg.MaxLife));
                using (var rp = new Pen(Color.FromArgb(al, rg.Col), 1.6f))
                    _g.DrawEllipse(rp, rg.X - rg.R, rg.Y - rg.R, rg.R * 2, rg.R * 2);
            }

            foreach (var p in _particles)
            {
                int a = (int)(240 * Math.Max(0f, 1f - p.Life / p.MaxLife));
                if (p.IsLine)
                {
                    float spd = (float)Math.Sqrt(p.Vx * p.Vx + p.Vy * p.Vy);
                    if (spd > 1)
                    {
                        using (var lp = new Pen(Color.FromArgb(a, p.Col), 1.3f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                            _g.DrawLine(lp, p.X, p.Y, p.X - (p.Vx / spd) * p.Size, p.Y - (p.Vy / spd) * p.Size);
                    }
                }
                else
                {
                    using (var br = new SolidBrush(Color.FromArgb(a, p.Col)))
                        _g.FillEllipse(br, p.X - p.Size, p.Y - p.Size, p.Size * 2, p.Size * 2);
                }
            }

            DrawFighter(_fighters[0]);
            DrawFighter(_fighters[1]);

            foreach (var pr in _projectiles)
            {
                var st = _g.Save();
                _g.TranslateTransform(pr.X, pr.Y);
                if (pr.Kind == "airplane")
                {
                    _g.ScaleTransform(Math.Sign(pr.Vx), 1f);
                    PointF[] wing = { new PointF(10, 0), new PointF(-8, -5), new PointF(-5, 0), new PointF(-8, 4) };
                    using (var wb = new SolidBrush(_chalk)) using (var wp = new Pen(Color.FromArgb(90, 96, 104), 1f))
                    { _g.FillPolygon(wb, wing); _g.DrawPolygon(wp, wing); }
                }
                else if (pr.Kind == "rubber")
                {
                    using (var rp = new Pen(_amber, 2f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                        _g.DrawLine(rp, -8, 0, 8, 0);
                }
                else if (pr.Kind == "coffee")
                {
                    using (var cb = new SolidBrush(_coffee))
                        _g.FillEllipse(cb, -3.5f, -3.5f, 7f, 7f);
                }
                else
                {
                    using (var trail = new Pen(Color.FromArgb(145, 200, 205, 212), 1.5f))
                        _g.DrawLine(trail, 0, 0, -Math.Sign(pr.Vx) * 20, 0);
                    _g.RotateTransform(pr.Angle * 57.2958f);
                    using (var b1 = new SolidBrush(_chalk)) using (var b2 = new SolidBrush(ColorTranslator.FromHtml(_p1Hex)))
                    { _g.FillRectangle(b1, -8, -2.2f, 16, 4.4f); _g.FillRectangle(b2, -7, -5f, 13, 3.2f); }
                }
                _g.Restore(st);
            }

            // Ultra-minimal score dots (bottom-right above taskbar)
            if (_showScore)
            {
                float sx = _rightBound - 46;
                float sy = _floorY - 16;
                for (int i = 0; i < 2; i++)
                {
                    using (var br = new SolidBrush(i < _fighters[0].Wins ? _fighters[0].Col : Color.FromArgb(60, 128, 128, 128)))
                        _g.FillEllipse(br, sx + i * 8, sy, 5, 5);
                    using (var br = new SolidBrush(i < _fighters[1].Wins ? _fighters[1].Col : Color.FromArgb(60, 128, 128, 128)))
                        _g.FillEllipse(br, sx + 22 + i * 8, sy, 5, 5);
                }
            }

            // Subtle fading chaos/weapon indicator (never loud!)
            if (_subtleToast != null && _toastTimer > 0f)
            {
                int al = (int)(190 * Math.Min(1f, _toastTimer / 0.5f));
                var sz = _g.MeasureString(_subtleToast, _noteFont);
                float tx = (_leftBound + _rightBound) * 0.5f - sz.Width * 0.5f;
                float ty = _topBound + 18;
                using (var br = new SolidBrush(Color.FromArgb((int)(al * 0.65f), 18, 18, 18)))
                using (var tb = new SolidBrush(Color.FromArgb(al, 226, 232, 240)))
                {
                    _g.FillRectangle(br, tx - 8, ty - 2, sz.Width + 16, sz.Height + 4);
                    _g.DrawString(_subtleToast, _noteFont, tb, tx, ty);
                }
            }
        }

        private void DrawFighter(Fighter f)
        {
            var st = _g.Save();
            _g.TranslateTransform(f.X, f.Y);
            _g.ScaleTransform(f.Facing * f.SquashX, f.SquashY);

            Color col = f.HitFlash > 0 ? Color.FromArgb(229, 231, 235) : (f.SlowTimer > 0 ? _coffee : f.Col);
            float breath = f.Action == "idle" ? (float)Math.Sin(f.AnimTime * 4.5f) * 1.1f : 0f;
            float hipY = -18f + breath * 0.4f, shY = -33f + breath, headY = -39.5f + breath;
            PointF lf = new PointF(-5.5f, 0), rf = new PointF(6f, 0);
            PointF bh = new PointF(-5, -24.5f), fh = new PointF(9.5f, -26);
            float lkBx = 2.5f, lkBy = -2f, rkBx = 3f, rkBy = -2.5f, baBx = -2f, baBy = 2.5f, faBx = 0f, faBy = 3f;
            float tilt = 0f;

            if (f.Action == "walk")
            {
                float s = (float)Math.Sin(f.AnimTime * 14f), c = (float)Math.Cos(f.AnimTime * 14f);
                lf = new PointF(-s * 9, -Math.Max(0, -c) * 4.5f); rf = new PointF(s * 9, -Math.Max(0, c) * 4.5f);
                bh = new PointF(s * 7, -24); fh = new PointF(-s * 7 + 3, -24); tilt = 6f;
            }
            else if (f.Action == "jump" || f.Action == "jet")
            {
                lf = new PointF(-7, -5); rf = new PointF(5, -10); bh = new PointF(-8, -36); fh = new PointF(8, -36);
                lkBx = 4f; rkBx = 5f; if (f.JetActive) tilt = 9f;
            }
            else if (f.Action == "dash")
            {
                tilt = 18f; lf = new PointF(-12, -2); rf = new PointF(6, -4); fh = new PointF(14, -26); bh = new PointF(-9, -27);
            }
            else if (f.Action == "block")
            {
                hipY = -16f; shY = -30f; headY = -36.5f; lf = new PointF(-7, 0); rf = new PointF(6, 0);
                fh = new PointF(10, -29); bh = new PointF(7, -33);
                using (var shield = new Pen(f.BlockTime <= PARRY_WINDOW_SEC ? _amber : Color.FromArgb(156, 163, 175), 1.6f))
                    _g.DrawArc(shield, -5, -36, 24, 24, -65, 130);
            }
            else if (f.Action == "jab")
            {
                fh = new PointF(28, -31); bh = new PointF(-5, -26); faBy = 0f; tilt = 5f;
                using (var sw = new Pen(Color.FromArgb(120, 229, 231, 235), 1.4f)) _g.DrawLine(sw, 13, -31, 27, -31);
            }
            else if (f.Action == "kick")
            {
                tilt = -12f; rf = new PointF(35, -22); rkBx = 0; rkBy = 0; bh = new PointF(-9, -25); fh = new PointF(5, -26);
                using (var sw = new Pen(Color.FromArgb(120, 229, 231, 235), 1.5f)) _g.DrawArc(sw, -4, -36, 38, 28, -28, 52);
            }
            else if (f.Action == "stapler") { fh = new PointF(20, -28); bh = new PointF(-5, -26); tilt = 4f; }
            else if (f.Action == "hit") { tilt = -16f; fh = new PointF(5, -35); bh = new PointF(-10, -33); }
            else if (f.Action == "ko") { _g.TranslateTransform(0, -6); _g.RotateTransform(f.KoAngle); _g.TranslateTransform(0, 6); }

            if (tilt != 0f) { _g.TranslateTransform(0, hipY); _g.RotateTransform(tilt); _g.TranslateTransform(0, -hipY); }

            using (var pen = new Pen(col, 1.9f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            using (var headFill = new SolidBrush(Color.FromArgb(240, 18, 18, 18)))
            {
                DrawLimb(pen, 0, hipY, lf.X, lf.Y, lkBx, lkBy);
                DrawLimb(pen, 0, hipY, rf.X, rf.Y, rkBx, rkBy);
                _g.DrawLine(pen, 0, hipY, 0, shY);
                DrawLimb(pen, 0, shY, bh.X, bh.Y, baBx, baBy);
                DrawLimb(pen, 0, shY, fh.X, fh.Y, faBx, faBy);
                _g.FillEllipse(headFill, -5.2f, headY - 5.2f, 10.4f, 10.4f);
                _g.DrawEllipse(pen, -5.2f, headY - 5.2f, 10.4f, 10.4f);
            }

            if (f.JetActive)
            {
                using (var jp = new Pen(Color.FromArgb(180, 156, 163, 175), 1.4f))
                { _g.DrawLine(jp, -2, 2, -4, 10); _g.DrawLine(jp, 2, 2, 4, 11); }
            }

            _g.Restore(st);

            if (f.Hp > 0)
            {
                float bw = 24f, bx = f.X - bw * 0.5f, by = f.Y - 52f;
                using (var dotBr = new SolidBrush(f.ThrowReady ? _amber : Color.FromArgb(72, 156, 163, 175)))
                {
                    float r = f.ThrowReady ? 2.1f : 1.4f;
                    _g.FillEllipse(dotBr, bx + bw * 0.5f - r, by - 4 - r, r * 2, r * 2);
                }
                using (var trackBr = new SolidBrush(Color.FromArgb(70, 128, 128, 128)))
                using (var fillBr = new SolidBrush(f.ThrowReady ? _amber : f.Col))
                {
                    _g.FillRectangle(trackBr, bx, by, bw, 2f);
                    _g.FillRectangle(fillBr, bx, by, bw * Math.Max(0f, f.Hp / 100f), 2f);
                }
                if (f.JetFuel < JET_MAX_FUEL - 0.02f)
                {
                    using (var jBr = new SolidBrush(Color.FromArgb(185, 156, 163, 175)))
                        _g.FillRectangle(jBr, bx, by + 3f, bw * Math.Max(0f, f.JetFuel / JET_MAX_FUEL), 1.2f);
                }
            }
        }

        private void PushLayeredFrame()
        {
            IntPtr screenDc = GetDC(IntPtr.Zero);
            IntPtr memDc = CreateCompatibleDC(screenDc);
            IntPtr hBitmap = IntPtr.Zero;
            IntPtr oldBitmap = IntPtr.Zero;
            try
            {
                hBitmap = _frameBmp.GetHbitmap(Color.FromArgb(0));
                oldBitmap = SelectObject(memDc, hBitmap);
                var size = new SIZE { CX = _sw, CY = _sh };
                var src = new POINT { X = 0, Y = 0 };
                var dst = new POINT { X = Left, Y = Top };
                var blend = new BLENDFUNCTION { BlendOp = AC_SRC_OVER, SourceConstantAlpha = _opacity, AlphaFormat = AC_SRC_ALPHA };
                UpdateLayeredWindow(Handle, screenDc, ref dst, ref size, memDc, ref src, 0, ref blend, ULW_ALPHA);
            }
            finally
            {
                if (oldBitmap != IntPtr.Zero) SelectObject(memDc, oldBitmap);
                if (hBitmap != IntPtr.Zero) DeleteObject(hBitmap);
                DeleteDC(memDc);
                ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _exiting = true;
                UnregisterHotKey(Handle, HOTKEY_ID);
                if (_gameTimer != null) _gameTimer.Dispose();
                if (_scanTimer != null) _scanTimer.Dispose();
                if (_noteFont != null) _noteFont.Dispose();
                if (_g != null) _g.Dispose();
                if (_frameBmp != null) _frameBmp.Dispose();
                if (_tray != null) _tray.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
