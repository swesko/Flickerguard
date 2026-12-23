using System.Drawing.Drawing2D;

namespace FlickerGuard;

/// <summary>Colors (dark mode, validated data-viz palette).</summary>
public static class Theme
{
    public static readonly Color Bg = Color.FromArgb(0x11, 0x11, 0x11);
    public static readonly Color Surface = Color.FromArgb(0x19, 0x19, 0x19);
    public static readonly Color Surface2 = Color.FromArgb(0x24, 0x24, 0x24);
    public static readonly Color Grid = Color.FromArgb(0x2c, 0x2c, 0x2c);
    public static readonly Color Text = Color.FromArgb(0xef, 0xef, 0xef);
    public static readonly Color Text2 = Color.FromArgb(0x9c, 0x9c, 0x9c);
    public static readonly Color Blue = Color.FromArgb(0x33, 0x8c, 0xed);    // series 1
    public static readonly Color Orange = Color.FromArgb(0xe7, 0x66, 0x24);  // series 2
    public static readonly Color Aqua = Color.FromArgb(0x00, 0xa8, 0x88);    // series 3
    public static readonly Color Good = Color.FromArgb(0x0a, 0xac, 0x23);
    public static readonly Color Warning = Color.FromArgb(0xfb, 0xb3, 0x15);
    public static readonly Color Serious = Color.FromArgb(0xf1, 0x8a, 0x59);
    public static readonly Color Critical = Color.FromArgb(0xdc, 0x3c, 0x3d);

    public static (Color color, string label) RiskLevel(double r) =>
        r < 25 ? (Good, "Low") : r < 50 ? (Warning, "Moderate") : r < 75 ? (Serious, "High") : (Critical, "Severe");
}

public class Series
{
    public string Name; public Color Color; public Func<Tick, double> Value; public string Format = "0.0";
}

public class Band
{
    public double From, To; public Color Color; public string Label;
}

/// <summary>Simple time-series line chart with hover crosshair + tooltip. One y-axis only.</summary>
public class LineChart : Control
{
    public string Title = "";
    public string Unit = "";
    public double FixedMin = double.NaN, FixedMax = double.NaN;
    public List<Series> SeriesList = new();
    public List<Band> Bands = new();
    List<Tick> _data = new();
    int _hoverX = -1;
    Rectangle _plot;

