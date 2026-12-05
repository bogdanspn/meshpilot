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
    // Reading the BSSID or scanning counts as location use in Windows, so nothing polls in the background:
    // _poll only runs while the flyout is open; otherwise we react to WLAN notifications.
    readonly System.Windows.Forms.Timer _poll = new() { Interval = 3000 };
    readonly System.Windows.Forms.Timer _settle = new() { Interval = 1200 };          // debounce connect/roam bursts
    readonly System.Windows.Forms.Timer _retry = new() { Interval = 120_000 };        // re-check pin while off the pinned radio
    readonly System.Windows.Forms.Timer _fallback = new() { Interval = 60_000 };      // only if notifications are unavailable
    readonly Control _ui = new();

    List<Bss> _nodes = new();
    Connection? _conn;
    string? _lastBssid;
    bool _busy, _scanning;
    string? _testingBssid;
    DateTime _lastPinAttempt = DateTime.MinValue;
    // scan budget: reuse a recent scan where slightly old data is fine, back off while the pinned radio is missing
    const int RetryMinMs = 120_000, RetryMaxMs = 30 * 60_000;
    static readonly TimeSpan ScanReuse = TimeSpan.FromSeconds(30);
    int _retryMs = RetryMinMs;
    DateTime _lastScan = DateTime.MinValue;
    List<Bss> _lastAll = new();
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

        _s.MainKey = SpeedProbe.GatewayMac() is string gm ? Settings.DeviceKey(gm) : null;
        _ui.CreateControl();
        _poll.Tick += (_, _) => { if (_fly.Visible) Poll(); else _poll.Stop(); };
        _settle.Tick += (_, _) => { _settle.Stop(); Poll(); };
        _retry.Tick += (_, _) => { _retry.Stop(); Poll(); };
        _fallback.Tick += (_, _) => Poll();
        _wlan.Notification += OnWlanNotification;
        bool events = _wlan.StartNotifications();
        if (!events) _fallback.Start();
        Poll();
        _ = RefreshNodesAsync();
        Log.Write($"MeshPilot started; pinned={_s.PinnedBssid ?? "none"} keepPinned={_s.KeepPinned} events={(events ? "on" : "off, polling every 60 s")}");
    }

    /// <summary>"Node 2 2.4 GHz": device name plus band of the radio.</summary>
    string Label(string bssid)
    {
        var name = _s.DeviceName(Settings.DeviceKey(bssid));
        var b = _nodes.FirstOrDefault(n => n.Bssid == bssid);
        return b != null ? $"{name} {b.Band}" : name;
    }

    // ---------- WLAN events ----------

    void OnWlanNotification(uint source, int code, uint value)
    {
        if (_ui.IsDisposed) return;
        _ui.BeginInvoke(() =>
        {
            if (source == Wlan.SourceMsm && code == Wlan.MsmSignalQuality)
            {
                // signal changes arrive with the new quality: update without touching the BSSID
                if (_conn != null && Math.Abs(_conn.Quality - (int)value) >= 3) { _conn = _conn with { Quality = (int)value }; UpdateIcon(); }
                return;
            }
            bool changed = (source == Wlan.SourceAcm && code is Wlan.AcmConnectionComplete or Wlan.AcmDisconnected)
                        || (source == Wlan.SourceMsm && code is Wlan.MsmConnected or Wlan.MsmRoamingEnd or Wlan.MsmDisconnected);
            if (changed) { _settle.Stop(); _settle.Start(); }   // one Poll after the burst settles
        });
    }

    // ---------- state ----------

    void Poll()
    {
        _conn = _wlan.GetConnection();
        if (_conn?.Bssid != _lastBssid)
        {
            if (_lastBssid != null && _conn != null)
            {
                Log.Write($"roam: {Label(_lastBssid)} -> {Label(_conn.Bssid)}");
                if (!_busy && _lastBssid == _s.PinnedBssid && _s.KeepPinned)
                    Notify($"Windows moved you to {Label(_conn.Bssid)}", "Moving back to the pinned radio\u2026");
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
        if (_conn == null) { SetIcon(IconState.Disconnected, 0, "MeshPilot: not connected"); return; }
        var node = _nodes.FirstOrDefault(n => n.Bssid == _conn.Bssid);
        var state = _s.PinnedBssid == null || _conn.Bssid == _s.PinnedBssid ? IconState.Pinned : IconState.Other;
        var band = node != null ? $"\n{node.Band}, channel {node.Channel}" : "";
        SetIcon(state, _conn.Quality, $"{Label(_conn.Bssid)}{band}\nSignal {_conn.Quality}%, link {_conn.RxMbps} Mbps");
    }

    void SetIcon(IconState st, int q, string tip)
    {
        _ni.Icon = TrayIcons.Get(st, q);
        _ni.Text = tip.Length > 127 ? tip[..127] : tip;
        if (_busy) { _busyText = tip; if (_fly.Visible) _fly.Apply(Model()); }
    }

    /// <summary>Scan (about 4 s), or reuse the last result if it's under 30 s old and a fresh one isn't required.</summary>
    async Task<List<Bss>> ScanAsync(bool fresh, CancellationToken ct = default)
    {
        if (!fresh && DateTime.Now - _lastScan < ScanReuse) return _lastAll;
        _wlan.Scan();
        await Task.Delay(4000, ct);
        _lastAll = _wlan.GetBssList();
        _lastScan = DateTime.Now;
        return _lastAll;
    }

    async Task RefreshNodesAsync(bool fresh = false)
    {
        if (_busy || _scanning) return;
        bool reuse = !fresh && DateTime.Now - _lastScan < ScanReuse;
        if (!reuse) { _scanning = true; UpdateIcon(); }
        try
        {
            var all = await ScanAsync(fresh);
            _s.MainKey = SpeedProbe.GatewayMac() is string gm ? Settings.DeviceKey(gm) : _s.MainKey;
            _nodes = Visible(all);
        }
        finally { _scanning = false; UpdateIcon(); }
    }

    void ResetBackoff() { _retryMs = RetryMinMs; _retry.Stop(); }

    /// <summary>Access points broadcasting the SSID we're on (or pinned to), de-duplicated, strongest first.</summary>
    List<Bss> Visible(List<Bss> all)
    {
        var ssid = _conn?.Ssid ?? _s.PinnedSsid;
        return all.Where(b => b.Ssid == ssid && !(_s.SkipTwoPointFour && b.Band == "2.4 GHz"))
                  .GroupBy(b => b.Bssid).Select(g => g.OrderByDescending(x => x.Quality).First())
                  .OrderBy(b => _s.DeviceNumber(Settings.DeviceKey(b.Bssid))).ThenByDescending(b => b.FreqMHz).ToList();
    }

    // ---------- keep pinned ----------

    async Task ReturnToPinnedAsync()
    {
        if (_conn == null) return;
        if (_s.PinnedBssid == null || _conn.Bssid == _s.PinnedBssid) { ResetBackoff(); return; }
        if (_s.PinnedSsid != null && _conn.Ssid != _s.PinnedSsid) return;           // different network: leave it alone
        if (DateTime.Now - _lastPinAttempt < TimeSpan.FromSeconds(45)) { _retry.Stop(); _retry.Interval = 46_000; _retry.Start(); return; }   // cooldown, never flap
        _lastPinAttempt = DateTime.Now;

        _nodes = Visible(await ScanAsync(fresh: false));
        var target = _nodes.FirstOrDefault(n => n.Bssid == _s.PinnedBssid);
        if (target == null || target.Quality < _s.MinSignal)
        {
            // look again later, backing off 2, 4, 8 ... up to 30 minutes while the pinned radio stays missing
            _retry.Stop(); _retry.Interval = _retryMs; _retry.Start();
            Log.Write((target == null ? $"on {Label(_conn.Bssid)}; pinned radio not visible" : $"on {Label(_conn.Bssid)}; pinned at {target.Quality}% < {_s.MinSignal}%")
                      + $", staying; next check in {_retryMs / 60_000} min");
            _retryMs = Math.Min(_retryMs * 2, RetryMaxMs);
            return;
        }
        int rc = _wlan.ConnectTo(_conn.Profile, target.Bssid);
        ResetBackoff();
        Log.Write($"on {Label(_conn.Bssid)}; pinned visible at {target.Quality}% -> reconnecting (rc={rc})");
    }

    void Connect(Bss n)
    {
        if (_conn == null) return;
        _lastPinAttempt = DateTime.Now;   // don't let keep-pinned fight a manual choice immediately
        int rc = _wlan.ConnectTo(_conn.Profile, n.Bssid);
        Log.Write($"manual connect -> {Label(n.Bssid)} (rc={rc})");
    }

    void Pin(Bss n)
    {
        _s.PinnedBssid = n.Bssid;
        _s.PinnedSsid = n.Ssid;
        _s.Save();
        ResetBackoff();
        Log.Write($"pinned {Label(n.Bssid)}");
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
            SetIcon(IconState.Busy, 100, "Scanning\u2026");
            var cands = Visible(await ScanAsync(fresh: true, ct)).Where(b => b.Quality >= _s.MinSignal).ToList();
            if (cands.Count == 0) { Notify("No nodes found", $"Nothing above {_s.MinSignal}% signal."); return; }
            // test the node we're on first, so a single-node result costs no reconnect
            cands = cands.OrderByDescending(c => c.Bssid == _conn?.Bssid).ToList();
            Log.Write($"speed test: {cands.Count} node(s): {string.Join(", ", cands.Select(c => $"{Label(c.Bssid)} {c.Quality}%"))}");

            for (int i = 0; i < cands.Count; i++)
            {
                var c = cands[i];
                var name = Label(c.Bssid);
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
            var summary = string.Join(", ", results.OrderByDescending(kv => kv.Value).Select(kv => $"{Label(kv.Key.Bssid)} {kv.Value:0} Mbps"));
            Log.Write($"speed test done; pinned {Label(best.Bssid)}");
            Notify($"Pinned {Label(best.Bssid)}: {results[best]:0} Mbps", summary);
        }
        catch (OperationCanceledException) { Log.Write("speed test cancelled"); }
        catch (Exception ex) { Log.Write($"speed test error: {ex.Message}"); Notify("Speed test error", ex.Message); }
        finally { EndBusy(); }
    }

    void EndBusy()
    {
        _busy = false;
        _testingBssid = null;
        _lastPinAttempt = DateTime.Now;
        _testCts = null;
        Poll();
    }

    /// <summary>Speed-test one radio, then go back to where we were.</summary>
    async Task TestRadioAsync(string bssid)
    {
        if (_conn == null || _busy) return;
        var back = _conn.Bssid;
        var profile = _conn.Profile;
        _busy = true;
        _testCts = new CancellationTokenSource();
        var ct = _testCts.Token;
        try
        {
            _testingBssid = bssid;
            var name = Label(bssid);
            var q = _nodes.FirstOrDefault(n => n.Bssid == bssid)?.Quality ?? 0;
            SetIcon(IconState.Busy, q, $"Testing {name}\u2026");
            if (!await SwitchAndWaitAsync(profile, bssid, ct)) { Log.Write($"test {name}: could not connect"); Notify("Could not connect", name); return; }
            var r = await SpeedProbe.RunAsync(_s.TestUrl, _s.TestSeconds, _s.TestStreams, ct);
            _s.LastMbps[bssid] = r.Mbps;
            _s.Save();
            Log.Write($"test {name}: {r.Mbps:0} Mbps, gateway ping {r.PingMs:0.#} ms, signal {q}%");
            if (back != bssid) await SwitchAndWaitAsync(profile, back, ct);
            Notify($"{name}: {r.Mbps:0} Mbps", $"Gateway ping {r.PingMs:0.#} ms, signal {q}%");
        }
        catch (OperationCanceledException) { Log.Write("speed test cancelled"); if (_wlan.GetConnection()?.Bssid != back) _wlan.ConnectTo(profile, back); }
        catch (Exception ex) { Log.Write($"speed test error: {ex.Message}"); Notify("Speed test error", ex.Message); }
        finally { EndBusy(); }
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
        Poll();
        _fly.Apply(Model(), force: true);
        _fly.ShowNear(Cursor.Position);
        _poll.Start();
        _ = RefreshNodesAsync();
    }

    public FlyoutModel Model()
    {
        var c = _conn;
        var cur = c != null ? _nodes.FirstOrDefault(n => n.Bssid == c.Bssid) : null;
        var state = _busy ? IconState.Busy : c == null ? IconState.Disconnected
                  : _s.PinnedBssid == null || c.Bssid == _s.PinnedBssid ? IconState.Pinned : IconState.Other;
        string status = c == null ? "Not connected" : _s.DeviceName(Settings.DeviceKey(c.Bssid));
        string detail = c == null ? "Waiting for Wi-Fi…"
                      : (cur != null ? $"{cur.Band} ch{cur.Channel}\t{cur.Rssi} dBm\t" : "") + $"link {c.RxMbps} Mbps";
        var devices = _nodes.GroupBy(n => Settings.DeviceKey(n.Bssid))
            .Select(g => new DeviceVm(g.Key, _s.DeviceNumber(g.Key), _s.DeviceName(g.Key), g.Any(n => n.Bssid == c?.Bssid),
                g.Select(n => new RadioVm(n.Bssid, n.Band, n.Channel, n.Quality,
                                          _s.LastMbps.TryGetValue(n.Bssid, out var m) ? m : null, n.Quality < _s.MinSignal,
                                          n.Bssid == c?.Bssid, n.Bssid == _s.PinnedBssid, n.Bssid == _testingBssid)).ToList()))
            .OrderBy(d => d.Number).ToList();
        string info = _s.LastTest is DateTime t ? $"Last speed test {t:ddd HH:mm}" : "No speed test yet";
        return new FlyoutModel(status, detail, c?.Ssid ?? _s.PinnedSsid ?? "", state, TrayIcons.Level(c?.Quality ?? 0), _scanning, devices, _busy, _busyText,
                               _s.KeepPinned, _s.PinnedBssid != null, _s.SkipTwoPointFour, AutostartEnabled, info);
    }

    // IFlyoutActions
    public void Connect(string bssid) { var n = _nodes.FirstOrDefault(x => x.Bssid == bssid); if (n != null) Connect(n); }
    public void Pin(string bssid) { var n = _nodes.FirstOrDefault(x => x.Bssid == bssid); if (n != null) Pin(n); }
    public void Unpin() { _s.PinnedBssid = null; _s.Save(); ResetBackoff(); Log.Write("unpinned"); UpdateIcon(); }
    public async void FindFastest() => await FindFastestAsync();
    public void CancelTest() => _testCts?.Cancel();
    public async void Rescan() => await RefreshNodesAsync(fresh: true);
    public void SetKeepPinned(bool on) { _s.KeepPinned = on; _s.Save(); ResetBackoff(); UpdateIcon(); }
    public void SetSkip24(bool on) { _s.SkipTwoPointFour = on; _s.Save(); _nodes = Visible(_lastAll); UpdateIcon(); }
    public void SetAutostart(bool on) { if (on != AutostartEnabled) ToggleAutostart(); UpdateIcon(); }
    public void OpenLog() { _fly.HideFlyout(); Open(Log.FilePath); }
    public void OpenSettings() { _fly.HideFlyout(); _s.Save(); Open(Path.Combine(Settings.Dir, "settings.json")); }
    public void Quit() => ExitThread();

    public void Rename(string deviceKey, string name)
    {
        if (string.IsNullOrWhiteSpace(name)) _s.Names.Remove(deviceKey); else _s.Names[deviceKey] = name.Trim();
        _s.Save();
        Log.Write($"renamed {deviceKey} -> {_s.DeviceName(deviceKey)}");
        UpdateIcon();
    }

    public async void TestRadio(string bssid) => await TestRadioAsync(bssid);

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
        _poll.Stop(); _settle.Stop(); _retry.Stop(); _fallback.Stop();
        _wlan.Notification -= OnWlanNotification;
        _fly.Dispose();
        _ni.Visible = false;
        _ni.Dispose();
        _wlan.Dispose();
        base.ExitThreadCore();
    }
}
