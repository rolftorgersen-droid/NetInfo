using System.Diagnostics;
using System.Globalization;
using System.Net;
using NetInfo.Infrastructure;

namespace NetInfo.Services;

public enum SpeedPhase { Connecting, Latency, Download, Upload, Done }

public sealed record SpeedProgress(SpeedPhase Phase, double Mbps, double Fraction);

public sealed record SpeedResult(
    DateTime When,
    double PingMs,
    double JitterMs,
    double DownloadMbps,
    double UploadMbps,
    string? Server,
    string? Isp,
    string? PublicIp,
    double DownloadPeakMbps = 0,
    double UploadPeakMbps = 0);

/// <summary>
/// Hastighetstest mot Cloudflares öppna mätservrar (speed.cloudflare.com) – samma som används av
/// speed.cloudflare.com i webbläsaren. Närmaste server väljs automatiskt via anycast.
/// </summary>
public sealed class SpeedTestService
{
    private const string BaseUrl = "https://speed.cloudflare.com";

    public TimeSpan DownloadDuration { get; init; } = TimeSpan.FromSeconds(10);
    public TimeSpan UploadDuration { get; init; } = TimeSpan.FromSeconds(8);
    public int DownloadStreams { get; init; } = 6;
    public int UploadStreams { get; init; } = 4;

    /// <summary>
    /// Tid i början av varje fas som inte räknas (uppkoppling och TCP slow start). Minst 1,5 s och en
    /// fjärdedel av fasen – via VPN eller med lång svarstid tar det längre tid innan hastigheten stabiliserats.
    /// </summary>
    private static TimeSpan WarmupFor(TimeSpan duration) =>
        TimeSpan.FromSeconds(Math.Max(1.5, duration.TotalSeconds * 0.25));

    private sealed class Counter { public long Bytes; public int Errors; }

    public async Task<SpeedResult> RunAsync(IProgress<SpeedProgress> progress, CancellationToken ct)
    {
        progress.Report(new SpeedProgress(SpeedPhase.Connecting, 0, 0));
        var info = await NetworkInfoService.GetPublicInfoAsync(ct);
        string? server = info is null ? null
            : string.Join(" ", new[] { info.City, info.Colo is null ? null : $"({info.Colo})" }.Where(s => !string.IsNullOrEmpty(s)));

        progress.Report(new SpeedProgress(SpeedPhase.Latency, 0, 0));
        var (ping, jitter) = await MeasureLatencyAsync(progress, ct);

        var (down, downPeak) = await MeasureThroughputAsync(SpeedPhase.Download, DownloadStreams, DownloadDuration, DownloadWorker, progress, ct);
        var (up, upPeak) = await MeasureThroughputAsync(SpeedPhase.Upload, UploadStreams, UploadDuration, UploadWorker, progress, ct);

        progress.Report(new SpeedProgress(SpeedPhase.Done, 0, 1));
        return new SpeedResult(DateTime.Now, ping, jitter, down, up,
            string.IsNullOrWhiteSpace(server) ? null : server, info?.Isp, info?.Ip, downPeak, upPeak);
    }

    // ---------------------------------------------------------------- Latens

    private static async Task<(double ping, double jitter)> MeasureLatencyAsync(IProgress<SpeedProgress> progress, CancellationToken ct)
    {
        const int count = 20;
        var samples = new List<double>();
        for (int i = 0; i < count + 1; i++)
        {
            ct.ThrowIfCancellationRequested();
            var sw = Stopwatch.StartNew();
            using var resp = await Http.Client.GetAsync($"{BaseUrl}/__down?bytes=0", HttpCompletionOption.ResponseHeadersRead, ct);
            sw.Stop();
            resp.EnsureSuccessStatusCode();
            if (i == 0) continue; // första anropet inkluderar TCP/TLS-uppkoppling

            var ms = sw.Elapsed.TotalMilliseconds - ServerTimeMs(resp);
            samples.Add(Math.Max(0.1, ms));
            progress.Report(new SpeedProgress(SpeedPhase.Latency, 0, (double)i / count));
        }

        // Jitter = genomsnittlig skillnad mellan på varandra följande mätningar (i mätordning).
        double jitter = samples.Zip(samples.Skip(1), (a, b) => Math.Abs(b - a)).DefaultIfEmpty(0).Average();
        var sorted = samples.Order().ToList();
        double median = sorted[sorted.Count / 2];
        return (median, jitter);
    }

