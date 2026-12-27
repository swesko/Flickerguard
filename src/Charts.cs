using System.Drawing.Drawing2D;

namespace FlickerGuard;

public class Series
{
    public string Name; public Color Color; public Func<Tick, double> Value; public string Format = "0.0"; public float Thick = 1.8f;
}

public class Band
{
    public double From, To; public Color Color; public string Label;
}

/// <summary>Simple time-series line chart with hover crosshair + tooltip. One y-axis only.</summary>
public class LineChart : DrawnControl
{
    const double GapSeconds = 4;   // a longer pause between measurements is a gap, not a straight line
    public string Title = "";
    public string Unit = "";
    public string Empty = "Waiting for data...";
    public double FixedMin = double.NaN, FixedMax = double.NaN;
    public List<Series> SeriesList = new();
    public List<Band> Bands = new();
    List<Tick> _data = new();
    int _hoverX = -1;
    Rectangle _plot;

    public void SetData(List<Tick> data) { _data = data; Invalidate(); }

    protected override void OnMouseMove(MouseEventArgs e) { int x = At(e).X; if (x != _hoverX) { _hoverX = x; Invalidate(); } }
    protected override void OnMouseLeave(EventArgs e) { _hoverX = -1; Invalidate(); }

    protected override void Draw(Graphics g)
    {
        var font = Ui.Body;
        Ui.Card(g, W, H);
        using var t1 = new SolidBrush(Theme.Text);
        using var t2 = new SolidBrush(Theme.Text2);
        g.DrawString(Title, Ui.Title, t1, 14, 10);
        float titleEnd = 14 + g.MeasureString(Title, Ui.Title).Width;
        if (Unit != "") { g.DrawString(Unit, font, t2, titleEnd, 12); titleEnd += g.MeasureString(Unit, font).Width; }

        // legend (only for 2+ series)
        if (SeriesList.Count > 1 && titleEnd + SeriesList.Sum(s => g.MeasureString(s.Name, font).Width + 30) < W)
        {
            float lx = W - 10;
            foreach (var s in Enumerable.Reverse(SeriesList))
            {
                lx -= g.MeasureString(s.Name, font).Width;
                g.DrawString(s.Name, font, t2, lx, 12);
                lx -= 16;
                using var p = new Pen(s.Color, 2.5f);
                g.DrawLine(p, lx, 20, lx + 12, 20);
                lx -= 12;
            }
        }

        _plot = new Rectangle(48, 40, Math.Max(10, W - 64), Math.Max(10, H - 68));
        if (_data.Count < 2)
        {
            g.DrawString(Empty, font, t2, new RectangleF(14, 40, W - 28, H - 60), Ui.Centered);
            return;
        }

        double t0 = _data[0].T, t1v = _data[^1].T;
        if (t1v - t0 < 1) t1v = t0 + 1;
        double ymin = double.IsNaN(FixedMin) ? 0 : FixedMin, ymax = FixedMax;
        if (double.IsNaN(ymax))
        {
            double top = 1;
            foreach (var d in _data) foreach (var s in SeriesList) { double v = s.Value(d); if (v > top) top = v; }   // NaN is never larger
            ymax = NiceCeil(top * 1.1);
        }
        float X(double t) => (float)(_plot.Left + (t - t0) / (t1v - t0) * _plot.Width);
        float Y(double v) => (float)(_plot.Bottom - (Math.Clamp(v, ymin, ymax) - ymin) / (ymax - ymin) * _plot.Height);

        // bands (e.g. LFC zone, risk levels)
        foreach (var b in Bands)
        {
            if (b.To < ymin || b.From > ymax) continue;
            float yTop = Y(b.To), yBot = Y(b.From);
            using var br = new SolidBrush(Color.FromArgb(34, b.Color));
            g.FillRectangle(br, _plot.Left, yTop, _plot.Width, Math.Max(1, yBot - yTop));
        }

        // grid + y labels (recessive)
        using var gridPen = new Pen(Theme.Grid, 1f);
        for (int i = 0; i <= 4; i++)
        {
            double v = ymin + (ymax - ymin) * i / 4;
            float y = Y(v);
            g.DrawLine(gridPen, _plot.Left, y, _plot.Right, y);
            var s = v.ToString("0.##");
            g.DrawString(s, font, t2, _plot.Left - g.MeasureString(s, font).Width - 2, y - 8);
        }
        // x labels: seconds ago
        double span = t1v - t0;
        foreach (var frac in new[] { 0.0, 0.5, 1.0 })
        {
            double ago = span * (1 - frac);
            string s = ago < 1 ? "now" : ago >= 120 ? $"-{ago / 60:0} min" : $"-{ago:0} s";
            var w = g.MeasureString(s, font).Width;
            float x = (float)(_plot.Left + frac * _plot.Width - (frac == 0 ? 0 : frac == 1 ? w : w / 2));
            g.DrawString(s, font, t2, x, _plot.Bottom + 4);
        }

        foreach (var s in SeriesList) DrawSeries(g, s, X, Y);

        // band names on top of the lines, on a small dark plate so they stay readable
        using (var plate = new SolidBrush(Color.FromArgb(190, Theme.Bg)))
            foreach (var b in Bands)
            {
                if (string.IsNullOrEmpty(b.Label) || b.To < ymin || b.From > ymax) continue;
                var sz = g.MeasureString(b.Label, Ui.Small); float y = Y(b.To) + 1, x = _plot.Left + 4;
                if (Y(b.From) - y < 6) continue;
                g.FillRectangle(plate, x, y, sz.Width, sz.Height - 1); g.DrawString(b.Label, Ui.Small, t2, x, y);
            }

        if (_hoverX >= _plot.Left && _hoverX <= _plot.Right) DrawHover(g, X, Y, t0 + (double)(_hoverX - _plot.Left) / _plot.Width * (t1v - t0));
    }

