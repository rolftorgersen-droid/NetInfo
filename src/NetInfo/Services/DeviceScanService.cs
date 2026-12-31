using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.Json;
using NetInfo.Infrastructure;

namespace NetInfo.Services;

public sealed record LanDevice(
    string Ip,
    string Mac,
    string? HostName,
    string? Vendor,
    double? PingMs,
    IReadOnlyList<int> OpenPorts,
    string Kind,
    bool IsGateway,
    bool IsSelf,
    bool RandomMac,
    string? Model = null,
    string? WebUrl = null,
    string? UpnpType = null);

public sealed record LanRange(IPAddress Network, int Prefix, IPAddress Self, IPAddress? Gateway, string AdapterName)
{
    public string Cidr => $"{Network}/{Prefix}";
}

/// <summary>
/// Hittar enheter i det egna lokala nätverket. Först pingas alla adresser i subnätet samtidigt, sedan läses
/// Windows grannlista (ARP) – där finns även enheter som inte svarar på ping. Namn hämtas via DNS, NetBIOS
/// och mDNS, modell via UPnP och tillverkare från en inbyggd lista. Skannar bara det nät datorn själv sitter på.
/// </summary>
public static class DeviceScanService
{
    /// <summary>Portar som används för att gissa vad en enhet är (bara på det egna nätet).</summary>
    private static readonly int[] ProbePorts = [22, 53, 80, 443, 445, 515, 548, 554, 631, 1900, 3389, 5000, 8009, 8080, 9100, 62078];

