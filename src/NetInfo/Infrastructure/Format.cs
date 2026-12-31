using System.Globalization;

namespace NetInfo.Infrastructure;

public static class Format
{
    private static CultureInfo Culture => L.Culture;

    public static string Ms(double? ms) => ms is null ? "–" : ms < 10 ? $"{ms.Value.ToString("0.0", Culture)} ms" : $"{ms.Value:0} ms";

    public static string Mbps(double mbps) =>
        mbps >= 100 ? mbps.ToString("0", Culture) : mbps >= 10 ? mbps.ToString("0.0", Culture) : mbps.ToString("0.00", Culture);

    public static string Percent(double p) => p.ToString("0.#", Culture) + " %";

    public static string LinkSpeed(long bitsPerSecond)
    {
        if (bitsPerSecond <= 0) return "–";
        if (bitsPerSecond >= 1_000_000_000) return $"{(bitsPerSecond / 1_000_000_000d).ToString("0.#", Culture)} Gbit/s";
        if (bitsPerSecond >= 1_000_000) return $"{(bitsPerSecond / 1_000_000d).ToString("0.#", Culture)} Mbit/s";
        return $"{(bitsPerSecond / 1000d).ToString("0.#", Culture)} kbit/s";
    }

    public static string Bytes(long bytes)
    {
        string[] u = ["B", "kB", "MB", "GB", "TB"];
        double v = bytes;
        int i = 0;
        while (v >= 1024 && i < u.Length - 1) { v /= 1024; i++; }
        return $"{v.ToString(i == 0 ? "0" : "0.0", Culture)} {u[i]}";
    }

    /// <summary>
    /// Bandet som det visas: "2,4 GHz" eller "2.4 GHz". I koden, i sparade mätningar och i kartfilerna heter bandet
    /// alltid "2,4 GHz" oavsett språk – använd det här bara i texter.
    /// </summary>
    public static string Band(string? band) => band is null ? "" : L.IsEnglish ? band.Replace(',', '.') : band;

    public static string Mac(string raw)
    {
        if (string.IsNullOrEmpty(raw)) return "–";
        return string.Join("-", Enumerable.Range(0, raw.Length / 2).Select(i => raw.Substring(i * 2, 2)));
    }
}
