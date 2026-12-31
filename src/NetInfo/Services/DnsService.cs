using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace NetInfo.Services;

public sealed record DnsLookupResult(string Query, double Ms, IReadOnlyList<string> Addresses, string? Error);

public static class DnsService
{
    /// <summary>Uppslag via Windows egen resolver (som programmen på datorn använder).</summary>
    public static async Task<DnsLookupResult> LookupAsync(string query, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            if (IPAddress.TryParse(query, out var ip))
            {
                var entry = await Dns.GetHostEntryAsync(ip.ToString(), ct);
                sw.Stop();
                return new DnsLookupResult(query, sw.Elapsed.TotalMilliseconds, [entry.HostName], null);
            }
            var addrs = await Dns.GetHostAddressesAsync(query, ct);
            sw.Stop();
            return new DnsLookupResult(query, sw.Elapsed.TotalMilliseconds,
                addrs.OrderBy(a => a.AddressFamily == AddressFamily.InterNetwork ? 0 : 1).Select(a => a.ToString()).ToList(), null);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            sw.Stop();
            return new DnsLookupResult(query, sw.Elapsed.TotalMilliseconds, [], ex is SocketException ? L.T("Namnet kunde inte slås upp.", "The name could not be looked up.") : ex.Message);
        }
    }

    /// <summary>
    /// Skickar en egen DNS-fråga (A-post, UDP port 53) direkt till en viss DNS-server och mäter svarstiden.
    /// Används för att jämföra olika DNS-servrar. Returnerar null vid timeout/fel.
    /// </summary>
    public static async Task<double?> QueryServerAsync(IPAddress server, string domain, int timeoutMs, CancellationToken ct)
    {
        using var udp = new UdpClient(server.AddressFamily);
        var id = (ushort)Random.Shared.Next(ushort.MaxValue);
        var packet = BuildQuery(id, domain);
        var ep = new IPEndPoint(server, 53);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeoutMs);
        var sw = Stopwatch.StartNew();
        try
        {
            await udp.SendAsync(packet, ep, cts.Token);
            while (true)
            {
                var res = await udp.ReceiveAsync(cts.Token);
                var buf = res.Buffer;
                if (buf.Length < 12) continue;
                if (BinaryPrimitives.ReadUInt16BigEndian(buf) != id) continue;
                sw.Stop();
                int rcode = buf[3] & 0x0F;
                return rcode is 0 or 3 ? sw.Elapsed.TotalMilliseconds : null; // 3 = NXDOMAIN, men servern svarade
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null; // timeout
        }
        catch (SocketException)
        {
            return null;
        }
    }

    private static byte[] BuildQuery(ushort id, string domain)
    {
        var ms = new MemoryStream();
        Span<byte> header = stackalloc byte[12];
        BinaryPrimitives.WriteUInt16BigEndian(header[0..], id);
        BinaryPrimitives.WriteUInt16BigEndian(header[2..], 0x0100); // standardfråga, rekursion önskas
        BinaryPrimitives.WriteUInt16BigEndian(header[4..], 1);      // QDCOUNT
        ms.Write(header);
        foreach (var label in domain.TrimEnd('.').Split('.'))
        {
            var bytes = System.Text.Encoding.ASCII.GetBytes(label);
            ms.WriteByte((byte)bytes.Length);
            ms.Write(bytes);
        }
        ms.WriteByte(0);
        ms.Write([0, 1, 0, 1]); // QTYPE=A, QCLASS=IN
        return ms.ToArray();
    }
}
