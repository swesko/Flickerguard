using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Win32;

namespace FlickerGuard;

/// <summary>The main window: header, tabs, and the loop that measures twice a second. The tabs themselves are built in MainForm.Pages.cs.</summary>
public partial class MainForm : Form
{
    readonly AppSettings _cfg = AppSettings.Load();
    readonly MetricsEngine _metrics = new();
    readonly ScreenSampler _screen = new();
    readonly CsvLogger _csv = new();
    readonly PresentMonReader _pm;
    readonly SmartCapRunner _smartCap = new();
    readonly System.Windows.Forms.Timer _timer = new() { Interval = 500 }, _toastTimer = new() { Interval = 8000 };
    volatile bool _busy;
    volatile DisplayInfo _display;
    double _windowSec = 60;
    DateTime _lastSlow = DateTime.MinValue, _lastAdvice = DateTime.MinValue, _lastDriverRead = DateTime.Now;
    readonly ConcurrentDictionary<string, (uint? mode, uint? state)> _vrrOverrideCache = new(StringComparer.OrdinalIgnoreCase);
    Tick _lastTick;

    // refresh rate switching for game profiles
    string _activeProfileExe, _profileDevice;
    int _hzBeforeProfile;
    bool _desktopHzApplied;

    readonly Panel _content = new() { Dock = DockStyle.Fill, BackColor = Theme.Bg };
    readonly Dictionary<string, Control> _pages = new();
    readonly Label _status = new() { AutoSize = true, ForeColor = Theme.Text2, Margin = new Padding(12, 9, 0, 0) };
    readonly Pill _pMon = new(), _pGsync = new(), _pFrames = new(), _pFront = new();
    readonly TabStrip _tabs = new() { Dock = DockStyle.Top };

