using System.Drawing.Drawing2D;

namespace MeshPilot;

/// <summary>Base for owner-drawn, theme-aware, DPI-aware controls.</summary>
public abstract class Widget : Control
{
    protected Theme T => Theme.Current;
    protected bool Hot, Pressed;
    protected Point Mouse;

    protected Widget()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint |
                 ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        Margin = Padding.Empty;
        Cursor = Cursors.Default;
    }

    protected int Dp(float v) => (int)Math.Round(v * DeviceDpi / 96f);
    protected Font F(float pt, FontStyle st = FontStyle.Regular, string? family = null) => Fonts.Get(family ?? Theme.TextFont, pt, st);

    protected override void OnMouseEnter(EventArgs e) { Hot = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { Hot = false; Pressed = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseMove(MouseEventArgs e) { Mouse = e.Location; Invalidate(); base.OnMouseMove(e); }
    protected override void OnMouseDown(MouseEventArgs e) { Pressed = true; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { Pressed = false; Invalidate(); base.OnMouseUp(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(T.Bg);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        Draw(g);
    }

    protected abstract void Draw(Graphics g);

    protected void FillRound(Graphics g, Rectangle r, int radius, Color c, Color? border = null)
    {
        using var p = TrayIcons.RoundRect(new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1), radius);
        using (var b = new SolidBrush(c)) g.FillPath(b, p);
        if (border is Color bc) using (var pen = new Pen(bc)) g.DrawPath(pen, p);
    }

    protected void DrawStr(Graphics g, string s, Font f, Color c, Rectangle r, TextFormatFlags flags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter)
        => TextRenderer.DrawText(g, s, f, r, c, flags | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
}

public static class Fonts
{
    static readonly Dictionary<(string, float, FontStyle), Font> Cache = new();
    public static Font Get(string fam, float pt, FontStyle st)
    {
        if (!Cache.TryGetValue((fam, pt, st), out var f)) Cache[(fam, pt, st)] = f = new Font(fam, pt, st);
        return f;
    }
}

/// <summary>Header: app glyph, title, live status line and a refresh button.</summary>
public sealed class Header : Widget
{
    public string Status = "", Detail = "";
    public IconState State;
    public int Level;
    public event Action? RefreshClicked;
    Rectangle Btn => new(Width - Dp(36), Dp(10), Dp(32), Dp(32));

    protected override void Draw(Graphics g)
    {
        var tile = new Rectangle(0, Dp(8), Dp(36), Dp(36));
        FillRound(g, tile, Dp(8), T.Card, T.Border);
        TrayIcons.DrawGlyph(g, RectangleF.Inflate(tile, -Dp(7), -Dp(7)), TrayIcons.ColorOf(State), Level, 2.4f);
        int x = Dp(48);
        DrawStr(g, Status, F(11.5f, FontStyle.Bold, Theme.DisplayFont), T.Text, new Rectangle(x, Dp(6), Width - x - Dp(44), Dp(22)));
        DrawStr(g, Detail, F(8.75f), T.SubText, new Rectangle(x, Dp(28), Width - x - Dp(44), Dp(18)));
        var b = Btn;
        if (Hot && b.Contains(Mouse)) FillRound(g, b, Dp(6), T.CardHover);
        DrawStr(g, Glyph.Refresh, F(11, family: Theme.GlyphFont), T.SubText, b, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }

    protected override void OnMouseClick(MouseEventArgs e) { if (Btn.Contains(e.Location)) RefreshClicked?.Invoke(); base.OnMouseClick(e); }
}

/// <summary>Small upper-case section caption.</summary>
public sealed class Caption : Widget
{
    public Caption(string text) { base.Text = text; }
    protected override void Draw(Graphics g) =>
        DrawStr(g, base.Text, F(8.25f, FontStyle.Bold), T.SubText, new Rectangle(Dp(2), 0, Width, Height), TextFormatFlags.Left | TextFormatFlags.Bottom);
}

/// <summary>One mesh node as a card: status dot, name, details, Connect + Pin + Rename actions.</summary>
public sealed class NodeCard : Widget
{
    public string Title = "", Sub = "";
    public bool Current, Pinned, Busy;
    public int Level;
    public event Action? ConnectClicked, PinClicked, RenameClicked;

    Rectangle PinBtn => new(Width - Dp(40), (Height - Dp(30)) / 2, Dp(30), Dp(30));
    Rectangle EditBtn => new(Width - Dp(72), (Height - Dp(30)) / 2, Dp(30), Dp(30));
    Rectangle ConnectBtn => new(Width - Dp(72) - Dp(84), (Height - Dp(28)) / 2, Dp(78), Dp(28));

    protected override void Draw(Graphics g)
    {
        var card = new Rectangle(0, 0, Width, Height);
        FillRound(g, card, Dp(6), Hot ? T.CardHover : T.Card, Current ? Theme.Mix(T.Border, T.Accent, 0.55) : T.Border);

        // node glyph: coloured when current
        var gl = new Rectangle(Dp(12), (Height - Dp(22)) / 2, Dp(22), Dp(22));
        TrayIcons.DrawGlyph(g, gl, Current ? TrayIcons.ColorOf(IconState.Pinned) : T.SubText, Level, 2.4f);

        int x = Dp(46), right = Hot && !Current && !Busy ? ConnectBtn.Left - Dp(6) : EditBtn.Left - Dp(4);
        var title = Title + (Current ? "  ·  connected" : "");
        DrawStr(g, title, F(9.75f, FontStyle.Bold), T.Text, new Rectangle(x, Dp(8), right - x, Dp(20)));
        DrawStr(g, Sub, F(8.75f), T.SubText, new Rectangle(x, Dp(28), right - x, Dp(18)));

        if (Hot && !Current && !Busy)
        {
            var cb = ConnectBtn;
            bool h = cb.Contains(Mouse);
            FillRound(g, cb, Dp(4), h ? T.AccentHover : T.Accent);
            DrawStr(g, "Connect", F(8.75f, FontStyle.Bold), T.OnAccent, cb, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
        IconBtn(g, EditBtn, Glyph.Edit, false, Hot);
        IconBtn(g, PinBtn, Pinned ? Glyph.PinFilled : Glyph.Pin, Pinned, true);
    }

    void IconBtn(Graphics g, Rectangle b, string glyph, bool on, bool visible)
    {
        if (!visible) return;
        if (Hot && b.Contains(Mouse)) FillRound(g, b, Dp(4), T.Dark ? Color.FromArgb(62, 62, 62) : Color.FromArgb(234, 234, 234));
        DrawStr(g, glyph, F(on ? 11 : 10, family: Theme.GlyphFont), on ? T.Accent : T.SubText, b, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Right || EditBtn.Contains(e.Location)) RenameClicked?.Invoke();
        else if (PinBtn.Contains(e.Location)) { if (!Busy) PinClicked?.Invoke(); }
        else if (!Current && !Busy && ConnectBtn.Contains(e.Location)) ConnectClicked?.Invoke();
        base.OnMouseClick(e);
    }
}

/// <summary>Rounded button; Primary = accent filled.</summary>
public sealed class Button2 : Widget
{
    public bool Primary;
    public string? Icon;
    public Button2(string text, bool primary, string? icon = null) { base.Text = text; Primary = primary; Icon = icon; }

    protected override void Draw(Graphics g)
    {
        var r = new Rectangle(0, 0, Width, Height);
        if (Primary) FillRound(g, r, Dp(5), Pressed ? T.Accent : Hot ? T.AccentHover : T.Accent);
        else FillRound(g, r, Dp(5), Hot ? T.CardHover : T.Card, T.Border);
        var fg = Primary ? T.OnAccent : T.Text;
        var f = F(9.5f, FontStyle.Bold);
        var textW = TextRenderer.MeasureText(g, base.Text, f, Size.Empty, TextFormatFlags.NoPadding).Width;
        int gw = Icon != null ? Dp(24) : 0, x = (Width - textW - gw) / 2;
        if (Icon != null) DrawStr(g, Icon, F(10.5f, family: Theme.GlyphFont), fg, new Rectangle(x, 0, Dp(20), Height), TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
        DrawStr(g, base.Text, f, fg, new Rectangle(x + gw, 0, textW + Dp(4), Height), TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }
}

/// <summary>Label + Windows 11 toggle switch.</summary>
public sealed class ToggleRow : Widget
{
    public bool On;
    public string Hint;
    public event Action<bool>? Changed;
    public ToggleRow(string label, string hint, bool on) { base.Text = label; Hint = hint; On = on; }

    protected override void Draw(Graphics g)
    {
        if (Hot) FillRound(g, new Rectangle(0, 0, Width, Height), Dp(6), T.CardHover);
        DrawStr(g, base.Text, F(9.5f), T.Text, new Rectangle(Dp(10), Dp(4), Width - Dp(70), Dp(20)));
        if (Hint.Length > 0) DrawStr(g, Hint, F(8.25f), T.SubText, new Rectangle(Dp(10), Dp(22), Width - Dp(70), Dp(16)));

        var sw = new Rectangle(Width - Dp(50), (Height - Dp(20)) / 2, Dp(40), Dp(20));
        int knob = Pressed ? Dp(14) : Hot ? Dp(14) : Dp(12);
        if (On)
        {
            FillRound(g, sw, sw.Height / 2, Hot ? T.AccentHover : T.Accent);
            using var b = new SolidBrush(T.OnAccent);
            g.FillEllipse(b, sw.Right - Dp(10) - knob / 2, sw.Top + (sw.Height - knob) / 2, knob, knob);
        }
        else
        {
            FillRound(g, sw, sw.Height / 2, T.Dark ? Color.FromArgb(39, 39, 39) : Color.FromArgb(246, 246, 246), T.Track);
            using var b = new SolidBrush(T.Track);
            g.FillEllipse(b, sw.Left + Dp(10) - knob / 2, sw.Top + (sw.Height - knob) / 2, knob, knob);
        }
    }

    protected override void OnMouseClick(MouseEventArgs e) { On = !On; Invalidate(); Changed?.Invoke(On); base.OnMouseClick(e); }
}

/// <summary>Footer: muted info text on the left, small text links on the right.</summary>
public sealed class Footer : Widget
{
    public string Info = "";
    public readonly List<(string glyph, string tip, Action act)> Links = new();
    readonly ToolTip _tip = new();
    int _lastHover = -1;

    Rectangle LinkRect(int i) => new(Width - Dp(32) * (Links.Count - i), (Height - Dp(30)) / 2, Dp(30), Dp(30));

    protected override void Draw(Graphics g)
    {
        DrawStr(g, Info, F(8.25f), T.SubText, new Rectangle(Dp(2), 0, Width - Dp(32) * Links.Count - Dp(4), Height));
        for (int i = 0; i < Links.Count; i++)
        {
            var r = LinkRect(i);
            if (Hot && r.Contains(Mouse)) FillRound(g, r, Dp(4), T.CardHover);
            DrawStr(g, Links[i].glyph, F(10.5f, family: Theme.GlyphFont), T.SubText, r, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int i = Enumerable.Range(0, Links.Count).FirstOrDefault(i => LinkRect(i).Contains(e.Location), -1);
        if (i != _lastHover) { _lastHover = i; if (i >= 0) _tip.Show(Links[i].tip, this, LinkRect(i).Left, -Dp(26), 1500); else _tip.Hide(this); }
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        for (int i = 0; i < Links.Count; i++) if (LinkRect(i).Contains(e.Location)) { _tip.Hide(this); Links[i].act(); break; }
        base.OnMouseClick(e);
    }
}