    /// <summary>
    /// With more measurements than pixels, every pixel column shows its lowest and highest value.
    /// Simply skipping measurements would hide short spikes, and spikes are what this app is about.
    /// </summary>
    void DrawSeries(Graphics g, Series s, Func<double, float> X, Func<double, float> Y)
    {
        using var pen = new Pen(s.Color, s.Thick) { LineJoin = LineJoin.Round };
        var pts = new List<PointF>(Math.Min(_data.Count, _plot.Width * 2) + 2);
        void Flush()
        {
            if (pts.Count > 1) g.DrawLines(pen, pts.ToArray());
            else if (pts.Count == 1) { using var dot = new SolidBrush(s.Color); g.FillEllipse(dot, pts[0].X - 1, pts[0].Y - 1, 2, 2); }
            pts.Clear();
        }
        bool dense = _data.Count > _plot.Width;
        int col = int.MinValue; PointF lo = default, hi = default;   // lo/hi: highest and lowest point on screen in this column
        void EndColumn()
        {
            if (col == int.MinValue) return;
            if (lo == hi) pts.Add(lo); else if (lo.X <= hi.X) { pts.Add(lo); pts.Add(hi); } else { pts.Add(hi); pts.Add(lo); }
            col = int.MinValue;
        }
        double prev = _data[0].T;
        foreach (var d in _data)
        {
            if (d.T - prev > GapSeconds) { EndColumn(); Flush(); }
            prev = d.T;
            double v = s.Value(d);
            if (double.IsNaN(v)) { EndColumn(); Flush(); continue; }   // no value: leave the line open
            var p = new PointF(X(d.T), Y(v));
            if (!dense) { pts.Add(p); continue; }
            if ((int)p.X != col) { EndColumn(); col = (int)p.X; lo = hi = p; }
            else { if (p.Y < lo.Y) lo = p; if (p.Y > hi.Y) hi = p; }
        }
        EndColumn(); Flush();
    }

