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

    /// <summary>Draw spinners as a fixed, well-formed frame (used for README screenshots).</summary>
    public static bool FrozenSpinner;

    /// <summary>True while this widget shows an animated spinner (the flyout drives the redraws).</summary>
    public virtual bool Spinning => false;

    protected int Dp(float v) => (int)Math.Round(v * DeviceDpi / 96f);

    /// <summary>Windows 11-style progress ring: a rotating arc whose length breathes.</summary>
    protected void DrawSpinner(Graphics g, Rectangle r, Color c, float stroke = 2f)
    {
        long t = Environment.TickCount64;
        float angle = t % 1000 / 1000f * 360f;
        float sweep = 60 + 200 * (0.5f + 0.5f * MathF.Sin(t / 1600f * MathF.Tau));
        if (FrozenSpinner) { angle = 200; sweep = 250; }   // static frame for screenshots
        using var pen = new Pen(c, Dp(stroke)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        var rr = Rectangle.Inflate(r, -Dp(stroke), -Dp(stroke));
        g.DrawArc(pen, rr, angle, sweep);
    }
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

    /// <summary>Draws text; tab-separated parts are laid out with even gaps (no separator characters).</summary>
    protected void DrawStr(Graphics g, string s, Font f, Color c, Rectangle r, TextFormatFlags flags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter)
    {
        const TextFormatFlags common = TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;
        if (!s.Contains('\t')) { TextRenderer.DrawText(g, s, f, r, c, flags | common); return; }
        int x = r.Left, gap = Dp(14);
        foreach (var part in s.Split('\t'))
        {
            if (x >= r.Right) break;
            int w = TextRenderer.MeasureText(g, part, f, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width;
            TextRenderer.DrawText(g, part, f, new Rectangle(x, r.Top, Math.Min(w + Dp(2), r.Right - x), r.Height), c,
                                  TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | common);
            x += w + gap;
        }
    }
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

/// <summary>Header: app glyph, title, live status line and a refresh button (spinner while scanning).</summary>
public sealed class Header : Widget
{
    public string Status = "", Detail = "";
    public IconState State;
    public int Level;
    public bool Scanning;
    public override bool Spinning => Scanning;
    public event Action? RefreshClicked;
    Rectangle Btn => new(Width - Dp(32), Dp(10), Dp(32), Dp(32));

    protected override void Draw(Graphics g)
    {
        var tile = new Rectangle(0, Dp(8), Dp(36), Dp(36));
        FillRound(g, tile, Dp(8), T.Card, T.Border);
        TrayIcons.DrawGlyph(g, RectangleF.Inflate(tile, -Dp(7), -Dp(7)), TrayIcons.ColorOf(State), Level, 2.4f);
        int x = Dp(48);
        DrawStr(g, Status, F(11.5f, FontStyle.Bold, Theme.DisplayFont), T.Text, new Rectangle(x, Dp(6), Width - x - Dp(40), Dp(22)));
        DrawStr(g, Detail, F(8.75f), T.SubText, new Rectangle(x, Dp(28), Width - x - Dp(40), Dp(18)));
        var b = Btn;
        if (Scanning) { DrawSpinner(g, Rectangle.Inflate(b, -Dp(7), -Dp(7)), T.Accent); return; }
        if (Hot && b.Contains(Mouse)) FillRound(g, b, Dp(6), T.CardHover);
        DrawStr(g, Glyph.Refresh, F(11, family: Theme.GlyphFont), T.SubText, b, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }

    protected override void OnMouseClick(MouseEventArgs e) { if (!Scanning && Btn.Contains(e.Location)) RefreshClicked?.Invoke(); base.OnMouseClick(e); }
}

/// <summary>Small upper-case section caption.</summary>
public sealed class Caption : Widget
{
    public Caption(string text) { base.Text = text; }
    protected override void Draw(Graphics g) =>
        DrawStr(g, base.Text, F(8.25f, FontStyle.Bold), T.SubText, new Rectangle(Dp(2), 0, Width, Height), TextFormatFlags.Left | TextFormatFlags.Bottom);
}

/// <summary>One mesh node as a card: numbered dot, name (renamed inline), details, icon actions.</summary>
public sealed class NodeCard : Widget
{
    public string Title = "", Sub = "";
    public int Number;
    public bool Current, Pinned, Busy, Testing;
    public override bool Spinning => Testing;
    public bool Editing => _edit != null;
    public event Action? ConnectClicked, PinClicked;
    public event Action<string>? Renamed;

    TextBox? _edit;
    readonly ToolTip _tip = new();
    string? _tipShown;

    // right-to-left: pin, connect/connected, rename
    Rectangle PinBtn => new(Width - Dp(38), (Height - Dp(30)) / 2, Dp(30), Dp(30));
    Rectangle WifiBtn => new(Width - Dp(70), (Height - Dp(30)) / 2, Dp(30), Dp(30));
    Rectangle EditBtn => new(Width - Dp(102), (Height - Dp(30)) / 2, Dp(30), Dp(30));
    int TextLeft => Dp(50);
    Rectangle TitleRect => new(TextLeft, Dp(7), EditBtn.Left - Dp(6) - TextLeft, Dp(22));

    protected override void Draw(Graphics g)
    {
        var card = new Rectangle(0, 0, Width, Height);
        FillRound(g, card, Dp(6), Hot || Editing ? T.CardHover : T.Card, Current ? Theme.Mix(T.Border, T.Accent, 0.55) : T.Border);

        // numbered node dot (spinner while this node is being speed-tested)
        var dot = new Rectangle(Dp(12), (Height - Dp(26)) / 2, Dp(26), Dp(26));
        if (Testing) DrawSpinner(g, dot, T.Accent, 2.5f);
        else
        {
            var c = Current ? TrayIcons.ColorOf(IconState.Pinned) : T.Dark ? Color.FromArgb(92, 92, 92) : Color.FromArgb(138, 138, 138);
            using (var b = new SolidBrush(c)) g.FillEllipse(b, dot);
            DrawStr(g, Number.ToString(), F(9.5f, FontStyle.Bold), Color.White, dot, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }

        var tr = TitleRect;
        if (Editing)
        {   // Win11 text field: subtle fill + accent underline
            FillRound(g, new Rectangle(tr.Left - Dp(4), tr.Top - Dp(1), tr.Width + Dp(8), tr.Height), Dp(4), T.Dark ? Color.FromArgb(30, 30, 30) : Color.White, T.Border);
            using var pen = new Pen(T.Accent, Dp(2));
            g.DrawLine(pen, tr.Left - Dp(3), tr.Bottom - Dp(1), tr.Right + Dp(3), tr.Bottom - Dp(1));
        }
        else DrawStr(g, Title, F(9.75f, FontStyle.Bold), T.Text, tr);
        DrawStr(g, Testing ? "Testing speed…" : Sub, F(8.75f), T.SubText, new Rectangle(TextLeft, Dp(29), tr.Width, Dp(18)));

        // connect / connected
        if (Current) Icon(g, WifiBtn, Glyph.Wifi, TrayIcons.ColorOf(IconState.Pinned), hover: false);
        else if (Hot && !Busy) Icon(g, WifiBtn, Glyph.Wifi, WifiBtn.Contains(Mouse) ? T.Accent : T.SubText, hover: true);
        if (Hot && !Editing) Icon(g, EditBtn, Glyph.Edit, EditBtn.Contains(Mouse) ? T.Text : T.SubText, hover: true);
        if (Pinned)
        {   // filled head + outline so the needle line shows
            Icon(g, PinBtn, Glyph.PinFilled, T.Accent, hover: true);
            DrawStr(g, Glyph.Pin, F(10.5f, family: Theme.GlyphFont), T.Accent, PinBtn, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
        else Icon(g, PinBtn, Glyph.Pin, PinBtn.Contains(Mouse) && Hot ? T.Text : T.SubText, hover: true);
    }

    void Icon(Graphics g, Rectangle b, string glyph, Color c, bool hover)
    {
        if (hover && Hot && b.Contains(Mouse)) FillRound(g, b, Dp(4), T.Dark ? Color.FromArgb(62, 62, 62) : Color.FromArgb(234, 234, 234));
        DrawStr(g, glyph, F(10.5f, family: Theme.GlyphFont), c, b, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        string? tip = PinBtn.Contains(e.Location) ? (Pinned ? "Unpin" : "Pin this node")
                    : EditBtn.Contains(e.Location) && !Editing ? "Rename"
                    : WifiBtn.Contains(e.Location) ? (Current ? "Connected" : Busy ? null : "Connect") : null;
        if (tip == _tipShown) return;
        _tipShown = tip;
        if (tip != null) _tip.Show(tip, this, e.X, -Dp(26), 1500); else _tip.Hide(this);
    }

    protected override void OnMouseLeave(EventArgs e) { _tip.Hide(this); _tipShown = null; base.OnMouseLeave(e); }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (Editing) return;
        if (e.Button == MouseButtons.Right || EditBtn.Contains(e.Location)) BeginRename();
        else if (PinBtn.Contains(e.Location)) { if (!Busy) PinClicked?.Invoke(); }
        else if (!Current && !Busy && WifiBtn.Contains(e.Location)) ConnectClicked?.Invoke();
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e) { base.OnMouseDoubleClick(e); if (TitleRect.Contains(e.Location)) BeginRename(); }

    /// <summary>Turns the title into an inline text field. Enter saves, Esc cancels, clicking away saves.</summary>
    public void BeginRename()
    {
        if (Editing) return;
        _tip.Hide(this);
        var tr = TitleRect;
        var f = F(9.75f, FontStyle.Bold);
        _edit = new TextBox
        {
            BorderStyle = BorderStyle.None, Font = f, Text = Title,
            BackColor = T.Dark ? Color.FromArgb(30, 30, 30) : Color.White, ForeColor = T.Text,
        };
        _edit.Bounds = new Rectangle(tr.Left, tr.Top + (tr.Height - _edit.PreferredHeight) / 2, tr.Width, _edit.PreferredHeight);
        bool done = false;
        void Finish(bool save)
        {
            if (done) return;
            done = true;
            var text = _edit!.Text.Trim();
            var box = _edit; _edit = null;
            Controls.Remove(box); box.Dispose();
            Invalidate();
            if (save && text != Title) Renamed?.Invoke(text);
        }
        _edit.KeyDown += (_, e) =>
        {
            if (e.KeyCode is Keys.Enter or Keys.Escape) { e.SuppressKeyPress = true; Finish(e.KeyCode == Keys.Enter); }
        };
        _edit.LostFocus += (_, _) => Finish(true);
        Controls.Add(_edit);
        Invalidate();
        _edit.Focus();
        _edit.SelectAll();
    }
}

/// <summary>Rounded button; Primary = accent filled. Busy = spinner + progress text + "Cancel".</summary>
public sealed class Button2 : Widget
{
    public bool Primary, Busy;
    public string? Icon;
    public override bool Spinning => Busy;
    public Button2(string text, bool primary, string? icon = null) { base.Text = text; Primary = primary; Icon = icon; }

    protected override void Draw(Graphics g)
    {
        var r = new Rectangle(0, 0, Width, Height);
        if (Primary) FillRound(g, r, Dp(5), Pressed ? T.Accent : Hot ? T.AccentHover : T.Accent);
        else FillRound(g, r, Dp(5), Hot ? T.CardHover : T.Card, T.Border);
        var fg = Primary ? T.OnAccent : T.Text;
        var f = F(9.5f, FontStyle.Bold);
        if (Busy)
        {
            DrawSpinner(g, new Rectangle(Dp(12), (Height - Dp(18)) / 2, Dp(18), Dp(18)), T.Accent);
            DrawStr(g, base.Text, F(9.5f), fg, new Rectangle(Dp(40), 0, Width - Dp(120), Height));
            DrawStr(g, "Cancel", f, T.Accent, new Rectangle(Width - Dp(80), 0, Dp(68), Height), TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
            return;
        }
        var textW = TextRenderer.MeasureText(g, base.Text, f, Size.Empty, TextFormatFlags.NoPadding).Width;
        int gw = Icon != null ? Dp(24) : 0, x = (Width - textW - gw) / 2;
        if (Icon != null) DrawStr(g, Icon, F(10.5f, family: Theme.GlyphFont), fg, new Rectangle(x, 0, Dp(20), Height), TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
        DrawStr(g, base.Text, f, fg, new Rectangle(x + gw, 0, textW + Dp(4), Height), TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }
}

/// <summary>Label + hint on the left (aligned with captions), Windows 11 toggle switch on the right.</summary>
public sealed class ToggleRow : Widget
{
    public bool On;
    public string Hint;
    public event Action<bool>? Changed;
    public ToggleRow(string label, string hint, bool on) { base.Text = label; Hint = hint; On = on; Cursor = Cursors.Hand; }

    protected override void Draw(Graphics g)
    {
        int x = Dp(2);
        if (Hint.Length > 0)
        {
            DrawStr(g, base.Text, F(9.5f), T.Text, new Rectangle(x, Dp(3), Width - Dp(60), Dp(20)));
            DrawStr(g, Hint, F(8.25f), T.SubText, new Rectangle(x, Dp(21), Width - Dp(60), Dp(16)));
        }
        else DrawStr(g, base.Text, F(9.5f), T.Text, new Rectangle(x, 0, Width - Dp(60), Height));

        var sw = new Rectangle(Width - Dp(42), (Height - Dp(20)) / 2, Dp(40), Dp(20));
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

    Rectangle LinkRect(int i) => new(Width - Dp(32) * (Links.Count - i) + Dp(4), (Height - Dp(30)) / 2, Dp(30), Dp(30));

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
