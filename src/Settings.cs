using System.Text.Json;

namespace MeshPilot;

public sealed class Settings
{
    /// <summary>Access point to stay on. Null = let Windows decide.</summary>
    public string? PinnedBssid { get; set; }
    /// <summary>SSID of the pinned node; pinning is ignored on other networks.</summary>
    public string? PinnedSsid { get; set; }
    /// <summary>Move back to the pinned node when Windows roams away.</summary>
    public bool KeepPinned { get; set; } = true;
    /// <summary>Only switch to a node if its signal is at least this (0-100).</summary>
    public int MinSignal { get; set; } = 40;
    /// <summary>Only consider 5/6 GHz access points.</summary>
    public bool SkipTwoPointFour { get; set; } = true;
    /// <summary>File downloaded during the speed test. A LAN URL measures Wi-Fi + mesh only.</summary>
    public string TestUrl { get; set; } = "https://speed.cloudflare.com/__down?bytes=25000000";
    public int TestSeconds { get; set; } = 6;
    public int TestStreams { get; set; } = 4;
    /// <summary>Custom device names keyed by device key (first 5 octets of the radio MAC).</summary>
    public Dictionary<string, string> Names { get; set; } = new();
    /// <summary>Device keys in the order they were first seen (drives the stable numbering).</summary>
    public List<string> DeviceOrder { get; set; } = new();
    /// <summary>Last measured speed per radio BSSID (Mbps), for display.</summary>
    public Dictionary<string, double> LastMbps { get; set; } = new();
    public DateTime? LastTest { get; set; }

    /// <summary>Device key of the main router (detected at runtime from the gateway MAC).</summary>
    [System.Text.Json.Serialization.JsonIgnore] public string? MainKey { get; set; }

    /// <summary>Radios of one mesh device have consecutive MACs: group them by the first 5 octets.</summary>
    public static string DeviceKey(string bssid) => bssid.Length >= 14 ? bssid[..14] : bssid;

    /// <summary>Main node first, then the other nodes in first-seen order.</summary>
    List<string> OrderedDevices()
    {
        var list = DeviceOrder.Where(k => k != MainKey).ToList();
        if (MainKey != null && DeviceOrder.Contains(MainKey)) list.Insert(0, MainKey);
        return list;
    }

    void Track(string key)
    {
        if (DeviceOrder.Contains(key)) return;
        DeviceOrder.Add(key);
        Save();
    }

    public int DeviceNumber(string key) { Track(key); return OrderedDevices().IndexOf(key) + 1; }

    public string DefaultName(string key)
    {
        Track(key);
        // vendor-neutral: the node wired to the internet is the main node, the rest are numbered nodes
        return key == MainKey ? "Main node" : $"Node {DeviceNumber(key)}";
    }

    public string DeviceName(string key) => Names.TryGetValue(key, out var n) ? n : DefaultName(key);

    // ---- persistence ----
    public static string Dir { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MeshPilot");
    static string FilePath => Path.Combine(Dir, "settings.json");
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var st = JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new();
                foreach (var k in st.Names.Keys.Where(k => k.Length > 14).ToList()) st.Names.Remove(k);   // v0.1 per-radio names
                return st;
            }
        }
        catch (Exception ex) { Log.Write($"settings unreadable, using defaults: {ex.Message}"); }
        return new();
    }

    public void Save()
    {
        Directory.CreateDirectory(Dir);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json));
    }
}

public static class Log
{
    public static string FilePath => Path.Combine(Settings.Dir, "meshpilot.log");
    static readonly object Gate = new();

    public static void Write(string msg)
    {
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(Settings.Dir);
                var fi = new FileInfo(FilePath);
                if (fi.Exists && fi.Length > 256 * 1024)   // keep it small: trim to the last ~half
                {
                    var lines = File.ReadAllLines(FilePath);
                    File.WriteAllLines(FilePath, lines.Skip(lines.Length / 2));
                }
                File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {msg}{Environment.NewLine}");
            }
            catch { /* logging must never crash the app */ }
        }
    }
}
