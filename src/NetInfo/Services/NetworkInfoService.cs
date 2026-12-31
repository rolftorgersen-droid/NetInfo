using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using NetInfo.Infrastructure;

namespace NetInfo.Services;

public sealed record AdapterInfo(
    string Name,
    string Description,
    string Type,
    long SpeedBps,
    string Mac,
    IReadOnlyList<string> IPv4,
    IReadOnlyList<string> IPv6,
    IReadOnlyList<string> Gateways,
    IReadOnlyList<string> DnsServers,
    bool? Dhcp,
    bool IsPrimary);

public sealed record PublicInfo(string Ip, string? Isp, string? City, string? Country, string? Colo);

public static class NetworkInfoService
{
    /// <summary>Aktiva nätverkskort (exkl. loopback och tunnlar). Det kort som har en gateway sorteras först.</summary>
    public static IReadOnlyList<AdapterInfo> GetAdapters()
    {
        var list = new List<AdapterInfo>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up) continue;
            if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;

            IPInterfaceProperties props;
            try { props = nic.GetIPProperties(); } catch { continue; }

            var v4 = props.UnicastAddresses
                .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
                .Select(a => $"{a.Address}/{a.PrefixLength}").ToList();
            var v6 = props.UnicastAddresses
                .Where(a => a.Address.AddressFamily == AddressFamily.InterNetworkV6)
                .Select(a => a.Address.ToString()).ToList();
            var gw = props.GatewayAddresses
                .Select(g => g.Address)
                .Where(a => a is not null && !a.Equals(IPAddress.Any) && !a.Equals(IPAddress.IPv6Any))
                .OrderBy(a => a.AddressFamily == AddressFamily.InterNetwork ? 0 : 1)
                .Select(a => a.ToString()).ToList();
            var dns = props.DnsAddresses.Select(a => a.ToString()).ToList();

            bool? dhcp = null;
            try { dhcp = props.GetIPv4Properties()?.IsDhcpEnabled; } catch { /* stöds inte alltid */ }

