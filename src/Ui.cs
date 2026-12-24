using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace FlickerGuard;

public static class Ui
{
    public static readonly Color Accent = Color.FromArgb(0x8b, 0x7c, 0xf6);       // violet accent (UI chrome only, not data)
    public static readonly Color AccentHover = Color.FromArgb(0xa3, 0x97, 0xf8);
    public static readonly Color AccentDeep = Color.FromArgb(0x4b, 0x3f, 0xb0);
    public static readonly Color Border = Color.FromArgb(0x2e, 0x2e, 0x2e);

    public static string IconFont => FontExists("Segoe Fluent Icons") ? "Segoe Fluent Icons" : "Segoe MDL2 Assets";
    static bool FontExists(string name) { using var f = new Font(name, 10); return f.Name == name; }

    public static GraphicsPath Round(RectangleF r, float radius)
    {
        var p = new GraphicsPath(); float d = radius * 2;
        if (radius <= 0) { p.AddRectangle(r); return p; }
        p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure(); return p;
    }

    /// <summary>Paints a rounded card (surface + 1px border) on the page background.</summary>
    public static void Card(Graphics g, Rectangle bounds, Color? fill = null, int radius = 12)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Theme.Bg);
        var r = new RectangleF(0.5f, 0.5f, bounds.Width - 1.5f, bounds.Height - 1.5f);
        using var path = Round(r, radius);
        using var b = new SolidBrush(fill ?? Theme.Surface);
        using var pen = new Pen(Border);
        g.FillPath(b, path); g.DrawPath(pen, path);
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
            int border = Accent.R | (Accent.G << 8) | (Accent.B << 16);
            DwmSetWindowAttribute(f.Handle, 34, ref border, 4);                          // border color (Win11)
        }
        catch { }
    }
}

/// <summary>Rounded flat button. Primary = accent fill.</summary>
public class FButton : Button
{
    public bool Primary, Danger;
    bool _hover, _down;
    public FButton(string text, bool primary = false)
    {
        Text = text; Primary = primary; FlatStyle = FlatStyle.Flat; FlatAppearance.BorderSize = 0;
        Height = 34; Cursor = Cursors.Hand; Font = new Font("Segoe UI Semibold", 9.5f); ForeColor = Theme.Text; BackColor = Theme.Bg;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        Margin = new Padding(0, 2, 8, 2);
        using var g = CreateGraphics();
        Width = (int)g.MeasureString(text, Font).Width + 30;
    }
    protected override void OnTextChanged(EventArgs e)
    {
        base.OnTextChanged(e);
        if (IsHandleCreated) { using var g = CreateGraphics(); Width = Math.Max(Width, (int)g.MeasureString(Text, Font).Width + 30); }
        Invalidate();
    }
    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; _down = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { _down = true; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.Clear(Parent?.BackColor ?? Theme.Bg);
        Color fill = Danger ? Theme.Critical : Primary ? (_hover ? Ui.AccentHover : Ui.Accent) : (_hover ? Color.FromArgb(0x30, 0x30, 0x30) : Theme.Surface2);
        if (_down) fill = ControlPaint.Dark(fill, 0.1f);
        if (!Enabled) fill = Theme.Surface;
        using var path = Ui.Round(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 8);
        using var b = new SolidBrush(fill); g.FillPath(b, path);
        if (!Primary && !Danger) { using var p = new Pen(Ui.Border); g.DrawPath(p, path); }
        TextRenderer.DrawText(g, Text, Font, ClientRectangle, Primary || Danger ? Color.White : (Enabled ? Theme.Text : Theme.Text2),
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        if (Focused && ShowFocusCues) { using var fp = new Pen(Ui.AccentHover, 1.5f); g.DrawPath(fp, path); }
    }
}

/// <summary>Top tab bar with icons and an accent underline on the active tab.</summary>
public class TabStrip : Control
{
    public record Tab(string Name, string Glyph);
    public readonly List<Tab> Tabs = new();
    public int Selected;
    int _hover = -1;
    readonly List<Rectangle> _rects = new();
    public event Action<string> TabChanged;

