using System.Runtime.InteropServices;

namespace MeshPilot;

public sealed record RadioVm(string Bssid, string Band, int Channel, int Quality, double? Mbps, bool Weak, bool Current, bool Pinned, bool Testing);
public sealed record DeviceVm(string Key, int Number, string Name, bool Current, IReadOnlyList<RadioVm> Radios);

public sealed record FlyoutModel(string Status, string Detail, string Ssid, IconState State, int Level, bool Scanning, IReadOnlyList<DeviceVm> Devices,
                                 bool Busy, string BusyText, bool KeepPinned, bool HasPin, bool Skip24, bool Autostart, string Info)
{
    /// <summary>Cheap structural signature so the panel only rebuilds when something visible changed.</summary>
    public string Key => string.Join("|", Status, Detail, Ssid, State, Level, Scanning, Busy, BusyText, KeepPinned, HasPin, Skip24, Autostart, Info,
                                     string.Join(";", Devices.Select(d => $"{d.Key},{d.Number},{d.Name},{d.Current}:" + string.Join(",", d.Radios))));
}

public interface IFlyoutActions
{
    void Connect(string bssid); void Pin(string bssid); void Unpin(); void Rename(string deviceKey, string name); void TestRadio(string bssid);
    void FindFastest(); void CancelTest(); void Rescan();
    void SetKeepPinned(bool on); void SetSkip24(bool on); void SetAutostart(bool on);
    void OpenLog(); void OpenSettings(); void Quit();
}

/// <summary>Windows 11-style tray flyout: rounded, themed, closes when it loses focus.</summary>
public sealed class Flyout : Form
{
    readonly IFlyoutActions _a;
    readonly FlowLayoutPanel _stack = new() { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = Padding.Empty };
    string _key = "";
    readonly System.Windows.Forms.Timer _anim = new() { Interval = 33 };
    public DateTime HiddenAt { get; private set; }
    int W => Dp(380);

    public Flyout(IFlyoutActions actions)
    {
        _a = actions;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        KeyPreview = true;
        Controls.Add(_stack);
        ApplyTheme();
        // redraw only the widgets that are spinning, ~30 fps, and only while visible
        _anim.Tick += (_, _) =>
        {
            bool any = false;
            foreach (Control c in _stack.Controls) if (c is Widget w && w.Spinning) { w.Invalidate(); any = true; }
            if (!any || !Visible) _anim.Stop();
        };
    }

    int Dp(float v) => (int)Math.Round(v * DeviceDpi / 96f);

    void ApplyTheme()
    {
        BackColor = Theme.Current.Bg;
        _stack.BackColor = Theme.Current.Bg;
        Padding = new Padding(Dp(16), Dp(12), Dp(16), Dp(10));
    }

    protected override CreateParams CreateParams
    {
        get { var cp = base.CreateParams; cp.ClassStyle |= 0x00020000; /* CS_DROPSHADOW */ cp.ExStyle |= 0x80; /* WS_EX_TOOLWINDOW */ return cp; }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int round = 2; DwmSetWindowAttribute(Handle, 33 /*CORNER_PREFERENCE*/, ref round, 4);
        int dark = Theme.Current.Dark ? 1 : 0; DwmSetWindowAttribute(Handle, 20 /*IMMERSIVE_DARK_MODE*/, ref dark, 4);
        var b = Theme.Current.Border; int colorref = b.R | (b.G << 8) | (b.B << 16);
        DwmSetWindowAttribute(Handle, 34 /*BORDER_COLOR*/, ref colorref, 4);
    }

    protected override void OnDeactivate(EventArgs e) { base.OnDeactivate(e); HideFlyout(); }
    bool IsEditing => _stack.Controls.OfType<DeviceCard>().Any(c => c.Editing);
    protected override void OnKeyDown(KeyEventArgs e) { if (e.KeyCode == Keys.Escape && !IsEditing) HideFlyout(); base.OnKeyDown(e); }

    public void HideFlyout() { Tips.Hide(); if (Visible) { Hide(); HiddenAt = DateTime.Now; } }

