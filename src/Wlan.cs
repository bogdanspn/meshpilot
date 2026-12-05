using System.Runtime.InteropServices;
using System.Text;

namespace MeshPilot;

/// <summary>A single access point (BSSID) seen in a scan.</summary>
public sealed record Bss(string Bssid, string Ssid, int Rssi, int Quality, int FreqMHz)
{
    public string Band => FreqMHz >= 5925 ? "6 GHz" : FreqMHz >= 4900 ? "5 GHz" : "2.4 GHz";
    public int Channel => FreqMHz switch
    {
        2484 => 14,
        < 2500 => (FreqMHz - 2407) / 5,
        >= 5925 => (FreqMHz - 5950) / 5,
        _ => (FreqMHz - 5000) / 5,
    };
}

/// <summary>The current Wi-Fi connection.</summary>
public sealed record Connection(string Ssid, string Bssid, string Profile, int Quality, int RxMbps, int TxMbps);

/// <summary>Thin wrapper over the native Windows WLAN API (wlanapi.dll).</summary>
public sealed class Wlan : IDisposable
{
    readonly IntPtr _h;
    public Guid Interface { get; }

    public Wlan()
    {
        Check(WlanOpenHandle(2, IntPtr.Zero, out _, out _h), "WlanOpenHandle");
        Check(WlanEnumInterfaces(_h, IntPtr.Zero, out var list), "WlanEnumInterfaces");
        try
        {
            if (Marshal.ReadInt32(list) < 1) throw new InvalidOperationException("No Wi-Fi adapter found.");
            var gb = new byte[16];
            Marshal.Copy(list + 8, gb, 0, 16);   // first WLAN_INTERFACE_INFO.InterfaceGuid
            Interface = new Guid(gb);
        }
        finally { WlanFreeMemory(list); }
    }

