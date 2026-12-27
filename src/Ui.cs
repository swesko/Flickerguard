using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace FlickerGuard;

/// <summary>
/// Colors. The background is real black on purpose: OLED pixels are off there, so FlickerGuard's own window
/// can't flicker the way a big dark-gray area does. Cards are outlined instead of filled.
/// </summary>
public static class Theme
{
    public static readonly Color Bg = Color.FromArgb(0x00, 0x00, 0x00);
    public static readonly Color Surface = Color.FromArgb(0x00, 0x00, 0x00);
    public static readonly Color Surface2 = Color.FromArgb(0x20, 0x20, 0x27);  // things you can click or type in
    public static readonly Color Hover = Color.FromArgb(0x30, 0x30, 0x3a);
    public static readonly Color Border = Color.FromArgb(0x35, 0x35, 0x3f);
    public static readonly Color Grid = Color.FromArgb(0x27, 0x27, 0x2e);
    public static readonly Color Text = Color.FromArgb(0xef, 0xef, 0xf2);
    public static readonly Color Text2 = Color.FromArgb(0xa2, 0xa2, 0xad);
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

public static class Ui
{
    public static readonly Color Accent = Color.FromArgb(0x7a, 0x69, 0xf0);       // violet accent (controls only, never data)
    public static readonly Color AccentHover = Color.FromArgb(0xa3, 0x97, 0xf8);
    public static readonly Color AccentDeep = Color.FromArgb(0x4b, 0x3f, 0xb0);

    // Fonts for everything that is drawn by hand. Made once: creating them on every repaint was a large part of the drawing work.
    // Sizes are in pixels at 100% Windows scaling; DrawnControl enlarges the whole drawing on a scaled screen.
    public static readonly Font Small = Px("Segoe UI", 11.5f), Body = Px("Segoe UI", 12f), Bold = Px("Segoe UI Semibold", 12.7f),
        Title = Px("Segoe UI Semibold", 14f), Big = Px("Segoe UI Semibold", 28f), Icon = Px(IconFont, 16f);
    static Font Px(string family, float size) => new(family, size, GraphicsUnit.Pixel);

    static string IconFont => FontExists("Segoe Fluent Icons") ? "Segoe Fluent Icons" : "Segoe MDL2 Assets";
    static bool FontExists(string name) { using var f = new Font(name, 10); return f.Name == name; }

    /// <summary>One line, cut off with "..." when it doesn't fit.</summary>
    public static readonly StringFormat OneLine = new() { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
    public static readonly StringFormat OneLineMiddle = new(OneLine) { LineAlignment = StringAlignment.Center };
    public static readonly StringFormat Centered = new(OneLine) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };

    public static GraphicsPath Round(RectangleF r, float radius)
    {
        var p = new GraphicsPath(); float d = radius * 2;
        if (radius <= 0) { p.AddRectangle(r); return p; }
        p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure(); return p;
    }

    /// <summary>Outlined rounded card on the page background.</summary>
    public static void Card(Graphics g, float width, float height)
    {
        g.Clear(Theme.Bg);
        using var path = Round(new RectangleF(0.5f, 0.5f, width - 1.5f, height - 1.5f), 10);
        using var pen = new Pen(Theme.Border);
        g.DrawPath(pen, path);
    }

    /// <summary>The same look for every table.</summary>
    public static DataGridView StyleGrid(DataGridView v)
    {
        v.BackgroundColor = Theme.Surface; v.GridColor = Theme.Grid; v.BorderStyle = BorderStyle.None; v.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
        v.RowHeadersVisible = false; v.EnableHeadersVisualStyles = false; v.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        v.AllowUserToResizeRows = false; v.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
        v.RowTemplate.Height = 30;
        var cell = v.DefaultCellStyle; cell.BackColor = Theme.Surface; cell.ForeColor = Theme.Text; cell.SelectionBackColor = AccentDeep; cell.SelectionForeColor = Color.White; cell.Padding = new Padding(4, 0, 4, 0);
        var head = v.ColumnHeadersDefaultCellStyle; head.BackColor = head.SelectionBackColor = Theme.Surface; head.ForeColor = head.SelectionForeColor = Theme.Text2; head.Padding = new Padding(4, 6, 4, 6);
        v.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize;
        return v;
    }

