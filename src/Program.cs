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
        var devices = new List<DeviceVm>
        {
            new("aa:aa:aa:aa:01", 1, "Main node", true, new List<RadioVm>
            {
                new("aa:aa:aa:aa:01:58", "5 GHz", 44, 81, 480, false, true, true, false),
                new("aa:aa:aa:aa:01:54", "2.4 GHz", 1, 90, 96, false, false, false, false),
            }),
            new("aa:aa:aa:aa:02", 2, "Node 2", false, new List<RadioVm>
            {
                new("aa:aa:aa:aa:02:bc", "5 GHz", 100, 83, 145, false, false, false, false),
                new("aa:aa:aa:aa:02:b8", "2.4 GHz", 1, 82, null, false, false, false, false),
            }),
            new("aa:aa:aa:aa:03", 3, "Node 3", false, new List<RadioVm>
            {
                new("aa:aa:aa:aa:03:6c", "2.4 GHz", 1, 38, null, true, false, false, false),
            }),
        };
        var m = new FlyoutModel("Main node", "5 GHz ch44\t-64 dBm\tlink 735 Mbps", "HomeNet", IconState.Pinned, 3, false, devices,
                                false, "", true, true, false, true, "Last speed test Fri 01:45");
        var busyDevices = new List<DeviceVm>
        {
            devices[0] with { Current = false, Radios = devices[0].Radios.Select(r => r with { Current = false }).ToList() },
            devices[1] with { Current = true, Radios = new List<RadioVm> { devices[1].Radios[0] with { Current = true, Testing = true, Mbps = null }, devices[1].Radios[1] } },
            devices[2],
        };
        var busy = m with { State = IconState.Busy, Devices = busyDevices, Busy = true, BusyText = "Testing Node 2 5 GHz (2/4)\u2026" };
        foreach (var (dark, model, name) in new[] { (false, m, "flyout-light"), (true, m, "flyout-dark"), (true, busy, "flyout-busy"), (true, m, "flyout-rename"), (false, m, "flyout-hover") })
        {
            Theme.Refresh(dark);
            using var f = new Flyout(new NoActions());
            f.Apply(model, force: true);
            f.Location = new Point(-20000, -20000);
            f.Show(); Application.DoEvents();
            if (name == "flyout-hover")
            {
                var stack = f.Controls[0].Controls;
                var c2 = stack.OfType<DeviceCard>().ElementAt(1); c2.SimulateHover(new Point(c2.Width / 2, c2.Height - 10));
                var t1 = stack.OfType<ToggleRow>().First(); t1.SimulateHover(new Point(t1.Width - 20, t1.Height / 2));
                Application.DoEvents();
            }
            if (name == "flyout-rename") { f.Controls[0].Controls.OfType<DeviceCard>().Last().BeginRename(); Application.DoEvents(); }
            f.Refresh();
            using var bmp = new Bitmap(f.Width, f.Height);
            f.DrawToBitmap(bmp, new Rectangle(0, 0, f.Width, f.Height));
            bmp.Save(Path.Combine(dir, name + ".png"));
            if (name is "flyout-light" or "flyout-busy")
            {
                bool heroDark = name == "flyout-busy";
                if (heroDark && !dark) continue;
                using var hero = Hero(bmp, heroDark, f.DeviceDpi / 96f, model.State, model.Level);
                hero.Save(Path.Combine(dir, heroDark ? "tray-dark.png" : "tray-light.png"));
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
        public void Connect(string b) { } public void Pin(string b) { } public void Unpin() { } public void Rename(string b, string n) { } public void TestRadio(string b) { }
        public void FindFastest() { } public void CancelTest() { } public void Rescan() { }
        public void SetKeepPinned(bool on) { } public void SetSkip24(bool on) { } public void SetAutostart(bool on) { }
        public void OpenLog() { } public void OpenSettings() { } public void Quit() { }
    }

    /// <summary>Marketing shot: the flyout above a realistic Windows 11 system tray, on a gradient background.</summary>
    static Bitmap Hero(Bitmap fly, bool dark, float sc, IconState state, int level)
    {
        int S(float v) => (int)Math.Round(v * sc);
        int taskbar = S(48), gap = S(12), top = S(56), right = S(12);
        int w = fly.Width + S(260), h = top + fly.Height + gap + taskbar;
        var bmp = new Bitmap(w, h);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;

        // desktop: diagonal gradient plus two soft glows
        var full = new Rectangle(0, 0, w, h);
        var (c1, c2, glowA, glowB) = dark
            ? (Color.FromArgb(15, 23, 42), Color.FromArgb(46, 16, 101), Color.FromArgb(70, 16, 185, 129), Color.FromArgb(80, 59, 130, 246))
            : (Color.FromArgb(224, 242, 254), Color.FromArgb(237, 233, 254), Color.FromArgb(90, 52, 211, 153), Color.FromArgb(80, 96, 165, 250));
        using (var bg = new System.Drawing.Drawing2D.LinearGradientBrush(full, c1, c2, 35f)) g.FillRectangle(bg, full);
        Glow(g, new RectangleF(-w * 0.3f, h * 0.3f, w * 0.8f, w * 0.8f), glowA);
        Glow(g, new RectangleF(w * 0.45f, -w * 0.4f, w * 0.8f, w * 0.8f), glowB);

        // ---- taskbar + system tray, laid out right to left like Windows 11 ----
        var fg = dark ? Color.White : Color.FromArgb(27, 27, 27);
        var tb = new Rectangle(0, h - taskbar, w, taskbar);
        using (var tbBrush = new SolidBrush(dark ? Color.FromArgb(238, 32, 32, 32) : Color.FromArgb(240, 238, 241, 246))) g.FillRectangle(tbBrush, tb);
        using (var line = new Pen(dark ? Color.FromArgb(50, 255, 255, 255) : Color.FromArgb(28, 0, 0, 0))) g.DrawLine(line, 0, tb.Top, w, tb.Top);
        int cy = tb.Top + taskbar / 2, x = w - right;
        var glyphFont = Fonts.Get(Theme.GlyphFont, 11f, FontStyle.Regular);
        var smallFont = Fonts.Get(Theme.TextFont, 8.25f, FontStyle.Regular);
        const TextFormatFlags C = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding;
        Rectangle Slot(int width) { x -= width; return new Rectangle(x, tb.Top + S(4), width, taskbar - S(8)); }
        void GlyphAt(Rectangle r, string gl, Font? f = null) => TextRenderer.DrawText(g, gl, f ?? glyphFont, r, fg, C);
        void TwoLines(Rectangle r, string a, string b, TextFormatFlags align)
        {
            int lh = S(16);
            TextRenderer.DrawText(g, a, smallFont, new Rectangle(r.X, cy - lh, r.Width, lh), fg, align | TextFormatFlags.Bottom | TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, b, smallFont, new Rectangle(r.X, cy + S(1), r.Width, lh), fg, align | TextFormatFlags.Top | TextFormatFlags.NoPadding);
        }

        GlyphAt(Slot(S(34)), "");                                   // notification bell
        x -= S(6);
        TwoLines(Slot(S(72)), "02:21", "05.12.2026", TextFormatFlags.Right); // clock
        x -= S(8);
        var qs = Slot(S(78));                                             // quick settings: Wi-Fi + volume
        GlyphAt(new Rectangle(qs.X, qs.Y, qs.Width / 2, qs.Height), "");
        GlyphAt(new Rectangle(qs.X + qs.Width / 2, qs.Y, qs.Width / 2, qs.Height), "");
        x -= S(4);
        TwoLines(Slot(S(40)), "ENG", "US", TextFormatFlags.HorizontalCenter); // input language
        x -= S(6);
        var mine = Slot(S(32));                                           // MeshPilot (flyout open => highlighted)
        var hl = new Rectangle(mine.X, cy - S(16), S(32), S(32));
        using (var hp = TrayIcons.RoundRect(hl, S(4)))
        using (var hb = new SolidBrush(dark ? Color.FromArgb(28, 255, 255, 255) : Color.FromArgb(14, 0, 0, 0))) g.FillPath(hb, hp);
        TrayIcons.DrawGlyph(g, RectangleF.Inflate(hl, -S(8), -S(8)), TrayIcons.ColorOf(state), level, 2.8f);
        var other = Slot(S(32));                                          // a generic neighbour tray icon
        using (var ob = new Pen(fg, S(1.4f))) g.DrawEllipse(ob, other.X + S(9), cy - S(7), S(14), S(14));
        using (var od = new SolidBrush(Color.FromArgb(14, 165, 233))) g.FillEllipse(od, other.X + S(18), cy + S(1), S(7), S(7));
        GlyphAt(Slot(S(32)), "", Fonts.Get(Theme.GlyphFont, 9f, FontStyle.Regular)); // show hidden icons chevron

        // ---- flyout: centred over its tray icon, kept 12 px from the screen edge ----
        int fx = Math.Clamp(mine.X + mine.Width / 2 - fly.Width / 2, S(12), w - fly.Width - S(12));
        var fr = new Rectangle(fx, tb.Top - gap - fly.Height, fly.Width, fly.Height);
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