    /// <summary>Cloudflare skickar "Server-Timing: cfRequestDuration;dur=1.23" – dra av serverns egen tid.</summary>
    private static double ServerTimeMs(HttpResponseMessage resp)
    {
        if (!resp.Headers.TryGetValues("Server-Timing", out var values)) return 0;
        foreach (var v in values)
        {
            var idx = v.IndexOf("dur=", StringComparison.OrdinalIgnoreCase);
            if (idx < 0) continue;
            var s = v[(idx + 4)..];
            var end = s.IndexOfAny([',', ';', ' ']);
            if (end >= 0) s = s[..end];
            if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) return d;
        }
        return 0;
    }

    // ---------------------------------------------------------------- Genomströmning

    /// <summary>
    /// Mäter genomströmningen. Returnerar snittet för den stabila delen av fasen (efter uppstarten) och
    /// toppvärdet (bästa sekunden). Live-värdet under testet är hastigheten den senaste sekunden.
    /// </summary>
    private async Task<(double Average, double Peak)> MeasureThroughputAsync(
        SpeedPhase phase, int streams, TimeSpan duration,
        Func<Counter, CancellationToken, Task> worker,
        IProgress<SpeedProgress> progress, CancellationToken ct)
    {
        var warmup = WarmupFor(duration);
        var counter = new Counter();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var sw = Stopwatch.StartNew();
        var workers = Enumerable.Range(0, streams).Select(_ => worker(counter, stop.Token)).ToArray();

        var samples = new List<(double t, long bytes)> { (0, 0) };
        long warmBytes = -1, endBytes = 0;
        double warmT = 0, endT = 0, peak = 0;

        try
        {
            while (sw.Elapsed < duration)
            {
                await Task.Delay(200, ct);
                double t = sw.Elapsed.TotalSeconds;
                long b = Interlocked.Read(ref counter.Bytes);
                samples.Add((t, b));

                // Mätfönstrets slut sätts här – inte efter att arbetarna stoppats. Tiden det tar att stänga
                // anslutningarna (särskilt via VPN) får inte räknas med, då blir resultatet för lågt.
                endT = t;
                endBytes = b;

                if (warmBytes < 0 && sw.Elapsed >= warmup) { warmBytes = b; warmT = t; }

                // Momentan hastighet över senaste sekunden
                var past = samples[0];
                for (int k = samples.Count - 1; k >= 0; k--)
                    if (samples[k].t <= t - 1.0) { past = samples[k]; break; }
                double dt = t - past.t;
                double mbps = dt > 0 ? (b - past.bytes) * 8 / dt / 1_000_000 : 0;
                if (warmBytes >= 0 && dt >= 0.9) peak = Math.Max(peak, mbps);
                progress.Report(new SpeedProgress(phase, mbps, Math.Min(1, t / duration.TotalSeconds)));

                if (b == 0 && counter.Errors >= streams * 3)
                    throw new HttpRequestException(L.T("Kunde inte nå mätservern (speed.cloudflare.com).", "Could not reach the test server (speed.cloudflare.com)."));
            }
        }
        finally
        {
            stop.Cancel();
            try { await Task.WhenAll(workers); } catch { /* avbrutna arbetare */ }
        }

        double seconds = endT - warmT;
        if (warmBytes < 0 || seconds <= 0.5) { warmBytes = 0; seconds = endT; } // för kort fas – använd hela
        double average = seconds > 0 ? (endBytes - warmBytes) * 8 / seconds / 1_000_000 : 0;
        return (average, Math.Max(peak, average));
    }

    private static async Task DownloadWorker(Counter counter, CancellationToken ct)
    {
        var buffer = new byte[128 * 1024];
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var resp = await Http.Client.GetAsync($"{BaseUrl}/__down?bytes=25000000",
                    HttpCompletionOption.ResponseHeadersRead, ct);
                resp.EnsureSuccessStatusCode();
                await using var stream = await resp.Content.ReadAsStreamAsync(ct);
                int n;
                while ((n = await stream.ReadAsync(buffer, ct)) > 0)
                    Interlocked.Add(ref counter.Bytes, n);
            }
            catch (OperationCanceledException) { return; }
            catch
            {
                Interlocked.Increment(ref counter.Errors);
                try { await Task.Delay(300, ct); } catch { return; }
            }
        }
    }

    private static async Task UploadWorker(Counter counter, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var content = new CountingContent(4 * 1024 * 1024, counter);
                using var resp = await Http.Client.PostAsync($"{BaseUrl}/__up", content, ct);
            }
            catch (OperationCanceledException) { return; }
            catch
            {
                Interlocked.Increment(ref counter.Errors);
                try { await Task.Delay(300, ct); } catch { return; }
            }
        }
    }

    /// <summary>Slumpdata som räknar hur många byte som faktiskt skickats.</summary>
    private sealed class CountingContent : HttpContent
    {
        private static readonly byte[] Chunk = CreateChunk();
        private readonly long _length;
        private readonly Counter _counter;

        public CountingContent(long length, Counter counter)
        {
            _length = length;
            _counter = counter;
            Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
        }

        private static byte[] CreateChunk()
        {
            var b = new byte[64 * 1024];
            Random.Shared.NextBytes(b);
            return b;
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken ct)
        {
            long remaining = _length;
            while (remaining > 0)
            {
                int n = (int)Math.Min(Chunk.Length, remaining);
                try
                {
                    await stream.WriteAsync(Chunk.AsMemory(0, n), ct);
                }
                catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
                {
                    // Anslutningen stängdes – helt normalt när uppladdningsfasen avbryts när tiden är slut,
                    // eller om servern avslutar förbindelsen. Sluta skicka; UploadWorker hanterar resten.
                    return;
                }
                Interlocked.Add(ref _counter.Bytes, n);
                remaining -= n;
            }
        }

        protected override bool TryComputeLength(out long length)
        {
            length = _length;
            return true;
        }
    }
}