    // ---- dark Windows title bar ----
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
    public static void DarkTitleBar(Form f)
    {
        try
        {
            int on = 1; DwmSetWindowAttribute(f.Handle, 20, ref on, 4);                  // immersive dark mode
            int color = Theme.Bg.R | (Theme.Bg.G << 8) | (Theme.Bg.B << 16);
            DwmSetWindowAttribute(f.Handle, 35, ref color, 4);                           // caption color (Win11)
            int border = AccentDeep.R | (AccentDeep.G << 8) | (AccentDeep.B << 16);
            DwmSetWindowAttribute(f.Handle, 34, ref border, 4);                          // border color (Win11)
        }
        catch { }
    }
}

/// <summary>
/// Base for everything FlickerGuard draws itself. Draw() works in "100% scaling" pixels (W x H); the result is enlarged to the
/// screen's Windows scaling, so text and charts keep their proportions at 125%, 150%, ...
/// </summary>
public abstract class DrawnControl : Control
{
    protected DrawnControl()
    {
        SetStyle(ControlStyles.ResizeRedraw | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
        BackColor = Theme.Bg;
    }

    protected float Zoom => DeviceDpi / 96f;
    protected int W => (int)(Width / Zoom);
    protected int H => (int)(Height / Zoom);
    protected Point At(MouseEventArgs e) => new((int)(e.X / Zoom), (int)(e.Y / Zoom));

    /// <summary>Width in screen pixels for a text plus some room around it.</summary>
    protected int WidthFor(string text, Font font, float extra)
    {
        using var bmp = new Bitmap(1, 1); using var g = Graphics.FromImage(bmp);
        return (int)Math.Ceiling((g.MeasureString(text, font).Width + extra) * Zoom);
    }

    protected abstract void Draw(Graphics g);

    protected sealed override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.ScaleTransform(Zoom, Zoom);
        Draw(g);
    }
}

/// <summary>Rounded flat button. Primary = accent fill.</summary>
public class FButton : Button
{
    public bool Primary, Danger;
    bool _hover, _down;
    float Zoom => DeviceDpi / 96f;
    public FButton(string text, bool primary = false)
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        Primary = primary; FlatStyle = FlatStyle.Flat; FlatAppearance.BorderSize = 0;
        Height = 32; Cursor = Cursors.Hand; ForeColor = Theme.Text; BackColor = Theme.Bg;
        Margin = new Padding(0, 2, 8, 2);
        Text = text; Width = Fit(1);   // at 100% scaling: the window enlarges it together with everything else
    }
    int Fit(float zoom)
    {
        using var bmp = new Bitmap(1, 1); using var g = Graphics.FromImage(bmp);
        return (int)Math.Ceiling((g.MeasureString(Text.Replace("&&", "&"), Ui.Bold).Width + 26) * zoom);
    }
    protected override void OnTextChanged(EventArgs e)
    {
        base.OnTextChanged(e);
        if (IsHandleCreated) Width = Math.Max(Width, Fit(Zoom));
        Invalidate();
    }
    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; _down = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { _down = true; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.Clear(Parent?.BackColor ?? Theme.Bg); g.ScaleTransform(Zoom, Zoom);
        float w = Width / Zoom, h = Height / Zoom;
        Color fill = !Enabled ? Theme.Bg : Danger ? (_hover ? Theme.Critical : Theme.Bg) : Primary ? (_down ? Ui.AccentDeep : _hover ? Ui.AccentHover : Ui.Accent) : _down ? Theme.Border : _hover ? Theme.Hover : Theme.Surface2;
        using var path = Ui.Round(new RectangleF(0.5f, 0.5f, w - 1.5f, h - 1.5f), 7);
        using var b = new SolidBrush(fill); g.FillPath(b, path);
        if (Danger || !Enabled) { using var p = new Pen(Danger && Enabled ? Theme.Critical : Theme.Border); g.DrawPath(p, path); }
        using var t = new SolidBrush(!Enabled ? Theme.Text2 : Danger && !_hover ? Theme.Critical : Primary || Danger ? Color.White : Theme.Text);
        g.DrawString(Text.Replace("&&", "&"), Ui.Bold, t, new RectangleF(0, 0, w, h), Ui.Centered);
        if (Focused && ShowFocusCues) { using var fp = new Pen(Color.White, 1.5f); g.DrawPath(fp, path); }
    }
}

/// <summary>A few choices next to each other, one of them picked (for example the time range).</summary>
public class Choice : DrawnControl
{
    readonly string[] _options;
    int _hover = -1;
    public int Selected { get; private set; }
    public event Action<int> Picked;

