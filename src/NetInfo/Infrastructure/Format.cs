using System.Globalization;

namespace NetInfo.Infrastructure;

public static class Format
{
    private static readonly CultureInfo Sv = CultureInfo.GetCultureInfo("sv-SE");

    public static string Ms(double? ms) => ms is null ? "–" : ms < 10 ? $"{ms.Value.ToString("0.0", Sv)} ms" : $"{ms.Value:0} ms";

    public static string Mbps(double mbps) =>
        mbps >= 100 ? mbps.ToString("0", Sv) : mbps >= 10 ? mbps.ToString("0.0", Sv) : mbps.ToString("0.00", Sv);

    public static string Percent(double p) => p.ToString("0.#", Sv) + " %";

    public static string LinkSpeed(long bitsPerSecond)
    {
        if (bitsPerSecond <= 0) return "–";
        if (bitsPerSecond >= 1_000_000_000) return $"{(bitsPerSecond / 1_000_000_000d).ToString("0.#", Sv)} Gbit/s";
        if (bitsPerSecond >= 1_000_000) return $"{(bitsPerSecond / 1_000_000d).ToString("0.#", Sv)} Mbit/s";
        return $"{(bitsPerSecond / 1000d).ToString("0.#", Sv)} kbit/s";
    }

    public static string Bytes(long bytes)
    {
        string[] u = ["B", "kB", "MB", "GB", "TB"];
        double v = bytes;
        int i = 0;
        while (v >= 1024 && i < u.Length - 1) { v /= 1024; i++; }
        return $"{v.ToString(i == 0 ? "0" : "0.0", Sv)} {u[i]}";
    }

    public static string Mac(string raw)
    {
        if (string.IsNullOrEmpty(raw)) return "–";
        return string.Join("-", Enumerable.Range(0, raw.Length / 2).Select(i => raw.Substring(i * 2, 2)));
    }
}
