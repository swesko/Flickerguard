using System.Diagnostics;

namespace FlickerGuard;

public partial class MainForm : Form
{
    readonly AppSettings _cfg = AppSettings.Load();
    readonly MetricsEngine _metrics = new();
    readonly ScreenSampler _screen = new();
    readonly CsvLogger _csv = new();
    PresentMonReader _pm;
    readonly SmartCapRunner _smartCap = new();
    readonly System.Windows.Forms.Timer _timer = new() { Interval = 500 };
    bool _busy;
    DisplayInfo _display;
    int _startupHz;
    double _windowSec = 60;
    string _activeProfileExe;
    bool _desktopHzApplied;
    DateTime _lastSlow = DateTime.MinValue, _lastAdvice = DateTime.MinValue, _lastDriverRead = DateTime.Now;
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, (uint? mode, uint? state)> _vrrOverrideCache = new(StringComparer.OrdinalIgnoreCase);

    // UI
    readonly Panel _content = new() { Dock = DockStyle.Fill, BackColor = Theme.Bg };
    readonly Dictionary<string, Control> _pages = new();
    readonly Label _status = new() { AutoSize = true, ForeColor = Theme.Text2, Margin = new Padding(4, 6, 0, 0) };
    readonly Pill _pMon = new(), _pGsync = new(), _pFrames = new(), _pFront = new();
    readonly TabStrip _tabs = new() { Dock = DockStyle.Top };
    StatTile _tVrr;
    ComboBox _cbApp;
    CheckBox _chkMpo;
    StatTile _tFps, _tFrame, _tPanel, _tDark, _tRisk;
    LineChart _cFps, _cFrame, _cRisk, _cDark;
    Histogram _hist;
    Label _why;
    FlowLayoutPanel _recList;
    ComboBox _cbMonitor, _cbHz, _cbGsync, _cbDesktopHz;
    NumericUpDown _nCap;
    CheckBox _chkWinVrr, _chkAuto, _chkCsv;
    Label _lblDriver, _lblLfc, _lblSmart, _lblSmartApps;
    LineChart _cSmart;
    ComboBox _cbSmart;
    DataGridView _grid;
    ListView _undoList;
    TextBox _tbPm, _tbPmArgs;
    NumericUpDown _nLfc, _nVrrMin, _nDark;