    public Choice(int selected, params string[] options)
    {
        _options = options; Selected = selected; SetStyle(ControlStyles.Selectable, true); TabStop = true; Cursor = Cursors.Hand;
        Size = new Size(74 * options.Length, 32); Margin = new Padding(0, 2, 8, 2);
        AccessibleRole = AccessibleRole.PageTabList; AccessibleName = string.Join(", ", options);
    }
    void Pick(int i) { if (i < 0 || i >= _options.Length || i == Selected) return; Selected = i; Invalidate(); Picked?.Invoke(i); }
    int Hit(MouseEventArgs e) => Math.Clamp(At(e).X * _options.Length / Math.Max(1, W), 0, _options.Length - 1);
    protected override void OnMouseMove(MouseEventArgs e) { int i = Hit(e); if (i != _hover) { _hover = i; Invalidate(); } }
    protected override void OnMouseLeave(EventArgs e) { _hover = -1; Invalidate(); }
    protected override void OnMouseDown(MouseEventArgs e) { Focus(); Pick(Hit(e)); }
    protected override bool IsInputKey(Keys k) => k is Keys.Left or Keys.Right || base.IsInputKey(k);
    protected override void OnKeyDown(KeyEventArgs e) { if (e.KeyCode == Keys.Left) Pick(Selected - 1); if (e.KeyCode == Keys.Right) Pick(Selected + 1); }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
    protected override void Draw(Graphics g)
    {
        g.Clear(Theme.Bg);
        using var all = Ui.Round(new RectangleF(0.5f, 0.5f, W - 1.5f, H - 1.5f), 7); using var line = new Pen(Focused && ShowFocusCues ? Color.White : Theme.Border); g.DrawPath(line, all);
        float w = W / (float)_options.Length;
        for (int i = 0; i < _options.Length; i++)
        {
            bool on = i == Selected;
            if (on || i == _hover) { using var p = Ui.Round(new RectangleF(i * w + 3, 3, w - 7, H - 7), 5); using var b = new SolidBrush(on ? Ui.AccentDeep : Theme.Surface2); g.FillPath(b, p); }
            using var t = new SolidBrush(on ? Color.White : Theme.Text2); g.DrawString(_options[i], Ui.Bold, t, new RectangleF(i * w, 0, w, H), Ui.Centered);
        }
    }
}

/// <summary>Top tab bar with icons and an accent underline on the active tab. Arrow keys work when it has the focus.</summary>
public class TabStrip : DrawnControl
{
    public record Tab(string Name, string Glyph);
    public readonly List<Tab> Tabs = new();
    public int Selected { get; private set; }
    int _hover = -1;
    readonly List<Rectangle> _rects = new();
    public event Action<string> TabChanged;

    public TabStrip()
    {
        SetStyle(ControlStyles.Selectable, true); TabStop = true;
        Height = 46; Cursor = Cursors.Hand; AccessibleRole = AccessibleRole.PageTabList; AccessibleName = "Tabs";
    }
    /// <summary>Where the last tab ends (screen pixels), to check that all tabs fit in the window.</summary>
    public int ContentRight => _rects.Count == 0 ? 0 : (int)(_rects[^1].Right * Zoom);
    public void Select(string name) => Go(Tabs.FindIndex(t => t.Name == name));
    public void Go(int i) { if (i < 0 || i >= Tabs.Count) return; Selected = i; Invalidate(); TabChanged?.Invoke(Tabs[i].Name); }
    public void Next(int by) => Go((Selected + by + Tabs.Count) % Tabs.Count);
    int Hit(MouseEventArgs e) => _rects.FindIndex(r => r.Contains(At(e)));
    protected override void OnMouseMove(MouseEventArgs e) { var i = Hit(e); if (i != _hover) { _hover = i; Invalidate(); } }
    protected override void OnMouseLeave(EventArgs e) { _hover = -1; Invalidate(); }
    protected override void OnMouseClick(MouseEventArgs e) => Go(Hit(e));
    protected override bool IsInputKey(Keys k) => k is Keys.Left or Keys.Right || base.IsInputKey(k);
    protected override void OnKeyDown(KeyEventArgs e) { if (e.KeyCode == Keys.Left) Next(-1); if (e.KeyCode == Keys.Right) Next(1); }
    protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
    protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
    protected override void Draw(Graphics g)
    {
        g.Clear(Theme.Bg);
        using var line = new Pen(Theme.Border); g.DrawLine(line, 0, H - 1, W, H - 1);
        _rects.Clear();
        int x = 14;
        for (int i = 0; i < Tabs.Count; i++)
        {
            var t = Tabs[i];
            int w = (int)g.MeasureString(t.Name, Ui.Title).Width + 46;
            var r = new Rectangle(x, 5, w, H - 11);
            _rects.Add(r);
            bool sel = i == Selected;
            if (i == _hover && !sel) { using var hp = Ui.Round(r, 7); using var hb = new SolidBrush(Theme.Surface2); g.FillPath(hb, hp); }
            if (sel && Focused && ShowFocusCues) { using var fp = Ui.Round(r, 7); g.DrawPath(Pens.White, fp); }
            using var ib = new SolidBrush(sel ? Ui.AccentHover : Theme.Text2); using var tb = new SolidBrush(sel || i == _hover ? Theme.Text : Theme.Text2);
            g.DrawString(t.Glyph, Ui.Icon, ib, new RectangleF(r.X + 8, r.Y + 1, 26, r.Height), Ui.Centered);
            g.DrawString(t.Name, Ui.Title, tb, new RectangleF(r.X + 34, r.Y, w - 32, r.Height), Ui.OneLineMiddle);
            if (sel) { using var ub = new SolidBrush(Ui.AccentHover); using var up = Ui.Round(new RectangleF(r.X + 8, H - 4, w - 16, 3), 1.5f); g.FillPath(ub, up); }
            x += w + 4;
        }
    }
}

