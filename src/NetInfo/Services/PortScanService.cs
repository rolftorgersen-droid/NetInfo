using System.Diagnostics;
using System.Net.Sockets;

namespace NetInfo.Services;

public sealed record PortResult(int Port, bool Open, double? Ms, string Service);

public static class PortScanService
{
    public static readonly IReadOnlyDictionary<int, string> WellKnown = new Dictionary<int, string>
    {
        [20] = L.T("FTP-data", "FTP data"), [21] = "FTP", [22] = "SSH", [23] = "Telnet", [25] = "SMTP", [53] = "DNS",
        [80] = "HTTP", [110] = "POP3", [123] = "NTP", [135] = "RPC", [139] = "NetBIOS", [143] = "IMAP",
        [443] = "HTTPS", [445] = "SMB", [465] = "SMTPS", [587] = "SMTP (submission)", [993] = "IMAPS",
        [995] = "POP3S", [1433] = "SQL Server", [1883] = "MQTT", [3306] = "MySQL", [3389] = L.T("Fjärrskrivbord", "Remote Desktop"),
        [5432] = "PostgreSQL", [5900] = "VNC", [8080] = "HTTP (alt)", [8443] = "HTTPS (alt)",
    };

    public static readonly int[] CommonPorts = [21, 22, 23, 25, 53, 80, 110, 135, 139, 143, 443, 445, 587, 993, 995, 1433, 3306, 3389, 5900, 8080, 8443];

    /// <summary>Tolkar t.ex. "80, 443, 8000-8010". Kastar FormatException vid ogiltig inmatning.</summary>
    public static List<int> ParsePorts(string text)
    {
        var set = new SortedSet<int>();
        foreach (var raw in text.Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries))
        {
            var part = raw.Trim();
            var dash = part.IndexOf('-');
            if (dash > 0)
            {
                int a = int.Parse(part[..dash]), b = int.Parse(part[(dash + 1)..]);
                if (a > b) (a, b) = (b, a);
                if (a < 1 || b > 65535) throw new FormatException(L.T("Portar måste vara 1–65535.", "Ports must be 1–65535."));
                if (b - a > 5000) throw new FormatException(L.T("Max 5000 portar per intervall.", "Max 5000 ports per range."));
                for (int p = a; p <= b; p++) set.Add(p);
            }
            else
            {
                int p = int.Parse(part);
                if (p < 1 || p > 65535) throw new FormatException(L.T("Portar måste vara 1–65535.", "Ports must be 1–65535."));
                set.Add(p);
            }
        }
        if (set.Count == 0) throw new FormatException(L.T("Ange minst en port.", "Enter at least one port."));
        return [.. set];
    }

    public static async Task ScanAsync(string host, IReadOnlyList<int> ports, int timeoutMs,
        IProgress<PortResult> progress, CancellationToken ct)
    {
        // Slå upp namnet en gång istället för en gång per port.
        var address = (await System.Net.Dns.GetHostAddressesAsync(host, ct))
            .OrderBy(a => a.AddressFamily == AddressFamily.InterNetwork ? 0 : 1)
            .First();

        using var gate = new SemaphoreSlim(64);
        var tasks = ports.Select(async port =>
        {
            await gate.WaitAsync(ct);
            try
            {
                progress.Report(await ProbeAsync(address, port, timeoutMs, ct));
            }
            finally
            {
                gate.Release();
            }
        });
        await Task.WhenAll(tasks);
    }

    private static async Task<PortResult> ProbeAsync(System.Net.IPAddress host, int port, int timeoutMs, CancellationToken ct)
    {
        var name = WellKnown.TryGetValue(port, out var n) ? n : "";
        using var client = new TcpClient(host.AddressFamily);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeoutMs);
        var sw = Stopwatch.StartNew();
        try
        {
            await client.ConnectAsync(host, port, cts.Token);
            sw.Stop();
            return new PortResult(port, true, sw.Elapsed.TotalMilliseconds, name);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch
        {
            return new PortResult(port, false, null, name);
        }
    }
}