    public MainForm()
    {
        Text = "FlickerGuard - OLED VRR flicker monitor & fixer";
        Width = 1400; Height = 900; MinimumSize = new Size(1100, 720);
        BackColor = Theme.Bg; ForeColor = Theme.Text; Font = new Font("Segoe UI", 9.5f);
        StartPosition = FormStartPosition.CenterScreen;

        _display = DisplayManager.Resolve(_cfg.MonitorDevice);
        _startupHz = _display?.RefreshHz ?? 0;

        // ---- header: logo, title, live status pills, pause button ----
        var header = new TableLayoutPanel { Dock = DockStyle.Top, Height = 92, BackColor = Theme.Bg, ColumnCount = 3, RowCount = 2, Padding = new Padding(18, 12, 18, 0) };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 50)); header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.RowStyles.Add(new RowStyle(SizeType.Absolute, 40)); header.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        var logo = new Logo { Size = new Size(40, 40), Margin = new Padding(0) };
        header.Controls.Add(logo, 0, 0); header.SetRowSpan(logo, 2);
        var titleRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0), BackColor = Theme.Bg };
        titleRow.Controls.Add(new Label { Text = "FlickerGuard", Font = new Font("Segoe UI Semibold", 17f), ForeColor = Theme.Text, AutoSize = true, Margin = new Padding(0, 0, 8, 0) });
        titleRow.Controls.Add(new Label { Text = "OLED VRR flicker monitor & fixer  ·  v" + AppVersion, Font = new Font("Segoe UI", 9.5f), ForeColor = Theme.Text2, AutoSize = true, Margin = new Padding(0, 10, 0, 0) });
        titleRow.Controls.Add(_status);
        header.Controls.Add(titleRow, 1, 0);
        var pills = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 2, 0, 0), BackColor = Theme.Bg };
        pills.Controls.AddRange(new Control[] { _pMon, _pGsync, _pFrames, _pFront });
        header.Controls.Add(pills, 1, 1);
        var startStop = new FButton("Pause monitoring");
        startStop.Click += (_, _) =>
        {
            _timer.Enabled = !_timer.Enabled;
            _pm.Paused = !_timer.Enabled; // frames would otherwise pile up in memory while paused
            _smartCap.SetEnabled(_timer.Enabled); // nobody would adjust the cap while paused
            startStop.Text = _timer.Enabled ? "Pause monitoring" : "Resume monitoring";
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

        _pages["Dashboard"] = BuildDashboard();
        _pages["Fixes"] = BuildFixes();
        _pages["Smart cap"] = BuildSmartCap();
        _pages["Brightness"] = BuildBrightness();
        _pages["Game profiles"] = BuildProfiles();
        _pages["Changes / Undo"] = BuildUndo();
        _pages["Setup"] = BuildSetup();
        foreach (var p in _pages.Values) { p.Dock = DockStyle.Fill; p.Visible = false; _content.Controls.Add(p); }
        _tabs.Select("Dashboard");
        HandleCreated += (_, _) => Ui.DarkTitleBar(this);

        _pm = new PresentMonReader(_metrics.Clock, _metrics.AddFrame);
        _metrics.AppVrr = exe => _vrrOverrideCache.GetOrAdd(exe, k => (NvidiaManager.GetApp(k, NvidiaManager.VRR_MODE), NvidiaManager.GetApp(k, NvidiaManager.VRR_APP_OVERRIDE)));
        Shown += (_, _) =>
        {
            if (_demo) return;
            StartPresentMon();
            Task.Run(SmartCapRunner.RestoreLeftovers).ContinueWith(_ => { if (!IsDisposed && IsHandleCreated) BeginInvoke(RefreshUndo); });
            Task.Run(() => { _ = NvidiaManager.Available; BeginInvoke(RefreshDriverState); });
            _timer.Start();
        };
        _timer.Tick += (_, _) => OnTick();
        FormClosing += OnClosingForm;
    }

    // ---------------- helpers ----------------
    /// <summary>For example "0.4.0-alpha.1" (without the build code .NET adds after a +).</summary>
    static string AppVersion => Application.ProductVersion.Split('+')[0];

    static FButton MakeButton(string text, int width = 0, bool primary = false)
    {
        var b = new FButton(text, primary);
        if (width > 0) b.Width = width;
        return b;
    }

    static Label H(string text, float size = 13f) => new() { Text = text, Font = new Font("Segoe UI Semibold", size), ForeColor = Theme.Text, AutoSize = true, Margin = new Padding(0, 14, 0, 6) };
    static Label P(string text, int width = 900) => new() { Text = text, ForeColor = Theme.Text2, MaximumSize = new Size(width, 0), AutoSize = true, Margin = new Padding(0, 0, 0, 8) };

    static ComboBox Combo(int width) => new() { Width = width, DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Theme.Surface2, ForeColor = Theme.Text, FlatStyle = FlatStyle.Flat };

    static FlowLayoutPanel Row() => new() { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Margin = new Padding(0, 2, 0, 6) };

    static Label L(string text) => new() { Text = text, ForeColor = Theme.Text, AutoSize = true, Margin = new Padding(0, 8, 8, 0) };

    void ShowPage(string name)
    {
        foreach (var kv in _pages) kv.Value.Visible = kv.Key == name;
        if (name == "Changes / Undo") RefreshUndo();
        if (name == "Brightness") RefreshBrightness();
        if (name == "Smart cap") RefreshSmartCap();
        if (name == "Fixes") { RefreshDriverState(); RefreshAdvice(); }
    }

    void Toast(string err, string okText)
    {
        if (err != null) MessageBox.Show(this, err, "FlickerGuard", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        else _status.Text = "✓  " + okText;
        RefreshUndo();
    }

    // ---------------- Dashboard ----------------
    Control BuildDashboard()
    {
        var root = new TableLayoutPanel { ColumnCount = 1, RowCount = 5, Padding = new Padding(12), BackColor = Theme.Bg };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 112));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));

        var tiles = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 6, Margin = new Padding(0) };
        for (int i = 0; i < 6; i++) tiles.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 16.66f));
        StatTile T(string l) { var t = new StatTile { Label = l, Dock = DockStyle.Fill, Margin = new Padding(4) }; return t; }
        tiles.Controls.Add(_tFps = T("FPS (app in front)"), 0, 0);
        tiles.Controls.Add(_tFrame = T("Frame time"), 1, 0);
        tiles.Controls.Add(_tPanel = T("Panel refresh (estimated)"), 2, 0);
        tiles.Controls.Add(_tVrr = T("VRR for this app"), 3, 0);
        tiles.Controls.Add(_tDark = T("Dark-gray screen area"), 4, 0);
        tiles.Controls.Add(_tRisk = T("Flicker risk"), 5, 0);
        root.Controls.Add(tiles, 0, 0);

        var range = Row();
        range.Controls.Add(L("Time range:"));
        foreach (var (lbl, sec) in new[] { ("1 min", 60.0), ("5 min", 300.0), ("30 min", 1800.0) })
        {
            var b = MakeButton(lbl, 70); b.Click += (_, _) => { _windowSec = sec; UpdateCharts(); }; range.Controls.Add(b);
        }
        var exportBtn = MakeButton("Open CSV log folder");
        exportBtn.Click += (_, _) => Process.Start("explorer.exe", AppPaths.Logs);
        range.Controls.Add(exportBtn);
        root.Controls.Add(range, 0, 1);

        var charts1 = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Margin = new Padding(0) };
        charts1.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50)); charts1.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        _cFps = new LineChart
        {
            Title = "FPS vs. estimated panel refresh", Unit = "Hz", Dock = DockStyle.Fill, Margin = new Padding(4),
            SeriesList =
            {
                new Series { Name = "FPS", Color = Theme.Blue, Value = t => t.Fps, Format = "0" },
                new Series { Name = "Panel Hz (est.)", Color = Theme.Orange, Value = t => t.PanelHzEst, Format = "0" }
            },
            Bands = { new Band { From = 58, To = 65, Color = Theme.Warning, Label = "LFC flip zone" } }
        };
        _cRisk = new LineChart
        {
            Title = "Flicker risk", Unit = "/100", FixedMin = 0, FixedMax = 100, Dock = DockStyle.Fill, Margin = new Padding(4),
            SeriesList = { new Series { Name = "Risk", Color = Theme.Text, Value = t => t.Risk, Format = "0" } },
            Bands =
            {
                new Band { From = 0, To = 25, Color = Theme.Good, Label = "Low" },
                new Band { From = 25, To = 50, Color = Theme.Warning, Label = "Moderate" },
                new Band { From = 50, To = 75, Color = Theme.Serious, Label = "High" },
                new Band { From = 75, To = 100, Color = Theme.Critical, Label = "Severe" },
            }
        };
        charts1.Controls.Add(_cFps, 0, 0); charts1.Controls.Add(_cRisk, 1, 0);
        root.Controls.Add(charts1, 0, 2);

        var charts2 = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, Margin = new Padding(0) };
        for (int i = 0; i < 3; i++) charts2.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.3f));
        _cFrame = new LineChart
        {
            Title = "Frame time", Unit = "ms", Dock = DockStyle.Fill, Margin = new Padding(4),
            SeriesList =
            {
                new Series { Name = "Average", Color = Theme.Blue, Value = t => t.FrameMs, Format = "0.0" },
                new Series { Name = "Worst 1%", Color = Theme.Orange, Value = t => t.FrameP99Ms, Format = "0.0" }
            }
        };
        _cDark = new LineChart
        {
            Title = "Dark-gray area of screen", Unit = "%", FixedMin = 0, FixedMax = 100, Dock = DockStyle.Fill, Margin = new Padding(4),
            SeriesList = { new Series { Name = "Dark gray", Color = Theme.Aqua, Value = t => t.DarkGrayPct, Format = "0" } }
        };
        _hist = new Histogram { Dock = DockStyle.Fill, Margin = new Padding(4) };
        charts2.Controls.Add(_cFrame, 0, 0); charts2.Controls.Add(_cDark, 1, 0); charts2.Controls.Add(_hist, 2, 0);
        root.Controls.Add(charts2, 0, 3);

        _why = new Label { Dock = DockStyle.Fill, ForeColor = Theme.Text2, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
        root.Controls.Add(_why, 0, 4);
        return root;
    }

    // ---------------- Fixes ----------------
    Control BuildFixes()
    {
        var page = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(20), BackColor = Theme.Bg };
        page.Controls.Add(H("Suggested fixes (based on the last 30 seconds)", 14f));
        page.Controls.Add(P("Every change is recorded first and can be undone on the 'Changes / Undo' page. Driver settings are the same ones NVIDIA Control Panel uses."));
        var refresh = MakeButton("Re-check now"); refresh.Click += (_, _) => RefreshAdvice();
        page.Controls.Add(refresh);
        _recList = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = new Padding(0, 8, 0, 8) };
        page.Controls.Add(_recList);

        page.Controls.Add(H("Manual controls", 14f));
        _lblDriver = P("NVIDIA: checking...");
        page.Controls.Add(_lblDriver);

        // monitor + refresh
        var r1 = Row();
        r1.Controls.Add(L("Monitor"));
        _cbMonitor = Combo(430);
        foreach (var d in DisplayManager.GetDisplays()) _cbMonitor.Items.Add(d);
        _cbMonitor.SelectedItem = _cbMonitor.Items.Cast<DisplayInfo>().FirstOrDefault(d => d.DeviceName == _display?.DeviceName);
        _cbMonitor.SelectedIndexChanged += (_, _) =>
        {
            if (_cbMonitor.SelectedItem is DisplayInfo d) { _display = d; _cfg.MonitorDevice = d.DeviceName; _cfg.Save(); FillRates(); }
        };
        r1.Controls.Add(_cbMonitor);
        r1.Controls.Add(L("   Refresh rate"));
        _cbHz = Combo(90); r1.Controls.Add(_cbHz);
        var applyHz = MakeButton("Apply");
        applyHz.Click += (_, _) =>
        {
            if (_display == null || _cbHz.SelectedItem is not int hz) return;
            Toast(DisplayManager.SetRefreshRate(_display.DeviceName, hz), $"Refresh rate set to {hz} Hz");
            _display = DisplayManager.Resolve(_display.DeviceName);
        };
        r1.Controls.Add(applyHz);
        page.Controls.Add(r1);

        // global fps cap
        var r2 = Row();
        r2.Controls.Add(L("Global FPS cap (NVIDIA Max Frame Rate)"));
        _nCap = new NumericUpDown { Minimum = 0, Maximum = 1000, Width = 80, BackColor = Theme.Surface2, ForeColor = Theme.Text };
        r2.Controls.Add(_nCap);
        var applyCap = MakeButton("Apply"); applyCap.Click += (_, _) => Toast(NvidiaManager.SetGlobal(NvidiaManager.FRL_FPS, (uint)_nCap.Value), _nCap.Value == 0 ? "Global cap off" : $"Global cap {_nCap.Value} fps");
        var offCap = MakeButton("Turn cap off"); offCap.Click += (_, _) => { _nCap.Value = 0; Toast(NvidiaManager.SetGlobal(NvidiaManager.FRL_FPS, 0), "Global cap off"); };
        r2.Controls.Add(applyCap); r2.Controls.Add(offCap);
        page.Controls.Add(r2);

        // gsync mode
        var r3 = Row();
        r3.Controls.Add(L("G-SYNC mode"));
        _cbGsync = Combo(260);
        _cbGsync.Items.AddRange(new object[] { "Off", "Fullscreen only (recommended)", "Fullscreen and windowed" });
        r3.Controls.Add(_cbGsync);
        var applyG = MakeButton("Apply");
        applyG.Click += (_, _) => { if (_cbGsync.SelectedIndex >= 0) Toast(NvidiaManager.SetGlobalGsyncMode((uint)_cbGsync.SelectedIndex), "G-SYNC mode changed (restart open apps and games)"); RefreshDriverState(); };
        r3.Controls.Add(applyG);
        page.Controls.Add(r3);
        page.Controls.Add(P("Note: G-SYNC must also be ticked in NVIDIA Control Panel > Set up G-SYNC for this monitor. This setting picks where it applies."));

        // windows vrr
        _chkWinVrr = new CheckBox { Text = "Windows 'Variable refresh rate' for windowed DirectX games (VRROptimizeEnable)", AutoSize = true, ForeColor = Theme.Text, Margin = new Padding(0, 6, 0, 6) };
        _chkWinVrr.Click += (_, _) => Toast(WindowsVrr.Set("VRROptimizeEnable", _chkWinVrr.Checked), "Windows VRR setting changed (restart games)");
        page.Controls.Add(_chkWinVrr);

        page.Controls.Add(H("G-SYNC off for one app", 12f));
        page.Controls.Add(P("For desktop apps that flicker even when you just look at them (Claude, Discord, Spotify, launchers...). Sets NVIDIA's 'G-SYNC Application Mode' to Off for that .exe only; games keep G-SYNC. Restart the app afterwards."));
        var r4 = Row();
        _cbApp = Combo(300); _cbApp.DropDownStyle = ComboBoxStyle.DropDown;
        _cbApp.DropDown += (_, _) =>
        {
            var seen = _metrics.Last(1800).Select(t => t.App).Where(a => !MetricsEngine.IsDesktop(a)).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(a => a).ToArray();
            var cur = _cbApp.Text; _cbApp.Items.Clear(); _cbApp.Items.AddRange(seen); _cbApp.Text = cur;
        };
        r4.Controls.Add(_cbApp);
        var offApp = MakeButton("G-SYNC off for this app", 0, true);
        offApp.Click += (_, _) => { var exe = AppExe(); if (exe != null) { Toast(Advisor.SaveProfile(_cfg, exe, p => p.Vrr = "Off"), $"G-SYNC off for {exe} (restart it)"); _vrrOverrideCache.Clear(); RefreshGrid(); } };
        var defApp = MakeButton("Back to default");
        defApp.Click += (_, _) => { var exe = AppExe(); if (exe != null) { Toast(Advisor.SaveProfile(_cfg, exe, p => p.Vrr = "Default"), $"{exe} back to default G-SYNC"); _vrrOverrideCache.Clear(); RefreshGrid(); } };
        r4.Controls.Add(offApp); r4.Controls.Add(defApp);
        page.Controls.Add(r4);

        _chkMpo = new CheckBox { Text = "Turn off Multi-Plane Overlay (MPO): fixes some Chromium/Electron app flicker. Restart needed; may be ignored on Windows 11 24H2+", AutoSize = true, ForeColor = Theme.Text, Margin = new Padding(0, 8, 0, 6) };
        _chkMpo.Click += (_, _) => Toast(WindowsMpo.SetDisabled(_chkMpo.Checked), _chkMpo.Checked ? "MPO off: restart Windows to apply" : "MPO back on: restart Windows to apply");
        page.Controls.Add(_chkMpo);

        page.Controls.Add(H("Frame-doubling fix (LFC): stop the 60/120 Hz flip", 12f));
        page.Controls.Add(P("When a game runs near 60 fps, NVIDIA's driver keeps switching frame doubling on and off, so this 240 Hz OLED jumps between ~60 and ~120 Hz and dark grays flicker. " +
                            "This fix tells the driver to double frames only below the monitor's VRR minimum (48 Hz), the same hidden setting NVIDIA G-SYNC Tweaks changes (credit: Orbmu2k's driver research). " +
                            "It is undocumented by NVIDIA, applies to every monitor on this GPU, is saved on the Undo page, and only works after a display-driver restart (screens go black for a few seconds; close games and recording apps first) or a Windows restart."));
        _lblLfc = P("Current: checking...");
        _lblLfc.ForeColor = Theme.Text;
        page.Controls.Add(_lblLfc);
        var r5 = Row();
        var lfcOn = MakeButton("Use lowest multiplier (fix)", 0, true);
        lfcOn.Click += (_, _) => SetLfc(LfcModel.LowestMultiplier);
        var lfcOff = MakeButton("NVIDIA default");
        lfcOff.Click += (_, _) => SetLfc(null);
        var lfcRestart = MakeButton("Restart display driver now");
        lfcRestart.Click += (_, _) => RestartDisplayDriver();
        r5.Controls.Add(lfcOn); r5.Controls.Add(lfcOff); r5.Controls.Add(lfcRestart);
        page.Controls.Add(r5);
        FillRates();
        return page;
    }

    void FillRates()
    {
        if (_cbHz == null || _display == null) return;
        _cbHz.Items.Clear();
        var rates = DisplayManager.GetRefreshRates(_display.DeviceName);
        foreach (var r in rates) _cbHz.Items.Add(r);
        _cbHz.SelectedItem = DisplayManager.GetCurrentRefresh(_display.DeviceName);
        if (_cbDesktopHz != null)
        {
            _cbDesktopHz.Items.Clear(); _cbDesktopHz.Items.Add("(leave as is)");
            foreach (var r in rates) _cbDesktopHz.Items.Add(r);
            _cbDesktopHz.SelectedItem = _cfg.DesktopRefreshHz > 0 ? _cfg.DesktopRefreshHz : "(leave as is)";
            if (_cbDesktopHz.SelectedIndex < 0) _cbDesktopHz.SelectedIndex = 0;
        }
    }

    string AppExe()
    {
        var exe = (_cbApp.Text ?? "").Trim().ToLowerInvariant();
        if (exe == "") { MessageBox.Show(this, "Pick or type an app, for example claude.exe"); return null; }
        return exe.EndsWith(".exe") ? exe : exe + ".exe";
    }

    static void OpenUrl(string url) { try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { } }

    void SetLfc(uint? value)
    {
        var err = NvidiaLfc.Set(value);
        if (err == null) { _metrics.LfcSplit = value; _metrics.LfcSplitPending = true; NvidiaLfc.MarkPending(_cfg, true); }
        Toast(err, value == null ? "Frame doubling back to NVIDIA default: restart the driver to apply" : "Frame-doubling fix saved: restart the driver to apply");
        RefreshDriverState();
    }

    void RestartDisplayDriver()
    {
        if (MessageBox.Show(this, "Restart the NVIDIA display driver now?\n\nScreens go black for a few seconds. Close games, OBS and other recording apps first, or they may crash.\nFlickerGuard reopens itself afterwards.",
                "Restart display driver", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        var err = NvidiaLfc.RestartDriver();
        if (err != null) { Toast(err, ""); return; }
        NvidiaLfc.MarkPending(_cfg, false);
        AppPaths.Log("Display driver restarted; relaunching FlickerGuard");
        // NVIDIA handles from before the restart are stale, so start fresh
        try { Process.Start(new ProcessStartInfo(Environment.ProcessPath ?? Application.ExecutablePath) { UseShellExecute = true }); } catch { }
        Application.Exit();
    }

    void RefreshDriverState()
    {
        if (_lblDriver == null) return;
        _lblDriver.Text = "NVIDIA: " + NvidiaManager.Status;
        Task.Run(() =>
        {
            var mode = NvidiaManager.GetGlobalGsyncMode();
            var mpo = WindowsMpo.IsDisabled();
            var cap = NvidiaManager.GetGlobal(NvidiaManager.FRL_FPS);
            var win = WindowsVrr.Get("VRROptimizeEnable");
            var lfc = NvidiaLfc.Get(out _);
            bool lfcPending = NvidiaLfc.IsPending(_cfg);
            BeginInvoke(() =>
            {
                _metrics.LfcSplit = lfc; _metrics.LfcSplitPending = lfcPending;
                if (_lblLfc != null)
                {
                    int hz = _display?.RefreshHz ?? 240;
                    var (e, r) = LfcModel.Thresholds(_cfg.VrrMinHz, hz, lfc ?? LfcModel.NvidiaDefault);
                    _lblLfc.Text = "Current: " + LfcModel.Describe(lfc) + (lfcPending ? "  (waiting for a driver restart)" : "") +
                                   (e > 0 ? $"\nOn {hz} Hz with a {_cfg.VrrMinHz} Hz minimum: doubling starts below {e:0.#} fps and stops above {r:0.#} fps." : "");
                }
                _metrics.NvidiaKnown = NvidiaManager.Available;
                _metrics.GsyncMode = NvidiaManager.Available ? (mode ?? 1) : null; // driver default is "fullscreen only"
                _metrics.GlobalCap = cap;
                if (mode is uint m && m <= 2) _cbGsync.SelectedIndex = (int)m; else if (NvidiaManager.Available) _cbGsync.SelectedIndex = 1;
                _nCap.Value = Math.Min(1000, cap ?? 0);
                _chkWinVrr.Checked = win ?? true;
                _chkMpo.Checked = mpo;
                _lblDriver.Text = "NVIDIA: " + NvidiaManager.Status;
            });
        });
    }

    void RefreshAdvice()
    {
        if (_recList == null) return;
        var recs = Advisor.Build(_metrics, _cfg, _display);
        _recList.SuspendLayout();
        _recList.Controls.Clear();
        foreach (var r in recs)
        {
            var card = new CardFlow { Margin = new Padding(0, 0, 0, 10), MinimumSize = new Size(940, 0),
                Stripe = r.Priority >= 85 ? Theme.Serious : r.Priority >= 50 ? Ui.Accent : r.Priority >= 200 ? Theme.Good : Theme.Text2 };
            if (r.Priority >= 200) card.Stripe = Theme.Good;
            card.Controls.Add(new Label { Text = r.Title, Font = new Font("Segoe UI Semibold", 11.5f), ForeColor = Theme.Text, AutoSize = true, Margin = new Padding(0, 0, 0, 4) });
            card.Controls.Add(P(r.Detail, 890));
            var btns = Row();
            if (r.ActionLabel != null && r.Apply != null)
            {
                var b = MakeButton(r.ActionLabel, 0, true);
                var rec = r;
                b.Click += (_, _) => { Toast(rec.Apply(), rec.ActionLabel + " - done"); RefreshDriverState(); RefreshGrid(); RefreshAdvice(); };
                btns.Controls.Add(b);
            }
            if (r.Link != null) { var l = MakeButton("Open web page"); var url = r.Link; l.Click += (_, _) => OpenUrl(url); btns.Controls.Add(l); }
            if (btns.Controls.Count > 0) card.Controls.Add(btns);
            _recList.Controls.Add(card);
        }
        _recList.ResumeLayout();
    }

    // ---------------- Profiles ----------------
    Control BuildSmartCap()
    {
        var root = new TableLayoutPanel { ColumnCount = 1, RowCount = 2, Padding = new Padding(12), BackColor = Theme.Bg };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize)); root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var top = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = new Padding(8, 0, 0, 8) };
        top.Controls.Add(H("Smart cap (experimental)", 14f));
        top.Controls.Add(P("Moves a game's FPS cap with its load. When the game stops keeping up, the cap drops within about a second. When the GPU has room again, it climbs in small steps. " +
                           "Even frame times keep the refresh rate, and dark grays, steadier. It costs some FPS, and it can't hide a sudden stutter.", 1100));
        top.Controls.Add(P("Needs PresentMon and RivaTuner Statistics Server (RTSS, free). RTSS hooks into games, and some anti-cheats block that. So FlickerGuard opens RTSS only while a game you turned on is running, " +
                           "and switches off when it sees an online game or an anti-cheat. No list is complete: for a game it doesn't know, click 'Never for this game' (click again to undo). If RTSS starts with Windows, turn that off in RTSS.", 1100));
        var r = Row();
        _cbSmart = Combo(300); _cbSmart.DropDownStyle = ComboBoxStyle.DropDown;
        _cbSmart.DropDown += (_, _) =>
        {
            var seen = _metrics.Last(1800).Select(t => t.App).Where(a => !MetricsEngine.IsDesktop(a)).Concat(_cfg.SmartCapApps).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(a => a).ToArray();
            var cur = _cbSmart.Text; _cbSmart.Items.Clear(); _cbSmart.Items.AddRange(seen); _cbSmart.Text = cur;
        };
        string Exe()
        {
            var x = (_cbSmart.Text ?? "").Trim().ToLowerInvariant();
            if (x == "" || x.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) { MessageBox.Show(this, "Pick or type a game, for example cyberpunk2077.exe"); return null; }
            return x.EndsWith(".exe") ? x : x + ".exe";
        }
        var on = MakeButton("Turn on for this game", 0, true); on.Click += (_, _) => { if (Exe() is string x) SetSmartCap(x, true); };
        var off = MakeButton("Turn off"); off.Click += (_, _) => { if (Exe() is string x) SetSmartCap(x, false); };
        var never = MakeButton("Never for this game"); never.Click += (_, _) => { if (Exe() is string x) SetSmartCapNever(x); };
        var get = MakeButton("Get RTSS"); get.Click += (_, _) => OpenUrl(Rtss.DownloadUrl);
        r.Controls.AddRange(new Control[] { _cbSmart, on, off, never, get });
        top.Controls.Add(r);
        _lblSmartApps = P("", 1100); top.Controls.Add(_lblSmartApps);
        _lblSmart = P("", 1100); _lblSmart.ForeColor = Theme.Text; top.Controls.Add(_lblSmart);
        root.Controls.Add(top, 0, 0);
        _cSmart = new LineChart
        {
            Title = "FPS vs. smart cap", Unit = "fps", Dock = DockStyle.Fill, Margin = new Padding(4),
            SeriesList =
            {
                new Series { Name = "FPS", Color = Theme.Blue, Value = t => t.Fps, Format = "0" },
                new Series { Name = "Smart cap (0 = off)", Color = Theme.Orange, Value = t => t.SmartCap, Format = "0" }
            }
        };
        root.Controls.Add(_cSmart, 0, 1);
        return root;
    }

    void SetSmartCap(string exe, bool on)
    {
        if (string.IsNullOrEmpty(exe)) return;
        if (on && _smartCap.WhyNot(exe, _cfg) is string why)
        {
            Toast($"Smart cap stays off for {exe}: {why}.\n\nUse a fixed cap instead: Game profiles > FPS cap. That one is set in the NVIDIA driver and doesn't need RTSS.", null);
            return;
        }
        var list = _cfg.SmartCapApps.Where(a => !a.Equals(exe, StringComparison.OrdinalIgnoreCase)).ToList();
        if (on) list.Add(exe);
        _cfg.SmartCapApps = list; _cfg.Save();
        if (!on) _smartCap.Stop();
        Toast(null, on ? $"Smart cap on for {exe}" : $"Smart cap off for {exe}");
        RefreshSmartCap();
    }

    void SetSmartCapNever(string exe)
    {
        if (_cfg.SmartCapNever.Contains(exe, StringComparer.OrdinalIgnoreCase))
        {
            _cfg.SmartCapNever = _cfg.SmartCapNever.Where(a => !a.Equals(exe, StringComparison.OrdinalIgnoreCase)).ToList();
            _cfg.Save(); Toast(null, $"{exe} is off the never list"); RefreshSmartCap();
            return;
        }
        _cfg.SmartCapNever = _cfg.SmartCapNever.Append(exe).ToList();
        SetSmartCap(exe, false);
        Toast(null, $"Smart cap will never touch {exe}");
    }

    void RefreshSmartCap()
    {
        if (_cSmart == null) return;
        _lblSmartApps.Text = "On for: " + (_cfg.SmartCapApps.Count == 0 ? "no games" : string.Join(", ", _cfg.SmartCapApps)) +
                             (_cfg.SmartCapNever.Count == 0 ? "" : "     Never for: " + string.Join(", ", _cfg.SmartCapNever));
        _lblSmart.Text = "Now: " + _smartCap.Status;
        var lim = SmartCapLimits.For(_display?.RefreshHz ?? 60, _cfg.VrrMinHz, _metrics.ActiveLfcSplit);
        _cSmart.Bands.Clear();
        if (lim.AvoidTo > lim.AvoidFrom) _cSmart.Bands.Add(new Band { From = lim.AvoidFrom, To = lim.AvoidTo, Color = Theme.Warning, Label = "Cap never stops here (frame doubling)" });
        _cSmart.SetData(_metrics.Last(120));
    }

    Control BuildProfiles()
    {
        var page = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(20), BackColor = Theme.Bg };
        page.Controls.Add(H("Game profiles", 14f));
        page.Controls.Add(P("One row per game (.exe). 'FPS cap' and 'VRR' are written into the NVIDIA driver for that exe, so they work even when FlickerGuard is closed. " +
                            "'Refresh Hz' is switched by FlickerGuard while the game is running (FlickerGuard must be open), and switched back afterwards."));
        _grid = new DataGridView
        {
            Width = 900, Height = 320, BackgroundColor = Theme.Surface, ForeColor = Theme.Text, GridColor = Theme.Grid, BorderStyle = BorderStyle.None,
            AllowUserToAddRows = true, RowHeadersVisible = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, EnableHeadersVisualStyles = false
        };
        _grid.DefaultCellStyle.BackColor = Theme.Surface; _grid.DefaultCellStyle.ForeColor = Theme.Text; _grid.DefaultCellStyle.SelectionBackColor = Theme.Blue;
        _grid.ColumnHeadersDefaultCellStyle.BackColor = Theme.Surface2; _grid.ColumnHeadersDefaultCellStyle.ForeColor = Theme.Text;
        _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Exe", HeaderText = "Game .exe (e.g. cyberpunk2077.exe)" });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Hz", HeaderText = "Refresh Hz (0 = don't change)" });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Cap", HeaderText = "FPS cap (0 = none)" });
        var vrrCol = new DataGridViewComboBoxColumn { Name = "Vrr", HeaderText = "G-SYNC (Off = off for this app only)", FlatStyle = FlatStyle.Flat };
        vrrCol.Items.AddRange("Default", "Off", "FixedRefresh");
        _grid.Columns.Add(vrrCol);
        _grid.DataError += (_, e) => e.ThrowException = false;
        page.Controls.Add(_grid);

        var r = Row();
        var addFg = MakeButton("Add the last game I was in");
        addFg.Click += (_, _) =>
        {
            var exe = _metrics.Last(600).Select(t => t.App).LastOrDefault(a => !MetricsEngine.IsDesktop(a));
            if (exe == null) { MessageBox.Show(this, "No game seen yet. Start the game, come back with Alt+Tab, then click again."); return; }
            if (_cfg.Profiles.Any(p => p.Exe.Equals(exe, StringComparison.OrdinalIgnoreCase))) return;
            _cfg.Profiles.Add(new AppProfile { Exe = exe.ToLowerInvariant() }); _cfg.Save(); RefreshGrid();
        };
        var save = MakeButton("Save && apply", 0, true);
        save.Click += (_, _) => SaveGrid();
        r.Controls.Add(addFg); r.Controls.Add(save);
        page.Controls.Add(r);

        _chkAuto = new CheckBox { Text = "Switch refresh rate automatically while a profiled game runs", AutoSize = true, ForeColor = Theme.Text, Checked = _cfg.AutoProfiles, Margin = new Padding(0, 10, 0, 4) };
        _chkAuto.CheckedChanged += (_, _) => { _cfg.AutoProfiles = _chkAuto.Checked; _cfg.Save(); };
        page.Controls.Add(_chkAuto);
        var r2 = Row();
        r2.Controls.Add(L("Desktop refresh rate (when no profiled game runs)"));
        _cbDesktopHz = Combo(130);
        _cbDesktopHz.SelectedIndexChanged += (_, _) => { _cfg.DesktopRefreshHz = _cbDesktopHz.SelectedItem is int hz ? hz : 0; _cfg.Save(); };
        r2.Controls.Add(_cbDesktopHz);
        page.Controls.Add(r2);
        RefreshGrid();
        return page;
    }

    void RefreshGrid()
    {
        if (_grid == null) return;
        _grid.Rows.Clear();
        foreach (var p in _cfg.Profiles) _grid.Rows.Add(p.Exe, p.RefreshHz, p.FpsCap, p.Vrr);
    }

    void SaveGrid()
    {
        var old = _cfg.Profiles.ToList();
        var list = new List<AppProfile>();
        foreach (DataGridViewRow row in _grid.Rows)
        {
            if (row.IsNewRow) continue;
            var exe = (row.Cells[0].Value?.ToString() ?? "").Trim().ToLowerInvariant();
            if (exe == "") continue;
            if (!exe.EndsWith(".exe")) exe += ".exe";
            int.TryParse(row.Cells[1].Value?.ToString(), out var hz);
            int.TryParse(row.Cells[2].Value?.ToString(), out var cap);
            list.Add(new AppProfile { Exe = exe, RefreshHz = hz, FpsCap = Math.Clamp(cap, 0, 1000), Vrr = row.Cells[3].Value?.ToString() ?? "Default" });
        }
        var errors = new List<string>();
        // removed rows -> clear their driver settings
        foreach (var gone in old.Where(o => list.All(n => n.Exe != o.Exe)))
            errors.Add(Advisor.ApplyDriverParts(new AppProfile { Exe = gone.Exe }));
        foreach (var p in list) errors.Add(Advisor.ApplyDriverParts(p));
        _cfg.Profiles = list; _cfg.Save();
        _vrrOverrideCache.Clear();
        RefreshGrid();
        var err = errors.Where(e => e != null).Distinct().ToList();
        Toast(err.Count == 0 ? null : string.Join("\n", err), "Profiles saved and applied");
    }

    // ---------------- Undo ----------------
    Control BuildUndo()
    {
        var page = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(20), BackColor = Theme.Bg };
        page.Controls.Add(H("Changes made by FlickerGuard", 14f));
        page.Controls.Add(P("Everything FlickerGuard changed, with the value it had before. 'Undo' puts the original back. This list is saved, so it survives restarts."));
        _undoList = new ListView { View = View.Details, FullRowSelect = true, Width = 980, Height = 380, BackColor = Theme.Surface, ForeColor = Theme.Text, BorderStyle = BorderStyle.None };
        _undoList.Columns.Add("What", 380); _undoList.Columns.Add("Now", 160); _undoList.Columns.Add("Original", 220); _undoList.Columns.Add("Changed", 200);
        page.Controls.Add(_undoList);
        var r = Row();
        var one = MakeButton("Undo selected");
        one.Click += (_, _) =>
        {
            bool profilesChanged = false;
            foreach (ListViewItem it in _undoList.SelectedItems)
            {
                if (it.Tag is not ChangeRecord rec) continue;
                if (rec.Kind == "rtss-cap")
                {
                    SetSmartCap(rec.Original.GetValueOrDefault("exe"), false);
                    if (!UndoJournal.Has(rec.Key)) continue;
                }
                var err = Advisor.UndoOne(rec);
                if (err == null && rec.Kind == "registry-lfc") NvidiaLfc.MarkPending(_cfg, true);
                if (err == null && _cfg.SyncAfterUndo(rec)) profilesChanged = true;
                Toast(err, "Undone: " + rec.Description);
            }
            if (profilesChanged) _cfg.Save();
            _vrrOverrideCache.Clear(); RefreshGrid();
            RefreshDriverState(); _display = DisplayManager.Resolve(_display?.DeviceName); FillRates();
        };
        var all = MakeButton("Undo everything (back to how it was)"); all.Danger = true;
        all.Click += (_, _) =>
        {
            if (MessageBox.Show(this, "Put every setting back to how it was before FlickerGuard?", "Undo everything", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            _cfg.AutoProfiles = false; _chkAuto.Checked = false;
            _cfg.DesktopRefreshHz = 0; _activeProfileExe = null;
            _cfg.SmartCapApps = new(); _smartCap.Stop();
            bool hadLfc = UndoJournal.Items.Any(i => i.Kind == "registry-lfc");
            Toast(Advisor.UndoAll(), hadLfc ? "Everything restored (restart the display driver or Windows for the frame-doubling change)" : "Everything restored");
            if (hadLfc) NvidiaLfc.MarkPending(_cfg, true);
            // the driver and profile watcher no longer apply per-app caps, refresh switches or G-SYNC overrides
            foreach (var p in _cfg.Profiles) { p.RefreshHz = 0; p.FpsCap = 0; p.Vrr = "Default"; }
            _cfg.Save(); _vrrOverrideCache.Clear(); RefreshGrid();
            RefreshDriverState(); _display = DisplayManager.Resolve(_display?.DeviceName); FillRates();
        };
        r.Controls.Add(one); r.Controls.Add(all);
        page.Controls.Add(r);
        return page;
    }

    void RefreshUndo()
    {
        if (_undoList == null) return;
        _undoList.Items.Clear();
        foreach (var rec in UndoJournal.Items)
        {
            string orig = rec.Kind switch
            {
                "refresh" => rec.Original.GetValueOrDefault("hz") + " Hz",
                "registry" => rec.Original.GetValueOrDefault("existed") == "True" ? rec.Original.GetValueOrDefault("raw") : "(not set)",
                "registry-mpo" => rec.Original.GetValueOrDefault("existed") == "True" ? "OverlayTestMode=" + rec.Original.GetValueOrDefault("value") : "MPO on (not set)",
                "rtss-cap" => rec.Original.GetValueOrDefault("limit") is string rl && rl != "0" ? $"RTSS limit {rl}" : "no RTSS limit",
                "registry-lfc" => rec.Original.GetValueOrDefault("existed") == "True" && uint.TryParse(rec.Original.GetValueOrDefault("value"), out var lv) ? LfcModel.Describe(lv) : LfcModel.Describe(null),
                _ => rec.Original.GetValueOrDefault("had") == "True" && uint.TryParse(rec.Original.GetValueOrDefault("value"), out var v)
                    ? NvidiaManager.Describe(uint.Parse(rec.Original["id"]), v) : "(driver default)"
            };
            var it = new ListViewItem(new[] { rec.Description, rec.Current, orig, rec.LastChanged.ToString("g") }) { Tag = rec };
            _undoList.Items.Add(it);
        }
    }

    // ---------------- Setup ----------------
    Control BuildSetup()
    {
        var page = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(20), BackColor = Theme.Bg };
        page.Controls.Add(H("Frame-time capture (PresentMon)", 14f));
        page.Controls.Add(P("For exact per-game frame times FlickerGuard uses Intel PresentMon (free, open source). Download the console version " +
                            "(file named like PresentMon-2.x.x-x64.exe) and put it next to FlickerGuard.exe or in Downloads - it's found automatically. " +
                            "Without it you still get the desktop frame counter, screen darkness and all fixes."));
        var r = Row();
        _tbPm = new TextBox { Width = 560, BackColor = Theme.Surface2, ForeColor = Theme.Text, Text = PresentMonReader.FindExe(_cfg.PresentMonPath) ?? "" };
        var browse = MakeButton("Browse...");
        browse.Click += (_, _) =>
        {
            using var dlg = new OpenFileDialog { Filter = "PresentMon|PresentMon*.exe|Programs|*.exe" };
            if (dlg.ShowDialog(this) == DialogResult.OK) _tbPm.Text = dlg.FileName;
        };
        var dl = MakeButton("Download page"); dl.Click += (_, _) => OpenUrl(Advisor.PresentMonUrl);
        r.Controls.Add(_tbPm); r.Controls.Add(browse); r.Controls.Add(dl);
        page.Controls.Add(r);
        var r2 = Row();
        r2.Controls.Add(L("Arguments"));
        _tbPmArgs = new TextBox { Width = 560, BackColor = Theme.Surface2, ForeColor = Theme.Text, Text = _cfg.PresentMonArgs };
        var restart = MakeButton("Save && restart capture", 0, true);
        restart.Click += (_, _) => { _cfg.PresentMonPath = _tbPm.Text.Trim(); _cfg.PresentMonArgs = _tbPmArgs.Text.Trim(); _cfg.Save(); StartPresentMon(); };
        r2.Controls.Add(_tbPmArgs); r2.Controls.Add(restart);
        page.Controls.Add(r2);

        page.Controls.Add(H("Risk model tuning", 14f));
        NumericUpDown N(int min, int max, int val) => new() { Minimum = min, Maximum = max, Value = Math.Clamp(val, min, max), Width = 70, BackColor = Theme.Surface2, ForeColor = Theme.Text };
        var r3 = Row();
        r3.Controls.Add(L("Monitor VRR minimum (Hz)")); r3.Controls.Add(_nVrrMin = N(20, 120, _cfg.VrrMinHz));
        r3.Controls.Add(L("   Frame doubling starts below (fps, non-NVIDIA only)")); r3.Controls.Add(_nLfc = N(30, 120, _cfg.LfcThresholdHz));
        r3.Controls.Add(L("   'Dark gray' = brightness up to (0-255)")); r3.Controls.Add(_nDark = N(10, 128, _cfg.DarkLumaMax));
        var saveT = MakeButton("Save"); saveT.Click += (_, _) => { _cfg.VrrMinHz = (int)_nVrrMin.Value; _cfg.LfcThresholdHz = (int)_nLfc.Value; _cfg.DarkLumaMax = (int)_nDark.Value; _cfg.Save(); Toast(null, "Saved"); };
        r3.Controls.Add(saveT);
        page.Controls.Add(r3);
        page.Controls.Add(P("How the flicker-risk score works (0-100):\n" +
            "  Risk = 100 x VRR x (0.2 + 0.8 x Dark) x (0.3 x LowFPS + 0.7 x Instability)\n" +
            "  - VRR: 1 when confirmed on, 0.6-0.85 likely, 0.45 unsure, 0.25 when the driver turns it off (some flicker can have other causes, like MPO).\n" +
            "  - Dark: share of the screen that is dark gray (0 at 5%, 1 at 40%+). Pure black is ignored: OLED pixels are off there.\n" +
            "  - LowFPS: 0 at 150+ fps, 1 at 60 fps or less.\n" +
            "  - Instability: the largest of frame-time variation (1 at 30%+), frame-time spikes (worst 1% at 4x the average = 1) and how often FPS crossed the frame-doubling point in the last 5 s.\n" +
            "  - VRR is decided from the NVIDIA settings (global and per app) plus PresentMon's present mode: 'Independent Flip' means G-SYNC treats the window as fullscreen.\n" +
            "'Panel refresh (estimated)' assumes the panel follows FPS under VRR and doubles/triples frames below the frame-doubling point. " +
            "It's an estimate: Windows has no API that reports the real panel refresh. The monitor's own OSD/Hz counter is the ground truth.", 960));

        page.Controls.Add(H("Data logging", 14f));
        _chkCsv = new CheckBox { Text = "Save measurements to CSV (2 rows per second) for Excel / Power BI / Python", AutoSize = true, ForeColor = Theme.Text, Checked = _cfg.CsvLogging };
        _chkCsv.CheckedChanged += (_, _) => { _cfg.CsvLogging = _chkCsv.Checked; _cfg.Save(); if (!_chkCsv.Checked) _csv.Stop(); };
        page.Controls.Add(_chkCsv);
        page.Controls.Add(P("Files: " + AppPaths.Root));
        return page;
    }

    void StartPresentMon()
    {
        var exe = PresentMonReader.FindExe(_cfg.PresentMonPath);
        _pm.Start(exe, _cfg.PresentMonArgs);
    }

    // ---------------- loop ----------------
    void OnTick()
    {
        if (_busy) return;
        _busy = true;
        var display = _display;
        Rectangle? selfRect = Visible && WindowState != FormWindowState.Minimized ? Bounds : null;
        Task.Run(() =>
        {
            try
            {
                var shot = display != null ? _screen.Sample(display.Bounds, _cfg.DarkLumaMax, selfRect) : _screen.Last;
                var tick = _metrics.Compute(shot, display, _cfg);
                tick.Light = ReadBrightness(display);
                _smartCap.Update(tick, _cfg, _metrics, display?.RefreshHz ?? 60);
                if (_cfg.CsvLogging) _csv.Write(tick);
                if (IsDisposed || !IsHandleCreated) { _busy = false; return; }
                BeginInvoke(() => { if (!IsDisposed) UpdateUi(tick); _busy = false; });
            }
            catch (Exception ex) { AppPaths.Log("Tick failed: " + ex); _busy = false; }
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
        if ((DateTime.Now - _lastAdvice).TotalSeconds >= 10 && _pages["Fixes"].Visible)
        {
            _lastAdvice = DateTime.Now;
            RefreshAdvice();
        }
    }

    void UpdateUi(Tick t)
    {
        _pMon.Set($"{_display?.MonitorName ?? "Monitor"}  {_display?.RefreshHz} Hz", Ui.Accent);
        _pGsync.Set(NvidiaManager.Available ? "G-SYNC: " + (t.GsyncMode is uint gm ? NvidiaManager.Describe(NvidiaManager.VRR_MODE, gm) : "?") : "NVIDIA: not available",
            !NvidiaManager.Available ? Theme.Text2 : t.GsyncMode == 2 ? Theme.Warning : Theme.Good);
        _pFrames.Set(t.Source.StartsWith("PresentMon") ? "PresentMon: live" : "Frames: desktop counter only", t.Source.StartsWith("PresentMon") ? Theme.Good : Theme.Warning);
        if (_smartCap.Warning != null) _status.Text = "⚠  " + _smartCap.Warning;
        else if (_status.Text.StartsWith("⚠")) _status.Text = "";
        _pFront.Set($"In front: {t.App}{(t.Fullscreen ? " (fullscreen)" : "")}", Theme.Blue);
        _tFps.Set(t.Fps > 0 ? t.Fps.ToString("0") : "-", t.App);
        _tFrame.Set(t.FrameMs > 0 ? t.FrameMs.ToString("0.0") + " ms" : "-", $"worst 1%: {t.FrameP99Ms:0} ms ({t.SpikeRatio:0.0}x), variation {t.JitterPct:0}%");
        _tPanel.Set(t.PanelHzEst.ToString("0") + " Hz", t.VrrLikely ? (t.LfcMultiplier > 1 ? $"VRR, frame doubling x{t.LfcMultiplier}" : "follows FPS (VRR)") : $"fixed {t.WindowsHz:0} Hz");
        _tVrr.Set(t.VrrFactor >= 0.85 ? "On" : t.VrrFactor >= 0.6 ? "Likely" : t.VrrFactor >= 0.4 ? "Unsure" : "Off", t.VrrState,
            t.VrrFactor >= 0.6 ? Theme.Warning : t.VrrFactor >= 0.4 ? Theme.Text2 : Theme.Good);
        _tDark.Set(t.DarkGrayPct.ToString("0") + " %", $"avg brightness {t.MeanLuma:0}/255");
        var (c, lbl) = Theme.RiskLevel(t.Risk);
        _tRisk.Set($"{t.Risk:0}  {lbl}", t.RiskWhy, c);
        _why.Text = "Why: " + t.RiskWhy;
        if (_pages["Dashboard"].Visible) UpdateCharts();
        if (_pages["Brightness"].Visible) RefreshBrightness();
        if (_pages["Smart cap"].Visible) RefreshSmartCap();
    }

    void UpdateCharts()
    {
        var data = _metrics.Last(_windowSec);
        // downsample long ranges so painting stays fast
        if (data.Count > 600) { int step = data.Count / 600 + 1; data = data.Where((_, i) => i % step == 0).ToList(); }
        _cFps.SetData(data); _cRisk.SetData(data); _cFrame.SetData(data); _cDark.SetData(data);
        var last = _metrics.Last(60);
        // Keep showing the app/game you were just using when you click FlickerGuard to inspect the Dashboard
        var app = last.LastOrDefault(x => !MetricsEngine.IsDesktop(x.App) && x.Source == "PresentMon")?.App
               ?? last.LastOrDefault(x => !x.App.Equals("flickerguard.exe", StringComparison.OrdinalIgnoreCase))?.App
               ?? last.LastOrDefault()?.App;
        _hist.SetData(last.Where(x => x.App == app && x.Source.StartsWith("PresentMon"))
            .SelectMany(x => RiskModel.NewestTickFrames(x.RecentFrameMs, x.Fps)));
    }

    /// <summary>Switch refresh rate while a profiled game is running.</summary>
    void RunProfileWatcher()
    {
        if (!_cfg.AutoProfiles || _display == null) return;
        var withHz = _cfg.Profiles.Where(p => p.RefreshHz > 0).ToList();
        AppProfile running = null;
        foreach (var p in withHz)
        {
            try { if (Process.GetProcessesByName(Path.GetFileNameWithoutExtension(p.Exe)).Length > 0) { running = p; break; } } catch { }
        }
        if (running != null && _activeProfileExe != running.Exe)
        {
            _activeProfileExe = running.Exe;
            var err = DisplayManager.SetRefreshRate(_display.DeviceName, running.RefreshHz);
            AppPaths.Log($"Profile {running.Exe}: refresh {running.RefreshHz} Hz {(err ?? "ok")}");
            _display = DisplayManager.Resolve(_display.DeviceName);
        }
        else if (running == null && _activeProfileExe != null)
        {
            _activeProfileExe = null;
            int back = _cfg.DesktopRefreshHz > 0 ? _cfg.DesktopRefreshHz : _startupHz;
            if (back > 0) DisplayManager.SetRefreshRate(_display.DeviceName, back);
            _display = DisplayManager.Resolve(_display.DeviceName);
        }
        else if (running == null && !_desktopHzApplied && _cfg.DesktopRefreshHz > 0)
        {
            // once at startup only: a refresh rate picked by hand on the Fixes tab must not be undone 2 s later
            _desktopHzApplied = true;
            if (_display.RefreshHz != _cfg.DesktopRefreshHz) DisplayManager.SetRefreshRate(_display.DeviceName, _cfg.DesktopRefreshHz);
            _display = DisplayManager.Resolve(_display.DeviceName);
        }
    }

    void OnClosingForm(object sender, FormClosingEventArgs e)
    {
        _timer.Stop();
        if (_activeProfileExe != null && _display != null && _startupHz > 0)
            DisplayManager.SetRefreshRate(_display.DeviceName, _cfg.DesktopRefreshHz > 0 ? _cfg.DesktopRefreshHz : _startupHz);
        _smartCap.SetEnabled(false);
        _pm?.Dispose(); _csv.Dispose(); _screen.Dispose(); _light.Dispose(); _lightLog.Save();
    }
}
