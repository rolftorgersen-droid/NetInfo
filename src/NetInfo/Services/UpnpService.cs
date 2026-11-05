using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Xml.Linq;
using NetInfo.Infrastructure;

namespace NetInfo.Services;

/// <summary>En enhet som svarade på UPnP-sökning (SSDP) i det lokala nätet.</summary>
public sealed record UpnpDevice(
    string Ip,
    string Location,
    string? FriendlyName,
    string? Manufacturer,
    string? ModelName,
    string? ModelNumber,
    string? DeviceType,
    string? PresentationUrl,
    string? WanControlUrl,
    string? WanServiceType)
{
    public bool IsGateway => WanControlUrl is not null || (DeviceType?.Contains("InternetGatewayDevice") ?? false);

    /// <summary>T.ex. "ASUS RT-AX58U" eller "Sonos Play:1".</summary>
    public string? Model
    {
        get
        {
            var model = string.Join(" ", new[] { ModelName, ModelNumber }
                .Where(s => !string.IsNullOrWhiteSpace(s)).Distinct()).Trim();
            if (model.Length == 0) return Manufacturer;
            if (Manufacturer is { Length: > 0 } m && !model.StartsWith(m.Split(' ')[0], StringComparison.OrdinalIgnoreCase))
                return $"{ShortVendor(m)} {model}";
            return model;
        }
    }

    private static string ShortVendor(string m) => m.Split([',', '('], 2)[0]
        .Replace(" Corporation", "").Replace(" Inc.", "").Replace(" Co., Ltd.", "").Trim();
}

/// <summary>
/// UPnP: hittar routern och andra enheter (TV, högtalare, skrivare, NAS) med namn och modell, och kan
/// fråga routern om dess adress mot internet – det avgör säkert om det finns dubbel NAT eller CGNAT.
/// Allt sker bara i det lokala nätet.
/// </summary>
public static class UpnpService
{
    private static readonly IPEndPoint SsdpEndpoint = new(IPAddress.Parse("239.255.255.250"), 1900);
    private static readonly SemaphoreSlim Gate = new(1);
    private static (DateTime When, IReadOnlyList<UpnpDevice> Devices)? _cache;

    /// <summary>Söker efter UPnP-enheter. Resultatet sparas i två minuter.</summary>
    public static async Task<IReadOnlyList<UpnpDevice>> DiscoverAsync(CancellationToken ct = default, bool refresh = false)
    {
        await Gate.WaitAsync(ct);
        try
        {
            if (!refresh && _cache is { } c && DateTime.Now - c.When < TimeSpan.FromMinutes(2)) return c.Devices;
            var devices = await DiscoverCoreAsync(ct);
            _cache = (DateTime.Now, devices);
            return devices;
        }
        finally { Gate.Release(); }
    }

    /// <summary>Routern (Internet Gateway Device), om den har UPnP påslaget.</summary>
    public static async Task<UpnpDevice?> FindGatewayAsync(string? gatewayIp, CancellationToken ct = default)
    {
        var all = await DiscoverAsync(ct);
        return all.Where(d => d.IsGateway)
            .OrderByDescending(d => d.Ip == gatewayIp)
            .ThenByDescending(d => d.WanControlUrl is not null)
            .FirstOrDefault();
    }

    private static async Task<IReadOnlyList<UpnpDevice>> DiscoverCoreAsync(CancellationToken ct)
    {
        var range = DeviceScanService.GetLocalRange();
        var locations = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); // location → ip
        try
        {
            using var udp = range is null ? new UdpClient(0) : new UdpClient(new IPEndPoint(range.Self, 0));
            udp.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 2);

            string Search(string st) =>
                "M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nMX: 2\r\n" +
                $"ST: {st}\r\nUSER-AGENT: Windows/10 UPnP/1.1 NetInfo/{AppInfo.Version}\r\n\r\n";

