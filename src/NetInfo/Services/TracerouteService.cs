using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;

namespace NetInfo.Services;

public sealed record TraceHop(int Hop, string? Address, string? HostName, double?[] Times, bool IsDestination);

public static class TracerouteService
{
    /// <summary>Kör traceroute med ICMP och stegvis ökande TTL. Varje hopp rapporteras när det är klart.</summary>
    public static async Task TraceAsync(string host, int maxHops, IProgress<TraceHop> progress, CancellationToken ct)
    {
        var target = (await Dns.GetHostAddressesAsync(host, ct))
            .OrderBy(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 0 : 1)
            .First();

        var buffer = new byte[32];
        for (int ttl = 1; ttl <= maxHops; ttl++)
        {
            ct.ThrowIfCancellationRequested();
            var times = new double?[3];
            IPAddress? hopAddr = null;
            bool reached = false;

            for (int probe = 0; probe < 3; probe++)
            {
                using var ping = new Ping();
                var sw = Stopwatch.StartNew();
                PingReply reply;
                try
                {
                    reply = await ping.SendPingAsync(target, TimeSpan.FromMilliseconds(2500), buffer,
                        new PingOptions(ttl, dontFragment: true), ct);
                }
                catch (OperationCanceledException) { throw; }
                catch { continue; }
                sw.Stop();

                if (reply.Status is IPStatus.Success or IPStatus.TtlExpired or IPStatus.TimeExceeded)
                {
                    hopAddr ??= reply.Address;
                    times[probe] = reply.Status == IPStatus.Success && reply.RoundtripTime > 0
                        ? reply.RoundtripTime
                        : Math.Max(0.1, sw.Elapsed.TotalMilliseconds);
                    if (reply.Status == IPStatus.Success) reached = true;
                }
            }

            string? name = null;
            if (hopAddr is not null)
            {
                try
                {
                    using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    cts.CancelAfter(1500);
                    var entry = await Dns.GetHostEntryAsync(hopAddr.ToString(), cts.Token);
                    if (!string.Equals(entry.HostName, hopAddr.ToString(), StringComparison.OrdinalIgnoreCase))
                        name = entry.HostName;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch { /* inget namn */ }
            }

            progress.Report(new TraceHop(ttl, hopAddr?.ToString(), name, times, reached));
            if (reached) return;
        }
    }
}