    void DrawHover(Graphics g, Func<double, float> X, Func<double, float> Y, double at)
    {
        var font = Ui.Body;
        var d = _data.MinBy(x => Math.Abs(x.T - at));
        float hx = X(d.T);
        using var cross = new Pen(Theme.Text2, 1f) { DashStyle = DashStyle.Dash };
        g.DrawLine(cross, hx, _plot.Top, hx, _plot.Bottom);
        var lines = new List<(string, Color?)> { ($"{d.Time:HH:mm:ss}  {d.App}", null) };
        foreach (var s in SeriesList)
        {
            if (double.IsNaN(s.Value(d))) { lines.Add(($"{s.Name}: off", s.Color)); continue; }
            float y = Y(s.Value(d));
            using var ring = new Pen(Theme.Bg, 2f); using var dot = new SolidBrush(s.Color);
            g.FillEllipse(dot, hx - 4, y - 4, 8, 8); g.DrawEllipse(ring, hx - 4, y - 4, 8, 8);
            lines.Add(($"{s.Name}: {s.Value(d).ToString(s.Format)} {Unit}", s.Color));
        }
        float tw = lines.Max(l => g.MeasureString(l.Item1, font).Width) + 26, th = lines.Count * 17 + 8;
        float tx = hx + 12 + tw > W - 6 ? Math.Max(6, hx - 12 - tw) : hx + 12;
        Tooltip(g, new RectangleF(tx, _plot.Top + 4, tw, th));
        using var t1 = new SolidBrush(Theme.Text); using var t2 = new SolidBrush(Theme.Text2);
        for (int i = 0; i < lines.Count; i++)
        {
            float ly = _plot.Top + 8 + i * 17;
            if (lines[i].Item2 is Color c) { using var b = new SolidBrush(c); g.FillRectangle(b, tx + 7, ly + 7, 10, 3); }
            g.DrawString(lines[i].Item1, font, i == 0 ? t2 : t1, tx + (i == 0 ? 5 : 20), ly);
        }
    }

    public static void Tooltip(Graphics g, RectangleF box)
    {
        using var bg = new SolidBrush(Theme.Surface2); using var line = new Pen(Theme.Border); using var path = Ui.Round(box, 6);
        g.FillPath(bg, path); g.DrawPath(line, path);
    }

    static double NiceCeil(double v)
    {
        double[] steps = { 1, 1.2, 1.6, 2, 2.4, 3.2, 4, 6, 8, 10 };   // a quarter of each is a round number too, for the grid lines
        double mag = Math.Pow(10, Math.Floor(Math.Log10(v)));
        foreach (var s in steps) if (s * mag >= v) return s * mag;
        return 10 * mag;
    }
}

/// <summary>Distribution of frame times (how often each frame time happened).</summary>
public class Histogram : DrawnControl
{
    const string Heading = "Frame time distribution";
    double[] _values = Array.Empty<double>();
    int[] _bins = Array.Empty<int>();
    double _binW = 1, _max = 40;
    int _hover = -1;
    Rectangle _plot;

    public void SetData(IEnumerable<double> frameMs)
    {
        _values = frameMs.Where(v => v > 0).ToArray();
        if (_values.Length > 0)
        {
            Array.Sort(_values);
            double p995 = _values[(int)Math.Min(_values.Length - 1, _values.Length * 0.995)];
            _max = Math.Max(10, Math.Ceiling(p995 / 5) * 5);
        }
        int n = 40; _binW = _max / n; _bins = new int[n];
        foreach (var v in _values) _bins[Math.Min(n - 1, (int)(v / _binW))]++;
        Invalidate();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        int x = At(e).X, i = -1;
        if (_plot.Width > 0 && _bins.Length > 0 && x >= _plot.Left && x <= _plot.Right) i = Math.Clamp((int)((x - _plot.Left) / (_plot.Width / (double)_bins.Length)), 0, _bins.Length - 1);
        if (i != _hover) { _hover = i; Invalidate(); }
    }
    protected override void OnMouseLeave(EventArgs e) { _hover = -1; Invalidate(); }

