namespace MeshPilot;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        if (args.Length > 1 && args[0] == "--connect")   // e.g. MeshPilot.exe --connect aa:bb:cc:dd:ee:ff
        {
            using var w = new Wlan();
            var c = w.GetConnection();
            if (c != null) Log.Write($"cli connect -> {args[1]} (rc={w.ConnectTo(c.Profile, args[1])})");
            return;
        }
        if (args.Length > 1 && args[0] == "--make-ico") { TrayIcons.WriteIco(args[1], 16, 20, 24, 32, 40, 48, 64, 128, 256); return; }
        if (args.Length > 1 && args[0] == "--preview") { ApplicationConfiguration.Initialize(); Preview(args[1]); return; }
        if (args.Length > 0 && args[0] == "--selftest") { SelfTest(args.Length > 1 ? args[1] : "selftest.txt"); return; }
        using var mutex = new Mutex(true, @"Local\MeshPilot.SingleInstance", out bool first);
        if (!first) return;   // already running in the tray
        ApplicationConfiguration.Initialize();
        Application.ThreadException += (_, e) => Log.Write($"UI error: {e.Exception}");
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Write($"fatal: {e.ExceptionObject}");
        try { Application.Run(new TrayApp()); }
        catch (Exception ex) { Log.Write($"startup failed: {ex}"); MessageBox.Show(ex.Message, "MeshPilot"); }
    }

    /// <summary>Dumps what the WLAN layer sees to a text file (no UI). For diagnostics.</summary>
    static void SelfTest(string outFile)
    {
        var sb = new System.Text.StringBuilder();
        try
        {
            using var w = new Wlan();
            sb.AppendLine($"interface {w.Interface}");
            var c = w.GetConnection();
            sb.AppendLine(c == null ? "not connected" : $"connected: ssid={c.Ssid} bssid={c.Bssid} profile={c.Profile} q={c.Quality}% rx={c.RxMbps} tx={c.TxMbps}");
            w.Scan(); Thread.Sleep(4500);
            foreach (var b in w.GetBssList().OrderBy(b => b.Ssid).ThenByDescending(b => b.Quality))
                sb.AppendLine($"  {b.Bssid}  {b.Ssid,-20} {b.Quality,3}%  {b.Rssi,4} dBm  {b.Band,-7} ch{b.Channel,-4} {b.FreqMHz} MHz");
            var st = Settings.Load();
            var r = SpeedProbe.RunAsync(st.TestUrl, st.TestSeconds, st.TestStreams, CancellationToken.None).GetAwaiter().GetResult();
            sb.AppendLine($"speed probe: {r.Mbps:0} Mbps (gateway ping {r.PingMs:0.#} ms) via {st.TestUrl}");
            sb.AppendLine($"gateway {SpeedProbe.Gateway()}  ping {SpeedProbe.GatewayPingAsync().GetAwaiter().GetResult():0.#} ms");
        }
        catch (Exception ex) { sb.AppendLine("ERROR " + ex); }
        File.WriteAllText(outFile, sb.ToString());
    }

    /// <summary>Renders the flyout with demo data (light + dark) and the tray icons to PNGs, for docs and visual checks.</summary>
    static void Preview(string dir)
    {
        Directory.CreateDirectory(dir);
        Widget.FrozenSpinner = true;
        var nodes = new List<NodeVm>
        {
            new("aa:aa:aa:aa:aa:01", 1, "Main router", "81%\t5 GHz ch44\t440 Mbps", true, true, false),
            new("aa:aa:aa:aa:aa:02", 2, "Satellite", "75%\t5 GHz ch100\t160 Mbps", false, false, false),
        };
        var m = new FlyoutModel("Main router", "5 GHz ch44\t-64 dBm\tlink 735 Mbps", "HomeNet", IconState.Pinned, 3, false, nodes,
                                false, "", true, true, true, true, "Last speed test Fri 01:45");
        var busyNodes = new List<NodeVm> { nodes[0] with { Current = false }, nodes[1] with { Testing = true, Current = true } };
        var busy = m with { State = IconState.Busy, Scanning = false, Nodes = busyNodes, Busy = true, BusyText = "Testing Satellite (2/2)…" };
        foreach (var (dark, model, name) in new[] { (false, m, "flyout-light"), (true, m, "flyout-dark"), (true, busy, "flyout-busy"), (true, m, "flyout-rename") })
        {
            Theme.Refresh(dark);
            using var f = new Flyout(new NoActions());
            f.Apply(model, force: true);
            f.Location = new Point(-20000, -20000);
            f.Show(); Application.DoEvents();
            if (name == "flyout-rename") { f.Controls[0].Controls.OfType<NodeCard>().Last().BeginRename(); Application.DoEvents(); }
            f.Refresh();
            using var bmp = new Bitmap(f.Width, f.Height);
            f.DrawToBitmap(bmp, new Rectangle(0, 0, f.Width, f.Height));
            bmp.Save(Path.Combine(dir, name + ".png"));
            if (name is "flyout-light" or "flyout-busy")
            {
                bool heroDark = name == "flyout-busy";
                if (heroDark && !dark) continue;
                using var hero = Hero(bmp, heroDark, f.DeviceDpi / 96f, model.State, model.Level);
                hero.Save(Path.Combine(dir, heroDark ? "preview-dark.png" : "preview-light.png"));
            }
        }
        // icon strip: states x signal levels, at 64 px for inspection
        using var strip = new Bitmap(64 * 4 + 50, 64 * 4 + 50);
        using (var g = Graphics.FromImage(strip))
        {
            g.Clear(Color.FromArgb(32, 32, 32));
            var states = new[] { IconState.Pinned, IconState.Other, IconState.Busy, IconState.Disconnected };
            for (int s = 0; s < 4; s++) for (int l = 0; l < 4; l++)
                TrayIcons.DrawGlyph(g, new RectangleF(10 + l * 74, 10 + s * 74, 60, 60), TrayIcons.ColorOf(states[s]), l, 2.2f);
        }
        strip.Save(Path.Combine(dir, "icons.png"));
        using var app = TrayIcons.AppArt(256); app.Save(Path.Combine(dir, "app.png"));
    }

    sealed class NoActions : IFlyoutActions
    {
        public void Connect(string b) { } public void Pin(string b) { } public void Unpin() { } public void Rename(string b, string n) { }
        public void FindFastest() { } public void CancelTest() { } public void Rescan() { }
        public void SetKeepPinned(bool on) { } public void SetSkip24(bool on) { } public void SetAutostart(bool on) { }
        public void OpenLog() { } public void OpenSettings() { } public void Quit() { }
    }

    /// <summary>Marketing shot: flyout with rounded corners and a soft shadow on a gradient, above a slim taskbar.</summary>
    static Bitmap Hero(Bitmap fly, bool dark, float sc, IconState state, int level)
    {
        int S(float v) => (int)Math.Round(v * sc);
        int margin = S(110), taskbar = S(48), gap = S(12);
        int w = fly.Width + margin * 2, h = fly.Height + S(70) + gap + taskbar;
        var bmp = new Bitmap(w, h);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;

        // background: diagonal gradient plus two soft glows
        var full = new Rectangle(0, 0, w, h);
        var (c1, c2, glowA, glowB) = dark
            ? (Color.FromArgb(15, 23, 42), Color.FromArgb(46, 16, 101), Color.FromArgb(70, 16, 185, 129), Color.FromArgb(80, 59, 130, 246))
            : (Color.FromArgb(224, 242, 254), Color.FromArgb(237, 233, 254), Color.FromArgb(90, 52, 211, 153), Color.FromArgb(80, 96, 165, 250));
        using (var bg = new System.Drawing.Drawing2D.LinearGradientBrush(full, c1, c2, 35f)) g.FillRectangle(bg, full);
        Glow(g, new RectangleF(-w * 0.25f, h * 0.35f, w * 0.8f, w * 0.8f), glowA);
        Glow(g, new RectangleF(w * 0.5f, -w * 0.35f, w * 0.8f, w * 0.8f), glowB);

        // flyout: soft shadow, rounded clip, hairline border
        var fr = new Rectangle((w - fly.Width) / 2, S(70) - S(14), fly.Width, fly.Height);
        float rad = S(8);
        for (int i = 18; i >= 1; i--)
        {
            using var sp = TrayIcons.RoundRect(new RectangleF(fr.X - i, fr.Y - i + S(10), fr.Width + 2 * i, fr.Height + 2 * i), rad + i);
            using var sb = new SolidBrush(Color.FromArgb(dark ? 8 : 3, 0, 0, 0));
            g.FillPath(sb, sp);
        }
        using (var clip = TrayIcons.RoundRect(fr, rad))
        {
            g.SetClip(clip);
            g.DrawImage(fly, fr);
            g.ResetClip();
            using var pen = new Pen(dark ? Color.FromArgb(70, 70, 70) : Color.FromArgb(215, 215, 215));
            g.DrawPath(pen, clip);
        }

        // taskbar with the tray icon under the flyout and a clock
        var tb = new Rectangle(0, h - taskbar, w, taskbar);
        using (var tbBrush = new SolidBrush(dark ? Color.FromArgb(225, 28, 28, 28) : Color.FromArgb(225, 243, 243, 243))) g.FillRectangle(tbBrush, tb);
        using (var line = new Pen(dark ? Color.FromArgb(60, 255, 255, 255) : Color.FromArgb(40, 0, 0, 0))) g.DrawLine(line, 0, tb.Top, w, tb.Top);
        var trayCenter = new Point(fr.X + fr.Width / 2, tb.Top + taskbar / 2);
        var hl = new Rectangle(trayCenter.X - S(18), trayCenter.Y - S(18), S(36), S(36));
        using (var hp = TrayIcons.RoundRect(hl, S(5)))
        using (var hb = new SolidBrush(dark ? Color.FromArgb(40, 255, 255, 255) : Color.FromArgb(18, 0, 0, 0))) g.FillPath(hb, hp);
        TrayIcons.DrawGlyph(g, RectangleF.Inflate(hl, -S(8), -S(8)), TrayIcons.ColorOf(state), level, 2.6f);
        var fg = dark ? Color.White : Color.FromArgb(27, 27, 27);
        TextRenderer.DrawText(g, "02:16", Fonts.Get(Theme.TextFont, 9f, FontStyle.Regular), new Rectangle(w - S(90), tb.Top, S(70), taskbar), fg,
                              TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        return bmp;
    }

    static void Glow(Graphics g, RectangleF r, Color c)
    {
        using var path = new System.Drawing.Drawing2D.GraphicsPath();
        path.AddEllipse(r);
        using var pg = new System.Drawing.Drawing2D.PathGradientBrush(path) { CenterColor = c, SurroundColors = new[] { Color.FromArgb(0, c) } };
        g.FillEllipse(pg, r);
    }
}
