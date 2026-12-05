using Microsoft.Win32;

namespace MeshPilot;

public sealed class TrayApp : ApplicationContext, IFlyoutActions
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    readonly Wlan _wlan = new();
    readonly Settings _s = Settings.Load();
    readonly NotifyIcon _ni = new();
    readonly Flyout _fly;
    string _busyText = "";
    readonly System.Windows.Forms.Timer _poll = new() { Interval = 3000 };
    readonly System.Windows.Forms.Timer _scan = new() { Interval = 60_000 };

    List<Bss> _nodes = new();
    Connection? _conn;
    string? _lastBssid;
    bool _busy, _scanning;
    string? _testingBssid;
    DateTime _lastPinAttempt = DateTime.MinValue;
    CancellationTokenSource? _testCts;

    public TrayApp()
    {
        _fly = new Flyout(this);
        _ni.Visible = true;
        _ni.MouseUp += (_, _) => ToggleFlyout();
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category != Microsoft.Win32.UserPreferenceCategory.General) return;
            Theme.Refresh(); _fly.Apply(Model(), force: true);
        };

        _poll.Tick += (_, _) => Poll();
        _scan.Tick += async (_, _) => await RefreshNodesAsync();
        Poll();
        _ = RefreshNodesAsync();
        _poll.Start();
        _scan.Start();
        Log.Write($"MeshPilot started; pinned={_s.PinnedBssid ?? "none"} keepPinned={_s.KeepPinned}");
    }

    // ---------- state ----------

    void Poll()
    {
        _conn = _wlan.GetConnection();
        if (_conn?.Bssid != _lastBssid)
        {
            if (_lastBssid != null && _conn != null)
            {
                Log.Write($"roam: {_s.NameOf(_lastBssid)} -> {_s.NameOf(_conn.Bssid)}");
                if (!_busy && _lastBssid == _s.PinnedBssid && _s.KeepPinned)
                    Notify($"Windows moved you to {_s.NameOf(_conn.Bssid)}", "Moving back to the pinned node…");
            }
            else if (_conn == null) Log.Write("disconnected");
            _lastBssid = _conn?.Bssid;
        }
        UpdateIcon();
        if (!_busy && _s.KeepPinned) _ = ReturnToPinnedAsync();
    }

    void UpdateIcon()
    {
        if (_fly.Visible) _fly.Apply(Model());
        if (_busy) return;   // busy state owns the icon/tooltip
        if (_conn == null) { SetIcon(IconState.Disconnected, 0, "MeshPilot — not connected"); return; }
        var node = _nodes.FirstOrDefault(n => n.Bssid == _conn.Bssid);
        var state = _s.PinnedBssid == null || _conn.Bssid == _s.PinnedBssid ? IconState.Pinned : IconState.Other;
        var band = node != null ? $" · {node.Band} ch{node.Channel}" : "";
        SetIcon(state, _conn.Quality, $"{_s.NameOf(_conn.Bssid)}{band}\n{_conn.Quality}% · link {_conn.RxMbps} Mbps");
    }

    void SetIcon(IconState st, int q, string tip)
    {
        _ni.Icon = TrayIcons.Get(st, q);
        _ni.Text = tip.Length > 127 ? tip[..127] : tip;
        if (_busy) { _busyText = tip; if (_fly.Visible) _fly.Apply(Model()); }
    }

    async Task RefreshNodesAsync()
    {
        if (_busy || _scanning) return;
        _scanning = true;
        UpdateIcon();
        try
        {
            _wlan.Scan();
            await Task.Delay(4000);
            _nodes = Visible(_wlan.GetBssList());
        }
        finally { _scanning = false; UpdateIcon(); }
    }

    /// <summary>Access points broadcasting the SSID we're on (or pinned to), de-duplicated, strongest first.</summary>
    List<Bss> Visible(List<Bss> all)
    {
        var ssid = _conn?.Ssid ?? _s.PinnedSsid;
        return all.Where(b => b.Ssid == ssid && !(_s.SkipTwoPointFour && b.Band == "2.4 GHz"))
                  .GroupBy(b => b.Bssid).Select(g => g.OrderByDescending(x => x.Quality).First())
                  .OrderBy(b => _s.NumberOf(b.Bssid)).ToList();
    }

    // ---------- keep pinned ----------

    async Task ReturnToPinnedAsync()
    {
        if (_conn == null || _s.PinnedBssid == null || _conn.Bssid == _s.PinnedBssid) return;
        if (_s.PinnedSsid != null && _conn.Ssid != _s.PinnedSsid) return;           // different network: leave it alone
        if (DateTime.Now - _lastPinAttempt < TimeSpan.FromSeconds(45)) return;      // cooldown, never flap
        _lastPinAttempt = DateTime.Now;

        _wlan.Scan();
        await Task.Delay(4000);
        _nodes = Visible(_wlan.GetBssList());
        var target = _nodes.FirstOrDefault(n => n.Bssid == _s.PinnedBssid);
        if (target == null) { Log.Write($"on {_s.NameOf(_conn.Bssid)}; pinned node not visible - staying"); return; }
        if (target.Quality < _s.MinSignal) { Log.Write($"on {_s.NameOf(_conn.Bssid)}; pinned at {target.Quality}% < {_s.MinSignal}% - staying"); return; }
        int rc = _wlan.ConnectTo(_conn.Profile, target.Bssid);
        Log.Write($"on {_s.NameOf(_conn.Bssid)}; pinned visible at {target.Quality}% -> reconnecting (rc={rc})");
    }

    void Connect(Bss n)
    {
        if (_conn == null) return;
        _lastPinAttempt = DateTime.Now;   // don't let keep-pinned fight a manual choice immediately
        int rc = _wlan.ConnectTo(_conn.Profile, n.Bssid);
        Log.Write($"manual connect -> {_s.NameOf(n.Bssid)} (rc={rc})");
    }

    void Pin(Bss n)
    {
        _s.PinnedBssid = n.Bssid;
        _s.PinnedSsid = n.Ssid;
        _s.Save();
        Log.Write($"pinned {_s.NameOf(n.Bssid)}");
        if (_conn?.Bssid != n.Bssid) Connect(n);
        UpdateIcon();
    }

    // ---------- speed test ----------

    async Task FindFastestAsync()
    {
        if (_conn == null) { Notify("Not connected", "Connect to Wi-Fi first."); return; }
        _busy = true;
        _testCts = new CancellationTokenSource();
        var ct = _testCts.Token;
        var profile = _conn.Profile;
        var results = new Dictionary<Bss, double>();
        try
        {
            SetIcon(IconState.Busy, 100, "Scanning for nodes…");
            _wlan.Scan();
            await Task.Delay(4000, ct);
            var cands = Visible(_wlan.GetBssList()).Where(b => b.Quality >= _s.MinSignal).ToList();
            if (cands.Count == 0) { Notify("No nodes found", $"Nothing above {_s.MinSignal}% signal."); return; }
            // test the node we're on first, so a single-node result costs no reconnect
            cands = cands.OrderByDescending(c => c.Bssid == _conn?.Bssid).ToList();
            Log.Write($"speed test: {cands.Count} node(s): {string.Join(", ", cands.Select(c => $"{_s.NameOf(c.Bssid)} {c.Quality}%"))}");

            for (int i = 0; i < cands.Count; i++)
            {
                var c = cands[i];
                var name = _s.NameOf(c.Bssid);
                _testingBssid = c.Bssid;
                SetIcon(IconState.Busy, c.Quality, $"Testing {name} ({i + 1}/{cands.Count})…");
                if (!await SwitchAndWaitAsync(profile, c.Bssid, ct)) { Log.Write($"  {name}: could not connect, skipped"); continue; }
                var r = await SpeedProbe.RunAsync(_s.TestUrl, _s.TestSeconds, _s.TestStreams, ct);
                results[c] = r.Mbps;
                _s.LastMbps[c.Bssid] = r.Mbps;
                Log.Write($"  {name}: {r.Mbps:0} Mbps, gateway ping {r.PingMs:0.#} ms, signal {c.Quality}% {c.Band} ch{c.Channel}");
            }
            if (results.Count == 0) { Notify("Speed test failed", "Could not test any node. See the log."); return; }

            var best = results.MaxBy(kv => kv.Value).Key;
            _s.PinnedBssid = best.Bssid;
            _s.PinnedSsid = best.Ssid;
            _s.LastTest = DateTime.Now;
            _s.Save();
            await SwitchAndWaitAsync(profile, best.Bssid, ct);
            var summary = string.Join("  ·  ", results.OrderByDescending(kv => kv.Value).Select(kv => $"{_s.NameOf(kv.Key.Bssid)} {kv.Value:0}"));
            Log.Write($"speed test done; pinned {_s.NameOf(best.Bssid)}");
            Notify($"Pinned {_s.NameOf(best.Bssid)} — {results[best]:0} Mbps", summary + " Mbps");
        }
        catch (OperationCanceledException) { Log.Write("speed test cancelled"); }
        catch (Exception ex) { Log.Write($"speed test error: {ex.Message}"); Notify("Speed test error", ex.Message); }
        finally
        {
            _busy = false;
            _testingBssid = null;
            _lastPinAttempt = DateTime.Now;
            _testCts = null;
            Poll();
        }
    }

    /// <summary>Connect to a BSSID and wait until associated and the gateway answers.</summary>
    async Task<bool> SwitchAndWaitAsync(string profile, string bssid, CancellationToken ct)
    {
        if (_wlan.GetConnection()?.Bssid != bssid)
        {
            _wlan.ConnectTo(profile, bssid);
            var until = DateTime.Now.AddSeconds(20);
            while (_wlan.GetConnection()?.Bssid != bssid)
            {
                if (DateTime.Now > until) return false;
                await Task.Delay(500, ct);
            }
        }
        for (int i = 0; i < 20; i++)   // up to ~10 s for the network to come back
        {
            if (await SpeedProbe.GatewayPingAsync() >= 0) return true;
            await Task.Delay(500, ct);
        }
        return false;
    }

    // ---------- flyout ----------

    void ToggleFlyout()
    {
        if (_fly.Visible) { _fly.HideFlyout(); return; }
        if ((DateTime.Now - _fly.HiddenAt).TotalMilliseconds < 300) return;   // the click that just closed it
        _fly.Apply(Model(), force: true);
        _fly.ShowNear(Cursor.Position);
        _ = RefreshNodesAsync();
    }

    public FlyoutModel Model()
    {
        var c = _conn;
        var cur = c != null ? _nodes.FirstOrDefault(n => n.Bssid == c.Bssid) : null;
        var state = _busy ? IconState.Busy : c == null ? IconState.Disconnected
                  : _s.PinnedBssid == null || c.Bssid == _s.PinnedBssid ? IconState.Pinned : IconState.Other;
        string status = c == null ? "Not connected" : _s.NameOf(c.Bssid);
        string detail = c == null ? "Waiting for Wi-Fi…"
                      : $"{(cur != null ? $"{cur.Band} ch{cur.Channel}  ·  {cur.Rssi} dBm  ·  " : "")}link {c.RxMbps} Mbps";
        var nodes = _nodes.Select(n => new NodeVm(n.Bssid, _s.NumberOf(n.Bssid), _s.NameOf(n.Bssid),
                        $"{n.Quality}%  ·  {n.Band} ch{n.Channel}" + (_s.LastMbps.TryGetValue(n.Bssid, out var m) ? $"  ·  {m:0} Mbps" : ""),
                        n.Bssid == c?.Bssid, n.Bssid == _s.PinnedBssid, n.Bssid == _testingBssid)).ToList();
        string info = _s.LastTest is DateTime t ? $"Last speed test {t:ddd HH:mm}" : "No speed test yet";
        return new FlyoutModel(status, detail, c?.Ssid ?? _s.PinnedSsid ?? "", state, TrayIcons.Level(c?.Quality ?? 0), _scanning, nodes, _busy, _busyText,
                               _s.KeepPinned, _s.PinnedBssid != null, _s.SkipTwoPointFour, AutostartEnabled, info);
    }

    // IFlyoutActions
    public void Connect(string bssid) { var n = _nodes.FirstOrDefault(x => x.Bssid == bssid); if (n != null) Connect(n); }
    public void Pin(string bssid) { var n = _nodes.FirstOrDefault(x => x.Bssid == bssid); if (n != null) Pin(n); }
    public void Unpin() { _s.PinnedBssid = null; _s.Save(); Log.Write("unpinned"); UpdateIcon(); }
    public async void FindFastest() => await FindFastestAsync();
    public void CancelTest() => _testCts?.Cancel();
    public async void Rescan() => await RefreshNodesAsync();
    public void SetKeepPinned(bool on) { _s.KeepPinned = on; _s.Save(); UpdateIcon(); }
    public void SetSkip24(bool on) { _s.SkipTwoPointFour = on; _s.Save(); _ = RefreshNodesAsync(); }
    public void SetAutostart(bool on) { if (on != AutostartEnabled) ToggleAutostart(); UpdateIcon(); }
    public void OpenLog() { _fly.HideFlyout(); Open(Log.FilePath); }
    public void OpenSettings() { _fly.HideFlyout(); _s.Save(); Open(Path.Combine(Settings.Dir, "settings.json")); }
    public void Quit() => ExitThread();

    public void Rename(string bssid)
    {
        _fly.HideFlyout();
        var name = Prompt.Show("Rename node", $"Name for {bssid}:", _s.NameOf(bssid) == bssid ? "" : _s.NameOf(bssid));
        if (name == null) return;
        if (string.IsNullOrWhiteSpace(name)) _s.Names.Remove(bssid); else _s.Names[bssid] = name.Trim();
        _s.Save();
        UpdateIcon();
    }

    void Notify(string title, string text) => _ni.ShowBalloonTip(5000, title, text, ToolTipIcon.Info);

    static void Open(string path)
    {
        if (!File.Exists(path)) File.WriteAllText(path, "");
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
    }

    static bool AutostartEnabled
    {
        get { using var k = Registry.CurrentUser.OpenSubKey(RunKey); return k?.GetValue("MeshPilot") != null; }
    }

    static void ToggleAutostart()
    {
        using var k = Registry.CurrentUser.CreateSubKey(RunKey);
        if (k.GetValue("MeshPilot") != null) k.DeleteValue("MeshPilot");
        else k.SetValue("MeshPilot", $"\"{Environment.ProcessPath}\"");
    }

    protected override void ExitThreadCore()
    {
        Log.Write("MeshPilot exiting");
        _testCts?.Cancel();
        _poll.Stop(); _scan.Stop();
        _fly.Dispose();
        _ni.Visible = false;
        _ni.Dispose();
        _wlan.Dispose();
        base.ExitThreadCore();
    }
}

/// <summary>Minimal text-input dialog.</summary>
static class Prompt
{
    public static string? Show(string title, string label, string value)
    {
        using var f = new Form { Text = title, FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterScreen,
                                 MinimizeBox = false, MaximizeBox = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                                 Padding = new Padding(12), TopMost = true, ShowInTaskbar = false };
        var lay = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Fill };
        var tb = new TextBox { Text = value, Width = 260 };
        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, AutoSize = true };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
        lay.Controls.Add(new Label { Text = label, AutoSize = true }, 0, 0); lay.SetColumnSpan(lay.GetControlFromPosition(0, 0)!, 2);
        lay.Controls.Add(tb, 0, 1); lay.SetColumnSpan(tb, 2);
        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill };
        buttons.Controls.Add(cancel); buttons.Controls.Add(ok);
        lay.Controls.Add(buttons, 0, 2); lay.SetColumnSpan(buttons, 2);
        f.Controls.Add(lay);
        f.AcceptButton = ok; f.CancelButton = cancel;
        return f.ShowDialog() == DialogResult.OK ? tb.Text : null;
    }
}
