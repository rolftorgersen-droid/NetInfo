using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace NetInfo.Services;

/// <summary>
/// Tar reda på vad enheter i det lokala nätet heter, på tre sätt:
/// omvänd DNS (routerns namnlista), NetBIOS (Windows-datorer, NAS, skrivare) och mDNS/Bonjour
/// (iPhone, Mac, Chromecast, Android, smarta högtalare).
/// </summary>
public static class NameResolver
{
    public static async Task<string?> ResolveAsync(string ip, CancellationToken ct)
    {
        var dns = ReverseDnsAsync(ip, ct);
        var nb = NetBiosAsync(ip, ct);
        var md = MdnsAsync(ip, ct);
        await Task.WhenAll(dns, nb, md);
        return Clean(md.Result) ?? Clean(dns.Result) ?? Clean(nb.Result);
    }

    /// <summary>Tar bort domändelar som ".lan", ".home", ".local" och ".fritz.box".</summary>
    private static string? Clean(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        name = name.Trim().TrimEnd('.');
        if (IPAddress.TryParse(name, out _)) return null;
        var first = name.Split('.')[0];
        return first.Length == 0 ? null : first;
    }

    public static async Task<string?> ReverseDnsAsync(string ip, CancellationToken ct)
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

    // ------------------------------------------------------------------ NetBIOS

    /// <summary>NetBIOS-namnfråga (node status, UDP 137) – svarar med datorns namn.</summary>
    public static async Task<string?> NetBiosAsync(string ip, CancellationToken ct)
    {
        var q = new byte[50];
        BinaryPrimitives.WriteUInt16BigEndian(q, (ushort)Random.Shared.Next(ushort.MaxValue));
        BinaryPrimitives.WriteUInt16BigEndian(q.AsSpan(4), 1); // QDCOUNT
        q[12] = 0x20;
        // "*" följt av 15 nollor, kodat med NetBIOS första nivåns kodning.
        q[13] = (byte)('A' + (0x2A >> 4));
        q[14] = (byte)('A' + (0x2A & 0x0F));
        for (int i = 15; i < 45; i++) q[i] = (byte)'A';
        q[45] = 0;
        BinaryPrimitives.WriteUInt16BigEndian(q.AsSpan(46), 0x0021); // NBSTAT
        BinaryPrimitives.WriteUInt16BigEndian(q.AsSpan(48), 0x0001); // IN

        var resp = await QueryUdpAsync(ip, 137, q, 900, ct);
        if (resp is null || resp.Length < 57) return null;
        try
        {
            int pos = 12;
            pos = SkipName(resp, pos);
            pos += 2 + 2 + 4; // type, class, ttl
            pos += 2;         // rdlength
            int count = resp[pos++];
            for (int i = 0; i < count && pos + 18 <= resp.Length; i++, pos += 18)
            {
                var name = Encoding.ASCII.GetString(resp, pos, 15).TrimEnd(' ', '\0');
                byte suffix = resp[pos + 15];
                bool group = (resp[pos + 16] & 0x80) != 0;
                if (suffix == 0x00 && !group && name.Length > 0 && !name.StartsWith("__")) return name;
            }
        }
        catch (IndexOutOfRangeException) { }
        return null;
    }

    // ------------------------------------------------------------------ mDNS

    /// <summary>
    /// Omvänd mDNS-fråga direkt till enheten (UDP 5353). Enheter med Bonjour/mDNS svarar med sitt namn,
    /// t.ex. "Rolfs-iPhone.local".
    /// </summary>
    public static async Task<string?> MdnsAsync(string ip, CancellationToken ct)
    {
        if (!IPAddress.TryParse(ip, out var addr) || addr.AddressFamily != AddressFamily.InterNetwork) return null;
        var b = addr.GetAddressBytes();
        var qname = $"{b[3]}.{b[2]}.{b[1]}.{b[0]}.in-addr.arpa";

        var ms = new MemoryStream();
        var header = new byte[12];
        BinaryPrimitives.WriteUInt16BigEndian(header, (ushort)Random.Shared.Next(ushort.MaxValue));
        BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(4), 1);
        ms.Write(header);
        foreach (var label in qname.Split('.'))
        {
            var lb = Encoding.ASCII.GetBytes(label);
            ms.WriteByte((byte)lb.Length);
            ms.Write(lb);
        }
        ms.WriteByte(0);
        ms.Write([0x00, 0x0C, 0x00, 0x01]); // PTR, IN

        var resp = await QueryUdpAsync(ip, 5353, ms.ToArray(), 900, ct);
        if (resp is null || resp.Length < 12) return null;
        try
        {
            int qd = BinaryPrimitives.ReadUInt16BigEndian(resp.AsSpan(4));
            int an = BinaryPrimitives.ReadUInt16BigEndian(resp.AsSpan(6));
            int pos = 12;
            for (int i = 0; i < qd; i++) pos = SkipName(resp, pos) + 4;
            for (int i = 0; i < an; i++)
            {
                pos = SkipName(resp, pos);
                int type = BinaryPrimitives.ReadUInt16BigEndian(resp.AsSpan(pos));
                int rdlen = BinaryPrimitives.ReadUInt16BigEndian(resp.AsSpan(pos + 8));
                int rd = pos + 10;
                if (type == 12) return ReadName(resp, rd);
                pos = rd + rdlen;
            }
        }
        catch (IndexOutOfRangeException) { }
        catch (ArgumentOutOfRangeException) { }
        return null;
    }

    // ------------------------------------------------------------------ Hjälpare

    private static async Task<byte[]?> QueryUdpAsync(string ip, int port, byte[] packet, int timeoutMs, CancellationToken ct)
    {
        try
        {
            using var udp = new UdpClient(AddressFamily.InterNetwork);
            var ep = new IPEndPoint(IPAddress.Parse(ip), port);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeoutMs);
            await udp.SendAsync(packet, ep, cts.Token);
            while (true)
            {
                var res = await udp.ReceiveAsync(cts.Token);
                if (res.RemoteEndPoint.Address.Equals(ep.Address) && res.Buffer.Length >= 12
                    && res.Buffer[0] == packet[0] && res.Buffer[1] == packet[1])
                    return res.Buffer;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return null; } // timeout, ICMP port unreachable m.m.
    }

    private static int SkipName(byte[] buf, int pos)
    {
        while (true)
        {
            int len = buf[pos];
            if (len == 0) return pos + 1;
            if ((len & 0xC0) == 0xC0) return pos + 2;
            pos += len + 1;
        }
    }

    private static string ReadName(byte[] buf, int pos)
    {
        var sb = new StringBuilder();
        for (int guard = 0; guard < 64; guard++)
        {
            int len = buf[pos];
            if (len == 0) break;
            if ((len & 0xC0) == 0xC0)
            {
                pos = ((len & 0x3F) << 8) | buf[pos + 1];
                continue;
            }
            if (sb.Length > 0) sb.Append('.');
            sb.Append(Encoding.UTF8.GetString(buf, pos + 1, len));
            pos += len + 1;
        }
        return sb.ToString();
    }
}