    public void ShowNear(Point anchor)
    {
        var scr = Screen.FromPoint(anchor);
        var wa = scr.WorkingArea; var b = scr.Bounds;
        int gap = Dp(12);
        int x = Math.Clamp(anchor.X - Width / 2, wa.Left + gap, wa.Right - Width - gap);
        int y = wa.Bottom < b.Bottom ? wa.Bottom - Height - gap       // taskbar at bottom
              : wa.Top > b.Top ? wa.Top + gap                         // taskbar at top
              : Math.Clamp(anchor.Y - Height / 2, wa.Top + gap, wa.Bottom - Height - gap);
        if (wa.Left > b.Left) x = wa.Left + gap;                      // taskbar left
        else if (wa.Right < b.Right) x = wa.Right - Width - gap;      // taskbar right
        Location = new Point(x, y);
        Show();
        Activate();
        if (_stack.Controls.OfType<Widget>().Any(x => x.Spinning)) _anim.Start();
        SetForegroundWindow(Handle);
    }

    /// <summary>Rebuilds the content from a model (no-op if nothing changed). Keeps the bottom edge anchored.</summary>
    public void Apply(FlyoutModel m, bool force = false)
    {
        if (IsEditing) return;                       // never rebuild under an open rename field
        if (!force && m.Key == _key) return;
        _key = m.Key;
        Tips.Hide();
        int bottom = Bottom;
        SuspendLayout(); _stack.SuspendLayout();
        foreach (Control c in _stack.Controls) c.Dispose();
        _stack.Controls.Clear();
        int w = W - Padding.Horizontal;

        var head = new Header { Status = m.Status, Detail = m.Detail, State = m.State, Level = m.Level, Scanning = m.Scanning, Size = new Size(w, Dp(52)) };
        head.RefreshClicked += _a.Rescan;
        Add(head, 0, 6);

        Add(new Caption(m.Ssid.Length > 0 ? $"MESH NODES ON {m.Ssid.ToUpperInvariant()}" : "MESH NODES") { Size = new Size(w, Dp(22)) }, 0, 6);
        if (m.Devices.Count == 0) Add(new Caption("Scanning…") { Size = new Size(w, Dp(30)) }, 0, 4);
        foreach (var d in m.Devices)
        {
            var card = new DeviceCard(d, m.Busy) { Width = w };
            card.Height = card.PreferredHeight;
            card.ConnectClicked += _a.Connect;
            card.PinClicked += b => { if (d.Radios.First(r => r.Bssid == b).Pinned) _a.Unpin(); else _a.Pin(b); };
            card.TestClicked += _a.TestRadio;
            card.Renamed += name => _a.Rename(d.Key, name);
            Add(card, 0, 6);
        }

        Button2 action = m.Busy ? new Button2(m.BusyText, false) { Busy = true } : new Button2("Find fastest node", true, Glyph.Speed);
        action.Size = new Size(w, Dp(36));
        action.Click += (_, _) => { if (m.Busy) _a.CancelTest(); else _a.FindFastest(); };
        Add(action, 6, 10);

        Add(new Caption("BEHAVIOUR") { Size = new Size(w, Dp(20)) }, 0, 2);
        var keep = new ToggleRow("Keep me on the pinned radio", m.HasPin ? "Switch back when Windows roams away" : "Pin a radio first", m.KeepPinned) { Size = new Size(w, Dp(44)) };
        keep.Changed += _a.SetKeepPinned;
        Add(keep, 0, 0);
        var skip = new ToggleRow("Skip 2.4 GHz radios", "Only list and test 5 / 6 GHz", m.Skip24) { Size = new Size(w, Dp(44)) };
        skip.Changed += _a.SetSkip24;
        Add(skip, 0, 0);
        var auto = new ToggleRow("Start with Windows", "", m.Autostart) { Size = new Size(w, Dp(36)) };
        auto.Changed += _a.SetAutostart;
        Add(auto, 0, 6);

        var foot = new Footer { Info = m.Info, Size = new Size(w, Dp(34)) };
        foot.Links.Add((Glyph.Doc, "Open log", _a.OpenLog));
        foot.Links.Add((Glyph.Settings, "Edit settings file", _a.OpenSettings));
        foot.Links.Add((Glyph.Power, "Quit MeshPilot", _a.Quit));
        Add(foot, 0, 0);

        _stack.ResumeLayout(); ResumeLayout(true);
        if (_stack.Controls.OfType<Widget>().Any(x => x.Spinning)) _anim.Start();
        if (Visible) Top = bottom - Height;   // grow upwards from the taskbar
    }

    void Add(Control c, int top, int bottom) { c.Margin = new Padding(0, Dp(top), 0, Dp(bottom)); _stack.Controls.Add(c); }

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int val, int size);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
}