    public TabStrip()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Height = 52; BackColor = Theme.Bg; Font = new Font("Segoe UI Semibold", 10.5f); Cursor = Cursors.Hand;
    }
    /// <summary>Where the last tab ends, to check that all tabs fit in the window.</summary>
    public int ContentRight => _rects.Count == 0 ? 0 : _rects[^1].Right;
    public void Select(string name) { var i = Tabs.FindIndex(t => t.Name == name); if (i >= 0) { Selected = i; Invalidate(); TabChanged?.Invoke(name); } }
    protected override void OnMouseMove(MouseEventArgs e) { var i = _rects.FindIndex(r => r.Contains(e.Location)); if (i != _hover) { _hover = i; Invalidate(); } }
    protected override void OnMouseLeave(EventArgs e) { _hover = -1; Invalidate(); }
    protected override void OnMouseClick(MouseEventArgs e) { var i = _rects.FindIndex(r => r.Contains(e.Location)); if (i >= 0) Select(Tabs[i].Name); }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.Clear(BackColor);
        using var line = new Pen(Ui.Border); g.DrawLine(line, 0, Height - 1, Width, Height - 1);
        using var icon = new Font(Ui.IconFont, 12f);
        _rects.Clear();
        int x = 16;
        for (int i = 0; i < Tabs.Count; i++)
        {
            var t = Tabs[i];
            int w = TextRenderer.MeasureText(t.Name, Font).Width + 52;
            var r = new Rectangle(x, 6, w, Height - 12);
            _rects.Add(r);
            bool sel = i == Selected;
            if (i == _hover && !sel) { using var hp = Ui.Round(r, 8); using var hb = new SolidBrush(Theme.Surface); g.FillPath(hb, hp); }
            var fg = sel ? Theme.Text : Theme.Text2;
            TextRenderer.DrawText(g, t.Glyph, icon, new Rectangle(r.X + 12, r.Y, 22, r.Height), sel ? Ui.AccentHover : Theme.Text2, TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter);
            TextRenderer.DrawText(g, t.Name, Font, new Rectangle(r.X + 38, r.Y, w - 38, r.Height), fg, TextFormatFlags.VerticalCenter | TextFormatFlags.Left);
            if (sel)
            {
                using var ub = new LinearGradientBrush(new Rectangle(r.X + 10, Height - 4, w - 20, 3), Ui.AccentHover, Ui.Accent, 0f);
                using var up = Ui.Round(new RectangleF(r.X + 10, Height - 4, w - 20, 3), 1.5f); g.FillPath(ub, up);
            }
            x += w + 4;
        }
    }
}

/// <summary>Small rounded status pill: colored dot + text.</summary>
public class Pill : Control
{
    public Color Dot = Theme.Text2;
    public Pill() { SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true); Height = 28; Font = new Font("Segoe UI", 9f); BackColor = Theme.Bg; Margin = new Padding(0, 0, 8, 0); }
    public void Set(string text, Color dot)
    {
        if (Text == text && Dot == dot) return;
        Text = text; Dot = dot; Width = TextRenderer.MeasureText(text, Font).Width + 34; Invalidate();
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.Clear(Parent?.BackColor ?? Theme.Bg);
        using var path = Ui.Round(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), Height / 2f - 1);
        using var b = new SolidBrush(Theme.Surface); using var p = new Pen(Ui.Border);
        g.FillPath(b, path); g.DrawPath(p, path);
        using var d = new SolidBrush(Dot); g.FillEllipse(d, 11, Height / 2 - 4, 8, 8);
        TextRenderer.DrawText(g, Text, Font, new Rectangle(24, 0, Width - 26, Height), Theme.Text, TextFormatFlags.VerticalCenter | TextFormatFlags.Left);
    }
}

/// <summary>A panel that paints itself as a rounded card. Children sit inside the padding.</summary>
public class CardPanel : Panel
{
    public CardPanel() { SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true); BackColor = Theme.Surface; Padding = new Padding(16); }
    protected override void OnPaint(PaintEventArgs e) => Ui.Card(e.Graphics, ClientRectangle);
}

/// <summary>Auto-sizing rounded card that stacks its children top to bottom (for recommendation cards etc.).</summary>
public class CardFlow : FlowLayoutPanel
{
    public Color? Stripe;
    public CardFlow()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Surface; FlowDirection = FlowDirection.TopDown; WrapContents = false; AutoSize = true; Padding = new Padding(20, 14, 16, 14);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        Ui.Card(e.Graphics, ClientRectangle);
        if (Stripe is Color c) { using var b = new SolidBrush(c); using var p = Ui.Round(new RectangleF(6, 14, 4, Height - 28), 2); e.Graphics.FillPath(b, p); }
    }
}

/// <summary>App logo: a glowing ring (OLED pixel) with a pulse line.</summary>
public class Logo : Control
{
    public Logo() { SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true); BackColor = Theme.Bg; }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.Clear(Parent?.BackColor ?? Theme.Bg);
        var r = new Rectangle(2, 2, Width - 5, Height - 5);
        using var path = Ui.Round(r, 10);
        using var b = new LinearGradientBrush(r, Ui.AccentHover, Ui.AccentDeep, 45f);
        g.FillPath(b, path);
        using var p = new Pen(Color.White, 2.2f) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round };
        float cy = Height / 2f, w = Width;
        g.DrawLines(p, new[] { new PointF(w * 0.18f, cy), new PointF(w * 0.36f, cy), new PointF(w * 0.46f, cy - 9), new PointF(w * 0.56f, cy + 9), new PointF(w * 0.66f, cy), new PointF(w * 0.82f, cy) });
    }
}
