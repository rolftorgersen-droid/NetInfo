using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NetInfo.Services;

/// <summary>Vilket värde täckningskartan visar.</summary>
public enum HeatLayer
{
    /// <summary>Signalen till det nät och den åtkomstpunkt datorn faktiskt var ansluten till.</summary>
    Connected,
    Band24,
    Band5,
    Band6,
    /// <summary>Hastigheten i hemnätet (nedladdning från NAS) i Mbit/s.</summary>
    Speed,
    /// <summary>Mobilens mätningar på webben: nedladdning ut till rolfit.se i Mbit/s.</summary>
    Mobile,
}

/// <summary>Beräkningar för täckningskartan: värden per mätpunkt, interpolering och färger.</summary>
public static class HeatmapMath
{
    /// <summary>Signal som används när det egna nätet inte hördes alls på ett band vid en punkt.</summary>
    public const int Unheard = -92;

    /// <summary>Gränsen för "bra" signal – räcker för video och samtal.</summary>
    public const int GoodRssi = -67;

    /// <summary>Gränsen för "bra" hastighet i hemnätet (Mbit/s).</summary>
    public const double GoodMbps = 100;

    /// <summary>Gränsen för "bra" i lagrets enhet (dBm eller Mbit/s).</summary>
    public static double GoodFor(HeatLayer layer) => layer switch
    {
        HeatLayer.Speed => GoodMbps,
        HeatLayer.Mobile => 50,
        _ => GoodRssi,
    };

    /// <summary>Om lagret visar hastighet (Mbit/s) i stället för signal (dBm).</summary>
    public static bool IsSpeed(HeatLayer layer) => layer is HeatLayer.Speed or HeatLayer.Mobile;

    /// <summary>Färg för ett värde i lagrets enhet.</summary>
    public static Color ColorFor(HeatLayer layer, double value) => IsSpeed(layer) ? SpeedColor(value) : ColorFor(value);

    /// <summary>Färg för en hastighet: rött under 10 Mbit/s, grönt från 400 Mbit/s (logaritmisk skala).</summary>
    public static Color SpeedColor(double mbps)
    {
        var t = Math.Clamp((Math.Log10(Math.Max(mbps, 1)) - 1) / (Math.Log10(400) - 1), 0, 1);
        return FromHsv(t * 120, 0.85, 0.95);
    }

    public static string? BandOf(HeatLayer layer) => layer switch
    {
        HeatLayer.Band24 => "2,4 GHz",
        HeatLayer.Band5 => "5 GHz",
        HeatLayer.Band6 => "6 GHz",
        _ => null,
    };

    /// <summary>Kartans eget nät: det SSID datorn oftast var ansluten till vid mätningarna.</summary>
    public static string OwnSsid(HeatProject p) =>
        p.Points.Where(x => x.Ssid.Length > 0).GroupBy(x => x.Ssid)
            .OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault() ?? "";

    /// <summary>Värdet vid en punkt för ett lager (dBm, eller Mbit/s för hastighet), eller null om det saknas uppgifter.</summary>
    public static double? Value(HeatPoint pt, HeatLayer layer, string ownSsid)
    {
        if (layer == HeatLayer.Connected) return pt.AvgRssi;
        if (IsSpeed(layer)) return pt.LocalDownMbps; // mobilens punkter görs om till HeatPoint med hastigheten här
        var band = BandOf(layer)!;
        int? best = pt.Band == band && pt.Ssid == ownSsid ? pt.AvgRssi : null;
        foreach (var n in pt.Networks)
            if (n.Ssid == ownSsid && n.Band == band)
                best = best is null ? n.Rssi : Math.Max(best.Value, n.Rssi);
        // Skanningen gjordes men det egna nätet hördes inte på bandet: räkna det som mycket svagt.
        if (best is null && pt.Networks.Count > 0) return Unheard;
        return best is null ? null : best.Value;
    }

    /// <summary>Om det egna nätet över huvud taget har hörts på lagrets band.</summary>
    public static bool LayerHasData(HeatProject p, HeatLayer layer, string ownSsid)
    {
        if (layer == HeatLayer.Connected) return p.Points.Count > 0;
        if (layer == HeatLayer.Speed) return p.Points.Any(pt => pt.LocalDownMbps is not null);
        if (layer == HeatLayer.Mobile) return p.Mobile.Any(m => m.DownMbps is not null);
        var band = BandOf(layer)!;
        return p.Points.Any(pt => (pt.Ssid == ownSsid && pt.Band == band)
                                  || pt.Networks.Any(n => n.Ssid == ownSsid && n.Band == band));
    }

