using System.Diagnostics;

namespace FlickerGuard;

/// <summary>The tabs of the main window (the Brightness tab is in BrightnessPage.cs).</summary>
public partial class MainForm
{
    const int PageWidth = 1000;   // width of the cards on the text pages, at 100% Windows scaling

    StatTile _tFps, _tFrame, _tPanel, _tVrr, _tDark, _tRisk;
    LineChart _cFps, _cFrame, _cRisk, _cDark, _cSmart;
    Histogram _hist;
    Label _why, _lblDriver, _lblLfc, _lblSmart, _lblSmartApps, _lblPm, _lblNoChanges;
    FlowLayoutPanel _recList, _undoButtons;
    ComboBox _cbMonitor, _cbHz, _cbGsync, _cbDesktopHz, _cbApp, _cbSmart;
    NumericUpDown _nCap;
    CheckBox _chkWinVrr, _chkAuto, _chkMpo;
    DataGridView _grid, _undoGrid;
    bool _filling;                        // the lists are being filled by the app, not changed by the user
    (uint? gsync, uint? cap)? _shown;     // driver values the G-SYNC and FPS cap boxes were last filled with
    string _advice = "";

    // ---------------- building blocks ----------------
    static FButton MakeButton(string text, Action click, bool primary = false)
    {
        var b = new FButton(text, primary);
        b.Click += (_, _) => click();
        return b;
    }

    static Label H(string text) => new() { Text = text, Font = new Font("Segoe UI Semibold", 12f), ForeColor = Theme.Text, AutoSize = true, Margin = new Padding(0, 0, 0, 4), UseMnemonic = false };
    static Label P(string text, int width = PageWidth - 40) => new() { Text = text, ForeColor = Theme.Text2, MaximumSize = new Size(width, 0), AutoSize = true, Margin = new Padding(0, 0, 0, 8), UseMnemonic = false };
    static Label L(string text, int left = 0) => new() { Text = text, ForeColor = Theme.Text, AutoSize = true, Margin = new Padding(left, 9, 8, 0), UseMnemonic = false };
    static ComboBox Combo(int width, bool typing = false) => new()
    {
        Width = width, DropDownStyle = typing ? ComboBoxStyle.DropDown : ComboBoxStyle.DropDownList, BackColor = Theme.Surface2, ForeColor = Theme.Text, FlatStyle = FlatStyle.Flat, Margin = new Padding(0, 5, 8, 5)
    };
    static NumericUpDown Number(int min, int max, int value) => new()
    {
        Minimum = min, Maximum = max, Value = Math.Clamp(value, min, max), Width = 72, BackColor = Theme.Surface2, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle, Margin = new Padding(0, 6, 8, 0)
    };
    static TextBox Input(int width, string text) => new() { Width = width, BackColor = Theme.Surface2, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle, Text = text, Margin = new Padding(0, 6, 8, 0) };
    static CheckBox Check(string text, bool on = false) => new() { Text = text, AutoSize = true, ForeColor = Theme.Text, Checked = on, Margin = new Padding(2, 4, 0, 6) };