            foreach (var st in new[] { "urn:schemas-upnp-org:device:InternetGatewayDevice:1", "upnp:rootdevice", "ssdp:all" })
            {
                var bytes = Encoding.ASCII.GetBytes(Search(st));
                await udp.SendAsync(bytes, SsdpEndpoint, ct);
            }

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(3));
            try
            {
                while (true)
                {
                    var res = await udp.ReceiveAsync(cts.Token);
                    var text = Encoding.ASCII.GetString(res.Buffer);
                    var loc = Header(text, "LOCATION");
                    if (loc is null || !Uri.TryCreate(loc, UriKind.Absolute, out var uri)) continue;
                    // Bara enheter i det egna nätet (privata adresser).
                    if (!IPAddress.TryParse(uri.Host, out var host) || !DiagnosisService.IsPrivate(host.ToString())) continue;
                    locations.TryAdd(loc, res.RemoteEndPoint.Address.ToString());
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { /* tiden ute */ }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (SocketException) { return []; }

        var devices = await Task.WhenAll(locations.Select(kv => DescribeAsync(kv.Key, kv.Value, ct)));
        return devices.Where(d => d is not null).Select(d => d!)
            // En enhet kan annonsera flera beskrivningar – behåll den med mest uppgifter.
            .GroupBy(d => d.Ip)
            .Select(g => g.OrderByDescending(d => d.WanControlUrl is not null).ThenByDescending(d => (d.ModelName?.Length ?? 0) + (d.FriendlyName?.Length ?? 0)).First())
            .ToList();
    }

    private static async Task<UpnpDevice?> DescribeAsync(string location, string ip, CancellationToken ct)
    {
        try
        {
            var xml = await Http.GetStringAsync(location, TimeSpan.FromSeconds(4), ct);
            var doc = XDocument.Parse(xml);
            XNamespace ns = doc.Root?.Name.Namespace ?? XNamespace.None;
            var dev = doc.Root?.Element(ns + "device");
            if (dev is null) return null;
            string? V(XElement e, string n) => e.Element(ns + n)?.Value?.Trim() is { Length: > 0 } v ? v : null;

            var baseUri = new Uri(doc.Root!.Element(ns + "URLBase")?.Value is { Length: > 0 } b ? b : location);

            // Leta efter WANIPConnection/WANPPPConnection i hela enhetsträdet.
            string? control = null, serviceType = null;
            foreach (var svc in dev.Descendants(ns + "service"))
            {
                var type = svc.Element(ns + "serviceType")?.Value ?? "";
                if (!type.Contains("WANIPConnection") && !type.Contains("WANPPPConnection")) continue;
                var url = svc.Element(ns + "controlURL")?.Value;
                if (string.IsNullOrWhiteSpace(url)) continue;
                control = new Uri(baseUri, url.Trim()).ToString();
                serviceType = type.Trim();
                if (type.Contains("WANIPConnection")) break;
            }

            string? pres = V(dev, "presentationURL");
            if (pres is not null && Uri.TryCreate(baseUri, pres, out var pu)) pres = pu.ToString();

            return new UpnpDevice(ip, location, V(dev, "friendlyName"), V(dev, "manufacturer"), V(dev, "modelName"),
                V(dev, "modelNumber"), V(dev, "deviceType"), pres, control, serviceType);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return null; }
    }

    /// <summary>Frågar routern vilken adress den har mot internet (WAN). Null om den inte svarar.</summary>
    public static async Task<string?> GetExternalIpAsync(UpnpDevice gateway, CancellationToken ct = default)
    {
        if (gateway.WanControlUrl is null || gateway.WanServiceType is null) return null;
        var body =
            "<?xml version=\"1.0\"?>" +
            "<s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\">" +
            $"<s:Body><u:GetExternalIPAddress xmlns:u=\"{gateway.WanServiceType}\" /></s:Body></s:Envelope>";
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, gateway.WanControlUrl)
            {
                Content = new StringContent(body, Encoding.UTF8, "text/xml"),
            };
            req.Headers.TryAddWithoutValidation("SOAPAction", $"\"{gateway.WanServiceType}#GetExternalIPAddress\"");
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(4));
            using var resp = await Http.Client.SendAsync(req, cts.Token);
            if (!resp.IsSuccessStatusCode) return null;
            var doc = XDocument.Parse(await resp.Content.ReadAsStringAsync(cts.Token));
            var ip = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "NewExternalIPAddress")?.Value?.Trim();
            return IPAddress.TryParse(ip, out _) ? ip : null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return null; }
    }

    private static string? Header(string response, string name)
    {
        foreach (var line in response.Split("\r\n"))
        {
            var i = line.IndexOf(':');
            if (i > 0 && line[..i].Trim().Equals(name, StringComparison.OrdinalIgnoreCase))
                return line[(i + 1)..].Trim();
        }
        return null;
    }
}