    /// <summary>Det nät datorn använder för internet (samma kort som trafiken till 1.1.1.1 går ut genom).</summary>
    public static LanRange? GetLocalRange()
    {
        IPAddress? routed = null;
        try
        {
            using var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            s.Connect(new IPEndPoint(IPAddress.Parse("1.1.1.1"), 53)); // skickar inget, väljer bara väg
            routed = (s.LocalEndPoint as IPEndPoint)?.Address;
        }
        catch { /* inget nät */ }

        LanRange? first = null;
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                continue;
            IPInterfaceProperties props;
            try { props = nic.GetIPProperties(); } catch { continue; }
            var gw = props.GatewayAddresses.Select(g => g.Address).FirstOrDefault(a => a?.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any));
            if (gw is null) continue;
            foreach (var ua in props.UnicastAddresses.Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork))
            {
                // Begränsa till högst /22 (1022 adresser) så att skanningen går fort.
                int prefix = Math.Clamp(ua.PrefixLength, 22, 30);
                uint self = ToUInt(ua.Address);
                uint mask = uint.MaxValue << (32 - prefix);
                var range = new LanRange(FromUInt(self & mask), prefix, ua.Address, gw, nic.Name);
                if (routed is not null && ua.Address.Equals(routed)) return range;
                first ??= range;
            }
        }
        return first;
    }

    public static async Task<IReadOnlyList<LanDevice>> ScanAsync(LanRange range, bool identify, bool lookupVendor,
        IProgress<(int Done, int Total, LanDevice? Found)> progress, CancellationToken ct)
    {
        uint net = ToUInt(range.Network);
        int hostBits = 32 - range.Prefix;
        uint count = hostBits >= 2 ? (1u << hostBits) - 2 : 0;
        var targets = Enumerable.Range(1, (int)count).Select(i => FromUInt(net + (uint)i)).ToList();

        // UPnP-sökningen pågår samtidigt som pingen.
        var upnpTask = UpnpService.DiscoverAsync(ct, refresh: true);

        // ---------------------------------------------------------- 1. Ping-svep
        var pings = new ConcurrentDictionary<string, double>();
        int done = 0;
        using (var gate = new SemaphoreSlim(128))
        {
            var tasks = targets.Select(async ip =>
            {
                await gate.WaitAsync(ct);
                try
                {
                    if (ip.Equals(range.Self)) return;
                    var p = await PingService.PingAsync(ip.ToString(), 700, ct: ct);
                    if (p.Success && p.RoundtripMs is double ms)
                    {
                        pings[ip.ToString()] = ms;
                        progress.Report((Volatile.Read(ref done), targets.Count,
                            new LanDevice(ip.ToString(), "–", null, null, ms, [], "", ip.Equals(range.Gateway), false, false)));
                    }
                }
                finally
                {
                    Interlocked.Increment(ref done);
                    gate.Release();
                }
            }).ToList();

            while (tasks.Any(t => !t.IsCompleted))
            {
                progress.Report((Volatile.Read(ref done), targets.Count, null));
                await Task.WhenAny(Task.WhenAll(tasks), Task.Delay(300, CancellationToken.None));
            }
            await Task.WhenAll(tasks);
        }
        progress.Report((targets.Count, targets.Count, null));

        // ---------------------------------------------------------- 2. ARP-tabellen
        // Kort paus så att Windows hinner få ARP-svar från enheter som inte svarar på ping.
        await Task.Delay(1200, ct);
        var targetSet = targets.Select(t => t.ToString()).ToHashSet();
        // Bara bekräftade poster (Reachable/Permanent) – gamla "Stale"-poster kan vara enheter som inte finns längre.
        var neighbours = ReadNeighbourTable(confirmedOnly: true).Where(kv => targetSet.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value);
        uint srcIp = BitConverter.ToUInt32(range.Self.GetAddressBytes(), 0);
        foreach (var ip in pings.Keys.Where(ip => !neighbours.ContainsKey(ip)).ToList())
            if (await Task.Run(() => Arp(IPAddress.Parse(ip), srcIp), ct) is string mac) neighbours[ip] = mac;

        var ips = pings.Keys.Union(neighbours.Keys).Append(range.Self.ToString()).Distinct().ToList();
        var upnp = (await upnpTask).ToDictionary(d => d.Ip, d => d);

        // ---------------------------------------------------------- 3. Namn, portar, modell
        using var enrichGate = new SemaphoreSlim(32);
        var devices = await Task.WhenAll(ips.Select(async ip =>
        {
            await enrichGate.WaitAsync(ct);
            try
            {
                bool self = ip == range.Self.ToString();
                string mac = self ? OwnMac(range.Self) ?? "–" : neighbours.GetValueOrDefault(ip) ?? "–";
                upnp.TryGetValue(ip, out var up);
                var nameTask = self ? Task.FromResult<string?>(Environment.MachineName) : NameResolver.ResolveAsync(ip, ct);
                var portTask = identify && !self ? ProbeAsync(ip, ct) : Task.FromResult<IReadOnlyList<int>>([]);
                await Task.WhenAll(nameTask, portTask);

                var ports = portTask.Result;
                string? web = up?.PresentationUrl
                    ?? (ports.Contains(80) ? $"http://{ip}/" : ports.Contains(443) ? $"https://{ip}/" : ports.Contains(8080) ? $"http://{ip}:8080/" : null);
                bool random = mac != "–" && IsRandomMac(mac);
                string? vendor = random || mac == "–" ? null
                    : OuiDatabase.Lookup(mac) ?? await VendorService.LookupAsync(mac, lookupVendor, ct);

                var dev = new LanDevice(ip, mac, nameTask.Result ?? up?.FriendlyName, vendor,
                    pings.TryGetValue(ip, out var ms) ? ms : null, ports, "",
                    range.Gateway is not null && ip == range.Gateway.ToString(), self, random,
                    up?.Model, web, up?.DeviceType);
                return dev with { Kind = GuessKind(dev) };
            }
            finally { enrichGate.Release(); }
        }));

        return devices.OrderBy(d => ToUInt(IPAddress.Parse(d.Ip))).ToList();
    }

    private static async Task<IReadOnlyList<int>> ProbeAsync(string ip, CancellationToken ct)
    {
        var open = new ConcurrentBag<int>();
        await Task.WhenAll(ProbePorts.Select(async port =>
        {
            using var client = new TcpClient();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(500);
            try
            {
                await client.ConnectAsync(ip, port, cts.Token);
                open.Add(port);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch { /* stängd */ }
        }));
        return open.OrderBy(p => p).ToList();
    }

    /// <summary>
    /// Enhetstypen på det valda språket. <see cref="LanDevice.Kind"/> är alltid den svenska typen, eftersom den
    /// sparas mellan sökningarna och avgör ikonen. En typ som är lika på båda språken (t.ex. NAS) finns inte med här.
    /// </summary>
    public static string KindText(string kind) => !L.IsEnglish ? kind : kind switch
    {
        "Den här datorn" => "This computer",
        "Skrivare" => "Printer",
        "Högtalare (Sonos)" => "Speaker (Sonos)",
        "TV/mediaspelare" => "TV/media player",
        "Mobil" => "Phone",
        "Kamera" => "Camera",
        "Windows-dator" => "Windows computer",
        "Smart hem" => "Smart home",
        "Nätverksutrustning" => "Network equipment",
        "Apple-enhet" => "Apple device",
        "Mobil/surfplatta (privat MAC)" => "Phone/tablet (private MAC)",
        "Linux/enhet med SSH" => "Linux/device with SSH",
        "Enhet med webbgränssnitt" => "Device with web interface",
        "Okänd" => "Unknown",
        _ => kind,
    };

    private static string GuessKind(LanDevice d)
    {
        if (d.IsSelf) return "Den här datorn";
        if (d.IsGateway) return "Router";
        var v = (d.Vendor ?? "").ToLowerInvariant();
        var n = ((d.HostName ?? "") + " " + (d.Model ?? "")).ToLowerInvariant();
        var t = (d.UpnpType ?? "").ToLowerInvariant();
        var p = d.OpenPorts;
        if (t.Contains("internetgatewaydevice")) return "Router";
        if (t.Contains("printer") || p.Contains(9100) || p.Contains(631) || p.Contains(515) || n.Contains("printer") || n.Contains("skrivare")
            || v.Contains("brother") || v.Contains("epson") || v.Contains("canon") || v.Contains("lexmark") || v.Contains("kyocera"))
            return "Skrivare";
        if (p.Contains(62078) || n.Contains("iphone") || n.Contains("ipad")) return "iPhone/iPad";
        if (p.Contains(8009) || n.Contains("chromecast") || n.Contains("google-home") || n.Contains("nest")) return "Chromecast/Google";
        if (v.Contains("sonos") || n.Contains("sonos")) return "Högtalare (Sonos)";
        if (t.Contains("mediarenderer") || n.Contains("tv") || n.Contains("bravia") || n.Contains("roku") || n.Contains("apple tv")) return "TV/mediaspelare";
        if (n.Contains("android") || n.Contains("galaxy") || n.Contains("pixel")) return "Mobil";
        if (p.Contains(554) || n.Contains("cam") || v.Contains("hikvision") || v.Contains("axis") || v.Contains("reolink") || v.Contains("dahua"))
            return "Kamera";
        if (v.Contains("synology") || v.Contains("qnap") || n.Contains("diskstation") || t.Contains("mediaserver") || (p.Contains(5000) && p.Contains(445))) return "NAS";
        if (p.Contains(3389) || (p.Contains(445) && !p.Contains(548))) return "Windows-dator";
        if (p.Contains(548) || n.Contains("macbook") || n.Contains("imac") || n.Contains("mac-mini")) return "Mac";
        if (v.Contains("samsung") || v.Contains("lg electronics") || v.Contains("sony")) return "TV/mediaspelare";
        if (v.Contains("raspberry")) return "Raspberry Pi";
        if (v.Contains("espressif") || v.Contains("tuya") || v.Contains("shelly") || v.Contains("philips lighting") || v.Contains("signify"))
            return "Smart hem";
        if (t.Contains("wlanaccesspoint") || v.Contains("ubiquiti") || v.Contains("tp-link") || v.Contains("netgear") || v.Contains("asus")
            || v.Contains("zyxel") || v.Contains("mikrotik") || v.Contains("eero") || v.Contains("deco"))
            return "Nätverksutrustning";
        if (v.Contains("apple")) return "Apple-enhet";
        if (d.RandomMac) return "Mobil/surfplatta (privat MAC)";
        if (p.Contains(22)) return "Linux/enhet med SSH";
        if (p.Contains(80) || p.Contains(443)) return "Enhet med webbgränssnitt";
        return "Okänd";
    }

    /// <summary>Lokalt administrerad MAC (bit 2 i första byten) betyder slumpad/privat adress.</summary>
    public static bool IsRandomMac(string mac)
    {
        var hex = mac.Replace(":", "").Replace("-", "");
        return hex.Length >= 2 && (Convert.ToByte(hex[..2], 16) & 0x02) != 0;
    }

    /// <summary>MAC-adressen för en viss IP (t.ex. routern), från Windows grannlista eller via ARP.</summary>
    public static string? MacFor(string ip)
    {
        if (ReadNeighbourTable().TryGetValue(ip, out var mac)) return mac;
        var range = GetLocalRange();
        if (range is null || !IPAddress.TryParse(ip, out var addr)) return null;
        return Arp(addr, BitConverter.ToUInt32(range.Self.GetAddressBytes(), 0));
    }

    private static string? OwnMac(IPAddress self)
    {
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            try
            {
                if (nic.GetIPProperties().UnicastAddresses.Any(a => a.Address.Equals(self)))
                    return Format.Mac(nic.GetPhysicalAddress().ToString()).Replace('-', ':');
            }
            catch { /* hoppa över */ }
        }
        return null;
    }

    /// <summary>
    /// Windows grannlista (ARP-tabellen) för IPv4: IP → MAC för enheter som nyligen har svarat.
    /// </summary>
    public static Dictionary<string, string> ReadNeighbourTable(bool confirmedOnly = false)
    {
        var result = new Dictionary<string, string>();
        IntPtr table = IntPtr.Zero;
        try
        {
            if (GetIpNetTable2(2 /* AF_INET */, out table) != 0 || table == IntPtr.Zero) return result;
            int n = Marshal.ReadInt32(table);
            for (int i = 0; i < n; i++)
            {
                var row = table + 8 + i * 88; // sizeof(MIB_IPNET_ROW2)
                if (Marshal.ReadInt16(row) != 2) continue; // sin_family
                var ipBytes = new byte[4];
                Marshal.Copy(row + 4, ipBytes, 0, 4);
                int macLen = Marshal.ReadInt32(row, 72);
                int state = Marshal.ReadInt32(row, 76);
                // 0 Unreachable, 1 Incomplete, 2 Probe, 3 Delay, 4 Stale, 5 Reachable, 6 Permanent
                if (macLen != 6 || state < (confirmedOnly ? 5 : 2)) continue;
                var mac = new byte[6];
                Marshal.Copy(row + 40, mac, 0, 6);
                if (mac.All(b => b == 0) || (mac[0] & 0x01) != 0) continue; // tom eller multicast/broadcast
                result[new IPAddress(ipBytes).ToString()] = string.Join(":", mac.Select(b => b.ToString("X2")));
            }
        }
        catch { /* äldre Windows */ }
        finally
        {
            if (table != IntPtr.Zero) FreeMibTable(table);
        }
        return result;
    }

    private static string? Arp(IPAddress ip, uint src)
    {
        try
        {
            var mac = new byte[6];
            uint len = 6;
            uint dest = BitConverter.ToUInt32(ip.GetAddressBytes(), 0);
            if (SendARP(dest, src, mac, ref len) != 0 || len < 6) return null;
            if (mac.All(b => b == 0)) return null;
            return string.Join(":", mac.Select(b => b.ToString("X2")));
        }
        catch { return null; }
    }

    private static uint ToUInt(IPAddress ip)
    {
        var b = ip.GetAddressBytes();
        return (uint)(b[0] << 24 | b[1] << 16 | b[2] << 8 | b[3]);
    }

    private static IPAddress FromUInt(uint v) =>
        new IPAddress(new byte[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v });

    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern int SendARP(uint destIp, uint srcIp, byte[] macAddr, ref uint physAddrLen);

    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern int GetIpNetTable2(ushort family, out IntPtr table);

    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern void FreeMibTable(IntPtr memory);
}