    /// <summary>Färg för en signalstyrka: rött (svagt) via gult till grönt (starkt).</summary>
    public static Color ColorFor(double rssi)
    {
        var t = Math.Clamp((rssi + 85) / 35.0, 0, 1); // −85 dBm = rött, −50 dBm = grönt
        return FromHsv(t * 120, 0.85, 0.95);
    }

    private static Color FromHsv(double h, double s, double v)
    {
        double c = v * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = v - c;
        var (r, g, b) = h switch
        {
            < 60 => (c, x, 0d),
            < 120 => (x, c, 0d),
            _ => (0d, c, x),
        };
        return Color.FromRgb((byte)Math.Round((r + m) * 255), (byte)Math.Round((g + m) * 255), (byte)Math.Round((b + m) * 255));
    }

    /// <summary>Resultatet av en rendering: bilden och hur stor del av det mätta området som har bra signal.</summary>
    public sealed record HeatResult(WriteableBitmap Bitmap, double GoodShare);

    /// <summary>
    /// Ritar värmekartan som en liten bild (skalas upp mjukt i fönstret). Värdena mellan punkterna
    /// interpoleras med inverterat avstånd (IDW). Långt från alla mätpunkter tonas kartan bort,
    /// eftersom vi inte vet något om signalen där.
    /// </summary>
    /// <param name="points">Punkternas läge (0–1) och signal i dBm.</param>
    /// <param name="aspect">Kartans bredd delat med höjd.</param>
    /// <param name="layer">Lagret avgör färgskalan och vad som räknas som bra.</param>
    public static HeatResult Render(IReadOnlyList<(double X, double Y, double Value)> points, double aspect, HeatLayer layer, int gridWidth = 260)
    {
        int gw = gridWidth, gh = Math.Max(2, (int)Math.Round(gridWidth / aspect));
        var pixels = new int[gw * gh];
        const double reach = 0.14;  // full färg inom detta avstånd (andel av kartans bredd)
        const double fadeTo = 0.26; // helt bortonat här
        long covered = 0, good = 0;
        var goodLimit = GoodFor(layer);
        // Hastighet interpoleras logaritmiskt (100 → 400 Mbit/s är ett lika stort steg som 25 → 100).
        bool log = IsSpeed(layer);

        for (int j = 0; j < gh; j++)
        {
            double cy = (j + 0.5) / gh;
            for (int i = 0; i < gw; i++)
            {
                double cx = (i + 0.5) / gw;
                double num = 0, den = 0, dmin = double.MaxValue, exact = double.NaN;
                foreach (var p in points)
                {
                    double dx = cx - p.X, dy = (cy - p.Y) / aspect;
                    double d2 = dx * dx + dy * dy;
                    if (d2 < 1e-10) { exact = p.Value; dmin = 0; break; }
                    double w = 1 / d2; // IDW med potens 2
                    num += w * (log ? Math.Log10(Math.Max(p.Value, 0.1)) : p.Value);
                    den += w;
                    dmin = Math.Min(dmin, Math.Sqrt(d2));
                }
                if (points.Count == 0) continue;
                double value = !double.IsNaN(exact) ? exact : log ? Math.Pow(10, num / den) : num / den;
                double alpha = dmin <= reach ? 1 : dmin >= fadeTo ? 0 : 1 - (dmin - reach) / (fadeTo - reach);
                if (alpha <= 0) continue;

                covered++;
                if (value >= goodLimit) good++;

                var c = ColorFor(layer, value);
                byte a = (byte)Math.Round(alpha * 165);
                // Pbgra32: färgerna förmultipliceras med alfa.
                pixels[j * gw + i] = (a << 24) | (c.R * a / 255 << 16) | (c.G * a / 255 << 8) | (c.B * a / 255);
            }
        }

        var bmp = new WriteableBitmap(gw, gh, 96, 96, PixelFormats.Pbgra32, null);
        bmp.WritePixels(new Int32Rect(0, 0, gw, gh), pixels, gw * 4, 0);
        bmp.Freeze();
        return new HeatResult(bmp, covered == 0 ? 0 : (double)good / covered);
    }
}
