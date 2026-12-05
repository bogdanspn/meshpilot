using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace MeshPilot;

public sealed record ProbeResult(double Mbps, double PingMs);

/// <summary>Measures download throughput and gateway latency on the current connection.</summary>
public static class SpeedProbe
{
    static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.Zero,          // fresh connections each test
        MaxConnectionsPerServer = 16,
    }) { Timeout = Timeout.InfiniteTimeSpan };

    public static async Task<ProbeResult> RunAsync(string url, int seconds, int streams, CancellationToken ct)
    {
        double ping = await GatewayPingAsync();
        long total = 0, atWarmup = -1;
        var sw = Stopwatch.StartNew();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(seconds + 1));   // 1 s warm-up is excluded from the result
        double warmupAt = 0;

        // Each stream keeps re-requesting the file until the timed window ends
        // (Cloudflare caps a single response at ~25 MB, far less than a 6 s download).
        async Task One(int i)
        {
            var buf = new byte[256 * 1024];
            var sep = url.Contains('?') ? '&' : '?';
            for (int round = 0; !cts.IsCancellationRequested; round++)
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, $"{url}{sep}mp={Environment.TickCount64}{i}{round}");
                req.Headers.CacheControl = new() { NoCache = true, NoStore = true };
                req.Headers.UserAgent.ParseAdd("MeshPilot/0.1");
                using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
                resp.EnsureSuccessStatusCode();
                await using var s = await resp.Content.ReadAsStreamAsync(cts.Token);
                int n;
                while ((n = await s.ReadAsync(buf, cts.Token)) > 0)
                {
                    long now = Interlocked.Add(ref total, n);
                    if (atWarmup < 0 && sw.Elapsed.TotalSeconds >= 1 &&
                        Interlocked.CompareExchange(ref atWarmup, now, -1) == -1) warmupAt = sw.Elapsed.TotalSeconds;
                }
            }
        }

        try { await Task.WhenAll(Enumerable.Range(0, streams).Select(One)); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { /* normal end of the timed window */ }

        double elapsed = sw.Elapsed.TotalSeconds - warmupAt;
        long bytes = atWarmup < 0 ? total : total - atWarmup;
        double mbps = elapsed > 0.5 ? bytes * 8 / elapsed / 1e6 : 0;
        return new ProbeResult(Math.Round(mbps), ping);
    }

    /// <summary>Average of 4 pings to the Wi-Fi default gateway; -1 if unreachable.</summary>
    public static async Task<double> GatewayPingAsync()
    {
        var gw = Gateway();
        if (gw == null) return -1;
        using var p = new Ping();
        var times = new List<long>();
        for (int i = 0; i < 4; i++)
        {
            try { var r = await p.SendPingAsync(gw, 1000); if (r.Status == IPStatus.Success) times.Add(r.RoundtripTime); }
            catch { }
        }
        return times.Count == 0 ? -1 : times.Average();
    }

    public static System.Net.IPAddress? Gateway() =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 && n.OperationalStatus == OperationalStatus.Up)
            .SelectMany(n => n.GetIPProperties().GatewayAddresses)
            .Select(g => g.Address)
            .FirstOrDefault(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && !a.Equals(System.Net.IPAddress.Any));

    /// <summary>MAC address of the default gateway (the main router), via ARP. Null if unknown.</summary>
    public static string? GatewayMac()
    {
        var gw = Gateway();
        if (gw == null) return null;
        var mac = new byte[6];
        int len = mac.Length;
        if (SendARP(BitConverter.ToInt32(gw.GetAddressBytes(), 0), 0, mac, ref len) != 0 || len < 6) return null;
        return string.Join(":", mac.Select(b => b.ToString("x2")));
    }

    [DllImport("iphlpapi.dll")] static extern int SendARP(int destIp, int srcIp, byte[] mac, ref int len);
}