    protected override void Draw(Graphics g)
    {
        var font = Ui.Body; Ui.Card(g, W, H);
        using var t1 = new SolidBrush(Theme.Text); using var t2 = new SolidBrush(Theme.Text2);
        g.DrawString(Heading, Ui.Title, t1, 14, 10);
        float x0 = 14 + g.MeasureString(Heading, Ui.Title).Width;
        g.DrawString("ms, last minute", font, t2, new RectangleF(x0, 12, Math.Max(1, W - x0 - 8), 18), Ui.OneLine);
        _plot = new Rectangle(16, 40, Math.Max(10, W - 32), Math.Max(10, H - 68));
        if (_values.Length == 0 || _bins.Length == 0) { g.DrawString("Needs PresentMon frame data (Setup tab)", font, t2, new RectangleF(14, 40, W - 28, H - 60), Ui.Centered); return; }
        int maxC = Math.Max(1, _bins.Max());
        float bw = _plot.Width / (float)_bins.Length;
        using var gridPen = new Pen(Theme.Border);
        g.DrawLine(gridPen, _plot.Left, _plot.Bottom, _plot.Right, _plot.Bottom);
        // reference lines: 240 Hz (4.2 ms), 120 Hz (8.3 ms), 60 Hz (16.7 ms)
        foreach (var (ms, lbl) in new[] { (1000 / 240.0, "240"), (1000 / 120.0, "120"), (1000 / 60.0, "60 fps") })
        {
            if (ms > _max) continue;
            float x = (float)(_plot.Left + ms / _max * _plot.Width);
            using var p = new Pen(Theme.Text2, 1f) { DashStyle = DashStyle.Dot };
            g.DrawLine(p, x, _plot.Top, x, _plot.Bottom);
            if (ms > _max * 0.06) g.DrawString(lbl, Ui.Small, t2, x + 2, _plot.Top);
        }
        using var bar = new SolidBrush(Theme.Blue); using var lit = new SolidBrush(Color.FromArgb(0x84, 0xb9, 0xf3));
        for (int i = 0; i < _bins.Length; i++)
        {
            float h = _bins[i] / (float)maxC * _plot.Height;
            if (h < 1 && _bins[i] > 0) h = 1;
            if (h <= 0) continue;
            g.FillRectangle(i == _hover ? lit : bar, _plot.Left + i * bw + 1, _plot.Bottom - h, Math.Max(1, bw - 2), h); // 2px gap between bars
        }
        double tick = new[] { 2.0, 5, 10, 20, 50, 100, 200, 500 }.FirstOrDefault(x => _max / x <= 6, _max);
        for (double at = 0; at <= _max + 0.001; at += tick)
        {
            var s = at.ToString("0"); float w = g.MeasureString(s, font).Width;
            g.DrawString(s, font, t2, Math.Clamp((float)(_plot.Left + at / _max * _plot.Width - w / 2), 4, W - w - 4), _plot.Bottom + 4);
        }
        if (_hover >= 0 && _hover < _bins.Length)
        {
            string s = $"{_hover * _binW:0.0} to {(_hover + 1) * _binW:0.0} ms: {_bins[_hover]} frames ({100.0 * _bins[_hover] / _values.Length:0.0}%)";
            var sz = g.MeasureString(s, font);
            float x = Math.Clamp(_plot.Left + _hover * bw, 8, Math.Max(8, W - sz.Width - 18));
            LineChart.Tooltip(g, new RectangleF(x, _plot.Top + 18, sz.Width + 10, sz.Height + 6));
            g.DrawString(s, font, t1, x + 5, _plot.Top + 21);
        }
    }
}

/// <summary>Big-number tile.</summary>
public class StatTile : DrawnControl
{
    static readonly ToolTip Tip = new() { AutoPopDelay = 20000 };   // the small text can be cut off; hovering shows all of it
    public string Label = "", Value = "-", Sub = "";
    public Color? Accent;
    public StatTile() => AccessibleRole = AccessibleRole.StaticText;

    public void Set(string value, string sub, Color? accent = null)
    {
        if (value == Value && sub == Sub && accent == Accent) return;
        if (sub != Sub) Tip.SetToolTip(this, sub);
        Value = value; Sub = sub; Accent = accent; AccessibleName = $"{Label}: {value}. {sub}"; Invalidate();
    }
    protected override void Draw(Graphics g)
    {
        Ui.Card(g, W, H);
        using var t1 = new SolidBrush(Theme.Text); using var t2 = new SolidBrush(Theme.Text2);
        g.DrawString(Label, Ui.Body, t2, new RectangleF(12, 11, W - 20, 18), Ui.OneLine);
        float x = 12;
        if (Accent is Color c) { using var b = new SolidBrush(c); g.FillEllipse(b, 15, 44, 11, 11); x = 29; }
        g.DrawString(Value, Ui.Big, t1, new RectangleF(x, 30, W - x - 4, 38), Ui.OneLine);
        g.DrawString(Sub, Ui.Small, t2, new RectangleF(12, H - 28, W - 20, 18), Ui.OneLine);
    }
}
