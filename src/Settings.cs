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
    /// <summary>Friendly names keyed by BSSID.</summary>
    public Dictionary<string, string> Names { get; set; } = new();
    /// <summary>Last measured speed per BSSID (Mbps), for display.</summary>
    public Dictionary<string, double> LastMbps { get; set; } = new();
    public DateTime? LastTest { get; set; }

    /// <summary>Stable number per node (1, 2, …), assigned the first time a BSSID is seen.</summary>
    public Dictionary<string, int> Numbers { get; set; } = new();

    public string NameOf(string bssid) => Names.TryGetValue(bssid, out var n) ? n : $"Node {NumberOf(bssid)}";

    public int NumberOf(string bssid)
    {
        if (Numbers.TryGetValue(bssid, out var n)) return n;
        Numbers[bssid] = n = Numbers.Count == 0 ? 1 : Numbers.Values.Max() + 1;
        Save();
        return n;
    }

    // ---- persistence ----
    public static string Dir { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MeshPilot");
    static string FilePath => Path.Combine(Dir, "settings.json");
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static Settings Load()
    {
        try { if (File.Exists(FilePath)) return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new(); }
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