/// <summary>
/// Inbyggd tillverkarlista (IEEE:s OUI-register) som läggs in i programmet när det byggs.
/// Gör att tillverkaren visas direkt utan att något behöver slås upp online.
/// </summary>
public static class OuiDatabase
{
    private static readonly Lazy<Dictionary<int, string>> Table = new(Load);

    public static bool IsAvailable => Table.Value.Count > 0;

    public static string? Lookup(string mac)
    {
        var hex = mac.Replace(":", "").Replace("-", "");
        if (hex.Length < 6 || !int.TryParse(hex[..6], System.Globalization.NumberStyles.HexNumber, null, out var oui)) return null;
        return Table.Value.TryGetValue(oui, out var v) ? v : null;
    }

    private static Dictionary<int, string> Load()
    {
        var dict = new Dictionary<int, string>();
        try
        {
            using var s = typeof(OuiDatabase).Assembly.GetManifestResourceStream("oui.txt.gz");
            if (s is null) return dict;
            using var gz = new System.IO.Compression.GZipStream(s, System.IO.Compression.CompressionMode.Decompress);
            using var r = new StreamReader(gz, System.Text.Encoding.UTF8);
            string? line;
            while ((line = r.ReadLine()) is not null)
            {
                if (line.Length < 8 || line[6] != '\t') continue;
                if (int.TryParse(line.AsSpan(0, 6), System.Globalization.NumberStyles.HexNumber, null, out var key))
                    dict[key] = line[7..];
            }
        }
        catch { /* ingen lista – onlineuppslag används */ }
        return dict;
    }
}

