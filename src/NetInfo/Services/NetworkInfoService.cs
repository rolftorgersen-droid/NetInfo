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

    /// <summary>Offentlig IP och leverantör via Cloudflare (med reserv till ipify).</summary>
    public static async Task<PublicInfo?> GetPublicInfoAsync(CancellationToken ct = default)
    {
        try
        {
            var json = await Http.GetStringAsync("https://speed.cloudflare.com/meta", TimeSpan.FromSeconds(6), ct);
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            string? S(string n) => r.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            var ip = S("clientIp");
            if (!string.IsNullOrEmpty(ip))
                return new PublicInfo(ip, S("asOrganization"), S("city"), S("country"), S("colo"));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { /* prova reserv */ }

        try
        {
            var ip = (await Http.GetStringAsync("https://api.ipify.org", TimeSpan.FromSeconds(6), ct)).Trim();
            return new PublicInfo(ip, null, null, null, null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return null; }
    }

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
            or NetworkInterfaceType.FastEthernetFx or NetworkInterfaceType.Ethernet3Megabit => "Ethernet (kabel)",
        NetworkInterfaceType.Wireless80211 => "Wi-Fi",
        NetworkInterfaceType.Ppp => "PPP",
        NetworkInterfaceType.Wwanpp or NetworkInterfaceType.Wwanpp2 => "Mobilt bredband",
        _ => t.ToString(),
    };
}
