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
        var nodes = new List<NodeVm>
        {
            new("aa:aa:aa:aa:aa:01", 1, "Main router", "81%\t5 GHz ch44\t440 Mbps", true, true, false),
            new("aa:aa:aa:aa:aa:02", 2, "Satellite", "75%\t5 GHz ch100\t160 Mbps", false, false, false),
        };
        var m = new FlyoutModel("Main router", "5 GHz ch44\t-64 dBm\tlink 735 Mbps", "HomeNet", IconState.Pinned, 3, false, nodes,
                                false, "", true, true, true, true, "Last speed test Fri 01:45");
        var busyNodes = new List<NodeVm> { nodes[0] with { Current = false }, nodes[1] with { Testing = true, Current = true } };
        var busy = m with { State = IconState.Busy, Scanning = false, Nodes = busyNodes, Busy = true, BusyText = "Testing Satellite (2/2)…" };
        foreach (var (dark, model, name) in new[] { (false, m, "flyout-light"), (true, m, "flyout-dark"), (false, busy, "flyout-busy"), (true, m, "flyout-rename") })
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
}