/// <summary>
/// Tillverkare utifrån MAC-adressens första tre byte (OUI). Slås upp online (api.macvendors.com) och
/// sparas i en lokal cache. Bara OUI-delen skickas, aldrig hela MAC-adressen.
/// </summary>
public static class VendorService
{
    private static readonly string CachePath = Path.Combine(AppInfo.DataFolder, "oui-cache.json");

    private static Dictionary<string, string>? _cache;
    private static readonly SemaphoreSlim Gate = new(1);
    private static DateTime _lastCall = DateTime.MinValue;

    public static async Task<string?> LookupAsync(string mac, bool online, CancellationToken ct)
    {
        var hex = mac.Replace(":", "").Replace("-", "").ToUpperInvariant();
        if (hex.Length < 6) return null;
        var oui = hex[..6];

        await Gate.WaitAsync(ct);
        try
        {
            _cache ??= Load();
            if (_cache.TryGetValue(oui, out var v)) return v.Length == 0 ? null : v;
            if (!online) return null;

            // Tjänsten tillåter ungefär ett anrop per sekund utan nyckel.
            var wait = TimeSpan.FromMilliseconds(1100) - (DateTime.Now - _lastCall);
            if (wait > TimeSpan.Zero) await Task.Delay(wait, ct);
            _lastCall = DateTime.Now;

            string? vendor = null;
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(4000);
                var prefix = $"{oui[..2]}-{oui[2..4]}-{oui[4..6]}";
                using var resp = await Http.Client.GetAsync($"https://api.macvendors.com/{prefix}", cts.Token);
                if (resp.IsSuccessStatusCode) vendor = (await resp.Content.ReadAsStringAsync(cts.Token)).Trim();
                else if (resp.StatusCode == HttpStatusCode.NotFound) vendor = "";
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch { /* försök igen nästa gång */ }

            if (vendor is not null)
            {
                _cache[oui] = vendor;
                Save();
            }
            return string.IsNullOrEmpty(vendor) ? null : vendor;
        }
        finally { Gate.Release(); }
    }

    private static Dictionary<string, string> Load()
    {
        try
        {
            if (File.Exists(CachePath))
                return JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(CachePath)) ?? [];
        }
        catch { /* trasig cache – börja om */ }
        return [];
    }

    private static void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(CachePath)!);
            File.WriteAllText(CachePath, JsonSerializer.Serialize(_cache));
        }
        catch { /* inte kritiskt */ }
    }
}
