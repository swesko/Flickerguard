using System.Drawing.Drawing2D;

namespace FlickerGuard;

/// <summary>One bar per game: the highest peak it reached, in nits. Hover a bar for the details.</summary>
public class BrightnessBars : Control
{
    List<AppBrightness> _items = new();
    double _sdrWhite = 200, _panelPeak;
    readonly List<Rectangle> _hit = new();
    int _hover = -1;

    public BrightnessBars()
    {
        SetStyle(ControlStyles.ResizeRedraw | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
        BackColor = Theme.Surface; Font = new Font("Segoe UI", 9f);
    }

    public static Color ColorOf(bool hdr) => hdr ? Theme.Orange : Theme.Blue;

    public void SetData(IEnumerable<AppBrightness> items, double sdrWhite, double panelPeak)
    {
        _items = items.OrderByDescending(a => a.Nits(a.Peak, sdrWhite)).ToList(); _sdrWhite = sdrWhite; _panelPeak = panelPeak; Invalidate();
    }

    protected override void OnMouseMove(MouseEventArgs e) { int i = _hit.FindIndex(r => r.Contains(e.Location)); if (i != _hover) { _hover = i; Invalidate(); } }
    protected override void OnMouseLeave(EventArgs e) { _hover = -1; Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; Ui.Card(g, ClientRectangle);
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        using var titleFont = new Font("Segoe UI Semibold", 10.5f);
        using var t1 = new SolidBrush(Theme.Text); using var t2 = new SolidBrush(Theme.Text2);
        const string title = "Highest peak per game or app";
        g.DrawString(title, titleFont, t1, 14, 10);
        g.DrawString("nits", Font, t2, 16 + g.MeasureString(title, titleFont).Width, 12);
        // legend
        float lx = Width - 14;
        foreach (var (name, hdr) in new[] { ("SDR (estimate)", false), ("HDR", true) })
        {
            lx -= g.MeasureString(name, Font).Width; g.DrawString(name, Font, t2, lx, 12);
            lx -= 14; using var b = new SolidBrush(ColorOf(hdr)); g.FillRectangle(b, lx, 16, 10, 10); lx -= 12;
        }
        _hit.Clear();
        if (_items.Count == 0) { g.DrawString("Nothing read yet. Press Start reading, then play for a minute.", Font, t2, 16, 48); return; }

        const int rowH = 28, top = 56, bottomPad = 34;
        int fit = Math.Max(1, (Height - top - bottomPad) / rowH);
        var shown = _items.Take(fit).ToList();
        float labelW = Math.Min(Width * 0.35f, shown.Max(a => g.MeasureString(a.App, Font).Width) + 8);
        float left = 14 + labelW, right = Width - 74, bottom = top + shown.Count * rowH;
        double max = Math.Max(shown.Max(a => a.Nits(a.Peak, _sdrWhite)), _panelPeak) * 1.02;
        if (max <= 0) max = 1;
        float X(double v) => (float)(left + v / max * (right - left));

        double step = NiceStep(max / 4);
        using var grid = new Pen(Theme.Grid);
        for (double v = 0; v <= max; v += step)
        {
            g.DrawLine(grid, X(v), top - 4, X(v), bottom);
            var s = v.ToString("0"); g.DrawString(s, Font, t2, X(v) - g.MeasureString(s, Font).Width / 2, bottom + 4);
        }
        using var ellipsis = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap, LineAlignment = StringAlignment.Center };
        for (int i = 0; i < shown.Count; i++)
        {
            var a = shown[i]; float y = top + i * rowH; double v = a.Nits(a.Peak, _sdrWhite);
            _hit.Add(new Rectangle(8, (int)y, Width - 16, rowH));
            g.DrawString(a.App, Font, t1, new RectangleF(14, y, labelW, rowH), ellipsis);
            float w = Math.Max(2, X(v) - left);
            var c = ColorOf(a.Hdr);
            using var b = new SolidBrush(i == _hover ? ControlPaint.Light(c, 0.4f) : c);
            var bar = new RectangleF(left, y + 7, w, 14);
            // square at the baseline, rounded at the data end
            if (w > 8) { using var p = Ui.Round(bar, 4); g.FillPath(b, p); g.FillRectangle(b, left, bar.Y, 5, bar.Height); } else g.FillRectangle(b, bar);
        }
        if (_panelPeak > 0)
        {
            using var p = new Pen(Theme.Text2, 1f) { DashStyle = DashStyle.Dash };
            float x = X(_panelPeak); g.DrawLine(p, x, top - 6, x, bottom);
            string s = $"screen's reported peak: {_panelPeak:0}"; float sw = g.MeasureString(s, Font).Width;
            g.DrawString(s, Font, t2, Math.Clamp(x - sw / 2, 14, Width - sw - 10), top - 22);
        }
        for (int i = 0; i < shown.Count; i++)   // values last, on top of the reference line
        {
            double v = shown[i].Nits(shown[i].Peak, _sdrWhite); var s = v.ToString("0"); var sz = g.MeasureString(s, Font);
            float x = X(v) + 4, y = top + i * rowH + (rowH - sz.Height) / 2;
            using var back = new SolidBrush(Theme.Surface); g.FillRectangle(back, x, y, sz.Width, sz.Height);
            g.DrawString(s, Font, t1, x, y);
        }
        if (_items.Count > fit) { var s = $"+{_items.Count - fit} more in the table"; g.DrawString(s, Font, t2, 14, Height - 22); }

        if (_hover >= 0 && _hover < shown.Count)
        {
            var a = shown[_hover];
            var lines = new[]
            {
                $"{a.App}  ({(a.Hdr ? "HDR" : "SDR, estimate")})", $"Highest peak: {a.Nits(a.Peak, _sdrWhite):0} nits", $"Usual peak: {a.Nits(a.UsualPeak, _sdrWhite):0} nits",
                $"Whole picture, usual: {a.Nits(a.Average, _sdrWhite):0} nits", $"{a.Samples} readings"
            };
            float w = lines.Max(l => g.MeasureString(l, Font).Width) + 16, h = lines.Length * 17 + 8;
            var box = new RectangleF(Math.Max(8, Width - w - 14), Math.Clamp(top + _hover * rowH + rowH, 8, Math.Max(8, Height - h - 6)), w, h);
            using var bg = new SolidBrush(Theme.Surface2); using var path = Ui.Round(box, 6);
            g.FillPath(bg, path); g.DrawPath(grid, path);
            for (int i = 0; i < lines.Length; i++) g.DrawString(lines[i], Font, i == 0 ? t2 : t1, box.X + 8, box.Y + 4 + i * 17);
        }
    }

    static double NiceStep(double v)
    {
        double mag = Math.Pow(10, Math.Floor(Math.Log10(Math.Max(v, 1))));
        foreach (var s in new[] { 1.0, 2, 5, 10 }) if (s * mag >= v) return s * mag;
        return 10 * mag;
    }
}
