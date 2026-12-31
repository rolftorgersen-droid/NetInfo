using System.Runtime.InteropServices;
using System.Text;

namespace NetInfo.Services;

/// <summary>Uppgifter om den Wi-Fi-anslutning datorn har just nu.</summary>
public sealed record WifiConnection(
    Guid InterfaceId,
    string InterfaceName,
    string Ssid,
    string Bssid,
    string Profile,
    int SignalQuality,       // 0–100 %
    int Rssi,                // dBm
    bool RssiIsEstimated,
    int Channel,
    double FrequencyMHz,
    string Band,
    string PhyType,          // t.ex. "Wi-Fi 6 (802.11ax)"
    int PhyGeneration,       // 4, 5, 6, 7 … (0 = äldre/okänt)
    double RxMbps,
    double TxMbps,
    string Auth,
    string Cipher);

/// <summary>Ett nätverk (en åtkomstpunkt/BSSID) som syns i närheten.</summary>
public sealed record WifiNetwork(
    string Ssid,
    string Bssid,
    int Rssi,
    int Quality,
    int Channel,
    double FrequencyMHz,
    string Band,
    int WidthMHz,
    string Standard,
    int Generation,
    string Security,
    int? Stations,
    int? ChannelUtilization, // 0–100 %, om åtkomstpunkten själv rapporterar det
    bool IsConnected);

public sealed record WifiInterface(Guid Id, string Description, bool Connected);

/// <summary>
/// Den egna Wi-Fi-anslutningen. <see cref="AccessDenied"/> är true när Windows döljer uppgifterna,
/// oftast för att platstjänster är avstängda (Windows 11 24H2+). Då är <see cref="Connection"/> null.
/// </summary>
public readonly record struct WifiReading(WifiConnection? Connection, bool AccessDenied);

/// <summary>Åtkomstpunkter i närheten. <see cref="AccessDenied"/> är true när Windows nekar skanning.</summary>
public readonly record struct WifiScan(IReadOnlyList<WifiNetwork> Networks, bool AccessDenied);

/// <summary>
/// Läser Wi-Fi-information via Windows Native Wi-Fi API (wlanapi.dll). Ger signalstyrka i dBm, kanal,
/// band, Wi-Fi-standard och länkhastighet för den egna anslutningen samt alla åtkomstpunkter i närheten.
/// </summary>
public static class WlanService
{
    private const int ERROR_SUCCESS = 0;
    private const int ERROR_ACCESS_DENIED = 5;
    private const int OPCODE_CURRENT_CONNECTION = 7;
    private const int OPCODE_RSSI = 0x10000102;

    /// <summary>Wi-Fi-kort i datorn. Tom lista om datorn saknar Wi-Fi eller tjänsten WLAN AutoConfig är avstängd.</summary>
    public static IReadOnlyList<WifiInterface> GetInterfaces()
    {
        var result = new List<WifiInterface>();
        if (!TryOpen(out var h)) return result;
        try
        {
            if (WlanEnumInterfaces(h, IntPtr.Zero, out var list) != ERROR_SUCCESS) return result;
            try
            {
                int count = Marshal.ReadInt32(list, 0);
                for (int i = 0; i < count; i++)
                {
                    var p = list + 8 + i * 532;
                    var guid = Marshal.PtrToStructure<Guid>(p);
                    var desc = Marshal.PtrToStringUni(p + 16, 256).TrimEnd('\0');
                    int state = Marshal.ReadInt32(p, 16 + 512);
                    result.Add(new WifiInterface(guid, desc, state == 1));
                }
            }
            finally { WlanFreeMemory(list); }
        }
        finally { WlanCloseHandle(h, IntPtr.Zero); }
        return result;
    }

    /// <summary>Är något Wi-Fi-kort anslutet (fungerar även utan platsåtkomst)?</summary>
    public static bool IsAnyConnected() => GetInterfaces().Any(i => i.Connected);

