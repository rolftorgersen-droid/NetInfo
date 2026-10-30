using System.Net;
using System.Net.Http.Headers;

namespace NetInfo.Infrastructure;

/// <summary>Delad HttpClient för hela appen.</summary>
public static class Http
{
    public static HttpClient Client { get; } = Create();

    private static HttpClient Create()
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.None,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            MaxConnectionsPerServer = 16,
            ConnectTimeout = TimeSpan.FromSeconds(10),
        };
        var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("NetInfo", AppInfo.Version));
        return client;
    }

    /// <summary>Hämtar en text med timeout.</summary>
    public static async Task<string> GetStringAsync(string url, TimeSpan timeout, CancellationToken ct = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        return await Client.GetStringAsync(url, cts.Token).ConfigureAwait(false);
    }
}