/// <summary>Small rounded status label: colored dot + text.</summary>
public class Pill : DrawnControl
{
    Color _dot = Theme.Text2;
    public Pill() { Size = new Size(10, 26); Margin = new Padding(0, 0, 8, 0); }
    public void Set(string text, Color dot)
    {
        if (Text == text && _dot == dot) return;
        Text = text; _dot = dot; AccessibleName = text; Width = WidthFor(text, Ui.Body, 34); Invalidate();
    }
    protected override void Draw(Graphics g)
    {
        g.Clear(Theme.Bg);
        if (Text == "") return;
        using var path = Ui.Round(new RectangleF(0.5f, 0.5f, W - 1.5f, H - 1.5f), H / 2f - 1);
        using var p = new Pen(Theme.Border); g.DrawPath(p, path);
        using var d = new SolidBrush(_dot); g.FillEllipse(d, 11, H / 2 - 4, 8, 8);
        using var t = new SolidBrush(Theme.Text); g.DrawString(Text, Ui.Body, t, new RectangleF(23, 0, W - 24, H), Ui.OneLineMiddle);
    }
}

/// <summary>Auto-sizing rounded card that stacks its children top to bottom (page sections, suggestions).</summary>
public class CardFlow : FlowLayoutPanel
{
    public Color? Stripe;
    public CardFlow()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Surface; FlowDirection = FlowDirection.TopDown; WrapContents = false; AutoSize = true; Padding = new Padding(20, 14, 16, 12);
        Margin = new Padding(0, 0, 0, 12);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; float z = DeviceDpi / 96f, h = Height / z;
        g.SmoothingMode = SmoothingMode.AntiAlias; g.ScaleTransform(z, z);
        Ui.Card(g, Width / z, h);
        if (Stripe is Color c) { using var b = new SolidBrush(c); using var p = Ui.Round(new RectangleF(7, 16, 3, h - 32), 1.5f); g.FillPath(b, p); }
    }
}

/// <summary>App logo: a rounded square (OLED pixel) with a pulse line.</summary>
public class Logo : DrawnControl
{
    protected override void Draw(Graphics g)
    {
        g.Clear(Theme.Bg);
        var r = new Rectangle(1, 1, W - 3, H - 3);
        using var path = Ui.Round(r, 10);
        using var b = new LinearGradientBrush(r, Ui.AccentHover, Ui.AccentDeep, 45f);
        g.FillPath(b, path);
        using var p = new Pen(Color.White, 2.2f) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round };
        float cy = H / 2f, w = W;
        g.DrawLines(p, new[] { new PointF(w * 0.18f, cy), new PointF(w * 0.36f, cy), new PointF(w * 0.46f, cy - 9), new PointF(w * 0.56f, cy + 9), new PointF(w * 0.66f, cy), new PointF(w * 0.82f, cy) });
    }
}