    /// <summary>
    /// Aktuell Wi-Fi-anslutning (null om datorn inte är ansluten via Wi-Fi). Kastar inga undantag:
    /// nekar Windows åtkomst (platstjänster avstängda) är <see cref="WifiReading.AccessDenied"/> true.
    /// </summary>
    public static WifiReading ReadCurrentConnection()
    {
        var none = new WifiReading(null, false);
        var denied = new WifiReading(null, true);
        var iface = GetInterfaces().FirstOrDefault(i => i.Connected);
        if (iface is null) return none;
        if (!TryOpen(out var h)) return none;
        try
        {
            var guid = iface.Id;
            int rc = WlanQueryInterface(h, ref guid, OPCODE_CURRENT_CONNECTION, IntPtr.Zero, out _, out var p, out _);
            // Windows 11 24H2+: utan platsåtkomst nekas även uppgifterna om den egna anslutningen.
            if (rc == ERROR_ACCESS_DENIED) return denied;
            if (rc != ERROR_SUCCESS) return none;
            WifiConnection conn;
            try
            {
                var profile = Marshal.PtrToStringUni(p + 8, 256).TrimEnd('\0');
                const int a = 520; // WLAN_ASSOCIATION_ATTRIBUTES
                var ssid = ReadSsid(p + a);
                var bssid = ReadMac(p + a + 40);
                // Vissa Windows-versioner lämnar namnet tomt i stället för att neka åtkomst.
                if (ssid.Length == 0 && bssid == "00:00:00:00:00:00") return denied;
                int phy = Marshal.ReadInt32(p, a + 48);
                int quality = Marshal.ReadInt32(p, a + 56);
                double rx = (uint)Marshal.ReadInt32(p, a + 60) / 1000.0;
                double tx = (uint)Marshal.ReadInt32(p, a + 64) / 1000.0;
                const int s = 588; // WLAN_SECURITY_ATTRIBUTES
                bool secEnabled = Marshal.ReadInt32(p, s) != 0;
                int auth = Marshal.ReadInt32(p, s + 8);
                int cipher = Marshal.ReadInt32(p, s + 12);

                int rssi = 0;
                bool estimated = true;
                if (WlanQueryInterface(h, ref guid, OPCODE_RSSI, IntPtr.Zero, out _, out var pr, out _) == ERROR_SUCCESS)
                {
                    try { rssi = Marshal.ReadInt32(pr); estimated = rssi == 0; }
                    finally { WlanFreeMemory(pr); }
                }
                if (estimated) rssi = QualityToDbm(quality);

                conn = new WifiConnection(guid, iface.Description, ssid, bssid, profile, quality, rssi, estimated,
                    0, 0, "", PhyName(phy), PhyGeneration(phy), rx, tx,
                    secEnabled ? AuthName(auth) : L.T("Öppet (ingen kryptering)", "Open (no encryption)"), CipherName(cipher));
            }
            finally { WlanFreeMemory(p); }

            // Kanal och frekvens hämtas från BSS-listan för den egna åtkomstpunkten
            // (null = nekad utan platsbehörighet – då blir kanalen okänd).
            var own = GetBssList(h, guid)?.FirstOrDefault(b => string.Equals(b.Bssid, conn.Bssid, StringComparison.OrdinalIgnoreCase));
            if (own is not null)
                conn = conn with
                {
                    Channel = own.Channel,
                    FrequencyMHz = own.FrequencyMHz,
                    Band = own.Band,
                    Rssi = conn.RssiIsEstimated ? own.Rssi : conn.Rssi,
                    RssiIsEstimated = conn.RssiIsEstimated && own.Rssi == 0,
                };
            return new WifiReading(conn, false);
        }
        finally { WlanCloseHandle(h, IntPtr.Zero); }
    }