    public MainForm()
    {
        SuspendLayout();
        // all sizes below are for 100% Windows scaling; this makes Windows Forms enlarge them on a scaled screen
        AutoScaleDimensions = new SizeF(96, 96); AutoScaleMode = AutoScaleMode.Dpi;
        Text = "FlickerGuard";
        ClientSize = new Size(1384, 861); MinimumSize = new Size(1100, 720);
        BackColor = Theme.Bg; ForeColor = Theme.Text; Font = new Font("Segoe UI", 9.5f);
        StartPosition = FormStartPosition.CenterScreen;

        _display = DisplayManager.Resolve(_cfg.MonitorDevice);

        // ---- header: logo, title, live status pills, pause button ----
        var header = new TableLayoutPanel { Dock = DockStyle.Top, Height = 88, BackColor = Theme.Bg, ColumnCount = 3, RowCount = 2, Padding = new Padding(18, 12, 18, 0) };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 54)); header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.RowStyles.Add(new RowStyle(SizeType.Absolute, 38)); header.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        var logo = new Logo { Size = new Size(42, 42), Margin = new Padding(0, 4, 0, 0) };
        header.Controls.Add(logo, 0, 0); header.SetRowSpan(logo, 2);
        var titleRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0), BackColor = Theme.Bg };
        titleRow.Controls.Add(new Label { Text = "FlickerGuard", Font = new Font("Segoe UI Semibold", 16f), ForeColor = Theme.Text, AutoSize = true, Margin = new Padding(0, 0, 4, 0) });
        titleRow.Controls.Add(new Label { Text = "v" + AppVersion, ForeColor = Theme.Text2, AutoSize = true, Margin = new Padding(0, 9, 0, 0) });
        titleRow.Controls.Add(_status);
        header.Controls.Add(titleRow, 1, 0);
        var pills = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(4, 2, 0, 0), BackColor = Theme.Bg };
        pills.Controls.AddRange(new Control[] { _pMon, _pGsync, _pFrames, _pFront });
        header.Controls.Add(pills, 1, 1);
        var startStop = new FButton("Resume monitoring") { Text = "Pause monitoring" };   // made wide enough for the longer text
        startStop.Click += (_, _) =>
        {
            _timer.Enabled = !_timer.Enabled;
            _pm.Paused = !_timer.Enabled; // frames would otherwise pile up in memory while paused
            bool on = _timer.Enabled;
            Task.Run(() => _smartCap.SetEnabled(_timer.Enabled)); // nobody would adjust the cap while paused
            startStop.Text = on ? "Pause monitoring" : "Resume monitoring";
            startStop.Primary = !on;
            if (!on) _pFront.Set("Paused", Theme.Warning);
        };
        header.Controls.Add(startStop, 2, 0);

        _tabs.Tabs.AddRange(new[]
        {
            new TabStrip.Tab("Dashboard", "\uE9D2"), new TabStrip.Tab("Fixes", "\uE90F"), new TabStrip.Tab("Smart cap", "\uEC4A"), new TabStrip.Tab("Brightness", "\uE706"), new TabStrip.Tab("Game profiles", "\uE7FC"),
            new TabStrip.Tab("Changes / Undo", "\uE7A7"), new TabStrip.Tab("Setup", "\uE713")
        });
        _tabs.TabChanged += ShowPage;

        Controls.Add(_content); Controls.Add(_tabs); Controls.Add(header);
        _content.Padding = new Padding(10, 6, 10, 10);

        _pm = new PresentMonReader(_metrics.Clock, _metrics.AddFrame);
        _pages["Dashboard"] = BuildDashboard();
        _pages["Fixes"] = BuildFixes();
        _pages["Smart cap"] = BuildSmartCap();
        _pages["Brightness"] = BuildBrightness();
        _pages["Game profiles"] = BuildProfiles();
        _pages["Changes / Undo"] = BuildUndo();
        _pages["Setup"] = BuildSetup();
        FillRates();
        foreach (var p in _pages.Values) { p.Dock = DockStyle.Fill; p.Visible = false; _content.Controls.Add(p); }
        _tabs.Select("Dashboard");
        ResumeLayout(true);

        HandleCreated += (_, _) => Ui.DarkTitleBar(this);
        Load += (_, _) =>
        {
            // a small or strongly scaled screen: never open larger than the screen
            var free = Screen.FromControl(this).WorkingArea;
            MinimumSize = new Size(Math.Min(MinimumSize.Width, free.Width), Math.Min(MinimumSize.Height, free.Height));
            if (Width > free.Width || Height > free.Height) Bounds = Rectangle.Intersect(free, new Rectangle(free.Location, Size));
        };
        _metrics.AppVrr = exe => _vrrOverrideCache.GetOrAdd(exe, NvidiaManager.ReadAppGsync);
        _toastTimer.Tick += (_, _) => { _toastTimer.Stop(); _status.Text = ""; };
        Shown += (_, _) =>
        {
            if (_demo) return;
            StartPresentMon();
            Task.Run(SmartCapRunner.RestoreLeftovers).ContinueWith(_ => OnUi(RefreshUndo));
            Task.Run(() => { _ = NvidiaManager.Available; OnUi(RefreshDriverState); });
            SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
            _timer.Start();
        };
        _timer.Tick += (_, _) => OnTick();
        Activated += (_, _) => { if (_lastTick != null) UpdateUi(_lastTick); };   // it isn't redrawn while a game covers it
        FormClosing += OnClosingForm;
    }

    // ---------------- helpers ----------------
    /// <summary>For example "0.4.0-alpha.1" (without the build code .NET adds after a +).</summary>
    static string AppVersion => Application.ProductVersion.Split('+')[0];

    /// <summary>Runs something on the window's thread. Does nothing when the window is already closed.</summary>
    void OnUi(Action a)
    {
        try { if (!IsDisposed && IsHandleCreated) BeginInvoke(a); } catch (InvalidOperationException) { }
    }

    /// <summary>Ctrl+Tab, Ctrl+Shift+Tab and Ctrl+1 to Ctrl+7 switch tabs.</summary>
    protected override bool ProcessCmdKey(ref Message msg, Keys k)
    {
        if (k == (Keys.Control | Keys.Tab)) { _tabs.Next(1); return true; }
        if (k == (Keys.Control | Keys.Shift | Keys.Tab)) { _tabs.Next(-1); return true; }
        if (k >= (Keys.Control | Keys.D1) && k <= (Keys.Control | Keys.D7)) { _tabs.Go((int)(k & Keys.KeyCode) - (int)Keys.D1); return true; }
        return base.ProcessCmdKey(ref msg, k);
    }

    void ShowPage(string name)
    {
        foreach (var kv in _pages) kv.Value.Visible = kv.Key == name;
        if (name == "Dashboard") UpdateCharts();
        if (name == "Changes / Undo") RefreshUndo();
        if (name == "Brightness") RefreshBrightness();
        if (name == "Smart cap") RefreshSmartCap();
        if (name == "Fixes") { RefreshDriverState(); RefreshAdvice(); }
        if (name == "Setup") RefreshSetup();
    }

    void Toast(string err, string okText)
    {
        if (err != null) MessageBox.Show(this, err, "FlickerGuard", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        else { _status.ForeColor = Theme.Good; _status.Text = "✓  " + okText; _toastTimer.Stop(); _toastTimer.Start(); }
        RefreshUndo();
    }

    void StartPresentMon()
    {
        _pm.Start(PresentMonReader.FindExe(_cfg.PresentMonPath), _cfg.PresentMonArgs);
        RefreshSetup();
    }

    // ---------------- monitor ----------------
    /// <summary>Resolution, refresh rate or the set of monitors changed, also when that was done in Windows or by a game.</summary>
    void OnDisplayChanged(object sender, EventArgs e) => OnUi(ReloadDisplay);

    void ReloadDisplay()
    {
        _display = DisplayManager.Resolve(_cfg.MonitorDevice);
        FillRates();
    }

    // ---------------- loop ----------------
    /// <summary>True when another program's window hides this one completely, for example a fullscreen game.</summary>
    bool CoveredByOther()
    {
        var front = Native.GetForegroundWindow();
        if (front == Handle || front == IntPtr.Zero) return false;
        Native.GetWindowThreadProcessId(front, out var pid);
        if (MetricsEngine.IsDesktop(ForegroundApp.Name(front, pid) ?? "idle")) return false;   // the desktop "window" is screen-sized but lies behind everything
        if (!Native.GetWindowRect(front, out var r)) return false;
        return Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom).Contains(Rectangle.Intersect(Bounds, Screen.FromControl(this).Bounds));
    }

    void OnTick()
    {
        if (_busy) return;
        _busy = true;
        var display = _display;
        bool visible = Visible && WindowState != FormWindowState.Minimized && !CoveredByOther();
        Rectangle? selfRect = visible ? Bounds : null;
        Task.Run(() =>
        {
            try
            {
                var shot = display != null ? _screen.Sample(display.Bounds, _cfg.DarkLumaMax, selfRect) : _screen.Last;
                var tick = _metrics.Compute(shot, display, _cfg);
                tick.Light = ReadBrightness(display);
                _smartCap.Update(tick, _cfg, _metrics, display?.RefreshHz ?? 60);
                if (_cfg.CsvLogging) _csv.Write(tick);
                OnUi(() =>
                {
                    _lastTick = tick;
                    if (!visible || !_timer.Enabled) return;   // nobody can see it: don't spend time on drawing
                    try { UpdateUi(tick); } catch (Exception ex) { AppPaths.Log("Drawing failed: " + ex); }
                });
            }
            catch (Exception ex) { AppPaths.Log("Tick failed: " + ex); }
            finally { _busy = false; }
        });

        if ((DateTime.Now - _lastSlow).TotalSeconds >= 2)
        {
            _lastSlow = DateTime.Now;
            RunProfileWatcher();
        }
        // pick up G-SYNC changes made outside FlickerGuard (NVIDIA Control Panel / NVIDIA App)
        if ((DateTime.Now - _lastDriverRead).TotalSeconds >= 30)
        {
            _lastDriverRead = DateTime.Now;
            _vrrOverrideCache.Clear();
            RefreshDriverState();
        }
        if (visible && _pages["Fixes"].Visible && (DateTime.Now - _lastAdvice).TotalSeconds >= 10) RefreshAdvice();
    }

    void UpdateUi(Tick t)
    {
        bool pm = t.Source.StartsWith("PresentMon");
        _pMon.Set($"{_display?.MonitorName ?? "Monitor"}  {_display?.RefreshHz} Hz", Ui.Accent);
        _pGsync.Set(NvidiaManager.Available ? "G-SYNC: " + (t.GsyncMode is uint gm ? NvidiaManager.Describe(NvidiaManager.VRR_MODE, gm) : "?") : "NVIDIA: not available",
            !NvidiaManager.Available ? Theme.Text2 : t.GsyncMode == 2 ? Theme.Warning : Theme.Good);
        _pFrames.Set(pm ? "PresentMon: live" : "PresentMon: no frames (see Setup)", pm ? Theme.Good : Theme.Warning);
        _pFront.Set($"In front: {t.App}{(t.Fullscreen ? " (fullscreen)" : "")}", Theme.Blue);
        if (_smartCap.Warning != null) { _toastTimer.Stop(); _status.ForeColor = Theme.Warning; _status.Text = "⚠  " + _smartCap.Warning; }
        else if (_status.Text.StartsWith("⚠")) _status.Text = "";

        if (_pages["Dashboard"].Visible)
        {
            _tFps.Set(t.Fps > 0 ? t.Fps.ToString("0") : "-", t.App);
            _tFrame.Set(t.FrameMs > 0 ? t.FrameMs.ToString("0.0") + " ms" : "-", $"worst 1%: {t.FrameP99Ms:0} ms, ±{t.JitterPct:0}%");
            _tPanel.Set(t.PanelHzEst.ToString("0") + " Hz", t.VrrLikely ? (t.LfcMultiplier > 1 ? $"VRR, frame doubling x{t.LfcMultiplier}" : "follows FPS (VRR)") : $"fixed {t.WindowsHz:0} Hz");
            _tVrr.Set(t.VrrFactor >= 0.85 ? "On" : t.VrrFactor >= 0.6 ? "Likely" : t.VrrFactor >= 0.4 ? "Unsure" : "Off", t.VrrState,
                t.VrrFactor >= 0.6 ? Theme.Warning : t.VrrFactor >= 0.4 ? Theme.Text2 : Theme.Good);
            _tDark.Set(t.DarkGrayPct.ToString("0") + " %", $"mean level {t.MeanLuma:0} of 255");
            var (c, lbl) = Theme.RiskLevel(t.Risk);
            _tRisk.Set(t.Risk.ToString("0"), lbl + " (0 to 100)", c);
            _why.Text = "Why this risk: " + t.RiskWhy;
            UpdateCharts();
        }
        if (_pages["Brightness"].Visible) RefreshBrightness();
        if (_pages["Smart cap"].Visible) RefreshSmartCap();
        if (_pages["Setup"].Visible) RefreshSetup();
    }

    void UpdateCharts()
    {
        var data = _metrics.Last(_windowSec);
        _cFps.SetData(data); _cRisk.SetData(data); _cFrame.SetData(data); _cDark.SetData(data);
        var last = _metrics.Last(60);
        // Keep showing the app/game you were just using when you click FlickerGuard to inspect the Dashboard
        var app = last.LastOrDefault(x => !MetricsEngine.IsDesktop(x.App) && x.Source == "PresentMon")?.App
               ?? last.LastOrDefault(x => !x.App.Equals("flickerguard.exe", StringComparison.OrdinalIgnoreCase))?.App
               ?? last.LastOrDefault()?.App;
        _hist.SetData(last.Where(x => x.App == app && x.Source.StartsWith("PresentMon"))
            .SelectMany(x => RiskModel.NewestTickFrames(x.RecentFrameMs, x.Fps)));
    }

    static bool IsRunning(string exe)
    {
        try
        {
            var ps = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe));
            foreach (var p in ps) p.Dispose();
            return ps.Length > 0;
        }
        catch { return false; }
    }

    /// <summary>Switch refresh rate while a profiled game is running.</summary>
    void RunProfileWatcher()
    {
        // switched off while a game runs: go back to the desktop rate, as if the game had closed
        var running = _cfg.AutoProfiles ? _cfg.Profiles.FirstOrDefault(p => p.RefreshHz > 0 && IsRunning(p.Exe)) : null;
        if (running == null && _activeProfileExe != null) { EndProfile(); return; }
        if (_display == null) return;
        if (running != null && _activeProfileExe != running.Exe)
        {
            // the rate to go back to is the one from just before the game, on the monitor that was switched
            if (_activeProfileExe == null) { _hzBeforeProfile = DisplayManager.GetCurrentRefresh(_display.DeviceName); _profileDevice = _display.DeviceName; }
            _activeProfileExe = running.Exe;
            var err = DisplayManager.SetRefreshRate(_profileDevice, running.RefreshHz);
            AppPaths.Log($"Profile {running.Exe}: refresh {running.RefreshHz} Hz {(err ?? "ok")}");
            if (err != null) { _status.ForeColor = Theme.Warning; _status.Text = $"{running.Exe}: {err}"; _toastTimer.Stop(); _toastTimer.Start(); }
            ReloadDisplay();
        }
        else if (running == null && !_desktopHzApplied && _cfg.AutoProfiles && _cfg.DesktopRefreshHz > 0)
        {
            // once at startup only: a refresh rate picked by hand on the Fixes tab must not be undone 2 s later
            _desktopHzApplied = true;
            DisplayManager.SetRefreshRate(_display.DeviceName, _cfg.DesktopRefreshHz);
            ReloadDisplay();
        }
    }

    /// <summary>The profiled game closed (or FlickerGuard does): put the refresh rate back.</summary>
    void EndProfile()
    {
        _activeProfileExe = null;
        int back = _cfg.DesktopRefreshHz > 0 ? _cfg.DesktopRefreshHz : _hzBeforeProfile;
        if (back > 0 && _profileDevice != null && DisplayManager.SetRefreshRate(_profileDevice, back) is string err) AppPaths.Log("Refresh rate not put back: " + err);
        ReloadDisplay();
    }

    void OnClosingForm(object sender, FormClosingEventArgs e)
    {
        _timer.Stop(); _toastTimer.Stop();
        SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
        if (_activeProfileExe != null) EndProfile();
        _smartCap.SetEnabled(false);
        _pm.Dispose(); _csv.Dispose(); _screen.Dispose(); _light.Dispose(); _lightLog.Save();
    }
}