    public void Scan()
    {
        var g = Interface;
        WlanScan(_h, ref g, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
    }

    public List<Bss> GetBssList()
    {
        var g = Interface;
        var result = new List<Bss>();
        if (WlanGetNetworkBssList(_h, ref g, IntPtr.Zero, 1 /*infrastructure*/, false, IntPtr.Zero, out var p) != 0) return result;
        try
        {
            int n = Marshal.ReadInt32(p, 4);
            int size = Marshal.SizeOf<WLAN_BSS_ENTRY>();
            for (int i = 0; i < n; i++)
            {
                var e = Marshal.PtrToStructure<WLAN_BSS_ENTRY>(p + 8 + i * size);
                var ssid = Encoding.UTF8.GetString(e.dot11Ssid.ucSSID, 0, (int)Math.Min(e.dot11Ssid.uSSIDLength, 32));
                result.Add(new Bss(Mac(e.dot11Bssid), ssid, e.lRssi, (int)e.uLinkQuality, (int)(e.ulChCenterFrequency / 1000)));
            }
        }
        finally { WlanFreeMemory(p); }
        return result;
    }

    public Connection? GetConnection()
    {
        var g = Interface;
        if (WlanQueryInterface(_h, ref g, 7 /*current_connection*/, IntPtr.Zero, out _, out var p, IntPtr.Zero) != 0) return null;
        try
        {
            var a = Marshal.PtrToStructure<WLAN_CONNECTION_ATTRIBUTES>(p);
            if (a.isState != 1 /*connected*/) return null;
            var s = a.assoc;
            var ssid = Encoding.UTF8.GetString(s.dot11Ssid.ucSSID, 0, (int)Math.Min(s.dot11Ssid.uSSIDLength, 32));
            return new Connection(ssid, Mac(s.dot11Bssid), a.strProfileName, (int)s.wlanSignalQuality,
                                  (int)(s.ulRxRate / 1000), (int)(s.ulTxRate / 1000));
        }
        finally { WlanFreeMemory(p); }
    }

    /// <summary>Connect using a saved profile, restricted to one specific access point.</summary>
    public int ConnectTo(string profile, string bssid)
    {
        var mac = bssid.Split(':').Select(x => Convert.ToByte(x, 16)).ToArray();
        // DOT11_BSSID_LIST: NDIS_OBJECT_HEADER{Type=0x80,Revision=1,Size=18}, uNumOfEntries=1, uTotalNumOfEntries=1, MAC
        var b = new byte[32];
        b[0] = 0x80; b[1] = 1; b[2] = 18; b[4] = 1; b[8] = 1;
        Array.Copy(mac, 0, b, 12, 6);
        var buf = Marshal.AllocHGlobal(b.Length);
        try
        {
            Marshal.Copy(b, 0, buf, b.Length);
            var cp = new WLAN_CONNECTION_PARAMETERS { wlanConnectionMode = 0, strProfile = profile, pDesiredBssidList = buf, dot11BssType = 1 };
            var g = Interface;
            return WlanConnect(_h, ref g, ref cp, IntPtr.Zero);
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    /// <summary>
    /// Raised (on a WLAN worker thread) for ACM/MSM notifications: (source, code, value).
    /// value carries the signal quality for MSM signal_quality_change, otherwise 0.
    /// Event-driven updates avoid polling the BSSID, which Windows counts as location use.
    /// </summary>
    public event Action<uint, int, uint>? Notification;
    NotificationCallback? _cb;   // keep the delegate alive while registered

    public const uint SourceAcm = 0x08, SourceMsm = 0x10;
    public const int AcmConnectionComplete = 10, AcmDisconnected = 21;
    public const int MsmConnected = 4, MsmRoamingEnd = 6, MsmSignalQuality = 8, MsmDisconnected = 10;

    public bool StartNotifications()
    {
        _cb = (data, _) =>
        {
            try
            {
                uint source = (uint)Marshal.ReadInt32(data);
                int code = Marshal.ReadInt32(data, 4);
                // WLAN_NOTIFICATION_DATA: DWORD source, DWORD code, GUID iface (16), DWORD dataSize, PVOID data
                int size = Marshal.ReadInt32(data, 24);
                IntPtr pData = Marshal.ReadIntPtr(data, IntPtr.Size == 8 ? 32 : 28);
                uint value = source == SourceMsm && code == MsmSignalQuality && size >= 4 && pData != IntPtr.Zero ? (uint)Marshal.ReadInt32(pData) : 0;
                Notification?.Invoke(source, code, value);
            }
            catch { /* never let an exception escape into native code */ }
        };
        return WlanRegisterNotification(_h, SourceAcm | SourceMsm, true, _cb, IntPtr.Zero, IntPtr.Zero, out _) == 0;
    }

    public void Dispose()
    {
        if (_cb != null) WlanRegisterNotification(_h, 0, true, null, IntPtr.Zero, IntPtr.Zero, out _);
        WlanCloseHandle(_h, IntPtr.Zero);
    }

    static string Mac(byte[] m) => string.Join(":", m.Take(6).Select(x => x.ToString("x2")));
    static void Check(int rc, string fn) { if (rc != 0) throw new InvalidOperationException($"{fn} failed ({rc})"); }

    // ---- native ----
    [DllImport("wlanapi.dll")] static extern int WlanOpenHandle(uint v, IntPtr r, out uint nv, out IntPtr h);
    [DllImport("wlanapi.dll")] static extern int WlanCloseHandle(IntPtr h, IntPtr r);
    [DllImport("wlanapi.dll")] static extern int WlanEnumInterfaces(IntPtr h, IntPtr r, out IntPtr list);
    [DllImport("wlanapi.dll")] static extern void WlanFreeMemory(IntPtr p);
    [DllImport("wlanapi.dll")] static extern int WlanScan(IntPtr h, ref Guid g, IntPtr ssid, IntPtr ie, IntPtr r);
    [DllImport("wlanapi.dll")] static extern int WlanGetNetworkBssList(IntPtr h, ref Guid g, IntPtr ssid, int bssType, bool secEnabled, IntPtr r, out IntPtr list);
    [DllImport("wlanapi.dll")] static extern int WlanQueryInterface(IntPtr h, ref Guid g, int opCode, IntPtr r, out int size, out IntPtr data, IntPtr valueType);
    [DllImport("wlanapi.dll")] static extern int WlanConnect(IntPtr h, ref Guid g, ref WLAN_CONNECTION_PARAMETERS p, IntPtr r);
    delegate void NotificationCallback(IntPtr data, IntPtr context);
    [DllImport("wlanapi.dll")] static extern int WlanRegisterNotification(IntPtr h, uint source, bool ignoreDuplicate, NotificationCallback? cb, IntPtr ctx, IntPtr r, out uint prev);

    [StructLayout(LayoutKind.Sequential)]
    struct DOT11_SSID { public uint uSSIDLength; [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] ucSSID; }

    [StructLayout(LayoutKind.Sequential)]
    struct WLAN_RATE_SET { public uint uRateSetLength; [MarshalAs(UnmanagedType.ByValArray, SizeConst = 126)] public ushort[] usRateSet; }

    [StructLayout(LayoutKind.Sequential)]
    struct WLAN_BSS_ENTRY
    {
        public DOT11_SSID dot11Ssid;
        public uint uPhyId;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 6)] public byte[] dot11Bssid;
        public int dot11BssType;
        public int dot11BssPhyType;
        public int lRssi;
        public uint uLinkQuality;
        public byte bInRegDomain;
        public ushort usBeaconPeriod;
        public ulong ullTimestamp;
        public ulong ullHostTimestamp;
        public ushort usCapabilityInformation;
        public uint ulChCenterFrequency;
        public WLAN_RATE_SET wlanRateSet;
        public uint ulIeOffset;
        public uint ulIeSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct WLAN_ASSOCIATION_ATTRIBUTES
    {
        public DOT11_SSID dot11Ssid;
        public int dot11BssType;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 6)] public byte[] dot11Bssid;
        public int dot11PhyType;
        public uint uDot11PhyIndex;
        public uint wlanSignalQuality;
        public uint ulRxRate;
        public uint ulTxRate;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct WLAN_SECURITY_ATTRIBUTES { public int bSecurityEnabled; public int bOneXEnabled; public int authAlgo; public int cipherAlgo; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WLAN_CONNECTION_ATTRIBUTES
    {
        public int isState;
        public int wlanConnectionMode;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string strProfileName;
        public WLAN_ASSOCIATION_ATTRIBUTES assoc;
        public WLAN_SECURITY_ATTRIBUTES sec;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WLAN_CONNECTION_PARAMETERS
    {
        public int wlanConnectionMode;
        [MarshalAs(UnmanagedType.LPWStr)] public string strProfile;
        public IntPtr pDot11Ssid;
        public IntPtr pDesiredBssidList;
        public int dot11BssType;
        public uint dwFlags;
    }
}