    static FlowLayoutPanel Row(params Control[] items)
    {
        var r = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 0, 6) };
        r.Controls.AddRange(items);
        return r;
    }

    /// <summary>A scrolling page whose cards stay in the middle of a wide window and get narrower in a small one.</summary>
    static FlowLayoutPanel Page()
    {
        var page = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, BackColor = Theme.Bg, Padding = new Padding(16, 12, 0, 12) };
        page.SizeChanged += (_, _) =>
        {
            int free = page.Width - SystemInformation.VerticalScrollBarWidth, w = CardWidth(page);
            page.SuspendLayout();
            page.Padding = new Padding((free - w) / 2, page.Padding.Top, 0, page.Padding.Bottom);
            FitCards(page, w);
            page.ResumeLayout();
        };
        return page;
    }

    /// <summary>Width for the cards of a page, in screen pixels.</summary>
    static int CardWidth(Control page)
    {
        float z = page.DeviceDpi / 96f;
        return Math.Clamp(page.Width - SystemInformation.VerticalScrollBarWidth - (int)(24 * z), (int)(400 * z), (int)(PageWidth * z));
    }

    static void FitCards(Control parent, int width)
    {
        int inside = width - 40 * parent.DeviceDpi / 96;
        foreach (Control c in parent.Controls)
        {
            if (c is CardFlow) { c.MinimumSize = c.MaximumSize = new Size(width, 0); FitCards(c, width); }
            else if (c is Label { MaximumSize.Width: > 0 }) c.MaximumSize = new Size(inside, 0);
            else if (c is DataGridView) c.Width = inside;
            else if (c is FlowLayoutPanel { FlowDirection: FlowDirection.TopDown }) FitCards(c, width);   // the list of suggestions
        }
    }

    /// <summary>One titled card on a page.</summary>
    static CardFlow Section(Control page, string title, string text, params Control[] items)
    {
        var card = new CardFlow { MinimumSize = new Size(PageWidth, 0), MaximumSize = new Size(PageWidth, 0) };
        card.Controls.Add(H(title));
        if (text != null) card.Controls.Add(P(text));
        card.Controls.AddRange(items);
        page?.Controls.Add(card);
        return card;
    }

    /// <summary>Fills a "pick or type an app" box with the programs seen in the last 30 minutes each time it opens.</summary>
    void OfferSeenApps(ComboBox box, Func<IEnumerable<string>> more = null) => box.DropDown += (_, _) =>
    {
        var seen = _metrics.Last(1800).Select(t => t.App).Where(a => !MetricsEngine.IsDesktop(a)).Concat(more?.Invoke() ?? Array.Empty<string>())
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(a => a).ToArray();
        var typed = box.Text; box.Items.Clear(); box.Items.AddRange(seen); box.Text = typed;
    };

    /// <summary>The .exe picked or typed in a box, or null after telling the user what's missing.</summary>
    string ExeIn(ComboBox box)
    {
        var x = (box.Text ?? "").Trim().ToLowerInvariant();
        if (x == "" || x.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            MessageBox.Show(this, "Pick or type the program's .exe name first, for example cyberpunk2077.exe", "FlickerGuard");
            return null;
        }
        return x.EndsWith(".exe") ? x : x + ".exe";
    }

    static void OpenUrl(string url) { try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose(); } catch { } }

    // ---------------- Dashboard ----------------
    Control BuildDashboard()
    {
        var root = new TableLayoutPanel { ColumnCount = 1, RowCount = 5, Padding = new Padding(4), BackColor = Theme.Bg };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 108));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 50));

        var tiles = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 6, Margin = new Padding(0) };
        for (int i = 0; i < 6; i++) tiles.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 16.66f));
        StatTile T(string l) => new() { Label = l, Dock = DockStyle.Fill, Margin = new Padding(4) };
        tiles.Controls.Add(_tRisk = T("Flicker risk"), 0, 0);
        tiles.Controls.Add(_tFps = T("FPS (app in front)"), 1, 0);
        tiles.Controls.Add(_tFrame = T("Frame time"), 2, 0);
        tiles.Controls.Add(_tPanel = T("Panel refresh (estimate)"), 3, 0);
        tiles.Controls.Add(_tVrr = T("VRR for this app"), 4, 0);
        tiles.Controls.Add(_tDark = T("Dark-gray screen area"), 5, 0);
        root.Controls.Add(tiles, 0, 0);

        // reason on the left, time range and log folder on the right
        var bar = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 3, Margin = new Padding(4, 2, 0, 2) };
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _why = new Label { Dock = DockStyle.Fill, ForeColor = Theme.Text2, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, UseMnemonic = false };
        var ranges = new[] { 60.0, 300, 1800 };
        var range = new Choice(0, "1 min", "5 min", "30 min"); range.Picked += i => { _windowSec = ranges[i]; UpdateCharts(); };
        bar.Controls.Add(_why, 0, 0); bar.Controls.Add(range, 1, 0);
        bar.Controls.Add(MakeButton("Open CSV logs", () => Process.Start("explorer.exe", AppPaths.Logs)?.Dispose()), 2, 0);
        root.Controls.Add(bar, 0, 1);

        var charts1 = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Margin = new Padding(0) };
        charts1.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50)); charts1.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        _cFps = new LineChart
        {
            Title = "FPS and panel refresh", Unit = "Hz", Dock = DockStyle.Fill, Margin = new Padding(4),
            SeriesList =
            {
                // drawn first and thicker: with VRR both are often the same, and then the FPS line runs inside it
                new Series { Name = "Panel Hz (est.)", Color = Theme.Orange, Value = t => t.PanelHzEst, Format = "0", Thick = 5 },
                new Series { Name = "FPS", Color = Theme.Blue, Value = t => t.Fps, Format = "0" }
            }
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
        return root;
    }

    /// <summary>Marks the FPS range where this monitor and driver setting really flip frame doubling on and off.</summary>
    void UpdateFlipZone()
    {
        int hz = _display?.RefreshHz ?? 240;
        var (from, to) = _metrics.NvidiaKnown ? LfcModel.Thresholds(_cfg.VrrMinHz, hz, _metrics.ActiveLfcSplit) : (_cfg.LfcThresholdHz - 4.0, _cfg.LfcThresholdHz + 3.0);
        _cFps.Bands = from > 0 ? new() { new Band { From = from - 1, To = to + 1, Color = Theme.Warning, Label = "frame doubling flips here" } } : new();
    }

    // ---------------- Fixes ----------------
    Control BuildFixes()
    {
        var page = Page();
        var head = Row(H("Suggested fixes"), MakeButton("Check again", () => { _advice = ""; RefreshAdvice(); }));
        head.Controls[0].Margin = new Padding(0, 6, 14, 0);
        page.Controls.Add(head);
        page.Controls.Add(P("Based on the last 30 seconds. Every change is written down first, and you can undo it on the Changes / Undo tab."));
        _recList = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = new Padding(0, 4, 0, 4) };
        page.Controls.Add(_recList);

        page.Controls.Add(H("Manual controls"));
        page.Controls.Add(_lblDriver = P("NVIDIA: checking..."));

        // monitor + refresh rate
        _cbMonitor = Combo(400); _cbHz = Combo(80);
        _cbMonitor.SelectedIndexChanged += (_, _) =>
        {
            if (_filling || _cbMonitor.SelectedItem is not DisplayInfo d) return;
            _cfg.MonitorDevice = d.DeviceName; _cfg.Save(); ReloadDisplay();
        };
        var hzRow = Row(L("Monitor"), _cbMonitor, L("Refresh rate", 10), _cbHz, MakeButton("Apply", () =>
        {
            if (_display == null || _cbHz.SelectedItem is not int hz) return;
            Toast(DisplayManager.SetRefreshRate(_display.DeviceName, hz), $"Refresh rate set to {hz} Hz");
            ReloadDisplay();
        }));

        // global fps cap
        _nCap = Number(0, 1000, 0);
        void Cap(int fps) { _nCap.Value = fps; Toast(NvidiaManager.SetGlobal(NvidiaManager.FRL_FPS, (uint)fps), fps == 0 ? "FPS cap off" : $"All games capped at {fps} fps"); RefreshDriverState(); }
        var capRow = Row(L("FPS cap for all games"), _nCap, MakeButton("Apply", () => Cap((int)_nCap.Value)), MakeButton("Turn cap off", () => Cap(0)));
        Section(page, "Refresh rate and FPS cap", "The cap is NVIDIA's own 'Max Frame Rate'. 0 means no cap.", hzRow, capRow);

        // G-SYNC
        _cbGsync = Combo(260);
        _cbGsync.Items.AddRange(new object[] { "Off", "Fullscreen only (recommended)", "Fullscreen and windowed" });
        var gRow = Row(L("Use G-SYNC for"), _cbGsync, MakeButton("Apply", () =>
        {
            if (_cbGsync.SelectedIndex >= 0) Toast(NvidiaManager.SetGlobalGsyncMode((uint)_cbGsync.SelectedIndex), "G-SYNC mode changed (restart open apps and games)");
            RefreshDriverState();
        }));
        _cbApp = Combo(260, typing: true); OfferSeenApps(_cbApp);
        void AppGsync(string vrr, string done)
        {
            if (ExeIn(_cbApp) is not string exe) return;
            Toast(Advisor.SaveProfile(_cfg, exe, p => p.Vrr = vrr), string.Format(done, exe)); _vrrOverrideCache.Clear(); RefreshGrid();
        }
        var appRow = Row(L("One app"), _cbApp, MakeButton("G-SYNC off for this app", () => AppGsync("Off", "G-SYNC off for {0} (restart it)"), true), MakeButton("Back to default", () => AppGsync("Default", "{0} back to default G-SYNC")));
        _chkWinVrr = Check("Windows 'Variable refresh rate' for older games in a window");
        _chkWinVrr.Click += (_, _) => Toast(WindowsVrr.Set("VRROptimizeEnable", _chkWinVrr.Checked), "Windows VRR setting changed (restart games)");
        _chkMpo = Check("Turn off Multi-Plane Overlay (MPO). Can help with browsers and chat apps. Needs a Windows restart; Windows 11 24H2 and newer may ignore it");
        _chkMpo.Click += (_, _) => Toast(WindowsMpo.SetDisabled(_chkMpo.Checked), _chkMpo.Checked ? "MPO off: restart Windows to apply" : "MPO back on: restart Windows to apply");
        Section(page, "G-SYNC", "G-SYNC must also be ticked for this monitor in NVIDIA Control Panel > Set up G-SYNC. If one desktop app flickers (Claude, Discord, Spotify, ...), switch G-SYNC off for that app only: games keep it.",
            gRow, appRow, _chkWinVrr, _chkMpo);

        // frame doubling
        _lblLfc = P("Now: checking..."); _lblLfc.ForeColor = Theme.Text;
        Section(page, "Frame doubling (LFC)",
            "Near 60 fps, NVIDIA's driver keeps switching frame doubling on and off. The screen then jumps between about 60 and 120 Hz, and dark grays flicker. This fix makes the driver double frames only below the monitor's VRR minimum.\n" +
            "It changes a hidden setting that NVIDIA doesn't document, for every monitor on this graphics card (found by Orbmu2k, NVIDIA G-SYNC Tweaks). It starts working after a display-driver restart: close games and recording apps first, the screens go black for a few seconds.",
            _lblLfc, Row(MakeButton("Use the fix", () => SetLfc(LfcModel.LowestMultiplier), true), MakeButton("NVIDIA default", () => SetLfc(null)), MakeButton("Restart display driver now", RestartDisplayDriver)));
        return page;
    }

    void FillRates()
    {
        _filling = true;
        try
        {
            _cbMonitor.Items.Clear();
            foreach (var d in DisplayManager.GetDisplays()) _cbMonitor.Items.Add(d);
            _cbMonitor.SelectedItem = _cbMonitor.Items.Cast<DisplayInfo>().FirstOrDefault(d => d.DeviceName == _display?.DeviceName);
            _cbHz.Items.Clear(); _cbDesktopHz.Items.Clear(); _cbDesktopHz.Items.Add("Leave as is");
            if (_display == null) return;
            foreach (var r in DisplayManager.GetRefreshRates(_display.DeviceName)) { _cbHz.Items.Add(r); _cbDesktopHz.Items.Add(r); }
            _cbHz.SelectedItem = _display.RefreshHz;
            // a rate this monitor doesn't offer right now stays in the list and in the settings: the other monitor may come back
            if (_cfg.DesktopRefreshHz > 0 && !_cbDesktopHz.Items.Contains(_cfg.DesktopRefreshHz)) _cbDesktopHz.Items.Add(_cfg.DesktopRefreshHz);
            _cbDesktopHz.SelectedItem = _cfg.DesktopRefreshHz > 0 ? _cfg.DesktopRefreshHz : "Leave as is";
        }
        finally { _filling = false; }
        UpdateFlipZone();
    }

    void SetLfc(uint? value)
    {
        var err = NvidiaLfc.Change(_cfg, () => NvidiaLfc.Set(value));
        Toast(err, !NvidiaLfc.IsPending(_cfg) ? "The driver already runs with this setting" : value == null ? "Back to NVIDIA default: restart the driver to apply" : "Fix saved: restart the driver to apply");
        RefreshDriverState();
    }

    async void RestartDisplayDriver()
    {
        if (MessageBox.Show(this, "Restart the NVIDIA display driver now?\n\nScreens go black for a few seconds. Close games, OBS and other recording apps first, or they may crash.\nFlickerGuard reopens itself afterwards.",
                "Restart display driver", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        _timer.Stop(); Enabled = false;
        var err = await Task.Run(NvidiaLfc.RestartDriver);
        Enabled = true;
        if (err != null) { _timer.Start(); Toast(err, ""); return; }
        NvidiaLfc.ClearPending(_cfg);
        AppPaths.Log("Display driver restarted; relaunching FlickerGuard");
        // NVIDIA handles from before the restart are stale, so start fresh. The new one waits until this one has closed.
        try { Process.Start(new ProcessStartInfo(Environment.ProcessPath ?? Application.ExecutablePath, Program.Restarted) { UseShellExecute = true })?.Dispose(); } catch { }
        Close();
    }

    void RefreshDriverState()
    {
        Task.Run(() =>
        {
            var (mode, cap) = NvidiaManager.ReadGlobals();
            var mpo = WindowsMpo.IsDisabled();
            var win = WindowsVrr.Get("VRROptimizeEnable");
            var lfc = NvidiaLfc.Get(out _);
            bool lfcPending = NvidiaLfc.IsPending(_cfg);
            OnUi(() =>
            {
                bool nv = NvidiaManager.Available;
                _metrics.LfcSplit = lfc; _metrics.LfcRunning = _cfg.LfcRunning; _metrics.LfcSplitPending = lfcPending;
                _metrics.NvidiaKnown = nv;
                _metrics.GsyncMode = nv ? (mode ?? 1) : null; // driver default is "fullscreen only"
                _metrics.GlobalCap = cap;
                int hz = _display?.RefreshHz ?? 240;
                var (e, r) = LfcModel.Thresholds(_cfg.VrrMinHz, hz, lfc ?? LfcModel.NvidiaDefault);
                _lblLfc.Text = "Now: " + LfcModel.Describe(lfc) + (lfcPending ? "  (waiting for a driver restart)" : "") +
                               (e > 0 ? $"\nAt {hz} Hz with a {_cfg.VrrMinHz} Hz minimum, doubling starts below {e:0.#} fps and stops above {r:0.#} fps." : "");
                // only when the driver's value really changed: this runs every 30 s and must not wipe a number you are typing
                if (_shown != (mode, cap))
                {
                    _shown = (mode, cap);
                    if (nv) _cbGsync.SelectedIndex = mode is uint m && m <= 2 ? (int)m : 1;
                    _nCap.Value = Math.Min(1000, cap ?? 0);
                }
                _chkWinVrr.Checked = win ?? true;
                _chkMpo.Checked = mpo;
                _lblDriver.Text = "NVIDIA: " + NvidiaManager.Status;
                UpdateFlipZone();
            });
        });
    }

    void RefreshAdvice()
    {
        _lastAdvice = DateTime.Now;
        var recs = Advisor.Build(_metrics, _cfg, _display);
        // rebuild the cards only when the suggestions change, and never under the mouse: you may be about to click one
        string advice = string.Join("|", recs.Select(r => r.Title + r.ActionLabel));
        if (advice == _advice || (_recList.Controls.Count > 0 && _advice != "" && _recList.RectangleToScreen(_recList.ClientRectangle).Contains(Cursor.Position))) return;
        _advice = advice;
        _recList.SuspendLayout();
        var old = _recList.Controls.Cast<Control>().ToArray();
        _recList.Controls.Clear();
        foreach (var c in old) c.Dispose();   // Controls.Clear() alone keeps the old cards (and their Windows handles) alive
        foreach (var r in recs)
        {
            var card = Section(null, r.Title, r.Detail);
            card.Stripe = r.Priority >= 200 ? Theme.Good : r.Priority >= 85 ? Theme.Serious : r.Priority >= 50 ? Ui.Accent : null;
            var btns = Row();
            if (r.ActionLabel != null && r.Apply != null)
                btns.Controls.Add(MakeButton(r.ActionLabel, () => { Toast(r.Apply(), r.ActionLabel + ": done"); _vrrOverrideCache.Clear(); RefreshDriverState(); RefreshGrid(); }, true));
            if (r.Link != null) btns.Controls.Add(MakeButton("Open web page", () => OpenUrl(r.Link)));
            if (btns.Controls.Count > 0) card.Controls.Add(btns); else btns.Dispose();
            if (DeviceDpi != 96) card.Scale(new SizeF(DeviceDpi / 96f, DeviceDpi / 96f));   // added later than the window's own scaling
            _recList.Controls.Add(card);
        }
        FitCards(_recList, CardWidth(_recList.Parent));
        _recList.ResumeLayout();
    }

    // ---------------- Smart cap ----------------
    Control BuildSmartCap()
    {
        var root = new TableLayoutPanel { ColumnCount = 1, RowCount = 2, Padding = new Padding(4), BackColor = Theme.Bg };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize)); root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _cbSmart = Combo(260, typing: true); OfferSeenApps(_cbSmart, () => _cfg.SmartCapApps);
        void With(Action<string> act) { if (ExeIn(_cbSmart) is string x) act(x); }
        var row = Row(_cbSmart, MakeButton("Turn on for this game", () => With(x => SetSmartCap(x, true)), true), MakeButton("Turn off", () => With(x => SetSmartCap(x, false))),
            MakeButton("Never for this game", () => With(SetSmartCapNever)), MakeButton("Get RTSS", () => OpenUrl(Rtss.DownloadUrl)));
        _lblSmart = P("Now: -", 1020); _lblSmart.ForeColor = Theme.Text;
        _lblSmartApps = P("", 1020);
        var card = new CardFlow { Dock = DockStyle.Fill, Margin = new Padding(4, 4, 4, 6) };
        card.Controls.AddRange(new Control[]
        {
            H("Smart cap (experimental)"),
            P("An FPS cap that follows the game: it drops when the game can't keep up and climbs back when there is room. Even frame times keep the refresh rate, and dark grays, steady. It costs a few FPS and can't hide a sudden stutter.", 1020),
            P("Needs PresentMon and RivaTuner Statistics Server (RTSS, free). RTSS hooks into games, which some anti-cheats block, so FlickerGuard opens it only for games you turn on and stops when it sees an online game or anti-cheat. " +
              "No list is complete: use 'Never for this game' for one it doesn't know (click again to undo). If RTSS starts with Windows, turn that off in RTSS.", 1020),
            row, _lblSmart, _lblSmartApps
        });
        root.SizeChanged += (_, _) => { foreach (var l in card.Controls.OfType<Label>()) if (l.MaximumSize.Width > 0) l.MaximumSize = new Size(Math.Clamp(root.Width - 60 * DeviceDpi / 96, 300, 1020 * DeviceDpi / 96), 0); };
        root.Controls.Add(card, 0, 0);
        _cSmart = new LineChart
        {
            Title = "FPS and smart cap", Unit = "fps", Dock = DockStyle.Fill, Margin = new Padding(4),
            SeriesList =
            {
                new Series { Name = "FPS", Color = Theme.Blue, Value = t => t.Fps, Format = "0" },
                new Series { Name = "Smart cap", Color = Theme.Orange, Value = t => t.SmartCap > 0 ? t.SmartCap : double.NaN, Format = "0" }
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
        _lblSmartApps.Text = "On for: " + (_cfg.SmartCapApps.Count == 0 ? "no games" : string.Join(", ", _cfg.SmartCapApps)) +
                             (_cfg.SmartCapNever.Count == 0 ? "" : "     Never for: " + string.Join(", ", _cfg.SmartCapNever));
        _lblSmart.Text = "Now: " + _smartCap.Status;
        var lim = SmartCapLimits.For(_display?.RefreshHz ?? 60, _cfg.VrrMinHz, _metrics.ActiveLfcSplit);
        _cSmart.Bands.Clear();
        if (lim.AvoidTo > lim.AvoidFrom) _cSmart.Bands.Add(new Band { From = lim.AvoidFrom, To = lim.AvoidTo, Color = Theme.Warning, Label = "the cap never stops here (frame doubling)" });
        _cSmart.SetData(_metrics.Last(120));
    }

    // ---------------- Game profiles ----------------
    Control BuildProfiles()
    {
        var page = Page();
        _grid = Ui.StyleGrid(new DataGridView { Size = new Size(PageWidth - 40, 240), AllowUserToAddRows = true, EditMode = DataGridViewEditMode.EditOnEnter, Margin = new Padding(0, 0, 0, 8) });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Exe", HeaderText = "Game (.exe)", FillWeight = 40 });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Hz", HeaderText = "Refresh Hz (0 = leave)", FillWeight = 20 });
        _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Cap", HeaderText = "FPS cap (0 = none)", FillWeight = 20 });
        var vrrCol = new DataGridViewComboBoxColumn { Name = "Vrr", HeaderText = "G-SYNC", FlatStyle = FlatStyle.Flat, FillWeight = 20, DisplayStyle = DataGridViewComboBoxDisplayStyle.ComboBox };
        vrrCol.Items.AddRange("Default", "Off", "FixedRefresh");
        _grid.Columns.Add(vrrCol);
        _grid.DataError += (_, e) => e.ThrowException = false;
        _grid.DefaultValuesNeeded += (_, e) => e.Row.SetValues("", 0, 0, "Default");
        Section(page, "Game profiles", "One row per game. FPS cap and G-SYNC are stored in the NVIDIA driver, so they work even when FlickerGuard is closed. " +
            "The refresh rate is switched while the game runs and FlickerGuard is open, and goes back afterwards.", _grid,
            Row(MakeButton("Save && apply", SaveGrid, true), MakeButton("Add the last game I was in", AddLastGame), MakeButton("Remove selected row", () =>
            {
                if (_grid.CurrentRow is { IsNewRow: false } row) { _grid.CancelEdit(); _grid.Rows.Remove(row); }
            })));

        _chkAuto = Check("Switch the refresh rate automatically while a game from the list runs", _cfg.AutoProfiles);
        _chkAuto.CheckedChanged += (_, _) => { _cfg.AutoProfiles = _chkAuto.Checked; _cfg.Save(); };
        _cbDesktopHz = Combo(130);
        _cbDesktopHz.SelectedIndexChanged += (_, _) => { if (_filling) return; _cfg.DesktopRefreshHz = _cbDesktopHz.SelectedItem is int hz ? hz : 0; _cfg.Save(); };
        Section(page, "Refresh rate switching", null, _chkAuto, Row(L("Refresh rate on the desktop, when no game from the list runs"), _cbDesktopHz));
        RefreshGrid();
        return page;
    }

    void RefreshGrid()
    {
        _grid.CancelEdit(); _grid.Rows.Clear();
        foreach (var p in _cfg.Profiles) _grid.Rows.Add(p.Exe, p.RefreshHz, p.FpsCap, p.Vrr);
    }

    void AddLastGame()
    {
        var exe = _metrics.Last(600).Select(t => t.App).LastOrDefault(a => !MetricsEngine.IsDesktop(a))?.ToLowerInvariant();
        if (exe == null) { MessageBox.Show(this, "No game seen yet. Start the game, come back with Alt+Tab, then click again.", "FlickerGuard"); return; }
        // straight into the table, so rows you typed but didn't save yet stay there
        if (!_grid.Rows.Cast<DataGridViewRow>().Any(r => exe.Equals(r.Cells[0].Value?.ToString()?.Trim(), StringComparison.OrdinalIgnoreCase))) _grid.Rows.Add(exe, 0, 0, "Default");
        Toast(null, $"{exe} is in the list. Fill in its row, then click Save & apply");
    }

    void SaveGrid()
    {
        _grid.EndEdit();
        var old = _cfg.Profiles; var list = new List<AppProfile>(); var errors = new List<string>();
        var rates = _cbHz.Items.OfType<int>().ToList();
        foreach (DataGridViewRow row in _grid.Rows)
        {
            if (row.IsNewRow) continue;
            string Cell(int i) => (row.Cells[i].Value?.ToString() ?? "").Trim();
            var exe = Cell(0).ToLowerInvariant();
            if (exe == "") continue;
            if (!exe.EndsWith(".exe")) exe += ".exe";
            int Whole(int i, string what) { if (Cell(i) == "" || int.TryParse(Cell(i), out var n) && n >= 0 && n <= 1000) return Cell(i) == "" ? 0 : int.Parse(Cell(i)); errors.Add($"{exe}: '{Cell(i)}' is not a valid {what}, so 0 was used."); return 0; }
            int hz = Whole(1, "refresh rate"), cap = Whole(2, "FPS cap");
            if (hz > 0 && rates.Count > 0 && !rates.Contains(hz)) errors.Add($"{exe}: this monitor has no {hz} Hz mode. It offers {string.Join(", ", rates)}.");
            list.RemoveAll(p => p.Exe == exe);   // the same game twice: the lower row counts
            list.Add(new AppProfile { Exe = exe, RefreshHz = hz, FpsCap = cap, Vrr = Cell(3) == "" ? "Default" : Cell(3) });
        }
        // removed rows -> clear their driver settings
        foreach (var gone in old.Where(o => list.All(n => !n.Exe.Equals(o.Exe, StringComparison.OrdinalIgnoreCase))))
            errors.Add(Advisor.ApplyDriverParts(new AppProfile { Exe = gone.Exe }));
        foreach (var p in list) errors.Add(Advisor.ApplyDriverParts(p));
        _cfg.Profiles = list; _cfg.Save();
        _vrrOverrideCache.Clear();
        RefreshGrid();
        var err = errors.Where(e => e != null).Distinct().ToList();
        Toast(err.Count == 0 ? null : "Saved, but please check:\n\n" + string.Join("\n", err), "Profiles saved and applied");
    }

    // ---------------- Undo ----------------
    Control BuildUndo()
    {
        var page = Page();
        _undoGrid = Ui.StyleGrid(new DataGridView
        {
            Size = new Size(PageWidth - 40, 380), AllowUserToAddRows = false, AllowUserToDeleteRows = false, ReadOnly = true, SelectionMode = DataGridViewSelectionMode.FullRowSelect, Margin = new Padding(0, 0, 0, 8)
        });
        foreach (var (name, weight) in new[] { ("What", 40), ("Now", 20), ("Before FlickerGuard", 24), ("Changed", 16) })
            _undoGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = name, FillWeight = weight, SortMode = DataGridViewColumnSortMode.NotSortable });
        _lblNoChanges = P("Nothing to undo: every setting is as it was before FlickerGuard.");
        var all = MakeButton("Undo everything", UndoEverything); all.Danger = true;
        Section(page, "Changes made by FlickerGuard", "Everything FlickerGuard changed, with the value from before. The list is saved, so it survives restarts.", _lblNoChanges, _undoGrid,
            _undoButtons = Row(MakeButton("Undo selected", UndoSelected, true), all));
        return page;
    }

    void UndoSelected()
    {
        bool profilesChanged = false; var errors = new List<string>(); int done = 0;
        var picked = _undoGrid.SelectedRows.Cast<DataGridViewRow>().Select(r => r.Tag).OfType<ChangeRecord>().ToList();
        foreach (var rec in picked)
        {
            if (rec.Kind == "rtss-cap")
            {
                SetSmartCap(rec.Original.GetValueOrDefault("exe"), false);
                if (!UndoJournal.Has(rec.Key)) { done++; continue; }
            }
            var err = rec.Kind == "registry-lfc" ? NvidiaLfc.Change(_cfg, () => Advisor.UndoOne(rec)) : Advisor.UndoOne(rec);
            if (err != null) { errors.Add(rec.Description + ": " + err); continue; }
            done++;
            if (_cfg.SyncAfterUndo(rec)) profilesChanged = true;
        }
        if (profilesChanged) _cfg.Save();
        if (picked.Count == 0) Toast("Click a line in the list first.", null);
        else Toast(errors.Count == 0 ? null : string.Join("\n", errors), done == 1 ? "Undone: " + picked[0].Description : $"{done} changes undone");
        _vrrOverrideCache.Clear(); RefreshGrid(); RefreshDriverState(); ReloadDisplay();
    }

    void UndoEverything()
    {
        if (MessageBox.Show(this, "Put every setting back to how it was before FlickerGuard?", "Undo everything", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
        _cfg.AutoProfiles = false; _chkAuto.Checked = false;
        _cfg.DesktopRefreshHz = 0; _activeProfileExe = null;
        _cfg.SmartCapApps = new(); _smartCap.Stop();
        var err = NvidiaLfc.Change(_cfg, Advisor.UndoAll);
        // the driver and profile watcher no longer apply per-app caps, refresh switches or G-SYNC overrides
        foreach (var p in _cfg.Profiles) { p.RefreshHz = 0; p.FpsCap = 0; p.Vrr = "Default"; }
        _cfg.Save(); _vrrOverrideCache.Clear(); RefreshGrid();
        Toast(err, NvidiaLfc.IsPending(_cfg) ? "Everything restored (restart Windows or the display driver for frame doubling)" : "Everything restored");
        RefreshDriverState(); ReloadDisplay();
    }

    void RefreshUndo()
    {
        var items = UndoJournal.Items;
        _lblNoChanges.Visible = items.Count == 0; _undoGrid.Visible = _undoButtons.Visible = items.Count > 0;
        _undoGrid.Rows.Clear();
        foreach (var rec in items)
        {
            string Was(string k) => rec.Original.GetValueOrDefault(k);
            string orig = rec.Kind switch
            {
                "refresh" => Was("hz") + " Hz",
                "registry" => Was("existed") == "True" ? Was("raw") : "(not set)",
                "registry-mpo" => Was("existed") == "True" ? "OverlayTestMode=" + Was("value") : "MPO on (not set)",
                "rtss-cap" => Was("limit") is string rl && rl != "0" ? $"RTSS limit {rl}" : "no RTSS limit",
                "registry-lfc" => Was("existed") == "True" && uint.TryParse(Was("value"), out var lv) ? LfcModel.Describe(lv) : LfcModel.Describe(null),
                _ => Was("had") == "True" && uint.TryParse(Was("value"), out var v) && uint.TryParse(Was("id"), out var id) ? NvidiaManager.Describe(id, v) : "(driver default)"
            };
            _undoGrid.Rows[_undoGrid.Rows.Add(rec.Description, rec.Current, orig, rec.LastChanged.ToString("g"))].Tag = rec;
        }
        _undoGrid.ClearSelection();
    }

    // ---------------- Setup ----------------
    Control BuildSetup()
    {
        var page = Page();
        var tbPm = Input(540, PresentMonReader.FindExe(_cfg.PresentMonPath) ?? "");
        var tbArgs = Input(540, _cfg.PresentMonArgs);
        _lblPm = P(""); _lblPm.ForeColor = Theme.Text;
        Section(page, "Exact frame times (PresentMon)",
            "FlickerGuard reads each game's frame times with Intel PresentMon (free). Download the console version, named like PresentMon-2.x.x-x64.exe, and put it next to FlickerGuard.exe or in Downloads: it is found by itself. " +
            "Without it you still get the desktop frame counter, screen darkness and all fixes.", _lblPm,
            Row(L("Program"), tbPm, MakeButton("Browse...", () =>
            {
                using var dlg = new OpenFileDialog { Filter = "PresentMon|PresentMon*.exe|Programs|*.exe" };
                if (dlg.ShowDialog(this) == DialogResult.OK) tbPm.Text = dlg.FileName;
            }), MakeButton("Download page", () => OpenUrl(Advisor.PresentMonUrl))),
            Row(L("Options"), tbArgs, MakeButton("Save && restart capture", () => { _cfg.PresentMonPath = tbPm.Text.Trim(); _cfg.PresentMonArgs = tbArgs.Text.Trim(); _cfg.Save(); StartPresentMon(); }, true)));
        // same width, so the two boxes line up
        foreach (var row in page.Controls[0].Controls.OfType<FlowLayoutPanel>()) { row.Controls[0].AutoSize = false; row.Controls[0].Size = new Size(62, 22); }

        var vrrMin = Number(20, 120, _cfg.VrrMinHz); var lfc = Number(30, 120, _cfg.LfcThresholdHz); var dark = Number(10, 128, _cfg.DarkLumaMax);
        var formula = P("Risk = 100 x VRR x (0.2 + 0.8 x Dark) x (0.3 x LowFPS + 0.7 x Instability). Each part goes from 0 to 1.\n\n" +
            "VRR: 1 when it is certainly on, 0.6 to 0.85 when likely, 0.45 when unsure, 0.25 when the driver turns it off (flicker can have other causes, like MPO). Decided from the NVIDIA settings and PresentMon's present mode; 'Independent Flip' means G-SYNC treats the window as fullscreen.\n" +
            "Dark: how much of the screen is dark gray. 0 at 5%, 1 at 40% or more. Pure black doesn't count: OLED pixels are off there.\n" +
            "LowFPS: 0 at 150 fps or more, 1 at 60 fps or less.\n" +
            "Instability: the largest of three: frame times that vary (1 at 30%), spikes (1 when the worst 1% takes 4x the average) and crossing the frame-doubling point in the last 5 seconds.\n\n" +
            "'Panel refresh' is an estimate: Windows can't report the real one. The Hz counter in the monitor's own menu is the truth.");
        formula.Visible = false;
        FButton show = null; show = MakeButton("Show how the score works", () => { formula.Visible = !formula.Visible; show.Text = formula.Visible ? "Hide the explanation" : "Show how the score works"; });
        Section(page, "Flicker-risk score", null,
            Row(L("Monitor's VRR minimum (Hz)"), vrrMin, L("Dark gray = brightness up to (0-255)", 14), dark),
            Row(L("Frame doubling starts below (fps, only used without NVIDIA)"), lfc),
            Row(MakeButton("Save", () =>
            {
                _cfg.VrrMinHz = (int)vrrMin.Value; _cfg.LfcThresholdHz = (int)lfc.Value; _cfg.DarkLumaMax = (int)dark.Value; _cfg.Save();
                UpdateFlipZone(); Toast(null, "Saved");
            }, true), show), formula);

        var csv = Check("Save measurements to CSV (2 rows per second, 2 to 3 MB per hour) for Excel, Power BI or Python", _cfg.CsvLogging);
        csv.CheckedChanged += (_, _) => { _cfg.CsvLogging = csv.Checked; _cfg.Save(); if (!csv.Checked) _csv.Stop(); };
        Section(page, "Data logging", null, csv, Row(MakeButton("Open the folder", () => Process.Start("explorer.exe", AppPaths.Root)?.Dispose())));
        return page;
    }

    void RefreshSetup() => _lblPm.Text = "Status: " + _pm.Status;
}
