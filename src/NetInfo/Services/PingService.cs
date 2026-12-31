using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace NetInfo.Services;

public readonly record struct PingResult(bool Success, double? RoundtripMs, IPStatus Status, IPAddress? Address);

public static class PingService
{
    private static readonly byte[] Payload = new byte[32];

    public static async Task<PingResult> PingAsync(string host, int timeoutMs = 2000, int ttl = 128, CancellationToken ct = default)
    {
        using var ping = new Ping();
        var sw = Stopwatch.StartNew();
        try
        {
            var reply = await ping.SendPingAsync(host, TimeSpan.FromMilliseconds(timeoutMs), Payload,
                new PingOptions(ttl, dontFragment: true), ct).ConfigureAwait(false);
            sw.Stop();
            if (reply.Status == IPStatus.Success)
            {
                // RoundtripTime är i hela ms och blir 0 för väldigt snabba svar (t.ex. routern).
                double ms = reply.RoundtripTime > 0
                    ? reply.RoundtripTime
                    : Math.Clamp(sw.Elapsed.TotalMilliseconds, 0.1, 0.9);
                return new PingResult(true, ms, reply.Status, reply.Address);
            }
            return new PingResult(false, sw.Elapsed.TotalMilliseconds, reply.Status, reply.Address);
        }
        catch (OperationCanceledException) { throw; }
        catch (PingException ex) when (ex.InnerException is SocketException)
        {
            return new PingResult(false, null, IPStatus.BadDestination, null);
        }
        catch
        {
            return new PingResult(false, null, IPStatus.Unknown, null);
        }
    }

    public static string Describe(IPStatus s) => s switch
    {
        IPStatus.Success => "OK",
        IPStatus.TimedOut => "Timeout",
        IPStatus.DestinationHostUnreachable => L.T("Värd ej nåbar", "Host unreachable"),
        IPStatus.DestinationNetworkUnreachable => L.T("Nät ej nåbart", "Network unreachable"),
        IPStatus.TtlExpired or IPStatus.TimeExceeded => L.T("TTL utgick", "TTL expired"),
        IPStatus.BadDestination => L.T("Okänd värd", "Unknown host"),
        _ => s.ToString(),
    };
}