    public LineChart()
    {
        DoubleBuffered = true;
        SetStyle(ControlStyles.ResizeRedraw | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
        BackColor = Theme.Surface;
        Font = new Font("Segoe UI", 9f);
    }

    public void SetData(List<Tick> data) { _data = data; Invalidate(); }

    protected override void OnMouseMove(MouseEventArgs e) { _hoverX = e.X; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { _hoverX = -1; Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        Ui.Card(g, ClientRectangle);
        using var titleFont = new Font("Segoe UI Semibold", 10.5f);
        using var t1 = new SolidBrush(Theme.Text);
        using var t2 = new SolidBrush(Theme.Text2);
        g.DrawString(Title, titleFont, t1, 14, 10);
        if (Unit != "") g.DrawString(Unit, Font, t2, 16 + g.MeasureString(Title, titleFont).Width, 12);

        // legend (only for 2+ series)
        if (SeriesList.Count > 1)
        {
            float lx = Width - 10;
            foreach (var s in Enumerable.Reverse(SeriesList))
            {
                var sz = g.MeasureString(s.Name, Font);
                lx -= sz.Width;
                g.DrawString(s.Name, Font, t2, lx, 12);
                lx -= 18;
                using var p = new Pen(s.Color, 2f);
                g.DrawLine(p, lx, 20, lx + 12, 20);
                lx -= 12;
            }
        }

        _plot = new Rectangle(52, 40, Math.Max(10, Width - 68), Math.Max(10, Height - 68));
        if (_data.Count < 2)
        {
            g.DrawString("Waiting for data...", Font, t2, _plot.Left + 8, _plot.Top + 8);
            return;
        }

        double t0 = _data[0].T, t1v = _data[^1].T;
        if (t1v - t0 < 1) t1v = t0 + 1;
        double ymin = FixedMin, ymax = FixedMax;
        if (double.IsNaN(ymin) || double.IsNaN(ymax))
        {
            var vals = _data.SelectMany(d => SeriesList.Select(s => s.Value(d))).Where(v => !double.IsNaN(v)).ToList();
            if (double.IsNaN(ymin)) ymin = 0;
            if (double.IsNaN(ymax)) ymax = NiceCeil(Math.Max(1, vals.Count > 0 ? vals.Max() * 1.1 : 1));
        }
        float X(double t) => (float)(_plot.Left + (t - t0) / (t1v - t0) * _plot.Width);
        float Y(double v) => (float)(_plot.Bottom - (Math.Max(ymin, Math.Min(ymax, v)) - ymin) / (ymax - ymin) * _plot.Height);

        // bands (e.g. LFC zone, risk levels)
        foreach (var b in Bands)
        {
            if (b.To < ymin || b.From > ymax) continue;
            float yTop = Y(b.To), yBot = Y(b.From);
            using var br = new SolidBrush(Color.FromArgb(38, b.Color));
            g.FillRectangle(br, _plot.Left, yTop, _plot.Width, Math.Max(1, yBot - yTop));
            if (!string.IsNullOrEmpty(b.Label))
                g.DrawString(b.Label, Font, t2, _plot.Right - g.MeasureString(b.Label, Font).Width - 4, yTop + 1);
        }

        // grid + y labels (recessive)
        using var gridPen = new Pen(Theme.Grid, 1f);
        for (int i = 0; i <= 4; i++)
        {
            double v = ymin + (ymax - ymin) * i / 4;
            float y = Y(v);
            g.DrawLine(gridPen, _plot.Left, y, _plot.Right, y);
            var s = v.ToString(ymax >= 20 ? "0" : "0.#");
            g.DrawString(s, Font, t2, _plot.Left - g.MeasureString(s, Font).Width - 4, y - 8);
        }
        // x labels: seconds ago
        double span = t1v - t0;
        foreach (var frac in new[] { 0.0, 0.5, 1.0 })
        {
            double ago = span * (1 - frac);
            string s = ago < 1 ? "now" : ago >= 120 ? $"-{ago / 60:0} min" : $"-{ago:0} s";
            var w = g.MeasureString(s, Font).Width;
            float x = (float)(_plot.Left + frac * _plot.Width - (frac == 0 ? 0 : frac == 1 ? w : w / 2));
            g.DrawString(s, Font, t2, x, _plot.Bottom + 4);
        }

        // lines
        foreach (var s in SeriesList)
        {
            var pts = _data.Select(d => new PointF(X(d.T), Y(s.Value(d)))).ToArray();
            using var pen = new Pen(s.Color, 2f) { LineJoin = LineJoin.Round };
            g.DrawLines(pen, pts);
        }

        // hover crosshair + tooltip
        if (_hoverX >= _plot.Left && _hoverX <= _plot.Right)
        {
            double th = t0 + (double)(_hoverX - _plot.Left) / _plot.Width * (t1v - t0);
            var d = _data.OrderBy(x => Math.Abs(x.T - th)).First();
            float hx = X(d.T);
            using var cross = new Pen(Theme.Text2, 1f) { DashStyle = DashStyle.Dash };
            g.DrawLine(cross, hx, _plot.Top, hx, _plot.Bottom);
            var lines = new List<(string, Color?)> { ($"{d.Time:HH:mm:ss}  {d.App}", null) };
            foreach (var s in SeriesList)
            {
                float y = Y(s.Value(d));
                using var ring = new Pen(Theme.Surface, 2f);
                using var dot = new SolidBrush(s.Color);
                g.FillEllipse(dot, hx - 4, y - 4, 8, 8); g.DrawEllipse(ring, hx - 4, y - 4, 8, 8);
                lines.Add(($"{s.Name}: {s.Value(d).ToString(s.Format)} {Unit}", s.Color));
            }
            float tw = lines.Max(l => g.MeasureString(l.Item1, Font).Width) + 26, thh = lines.Count * 17 + 8;
            float tx = hx + 12 + tw > Width ? hx - 12 - tw : hx + 12;
            var box = new RectangleF(tx, _plot.Top + 4, tw, thh);
            using var bg = new SolidBrush(Theme.Surface2);
            using var boxPath = Ui.Round(box, 6);
            g.FillPath(bg, boxPath); g.DrawPath(gridPen, boxPath);
            for (int i = 0; i < lines.Count; i++)
            {
                float ly = box.Y + 4 + i * 17;
                if (lines[i].Item2 is Color c) { using var b = new SolidBrush(c); g.FillRectangle(b, box.X + 6, ly + 5, 10, 3); }
                g.DrawString(lines[i].Item1, Font, i == 0 ? t2 : t1, box.X + (i == 0 ? 6 : 20), ly);
            }
        }
    }

    static double NiceCeil(double v)
    {
        double[] steps = { 1, 2, 2.5, 5, 10 };
        double mag = Math.Pow(10, Math.Floor(Math.Log10(v)));
        foreach (var s in steps) if (s * mag >= v) return s * mag;
        return 10 * mag;
    }
}

/// <summary>Distribution of frame times (how often each frame time happened).</summary>
public class Histogram : Control
{
    public string Title = "Frame time distribution";
    double[] _values = Array.Empty<double>();
    int[] _bins = Array.Empty<int>();
    double _binW = 1, _max = 40;
    int _hover = -1;
    Rectangle _plot;

    public Histogram()
    {
        SetStyle(ControlStyles.ResizeRedraw | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
        BackColor = Theme.Surface; Font = new Font("Segoe UI", 9f);
    }

    public void SetData(IEnumerable<double> frameMs)
    {
        _values = frameMs.Where(v => v > 0).ToArray();
        if (_values.Length > 0)
        {
            var sorted = _values.OrderBy(v => v).ToArray();
            double p995 = sorted[(int)Math.Min(sorted.Length - 1, sorted.Length * 0.995)];
            _max = Math.Max(10, Math.Ceiling(p995 / 5) * 5);
        }
        int n = 40; _binW = _max / n; _bins = new int[n];
        foreach (var v in _values) _bins[Math.Min(n - 1, (int)(v / _binW))]++;
        Invalidate();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        int i = _plot.Width > 0 && _bins.Length > 0 ? Math.Clamp((int)((e.X - _plot.Left) / (_plot.Width / (double)_bins.Length)), 0, _bins.Length - 1) : -1;
        _hover = e.X >= _plot.Left && e.X <= _plot.Right ? i : -1; Invalidate();
    }
    protected override void OnMouseLeave(EventArgs e) { _hover = -1; Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; Ui.Card(g, ClientRectangle);
        using var titleFont = new Font("Segoe UI Semibold", 10.5f);
        using var t1 = new SolidBrush(Theme.Text); using var t2 = new SolidBrush(Theme.Text2);
        g.DrawString(Title, titleFont, t1, 14, 10);
        g.DrawString("ms, last 60 s of the app in front", Font, t2, 16 + g.MeasureString(Title, titleFont).Width, 12);
        _plot = new Rectangle(52, 40, Math.Max(10, Width - 68), Math.Max(10, Height - 68));
        if (_values.Length == 0 || _bins.Length == 0) { g.DrawString("Needs PresentMon frame data", Font, t2, _plot.Left + 8, _plot.Top + 8); return; }
        int maxC = Math.Max(1, _bins.Max());
        float bw = _plot.Width / (float)_bins.Length;
        using var gridPen = new Pen(Theme.Grid);
        g.DrawLine(gridPen, _plot.Left, _plot.Bottom, _plot.Right, _plot.Bottom);
        for (int i = 0; i < _bins.Length; i++)
        {
            float h = _bins[i] / (float)maxC * _plot.Height;
            if (h < 1 && _bins[i] > 0) h = 1;
            var r = new RectangleF(_plot.Left + i * bw + 1, _plot.Bottom - h, Math.Max(1, bw - 2), h); // 2px gap between bars
            using var b = new SolidBrush(i == _hover ? Color.FromArgb(0x84, 0xb9, 0xf3) : Theme.Blue);
            if (h >= 4 && r.Width >= 4) { using var bp = Ui.Round(r, 2); g.FillPath(b, bp); } else g.FillRectangle(b, r);
        }
        // reference lines: 240 Hz (4.2 ms), 120 Hz (8.3 ms), 60 Hz (16.7 ms)
        foreach (var (ms, lbl) in new[] { (1000 / 240.0, "240"), (1000 / 120.0, "120"), (1000 / 60.0, "60 fps") })
        {
            if (ms > _max) continue;
            float x = (float)(_plot.Left + ms / _max * _plot.Width);
            using var p = new Pen(Theme.Text2, 1f) { DashStyle = DashStyle.Dot };
            g.DrawLine(p, x, _plot.Top, x, _plot.Bottom);
            g.DrawString(lbl, Font, t2, x + 2, _plot.Top);
        }
        foreach (var frac in new[] { 0.0, 0.25, 0.5, 0.75, 1.0 })
        {
            var s = (frac * _max).ToString("0");
            g.DrawString(s, Font, t2, (float)(_plot.Left + frac * _plot.Width - g.MeasureString(s, Font).Width / 2), _plot.Bottom + 4);
        }
        if (_hover >= 0 && _hover < _bins.Length)
        {
            string s = $"{_hover * _binW:0.0}-{(_hover + 1) * _binW:0.0} ms: {_bins[_hover]} frames ({100.0 * _bins[_hover] / _values.Length:0.0}%)";
            var sz = g.MeasureString(s, Font);
            float x = Math.Min(Width - sz.Width - 8, _plot.Left + _hover * bw);
            using var bg = new SolidBrush(Theme.Surface2);
            g.FillRectangle(bg, x, _plot.Top + 18, sz.Width + 8, sz.Height + 4);
            g.DrawString(s, Font, t1, x + 4, _plot.Top + 20);
        }
    }
}

/// <summary>Big-number tile.</summary>
public class StatTile : Control
{
    public string Label = "", Value = "-", Sub = "";
    public Color? Accent;
    public StatTile()
    {
        SetStyle(ControlStyles.ResizeRedraw | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
        BackColor = Theme.Surface;
    }
    public void Set(string value, string sub, Color? accent = null) { Value = value; Sub = sub; Accent = accent; Invalidate(); }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        Ui.Card(g, ClientRectangle);
        // accent stripe on top: status color if the tile has one, otherwise the UI accent
        using (var sb = new System.Drawing.Drawing2D.LinearGradientBrush(new Rectangle(14, 0, Math.Max(2, Width - 28), 3), Accent ?? Ui.Accent, Color.FromArgb(0, Accent ?? Ui.Accent), 0f))
            g.FillRectangle(sb, 14, 1, Math.Max(2, Width - 28), 3);
        using var lf = new Font("Segoe UI", 9f); using var vf = new Font("Segoe UI Semibold", 22f); using var sf = new Font("Segoe UI", 8.5f);
        using var t1 = new SolidBrush(Theme.Text); using var t2 = new SolidBrush(Theme.Text2);
        g.DrawString(Label, lf, t2, 14, 12);
        float x = 14;
        if (Accent is Color c) { using var b = new SolidBrush(c); g.FillEllipse(b, 16, 48, 12, 12); x = 32; }
        g.DrawString(Value, vf, t1, x, 30);
        g.DrawString(Sub, sf, t2, new RectangleF(14, Height - 30, Width - 22, 26));
    }
}
