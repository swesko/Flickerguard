namespace FlickerGuard;

/// <summary>The Brightness tab (part of the main window).</summary>
public partial class MainForm
{
    readonly BrightnessReader _light = new();
    readonly BrightnessLog _lightLog = new(AppPaths.BrightnessFile);
    DateTime _lightSaved = DateTime.Now;
    StatTile _tPeak, _tAvg, _tMode, _tScreen;
    LineChart _cLight;
    BrightnessBars _bars;
    DataGridView _lightGrid;
    FButton _btnLight;
    Label _lblLight;
    NumericUpDown _nWhite;
    bool _demo;                          // self test: don't measure anything
    List<AppBrightness> _lightDemo;      // self test: made-up list

    Control BuildBrightness()
    {
        var root = new TableLayoutPanel { ColumnCount = 1, RowCount = 5, Padding = new Padding(12), BackColor = Theme.Bg };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 112));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 55));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 45));

        var tiles = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, Margin = new Padding(0) };
        for (int i = 0; i < 4; i++) tiles.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
        StatTile T(string l) => new() { Label = l, Dock = DockStyle.Fill, Margin = new Padding(4) };
        tiles.Controls.Add(_tPeak = T("Peak right now"), 0, 0);
        tiles.Controls.Add(_tAvg = T("Whole picture (average)"), 1, 0);
        tiles.Controls.Add(_tMode = T("Windows HDR"), 2, 0);
        tiles.Controls.Add(_tScreen = T("Screen's reported peak"), 3, 0);
        root.Controls.Add(tiles, 0, 0);

        var r = Row();
        _btnLight = MakeButton("Start reading", 130, true);
        _btnLight.Click += (_, _) =>
        {
            _cfg.BrightnessOn = !_cfg.BrightnessOn; _cfg.Save();
            if (!_cfg.BrightnessOn) Task.Run(() => { _light.Stop(); _lightLog.Save(); });
            RefreshBrightness();
        };
        r.Controls.Add(_btnLight);
        r.Controls.Add(L("   SDR white of your monitor (nits)"));
        _nWhite = new NumericUpDown { Minimum = 40, Maximum = 1000, Value = Math.Clamp(_cfg.SdrWhiteNits, 40, 1000), Width = 70, BackColor = Theme.Surface2, ForeColor = Theme.Text, Margin = new Padding(0, 5, 12, 0) };
        _nWhite.ValueChanged += (_, _) => { _cfg.SdrWhiteNits = (int)_nWhite.Value; _cfg.Save(); RefreshBrightness(); };
        r.Controls.Add(_nWhite);
        var forget = MakeButton("Forget selected");
        forget.Click += (_, _) => { foreach (DataGridViewRow row in _lightGrid.SelectedRows) if (row.Tag is AppBrightness a) _lightLog.Remove(a.App, a.Hdr); RefreshBrightness(); };
        var all = MakeButton("Forget all");
        all.Click += (_, _) => { if (MessageBox.Show(this, "Clear the brightness list for every game?", "Forget all", MessageBoxButtons.YesNo) == DialogResult.Yes) { _lightLog.Clear(); RefreshBrightness(); } };
        r.Controls.Add(forget); r.Controls.Add(all);
        _lblLight = L(""); _lblLight.ForeColor = Theme.Text2; r.Controls.Add(_lblLight);
        root.Controls.Add(r, 0, 1);
        var help = P("Shows the brightness of the picture a game sends, not light measured off the screen: an OLED dims large bright areas by itself. HDR values are real nits. " +
                            "In SDR a game only sends 'percent of white', so nits are worked out from the white level you type above (it depends on your monitor's brightness setting).", 1000);
        root.SizeChanged += (_, _) => help.MaximumSize = new Size(Math.Max(300, root.Width - 40), 0);   // wrap to the window
        root.Controls.Add(help, 0, 2);

        var charts = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Margin = new Padding(0) };
        charts.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50)); charts.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        _cLight = new LineChart
        {
            Title = "Brightness, last 2 minutes", Unit = "nits", Dock = DockStyle.Fill, Margin = new Padding(4),
            SeriesList =
            {
                new Series { Name = "Peak", Color = Theme.Aqua, Value = t => LightNits(t.Light, t.Light.Peak), Format = "0" },
                new Series { Name = "Whole picture", Color = Theme.Blue, Value = t => LightNits(t.Light, t.Light.Average), Format = "0" }
            }
        };
        _bars = new BrightnessBars { Dock = DockStyle.Fill, Margin = new Padding(4) };
        charts.Controls.Add(_cLight, 0, 0); charts.Controls.Add(_bars, 1, 0);
        root.Controls.Add(charts, 0, 3);

        _lightGrid = new DataGridView
        {
            Dock = DockStyle.Fill, Margin = new Padding(4), BackgroundColor = Theme.Surface, ForeColor = Theme.Text, GridColor = Theme.Grid, BorderStyle = BorderStyle.None,
            AllowUserToAddRows = false, AllowUserToDeleteRows = false, ReadOnly = true, RowHeadersVisible = false, EnableHeadersVisualStyles = false,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill
        };
        _lightGrid.DefaultCellStyle.BackColor = Theme.Surface; _lightGrid.DefaultCellStyle.ForeColor = Theme.Text; _lightGrid.DefaultCellStyle.SelectionBackColor = Ui.AccentDeep;
        _lightGrid.ColumnHeadersDefaultCellStyle.BackColor = Theme.Surface2; _lightGrid.ColumnHeadersDefaultCellStyle.ForeColor = Theme.Text;
        _lightGrid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize;
        foreach (var (name, weight) in new[] { ("Game or app", 16), ("Mode", 8), ("Highest peak", 10), ("Usual peak", 10), ("Whole picture, usual", 11), ("Whole picture, max", 11), ("What it means", 48) })
            _lightGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = name, FillWeight = weight, SortMode = DataGridViewColumnSortMode.NotSortable });
        root.Controls.Add(_lightGrid, 0, 4);
        return root;
    }

    double LightNits(LightReading r, double value) => r.Hdr ? value : value * _cfg.SdrWhiteNits;

    /// <summary>Called from the measuring loop (background thread).</summary>
    LightReading ReadBrightness(DisplayInfo display)
    {
        if (!_cfg.BrightnessOn || display == null) return null;
        var r = _light.ReadForeground(display);
        if (!_cfg.BrightnessOn) { _light.Stop(); return null; }   // switched off while reading
        if (r is { Fresh: true }) _lightLog.Add(r, DateTime.Now);
        if ((DateTime.Now - _lightSaved).TotalSeconds > 15) { _lightSaved = DateTime.Now; _lightLog.Save(); }
        return r;
    }

    void RefreshBrightness()
    {
        if (_bars == null) return;
        bool on = _cfg.BrightnessOn || _demo;
        _btnLight.Text = on ? "Stop reading" : "Start reading";
        _lblLight.Text = on ? _light.Status : "Off";
        var data = _metrics.Last(120).Where(t => t.Light != null).ToList();
        // FlickerGuard itself is in front while you look at this tab, so keep showing the last game
        var t = data.LastOrDefault();
        if (t == null) { _tPeak.Set("-", on ? "Open a game or app, then come back" : "Press Start reading"); _tAvg.Set("-", ""); }
        else
        {
            string unit = t.Light.Hdr ? " nits" : " nits (est.)", app = t.App + (_metrics.Last(1).LastOrDefault()?.Light == null ? ", last reading" : "");
            _tPeak.Set(LightNits(t.Light, t.Light.Peak).ToString("0") + unit, t.Light.Hdr ? app : $"{100 * t.Light.Peak:0}% of SDR white, {app}");
            _tAvg.Set(LightNits(t.Light, t.Light.Average).ToString("0") + unit, "Large bright pictures make an OLED dim itself");
        }
        var p = _demo ? new PanelInfo(true, 800, 250) : _light.Panel; bool known = p.PeakNits > 0;
        _tMode.Set(!on ? "-" : p.Hdr ? "On" : known ? "Off" : "-", p.Hdr && t is { Light.Hdr: true } ? $"SDR apps are shown at {t.Light.SdrWhiteNits:0} nits" : "For the selected monitor");
        _tScreen.Set(known ? $"{p.PeakNits:0} nits" : "-", known ? $"{p.FullScreenNits:0} nits for a full white screen, says the monitor" : "Shown while reading");
        _cLight.SetData(data);

        var items = _lightDemo ?? _lightLog.Items;
        _bars.SetData(items, _cfg.SdrWhiteNits, items.Any(a => a.Hdr) ? p.PeakNits : 0);
        var picked = _lightGrid.SelectedRows.Cast<DataGridViewRow>().Select(x => x.Tag as AppBrightness).Where(a => a != null).Select(a => (a.App, a.Hdr)).ToHashSet();
        int scroll = _lightGrid.FirstDisplayedScrollingRowIndex;
        _lightGrid.SuspendLayout();
        while (_lightGrid.Rows.Count > items.Count) _lightGrid.Rows.RemoveAt(_lightGrid.Rows.Count - 1);
        while (_lightGrid.Rows.Count < items.Count) _lightGrid.Rows.Add();
        for (int i = 0; i < items.Count; i++)
        {
            var a = items[i]; string N(double v) => a.Nits(v, _cfg.SdrWhiteNits).ToString("0") + (a.Hdr ? " nits" : " (est.)");
            var row = _lightGrid.Rows[i];
            row.SetValues(a.App, a.Hdr ? "HDR on" : "SDR", N(a.Peak), N(a.UsualPeak), N(a.Average), N(a.MaxAverage), BrightnessAdvice.For(a, p.PeakNits));
            row.Tag = a; row.Selected = picked.Contains((a.App, a.Hdr));
        }
        if (scroll > 0 && scroll < items.Count) _lightGrid.FirstDisplayedScrollingRowIndex = scroll;
        _lightGrid.ResumeLayout();
    }
}