    /// <summary>
    /// Ber Wi-Fi-kortet att söka efter nät. Tar några sekunder innan resultatet finns.
    /// Returnerar false om Windows nekar skanning (platstjänster avstängda).
    /// </summary>
    public static bool RequestScan()
    {
        if (!TryOpen(out var h)) return true;
        try
        {
            foreach (var i in GetInterfaces())
            {
                var g = i.Id;
                int rc = WlanScan(h, ref g, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                if (rc == ERROR_ACCESS_DENIED) return false;
            }
            return true;
        }
        finally { WlanCloseHandle(h, IntPtr.Zero); }
    }

    /// <summary>Skannar och returnerar alla åtkomstpunkter som syns (en rad per BSSID).</summary>
    public static async Task<WifiScan> ScanAsync(CancellationToken ct = default)
    {
        if (!await Task.Run(RequestScan, ct)) return new WifiScan([], true);
        await Task.Delay(4000, ct); // drivrutinen behöver några sekunder
        return await Task.Run(ReadNetworks, ct);
    }

    /// <summary>Senast kända åtkomstpunkter (utan ny skanning). Kastar inga undantag vid nekad åtkomst.</summary>
    public static WifiScan ReadNetworks()
    {
        var result = new List<WifiNetwork>();
        if (!TryOpen(out var h)) return new WifiScan(result, false);
        try
        {
            string? connected = null;
            foreach (var i in GetInterfaces())
            {
                var g = i.Id;
                if (i.Connected && WlanQueryInterface(h, ref g, OPCODE_CURRENT_CONNECTION, IntPtr.Zero, out _, out var p, out _) == ERROR_SUCCESS)
                {
                    try { connected = ReadMac(p + 520 + 40); } finally { WlanFreeMemory(p); }
                }
                var bss = GetBssList(h, g);
                if (bss is null) return new WifiScan([], true);
                result.AddRange(bss);
            }
            return new WifiScan(result
                .GroupBy(n => n.Bssid)
                .Select(grp => grp.OrderByDescending(n => n.Rssi).First())
                .Select(n => n with { IsConnected = string.Equals(n.Bssid, connected, StringComparison.OrdinalIgnoreCase) })
                .OrderByDescending(n => n.Rssi)
                .ToList(), false);
        }
        finally { WlanCloseHandle(h, IntPtr.Zero); }
    }

    /// <summary>Åtkomstpunkter som ett Wi-Fi-kort ser. Null om Windows nekar åtkomst.</summary>
    private static List<WifiNetwork>? GetBssList(IntPtr h, Guid guid)
    {
        var list = new List<WifiNetwork>();
        int rc = WlanGetNetworkBssList(h, ref guid, IntPtr.Zero, 3 /* dot11_BSS_type_any */, false, IntPtr.Zero, out var p);
        if (rc == ERROR_ACCESS_DENIED) return null;
        if (rc != ERROR_SUCCESS) return list;
        try
        {
            int count = Marshal.ReadInt32(p, 4);
            for (int i = 0; i < count; i++)
            {
                var e = p + 8 + i * 360; // sizeof(WLAN_BSS_ENTRY)
                var ssid = ReadSsid(e);
                var bssid = ReadMac(e + 40);
                int rssi = Marshal.ReadInt32(e, 56);
                int quality = Marshal.ReadInt32(e, 60);
                ushort capability = (ushort)Marshal.ReadInt16(e, 88);
                double freq = (uint)Marshal.ReadInt32(e, 92) / 1000.0;
                int ieOffset = Marshal.ReadInt32(e, 352);
                int ieSize = Marshal.ReadInt32(e, 356);
                var ies = new byte[Math.Max(0, ieSize)];
                if (ieSize > 0) Marshal.Copy(e + ieOffset, ies, 0, ieSize);

                var info = ParseIes(ies, (capability & 0x10) != 0);
                list.Add(new WifiNetwork(
                    string.IsNullOrEmpty(ssid) ? L.T("(dolt nätverk)", "(hidden network)") : ssid,
                    bssid, rssi, quality, FrequencyToChannel(freq), freq, BandName(freq),
                    info.Width, GenerationName(info.Generation, freq), info.Generation, info.Security,
                    info.Stations, info.Utilization, false));
            }
        }
        finally { WlanFreeMemory(p); }
        return list;
    }

    // ------------------------------------------------------------------ IE-tolkning

    private sealed record IeInfo(int Generation, int Width, string Security, int? Stations, int? Utilization);

    private static IeInfo ParseIes(byte[] ies, bool privacy)
    {
        bool ht = false, vht = false, he = false, eht = false;
        int width = 20;
        string? rsn = null, wpa = null;
        int? stations = null, util = null;

        int i = 0;
        while (i + 2 <= ies.Length)
        {
            int id = ies[i], len = ies[i + 1];
            if (i + 2 + len > ies.Length) break;
            var d = new ReadOnlySpan<byte>(ies, i + 2, len);
            switch (id)
            {
                case 11 when len >= 5: // BSS Load
                    stations = d[0] | (d[1] << 8);
                    util = (int)Math.Round(d[2] * 100 / 255.0);
                    break;
                case 45: ht = true; break;                       // HT Capabilities (Wi-Fi 4)
                case 61 when len >= 2:                           // HT Operation
                    if ((d[1] & 0x04) != 0) width = Math.Max(width, 40);
                    break;
                case 191: vht = true; break;                     // VHT Capabilities (Wi-Fi 5)
                case 192 when len >= 3:                          // VHT Operation
                    if (d[0] == 1)
                    {
                        int seg0 = d[1], seg1 = d[2];
                        width = Math.Max(width, seg1 == 0 || seg0 == 0 ? 80 : 160);
                    }
                    else if (d[0] is 2 or 3) width = Math.Max(width, 160);
                    break;
                case 48: rsn = ParseRsn(d); break;               // RSN (WPA2/WPA3)
                case 221 when len >= 4 && d[0] == 0x00 && d[1] == 0x50 && d[2] == 0xF2 && d[3] == 0x01:
                    wpa = "WPA"; break;                          // gammal WPA (Microsoft-OUI)
                case 255 when len >= 1:                          // Extension
                    if (d[0] == 35) he = true;                   // HE Capabilities (Wi-Fi 6)
                    if (d[0] == 108) eht = true;                 // EHT Capabilities (Wi-Fi 7)
                    if (d[0] == 36 && len >= 7)                  // HE Operation – 6 GHz-info
                    {
                        bool sixGhz = (d[3] & 0x02) != 0;
                        if (sixGhz)
                        {
                            int off = 7 + ((d[2] & 0x40) != 0 ? 3 : 0) + ((d[2] & 0x80) != 0 ? 1 : 0);
                            if (off + 1 < len)
                            {
                                int ctrl = d[off + 1] & 0x03;
                                width = Math.Max(width, ctrl switch { 1 => 40, 2 => 80, 3 => 160, _ => 20 });
                            }
                        }
                    }
                    break;
            }
            i += 2 + len;
        }

        int gen = eht ? 7 : he ? 6 : vht ? 5 : ht ? 4 : 0;
        string security = rsn is not null && wpa is not null ? $"WPA/{rsn}"
            : rsn ?? wpa ?? (privacy ? "WEP" : L.T("Öppet", "Open"));
        return new IeInfo(gen, width, security, stations, util);
    }

    private static string ParseRsn(ReadOnlySpan<byte> d)
    {
        try
        {
            // version(2) + group cipher(4) + pairwise count(2) + n*4 + akm count(2) + n*4
            int pos = 2;
            int group = d[pos + 3]; pos += 4;
            int pc = d[pos] | (d[pos + 1] << 8); pos += 2;
            bool tkipOnly = true;
            for (int k = 0; k < pc; k++) { if (d[pos + 3] != 2) tkipOnly = false; pos += 4; }
            int ac = d[pos] | (d[pos + 1] << 8); pos += 2;
            var akms = new HashSet<int>();
            for (int k = 0; k < ac; k++) { akms.Add(d[pos + 3]); pos += 4; }

            bool sae = akms.Contains(8) || akms.Contains(24) || akms.Contains(9);
            bool psk = akms.Contains(2) || akms.Contains(6) || akms.Contains(4);
            bool ent = akms.Contains(1) || akms.Contains(5) || akms.Contains(3) || akms.Contains(12) || akms.Contains(11);
            bool owe = akms.Contains(18);

            string name;
            if (owe) name = "OWE (Enhanced Open)";
            else if (sae && psk) name = "WPA2/WPA3-Personal";
            else if (sae) name = "WPA3-Personal";
            else if (ent) name = akms.Contains(12) ? "WPA3-Enterprise" : "WPA2-Enterprise";
            else name = "WPA2-Personal";
            if (tkipOnly || (group == 2 && pc == 0)) name += " (TKIP)";
            return name;
        }
        catch (IndexOutOfRangeException) { return "WPA2"; }
    }

    // ------------------------------------------------------------------ Hjälpare

    public static int FrequencyToChannel(double mhz) => mhz switch
    {
        0 => 0,
        2484 => 14,
        < 2500 => (int)Math.Round((mhz - 2407) / 5),
        5935 => 2,
        < 5925 => (int)Math.Round((mhz - 5000) / 5),
        _ => (int)Math.Round((mhz - 5950) / 5),
    };

    public static string BandName(double mhz) => mhz switch
    {
        0 => "–",
        < 3000 => "2,4 GHz",
        < 5925 => "5 GHz",
        _ => "6 GHz",
    };

    /// <summary>Ungefärlig omräkning från Windows signalkvalitet (0–100) till dBm.</summary>
    public static int QualityToDbm(int q) => Math.Clamp(q / 2 - 100, -100, -50);

    /// <summary>Nätet är öppet, alltså utan kryptering (<paramref name="auth"/> är texten som visas, på valt språk).</summary>
    public static bool IsOpen(string auth) => auth.StartsWith(OpenText);

    private static string OpenText => L.T("Öppet", "Open");

    /// <summary>Signalstyrka beskriven i ord.</summary>
    public static string RssiText(int rssi) => rssi switch
    {
        >= -55 => L.T("Utmärkt", "Excellent"),
        >= -67 => L.T("Bra", "Good"),
        >= -75 => L.T("Svag", "Weak"),
        _ => L.T("Mycket svag", "Very weak"),
    };

    /// <summary>Antal staplar 0–4 för en signal i dBm.</summary>
    public static int RssiBars(int rssi) => rssi switch
    {
        >= -55 => 4,
        >= -67 => 3,
        >= -75 => 2,
        >= -85 => 1,
        _ => 0,
    };

    private static string GenerationName(int gen, double freq) => gen switch
    {
        7 => "Wi-Fi 7",
        6 => freq >= 5925 ? "Wi-Fi 6E" : "Wi-Fi 6",
        5 => "Wi-Fi 5",
        4 => "Wi-Fi 4",
        _ => L.T("Äldre (a/b/g)", "Older (a/b/g)"),
    };

    private static int PhyGeneration(int phy) => phy switch { 7 => 4, 8 => 5, 10 => 6, 11 => 7, _ => 0 };

    private static string PhyName(int phy) => phy switch
    {
        2 => "802.11 (DSSS)",
        4 => "802.11a",
        5 => "802.11b",
        6 => "802.11g",
        7 => "Wi-Fi 4 (802.11n)",
        8 => "Wi-Fi 5 (802.11ac)",
        9 => "802.11ad (60 GHz)",
        10 => "Wi-Fi 6 (802.11ax)",
        11 => "Wi-Fi 7 (802.11be)",
        _ => L.T("Okänd", "Unknown"),
    };

    private static string AuthName(int a) => a switch
    {
        1 => OpenText,
        2 => L.T("WEP (delad nyckel)", "WEP (shared key)"),
        3 => "WPA-Enterprise",
        4 => "WPA-Personal",
        6 => "WPA2-Enterprise",
        7 => "WPA2-Personal",
        8 or 11 => "WPA3-Enterprise",
        9 => "WPA3-Personal",
        10 => "OWE (Enhanced Open)",
        _ => L.T("Okänd", "Unknown"),
    };

    private static string CipherName(int c) => c switch
    {
        0 => L.T("Ingen", "None"),
        1 or 5 or 0x101 => "WEP",
        2 => "TKIP",
        4 => "AES (CCMP)",
        8 => "AES (GCMP)",
        10 => "AES-256 (CCMP)",
        9 => "AES-256 (GCMP)",
        _ => L.T("Okänd", "Unknown"),
    };

    private static string ReadSsid(IntPtr p)
    {
        int len = Math.Clamp(Marshal.ReadInt32(p), 0, 32);
        var bytes = new byte[len];
        Marshal.Copy(p + 4, bytes, 0, len);
        try { return new UTF8Encoding(false, true).GetString(bytes); }
        catch { return Encoding.Latin1.GetString(bytes); }
    }

    private static string ReadMac(IntPtr p)
    {
        var b = new byte[6];
        Marshal.Copy(p, b, 0, 6);
        return string.Join(":", b.Select(x => x.ToString("X2")));
    }

    private static bool TryOpen(out IntPtr handle)
    {
        handle = IntPtr.Zero;
        try { return WlanOpenHandle(2, IntPtr.Zero, out _, out handle) == ERROR_SUCCESS; }
        catch (DllNotFoundException) { return false; }
        catch (EntryPointNotFoundException) { return false; }
    }

    // ------------------------------------------------------------------ P/Invoke

    [DllImport("wlanapi.dll")]
    private static extern int WlanOpenHandle(uint clientVersion, IntPtr reserved, out uint negotiatedVersion, out IntPtr clientHandle);

    [DllImport("wlanapi.dll")]
    private static extern int WlanCloseHandle(IntPtr clientHandle, IntPtr reserved);

    [DllImport("wlanapi.dll")]
    private static extern int WlanEnumInterfaces(IntPtr clientHandle, IntPtr reserved, out IntPtr interfaceList);

    [DllImport("wlanapi.dll")]
    private static extern int WlanQueryInterface(IntPtr clientHandle, ref Guid interfaceGuid, int opCode,
        IntPtr reserved, out int dataSize, out IntPtr data, out int opcodeValueType);

    [DllImport("wlanapi.dll")]
    private static extern int WlanScan(IntPtr clientHandle, ref Guid interfaceGuid, IntPtr dot11Ssid, IntPtr ieData, IntPtr reserved);

    [DllImport("wlanapi.dll")]
    private static extern int WlanGetNetworkBssList(IntPtr clientHandle, ref Guid interfaceGuid, IntPtr dot11Ssid,
        int dot11BssType, [MarshalAs(UnmanagedType.Bool)] bool securityEnabled, IntPtr reserved, out IntPtr wlanBssList);

    [DllImport("wlanapi.dll")]
    private static extern void WlanFreeMemory(IntPtr memory);
}