            list.Add(new AdapterInfo(
                nic.Name, nic.Description, TypeName(nic.NetworkInterfaceType), nic.Speed,
                Format.Mac(nic.GetPhysicalAddress().ToString()),
                v4, v6, gw, dns, dhcp, IsPrimary: gw.Count > 0));
        }
        return list.OrderByDescending(a => a.IsPrimary).ThenBy(a => a.Name).ToList();
    }

    /// <summary>Första IPv4-gateway på ett aktivt kort, t.ex. routern.</summary>
    public static string? GetDefaultGateway() =>
        GetAdapters().SelectMany(a => a.Gateways)
            .FirstOrDefault(g => IPAddress.TryParse(g, out var ip) && ip.AddressFamily == AddressFamily.InterNetwork)
        ?? GetAdapters().SelectMany(a => a.Gateways).FirstOrDefault();

    /// <summary>System-DNS-servrar (IPv4 först).</summary>
    public static IReadOnlyList<string> GetDnsServers() =>
        GetAdapters().Where(a => a.IsPrimary).SelectMany(a => a.DnsServers)
            .Distinct()
            .OrderBy(s => s.Contains(':') ? 1 : 0)
            .ToList();

    /// <summary>
    /// Offentlig IP och operatör. Först Cloudflare (samma server som hastighetstestet, ger även platsen),
    /// och saknas operatören där frågas ipinfo.io och ipwho.is. Operatören behövs bland annat för att
    /// känna igen när trafiken går via VPN.
    /// </summary>
    public static async Task<PublicInfo?> GetPublicInfoAsync(CancellationToken ct = default)
    {
        string? ip = null, isp = null, city = null, country = null, colo = null;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, "https://speed.cloudflare.com/meta");
            req.Headers.Referrer = new Uri("https://speed.cloudflare.com/");
            req.Headers.TryAddWithoutValidation("Origin", "https://speed.cloudflare.com");
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(6));
            using var resp = await Http.Client.SendAsync(req, cts.Token);
            if (resp.IsSuccessStatusCode)
            {
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(cts.Token));
                var r = doc.RootElement;
                ip = Str(r, "clientIp");
                isp = Str(r, "asOrganization");
                city = Str(r, "city");
                country = Str(r, "country");
                colo = Str(r, "colo");
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { /* prova reserv */ }

        if (string.IsNullOrEmpty(isp))
        {
            // ipinfo.io: { "ip": "…", "city": "…", "country": "SE", "org": "AS3301 Telia Company AB" }
            try
            {
                using var doc = JsonDocument.Parse(await Http.GetStringAsync("https://ipinfo.io/json", TimeSpan.FromSeconds(6), ct));
                var r = doc.RootElement;
                ip ??= Str(r, "ip");
                isp = StripAsn(Str(r, "org"));
                city ??= Str(r, "city");
                country ??= Str(r, "country");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch { /* prova nästa */ }
        }

        if (string.IsNullOrEmpty(isp))
        {
            // ipwho.is: { "ip": "…", "city": "…", "country_code": "SE", "connection": { "isp": "…", "org": "…" } }
            try
            {
                using var doc = JsonDocument.Parse(await Http.GetStringAsync("https://ipwho.is/", TimeSpan.FromSeconds(6), ct));
                var r = doc.RootElement;
                ip ??= Str(r, "ip");
                if (r.TryGetProperty("connection", out var c) && c.ValueKind == JsonValueKind.Object)
                    isp = Str(c, "isp") ?? Str(c, "org");
                city ??= Str(r, "city");
                country ??= Str(r, "country_code");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch { /* ingen operatör */ }
        }

        if (string.IsNullOrEmpty(ip))
        {
            try { ip = (await Http.GetStringAsync("https://api.ipify.org", TimeSpan.FromSeconds(6), ct)).Trim(); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch { return null; }
        }
        return string.IsNullOrEmpty(ip) ? null : new PublicInfo(ip, string.IsNullOrWhiteSpace(isp) ? null : isp.Trim(), city, country, colo);
    }

    private static readonly string[] VpnWords =
    [
        "vpn", "mullvad", "proton", "nordvpn", "tefincom s.a", "surfshark", "expressvpn", "express vpn", "private internet access", "cyberghost",
        "ipvanish", "windscribe", "hide.me", "airvpn", "ivpn", "m247", "datacamp", "clouvider", "packethub", "tefincom",
        "leaseweb", "ovh", "hetzner", "digitalocean", "linode", "akamai connected", "vultr", "choopa", "hosting",
        "datacenter", "data center", "colocation", "server", "cdn77", "zenlayer", "xtom", "oneprovider", "performive",
    ];

    /// <summary>Ser operatören ut som en VPN-tjänst eller ett serverbolag (typiska VPN-utgångar)?</summary>
    public static bool LooksLikeVpnProvider(string? isp)
    {
        if (string.IsNullOrWhiteSpace(isp)) return false;
        var s = isp.ToLowerInvariant();
        return VpnWords.Any(s.Contains);
    }

    /// <summary>
    /// Den vanliga operatören bland tidigare mätningar: flest mätningar, och vid lika hellre en vanlig
    /// internetoperatör än något som ser ut som en VPN-tjänst.
    /// </summary>
    public static string? UsualIsp(IEnumerable<string?> isps) =>
        isps.Where(i => !string.IsNullOrWhiteSpace(i))
            .GroupBy(i => i!)
            .OrderBy(g => LooksLikeVpnProvider(g.Key) ? 1 : 0)
            .ThenByDescending(g => g.Count())
            .FirstOrDefault()?.Key;

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;

    /// <summary>"AS3301 Telia Company AB" → "Telia Company AB".</summary>
    private static string? StripAsn(string? org) =>
        org is null ? null : System.Text.RegularExpressions.Regex.Replace(org, @"^AS\d+\s+", "");

    /// <summary>Kontrollerar om internet faktiskt nås (inte bara att ett kort är anslutet).</summary>
    public static async Task<bool> HasInternetAsync(CancellationToken ct = default)
    {
        if (!NetworkInterface.GetIsNetworkAvailable()) return false;
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(5));
            using var resp = await Http.Client.GetAsync("http://www.msftconnecttest.com/connecttest.txt",
                HttpCompletionOption.ResponseHeadersRead, cts.Token);
            return resp.IsSuccessStatusCode;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch
        {
            // Reserv: ICMP mot Cloudflare
            try
            {
                using var p = new Ping();
                var reply = await p.SendPingAsync(IPAddress.Parse("1.1.1.1"), 2000);
                return reply.Status == IPStatus.Success;
            }
            catch { return false; }
        }
    }

    private static string TypeName(NetworkInterfaceType t) => t switch
    {
        NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetT
            or NetworkInterfaceType.FastEthernetFx or NetworkInterfaceType.Ethernet3Megabit => L.T("Ethernet (kabel)", "Ethernet (cable)"),
        NetworkInterfaceType.Wireless80211 => "Wi-Fi",
        NetworkInterfaceType.Ppp => "PPP",
        NetworkInterfaceType.Wwanpp or NetworkInterfaceType.Wwanpp2 => L.T("Mobilt bredband", "Mobile broadband"),
        _ => t.ToString(),
    };
}
