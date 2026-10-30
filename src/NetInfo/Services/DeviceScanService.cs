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
    bool RandomMac);

public sealed record LanRange(IPAddress Network, int Prefix, IPAddress Self, IPAddress? Gateway, string AdapterName)
{
    public string Cidr => $"{Network}/{Prefix}";
}

/// <summary>
/// Hittar enheter i det egna lokala nätverket: ping + ARP mot varje adress i subnätet, namn via
/// omvänd DNS och tillverkare utifrån MAC-adressens första del. Skannar bara det nät datorn själv sitter på.
/// </summary>
public static class DeviceScanService
{
    /// <summary>Portar som används för att gissa vad en enhet är (bara på det egna nätet).</summary>
    private static readonly int[] ProbePorts = [22, 53, 80, 443, 445, 515, 548, 554, 631, 1900, 3389, 5000, 8009, 8080, 9100, 62078];

    public static LanRange? GetLocalRange()
    {
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                continue;
            IPInterfaceProperties props;
            try { props = nic.GetIPProperties(); } catch { continue; }
            var gw = props.GatewayAddresses.Select(g => g.Address).FirstOrDefault(a => a?.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any));
            if (gw is null) continue;
            var ua = props.UnicastAddresses.FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork);
            if (ua is null) continue;

            // Begränsa till högst /22 (1022 adresser) så att skanningen går fort.
            int prefix = Math.Max(ua.PrefixLength, 22);
            uint self = ToUInt(ua.Address);
            uint mask = prefix == 0 ? 0 : uint.MaxValue << (32 - prefix);
            return new LanRange(FromUInt(self & mask), prefix, ua.Address, gw, nic.Name);
        }
        return null;
    }

    public static async Task<IReadOnlyList<LanDevice>> ScanAsync(LanRange range, bool identify, bool lookupVendor,
        IProgress<(int Done, int Total, LanDevice? Found)> progress, CancellationToken ct)
    {
        uint net = ToUInt(range.Network);
        int hostBits = 32 - range.Prefix;
        uint count = hostBits >= 2 ? (1u << hostBits) - 2 : 0;
        var targets = Enumerable.Range(1, (int)count).Select(i => FromUInt(net + (uint)i)).ToList();
        uint srcIp = BitConverter.ToUInt32(range.Self.GetAddressBytes(), 0);

        var found = new ConcurrentBag<LanDevice>();
        int done = 0;
        using var gate = new SemaphoreSlim(48);

        var tasks = targets.Select(async ip =>
        {
            await gate.WaitAsync(ct);
            try
            {
                ct.ThrowIfCancellationRequested();
                bool isSelf = ip.Equals(range.Self);
                double? ms = null;
                if (!isSelf)
                {
                    var p = await PingService.PingAsync(ip.ToString(), 600, ct: ct);
                    if (p.Success) ms = p.RoundtripMs;
                }

                string? mac = isSelf ? OwnMac(range.Self) : await Task.Run(() => Arp(ip, srcIp), ct);
                if (mac is null && ms is null && !isSelf) return;

                var dev = new LanDevice(ip.ToString(), mac ?? "–", null, null, ms, [], "", ip.Equals(range.Gateway), isSelf,
                    mac is not null && IsRandomMac(mac));
                found.Add(dev);
                progress.Report((Volatile.Read(ref done), targets.Count, dev));
            }
            finally
            {
                Interlocked.Increment(ref done);
                gate.Release();
            }
        }).ToList();

        // Rapportera framsteg även för adresser utan svar.
        var reporter = Task.Run(async () =>
        {
            while (tasks.Any(t => !t.IsCompleted))
            {
                progress.Report((Volatile.Read(ref done), targets.Count, null));
                await Task.Delay(300, CancellationToken.None);
            }
        }, CancellationToken.None);

        await Task.WhenAll(tasks);
        await reporter;

        // Berika: namn, tillverkare och typ.
        var list = found.ToList();
        var enriched = await Task.WhenAll(list.Select(async d =>
        {
            var name = d.IsSelf ? Environment.MachineName : await ReverseDnsAsync(d.Ip, ct);
            IReadOnlyList<int> ports = identify && !d.IsSelf ? await ProbeAsync(d.Ip, ct) : [];
            return d with { HostName = name, OpenPorts = ports };
        }));

        var result = new List<LanDevice>();
        foreach (var d in enriched.OrderBy(d => ToUInt(IPAddress.Parse(d.Ip))))
        {
            string? vendor = d.RandomMac ? null : await VendorService.LookupAsync(d.Mac, lookupVendor, ct);
            var dev = d with { Vendor = vendor };
            result.Add(dev with { Kind = GuessKind(dev) });
        }
        return result;
    }

    private static async Task<string?> ReverseDnsAsync(string ip, CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(1500);
            var e = await Dns.GetHostEntryAsync(ip, cts.Token);
            return string.Equals(e.HostName, ip, StringComparison.OrdinalIgnoreCase) ? null : e.HostName;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return null; }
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

    private static string GuessKind(LanDevice d)
    {
        if (d.IsSelf) return "Den här datorn";
        if (d.IsGateway) return "Router";
        var v = (d.Vendor ?? "").ToLowerInvariant();
        var n = (d.HostName ?? "").ToLowerInvariant();
        var p = d.OpenPorts;
        if (p.Contains(9100) || p.Contains(631) || p.Contains(515) || n.Contains("printer") || n.Contains("skrivare")
            || v.Contains("brother") || v.Contains("epson") || v.Contains("canon") || v.Contains("lexmark") || v.Contains("kyocera"))
            return "Skrivare";
        if (p.Contains(62078) || n.Contains("iphone") || n.Contains("ipad")) return "iPhone/iPad";
        if (p.Contains(8009) || n.Contains("chromecast") || n.Contains("google-home") || n.Contains("nest")) return "Chromecast/Google";
        if (n.Contains("android") || n.Contains("galaxy") || n.Contains("pixel")) return "Mobil";
        if (p.Contains(554) || n.Contains("cam") || v.Contains("hikvision") || v.Contains("axis") || v.Contains("reolink") || v.Contains("dahua"))
            return "Kamera";
        if (v.Contains("synology") || v.Contains("qnap") || (p.Contains(5000) && p.Contains(445))) return "NAS";
        if (p.Contains(3389) || (p.Contains(445) && !p.Contains(548))) return "Windows-dator";
        if (p.Contains(548) || n.Contains("macbook") || n.Contains("imac")) return "Mac";
        if (v.Contains("sonos")) return "Högtalare (Sonos)";
        if (v.Contains("samsung") || v.Contains("lg electronics") || v.Contains("sony") || n.Contains("tv")) return "TV/mediaspelare";
        if (v.Contains("raspberry")) return "Raspberry Pi";
        if (v.Contains("espressif") || v.Contains("tuya") || v.Contains("shelly") || v.Contains("philips lighting") || v.Contains("signify"))
            return "Smart hem";
        if (v.Contains("ubiquiti") || v.Contains("tp-link") || v.Contains("netgear") || v.Contains("asus") || v.Contains("zyxel") || v.Contains("mikrotik"))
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
}

/// <summary>
/// Tillverkare utifrån MAC-adressens första tre byte (OUI). Slås upp online (api.macvendors.com) och
/// sparas i en lokal cache. Bara OUI-delen skickas, aldrig hela MAC-adressen.
/// </summary>
public static class VendorService
{
    private static readonly string CachePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NetInfo", "oui-cache.json");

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
