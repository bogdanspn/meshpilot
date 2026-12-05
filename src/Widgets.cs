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

    /// <summary>Renders the hover state at a point without a real mouse (used by --preview).</summary>
    public void SimulateHover(Point p) { Hot = true; Mouse = p; Invalidate(); }

    protected override void OnMouseEnter(EventArgs e) { Hot = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { Hot = false; Pressed = false; Tips.HideFor(this); Invalidate(); base.OnMouseLeave(e); }
    protected override void Dispose(bool disposing) { Tips.HideFor(this); base.Dispose(disposing); }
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

/// <summary>
/// One shared tooltip for the whole flyout. A per-widget ToolTip window can outlive its widget
/// (flyout hidden or rebuilt) and get stuck on screen, so everything goes through here.
/// </summary>
public static class Tips
{
    static ToolTip? _t;
    static Control? _owner;

    public static void Show(Control owner, string text, int x, int y)
    {
        Hide();
        _t ??= new ToolTip { UseAnimation = false, UseFading = false };
        _owner = owner;
        _t.Show(text, owner, x, y, 2000);
    }

    public static void Hide()
    {
        if (_t != null && _owner != null && !_owner.IsDisposed && _owner.IsHandleCreated) _t.Hide(_owner);
        _owner = null;
    }

    /// <summary>Hide only if this control currently owns the tooltip.</summary>
    public static void HideFor(Control c) { if (_owner == c) Hide(); }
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
        if (Hot && b.Contains(Mouse)) FillRound(g, b, Dp(6), T.Subtle);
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

/// <summary>
/// One mesh device as a card: numbered dot and name (renamed inline), then one row per radio
/// (band, channel, signal, measured speed) with test, connect and pin actions.
/// </summary>
public sealed class DeviceCard : Widget
{
    readonly DeviceVm _d;
    readonly bool _busy;
    public override bool Spinning => _d.Radios.Any(r => r.Testing);
    public bool Editing => _edit != null;
    public event Action<string>? ConnectClicked, PinClicked, TestClicked, Renamed;

    TextBox? _edit;
    string? _tipShown;

    public DeviceCard(DeviceVm d, bool busy) { _d = d; _busy = busy; }

    int HeaderH => Dp(32);
    int RowH => Dp(30);
    public int PreferredHeight => HeaderH + _d.Radios.Count * RowH + Dp(8);
    int TextLeft => Dp(42);
    Rectangle EditBtn => new(Width - Dp(38), Dp(4), Dp(28), Dp(28));
    Rectangle TitleRect => new(TextLeft, Dp(7), EditBtn.Left - Dp(8) - TextLeft, Dp(22));
    Rectangle Row(int i) => new(0, HeaderH + i * RowH, Width, RowH);
    Rectangle Btn(int i, int slot) { var r = Row(i); return new(Width - Dp(38) - slot * Dp(32), r.Top + (RowH - Dp(28)) / 2, Dp(28), Dp(28)); }
    // slots right to left: 0 pin, 1 connect, 2 test

    protected override void Draw(Graphics g)
    {
        bool lit = Hot || Editing;
        FillRound(g, new Rectangle(0, 0, Width, Height), Dp(6), lit ? T.CardHover : T.Card,
                  _d.Current ? Theme.Mix(T.Border, T.Accent, lit ? 0.75 : 0.55) : lit ? T.BorderHover : T.Border);

        // numbered dot (green when you're connected to any radio of this device)
        var dot = new Rectangle(Dp(12), Dp(8), Dp(20), Dp(20));   // centred on the title line
        var dc = _d.Current ? TrayIcons.ColorOf(IconState.Pinned) : T.Dark ? Color.FromArgb(92, 92, 92) : Color.FromArgb(138, 138, 138);
        using (var b = new SolidBrush(dc)) g.FillEllipse(b, dot);
        DrawStr(g, _d.Number.ToString(), F(8.25f, FontStyle.Bold), Color.White, dot, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);

        var tr = TitleRect;
        if (Editing)
        {
            FillRound(g, new Rectangle(tr.Left - Dp(4), tr.Top - Dp(1), tr.Width + Dp(8), tr.Height), Dp(4), T.Dark ? Color.FromArgb(30, 30, 30) : Color.White, T.Border);
            using var pen = new Pen(T.Accent, Dp(2));
            g.DrawLine(pen, tr.Left - Dp(3), tr.Bottom - Dp(1), tr.Right + Dp(3), tr.Bottom - Dp(1));
        }
        else DrawStr(g, _d.Name, F(9.75f, FontStyle.Bold), T.Text, tr);
        if (Hot && !Editing) Icon(g, EditBtn, Glyph.Edit, EditBtn.Contains(Mouse) ? T.Text : T.SubText);

        for (int i = 0; i < _d.Radios.Count; i++)
        {
            var r = _d.Radios[i];
            var row = Row(i);
            bool rowHot = Hot && row.Contains(Mouse);
            if (i > 0) using (var sep = new Pen(T.Border)) g.DrawLine(sep, TextLeft, row.Top, Width - Dp(10), row.Top);

            string speed = r.Testing ? "testing…" : r.Mbps is double m ? $"{m:0} Mbps" : r.Weak ? "weak signal" : "not tested";
            var fg = r.Current ? T.Text : T.SubText;
            // columns: band + channel, signal, speed (speed may use the test-button space until the row is hovered)
            int colSig = TextLeft + Dp(80), colSpeed = colSig + Dp(38);
            int speedRight = (rowHot && !_busy) || r.Testing ? Btn(i, 2).Left - Dp(4) : Btn(i, 1).Left - Dp(4);
            DrawStr(g, $"{r.Band} ch{r.Channel}", F(8.75f, r.Current ? FontStyle.Bold : FontStyle.Regular), fg, new Rectangle(TextLeft, row.Top, colSig - TextLeft - Dp(4), row.Height));
            DrawStr(g, $"{r.Quality}%", F(8.75f), fg, new Rectangle(colSig, row.Top, Dp(36), row.Height));
            DrawStr(g, speed, F(8.75f), fg, new Rectangle(colSpeed, row.Top, speedRight - colSpeed, row.Height));

            // test
            if (r.Testing) DrawSpinner(g, Rectangle.Inflate(Btn(i, 2), -Dp(6), -Dp(6)), T.Accent);
            else if (rowHot && !_busy) Icon(g, Btn(i, 2), Glyph.Speed, Btn(i, 2).Contains(Mouse) ? T.Text : T.SubText);
            // connect / connected
            if (r.Current) Icon(g, Btn(i, 1), Glyph.Wifi, TrayIcons.ColorOf(IconState.Pinned), hover: false);
            else if (rowHot && !_busy) Icon(g, Btn(i, 1), Glyph.Wifi, Btn(i, 1).Contains(Mouse) ? T.Accent : T.SubText);
            // pin
            if (r.Pinned)
            {
                Icon(g, Btn(i, 0), Glyph.PinFilled, T.Accent);
                DrawStr(g, Glyph.Pin, F(10.5f, family: Theme.GlyphFont), T.Accent, Btn(i, 0), TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
            else if (rowHot || Hot) Icon(g, Btn(i, 0), Glyph.Pin, Btn(i, 0).Contains(Mouse) ? T.Text : T.SubText);
        }
    }

    void Icon(Graphics g, Rectangle b, string glyph, Color c, bool hover = true)
    {
        if (hover && Hot && b.Contains(Mouse)) FillRound(g, b, Dp(4), T.Dark ? Color.FromArgb(62, 62, 62) : Color.FromArgb(234, 234, 234));
        DrawStr(g, glyph, F(10.5f, family: Theme.GlyphFont), c, b, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }

    (int row, int slot) HitButton(Point p)
    {
        for (int i = 0; i < _d.Radios.Count; i++)
            for (int s = 0; s < 3; s++)
                if (Btn(i, s).Contains(p)) return (i, s);
        return (-1, -1);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        string? tip = null;
        if (EditBtn.Contains(e.Location) && !Editing) tip = "Rename";
        else
        {
            var (i, s) = HitButton(e.Location);
            if (i >= 0)
            {
                var r = _d.Radios[i];
                tip = s switch
                {
                    0 => r.Pinned ? "Unpin" : "Pin this radio",
                    1 => r.Current ? "Connected" : _busy ? null : "Connect",
                    _ => _busy ? null : "Test speed of this radio",
                };
            }
        }
        if (tip == _tipShown) return;
        _tipShown = tip;
        if (tip != null) Tips.Show(this, tip, e.X, e.Y - Dp(30)); else Tips.HideFor(this);
    }

    protected override void OnMouseLeave(EventArgs e) { Tips.HideFor(this); _tipShown = null; base.OnMouseLeave(e); }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (Editing) return;
        if (e.Button == MouseButtons.Right || EditBtn.Contains(e.Location)) { BeginRename(); return; }
        var (i, s) = HitButton(e.Location);
        if (i < 0 || _busy) return;
        var r = _d.Radios[i];
        if (s == 0) PinClicked?.Invoke(r.Bssid);
        else if (s == 1 && !r.Current) ConnectClicked?.Invoke(r.Bssid);
        else if (s == 2) TestClicked?.Invoke(r.Bssid);
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e) { base.OnMouseDoubleClick(e); if (TitleRect.Contains(e.Location)) BeginRename(); }

    /// <summary>Turns the name into an inline text field. Enter saves, Esc cancels, clicking away saves.</summary>
    public void BeginRename()
    {
        if (Editing) return;
        Tips.HideFor(this);
        var tr = TitleRect;
        _edit = new TextBox
        {
            BorderStyle = BorderStyle.None, Font = F(9.75f, FontStyle.Bold), Text = _d.Name,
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
            if (save && text != _d.Name) Renamed?.Invoke(text);
        }
        _edit.KeyDown += (_, e) => { if (e.KeyCode is Keys.Enter or Keys.Escape) { e.SuppressKeyPress = true; Finish(e.KeyCode == Keys.Enter); } };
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
        else FillRound(g, r, Dp(5), Hot ? T.CardHover : T.Card, Hot ? T.BorderHover : T.Border);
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
        int knob = Dp(12);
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
    int _lastHover = -1;

    protected override void OnMouseLeave(EventArgs e) { _lastHover = -1; base.OnMouseLeave(e); }

    Rectangle LinkRect(int i) => new(Width - Dp(32) * (Links.Count - i) + Dp(4), (Height - Dp(30)) / 2, Dp(30), Dp(30));

    protected override void Draw(Graphics g)
    {
        DrawStr(g, Info, F(8.25f), T.SubText, new Rectangle(Dp(2), 0, Width - Dp(32) * Links.Count - Dp(4), Height));
        for (int i = 0; i < Links.Count; i++)
        {
            var r = LinkRect(i);
            if (Hot && r.Contains(Mouse)) FillRound(g, r, Dp(4), T.Subtle);
            DrawStr(g, Links[i].glyph, F(10.5f, family: Theme.GlyphFont), T.SubText, r, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int i = Enumerable.Range(0, Links.Count).FirstOrDefault(i => LinkRect(i).Contains(e.Location), -1);
        if (i != _lastHover) { _lastHover = i; if (i >= 0) Tips.Show(this, Links[i].tip, LinkRect(i).Left, -Dp(26)); else Tips.HideFor(this); }
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        for (int i = 0; i < Links.Count; i++) if (LinkRect(i).Contains(e.Location)) { Tips.Hide(); Links[i].act(); break; }
        base.OnMouseClick(e);
    }
}
