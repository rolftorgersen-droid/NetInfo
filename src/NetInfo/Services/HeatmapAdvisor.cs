namespace NetInfo.Services;

/// <summary>Förslag på ny routerplacering. X och Y är andelar (0–1) av kartan.</summary>
public sealed record PlacementAdvice(double X, double Y, int Total, int GoodNow, int GoodAfter, double WorstNow, double WorstAfter, bool WorthMoving);

/// <summary>Förslag på var en mesh-nod eller accesspunkt gör mest nytta.</summary>
public sealed record MeshAdvice(double X, double Y, HeatPoint Near, int WeakCount);

/// <summary>Kanalråd för ett band, utifrån alla nät som hördes vid mätpunkterna.</summary>
public sealed record BandAdvice(string Band, ChannelAdvice Advice, bool ShouldChange);

/// <summary>Jämförelse mellan mätningen före och efter en ändring (samma platser).</summary>
public sealed record Comparison(int Matched, int BaselineCount, double AvgDelta, int Better, int Worse, int GoodBefore, int GoodAfter,
    double? SpeedBefore, double? SpeedAfter);

/// <summary>
/// Räknar fram förslag för täckningskartan. Allt bygger på mätpunkterna och är uppskattningar – väggar och
/// våningsplan syns inte på en planritning, men de syns i mätvärdena.
/// </summary>
public static class HeatmapAdvisor
{
    // ------------------------------------------------------------------ Routerplacering

    /// <summary>
    /// Föreslår en bättre plats för routern. En enkel radiomodell anpassas till mätningarna
    /// (signalen avtar med logaritmen av avståndet), och det som modellen inte förklarar räknas som
    /// "extra dämpning" vid punkten – t.ex. väggar runt ett rum. Sedan provas tusentals platser inom
    /// det mätta området, och den plats väljs där flest punkter får bra signal och den svagaste blir så stark som möjligt.
    /// </summary>
    public static PlacementAdvice? SuggestRouter(HeatProject p, double aspect)
    {
        if (p.RouterX is not double rx || p.RouterY is not double ry) return null;
        var pts = RouterPoints(p, rx, ry, aspect);
        if (pts.Count < 4) return null;

        double D(double x1, double y1, double x2, double y2)
        {
            double dx = x1 - x2, dy = (y1 - y2) / aspect;
            return Math.Max(0.02, Math.Sqrt(dx * dx + dy * dy));
        }

        // Anpassa rssi = a − 10·n·log10(d) med minsta kvadrat.
        var xs = pts.Select(q => Math.Log10(D(rx, ry, q.X, q.Y))).ToList();
        var ys = pts.Select(q => (double)q.AvgRssi).ToList();
        double mx = xs.Average(), my = ys.Average();
        double sxx = xs.Sum(x => (x - mx) * (x - mx)), sxy = xs.Zip(ys, (x, y) => (x - mx) * (y - my)).Sum();
        double n = sxx > 1e-6 ? Math.Clamp(-sxy / sxx / 10, 2, 5) : 3; // dämpningsexponent, 2 = fri sikt, 4–5 = många väggar
        double a = my + 10 * n * mx;
        var extra = pts.Select((q, i) => Math.Clamp(a - 10 * n * xs[i] - ys[i], -6, 25)).ToList();

        double Predict(double cx, double cy, int i) => Math.Min(-30, a - 10 * n * Math.Log10(D(cx, cy, pts[i].X, pts[i].Y)) - extra[i]);

        // Prova platser inom det mätta området (nära någon mätpunkt – routern ska stå inomhus).
        double minX = pts.Min(q => q.X), maxX = pts.Max(q => q.X), minY = pts.Min(q => q.Y), maxY = pts.Max(q => q.Y);
        const int steps = 48;
        (double x, double y, int good, double worst, double score) best = (rx, ry, 0, double.MinValue, double.MinValue);
        for (int i = 0; i <= steps; i++)
        for (int j = 0; j <= steps; j++)
        {
            double cx = minX + (maxX - minX) * i / steps, cy = minY + (maxY - minY) * j / steps;
            if (pts.Min(q => D(cx, cy, q.X, q.Y)) > 0.18) continue;
            var pred = Enumerable.Range(0, pts.Count).Select(k => Predict(cx, cy, k)).ToList();
            int good = pred.Count(v => v >= HeatmapMath.GoodRssi);
            double worst = pred.Min(), score = good * 1000 + worst + pred.Average() * 0.2;
            if (score > best.score) best = (cx, cy, good, worst, score);
        }

        int goodNow = pts.Count(q => q.AvgRssi >= HeatmapMath.GoodRssi);
        double worstNow = pts.Min(q => q.AvgRssi);
        bool farEnough = D(rx, ry, best.x, best.y) >= 0.06;
        bool worth = farEnough && (best.good > goodNow || best.worst - worstNow >= 4);
        return new PlacementAdvice(best.x, best.y, pts.Count, goodNow, best.good, worstNow, Math.Round(best.worst), worth);
    }

    /// <summary>
    /// Punkterna som var anslutna till själva routern (inte till en mesh-nod). Routern känns igen på
    /// åtkomstpunkten vid mätpunkten närmast routerns markering; de olika banden har oftast nästan samma MAC-adress.
    /// </summary>
    private static List<HeatPoint> RouterPoints(HeatProject p, double rx, double ry, double aspect)
    {
        var withSignal = p.Points.Where(q => q.Bssid.Length >= 14).ToList();
        if (withSignal.Count == 0) return [];
        var nearest = withSignal.OrderBy(q => Math.Pow(q.X - rx, 2) + Math.Pow((q.Y - ry) / aspect, 2)).First();
        var family = nearest.Bssid[..14];
        var list = withSignal.Where(q => q.Bssid.StartsWith(family, StringComparison.OrdinalIgnoreCase)).ToList();
        // Ingen tydlig familj (t.ex. slumpade adresser) – använd alla punkter.
        return list.Count >= withSignal.Count / 2 ? list : withSignal;
    }

    // ------------------------------------------------------------------ Mesh-nod

    /// <summary>
    /// Om det finns svaga platser: föreslår en mesh-nod vid den mätpunkt som fortfarande har bra signal
    /// (minst −65 dBm) och ligger närmast de svaga platserna. Där får noden en bra förbindelse bakåt
    /// till routern och räcker längre ut.
    /// </summary>
    public static MeshAdvice? SuggestMesh(HeatProject p, double aspect)
    {
        var weak = p.Points.Where(q => q.AvgRssi < HeatmapMath.GoodRssi).ToList();
        var strong = p.Points.Where(q => q.AvgRssi >= -65).ToList();
        if (weak.Count == 0 || strong.Count == 0) return null;
        double tx = weak.Average(q => q.X), ty = weak.Average(q => q.Y);
        var near = strong.OrderBy(q => Math.Pow(q.X - tx, 2) + Math.Pow((q.Y - ty) / aspect, 2)).First();
        // Lite närmare de svaga platserna än själva punkten, men inte för långt.
        double x = near.X + (tx - near.X) * 0.2, y = near.Y + (ty - near.Y) * 0.2;
        return new MeshAdvice(x, y, near, weak.Count);
    }

    // ------------------------------------------------------------------ Kanaler

    /// <summary>Kanalråd per band, utifrån de starkaste grannäten som hördes någonstans i hemmet.</summary>
    public static List<BandAdvice> SuggestChannels(HeatProject p, string ownSsid)
    {
        var result = new List<BandAdvice>();
        var all = p.Points.SelectMany(q => q.Networks)
            .GroupBy(n => n.Bssid)
            .Select(g => g.OrderByDescending(n => n.Rssi).First())
            .Select(n => new WifiNetwork(n.Ssid, n.Bssid, n.Rssi, 0, n.Channel, 0, n.Band, n.WidthMHz, "", 0, "", null, null, false))
            .ToList();
        if (all.Count == 0) return result;

        foreach (var band in new[] { "2,4 GHz", "5 GHz" })
        {
            // Den kanal det egna nätet använder på bandet just nu.
            int? current = p.Points.Where(q => q.Band == band && q.Ssid == ownSsid && q.Channel > 0)
                .GroupBy(q => q.Channel).OrderByDescending(g => g.Count()).Select(g => (int?)g.Key).FirstOrDefault()
                ?? all.Where(n => n.Band == band && n.Ssid == ownSsid && n.Channel > 0)
                    .GroupBy(n => n.Channel).OrderByDescending(g => g.Count()).Select(g => (int?)g.Key).FirstOrDefault();
            if (current is null) continue; // det egna nätet finns inte på bandet

            int width = all.Where(n => n.Band == band && n.Ssid == ownSsid).Select(n => n.WidthMHz).DefaultIfEmpty(band.StartsWith('5') ? 80 : 20).Max();
            if (ChannelAnalyzer.Analyze(all, band, ownSsid, current, width) is not { } advice) continue;

            bool sameChannel = band.StartsWith("2,4")
                ? advice.BestChannel == current
                : ChannelAnalyzer.Block(advice.BestChannel, Math.Clamp(width, 20, 80), band).Start == ChannelAnalyzer.Block(current.Value, Math.Clamp(width, 20, 80), band).Start;
            // Byt bara om det ger en tydlig förbättring.
            bool change = !sameChannel && advice.CurrentLoad >= 25 && advice.CurrentLoad - advice.BestLoad >= 15;
            result.Add(new BandAdvice(band, advice, change));
        }
        return result;
    }

    // ------------------------------------------------------------------ Före/efter

    /// <summary>Den punkt i <paramref name="points"/> som ligger på samma ställe som <paramref name="target"/>, om någon.</summary>
    public static HeatPoint? Match(HeatPoint target, IEnumerable<HeatPoint> points, double aspect) =>
        points.Select(q => (q, d: Math.Sqrt(Math.Pow(q.X - target.X, 2) + Math.Pow((q.Y - target.Y) / aspect, 2))))
            .Where(x => x.d <= 0.03)
            .OrderBy(x => x.d)
            .Select(x => x.q)
            .FirstOrDefault();

    public static Comparison? Compare(HeatProject p, double aspect)
    {
        if (p.Baseline is not { Count: > 0 } before) return null;
        var pairs = before.Select(b => (b, a: Match(b, p.Points, aspect))).Where(x => x.a is not null).Select(x => (x.b, a: x.a!)).ToList();
        if (pairs.Count == 0) return new Comparison(0, before.Count, 0, 0, 0, 0, 0, null, null);
        var deltas = pairs.Select(x => (double)(x.a.AvgRssi - x.b.AvgRssi)).ToList();
        var speedPairs = pairs.Where(x => x.a.LocalDownMbps is not null && x.b.LocalDownMbps is not null).ToList();
        return new Comparison(
            pairs.Count, before.Count, deltas.Average(),
            deltas.Count(d => d >= 3), deltas.Count(d => d <= -3),
            pairs.Count(x => x.b.AvgRssi >= HeatmapMath.GoodRssi), pairs.Count(x => x.a.AvgRssi >= HeatmapMath.GoodRssi),
            speedPairs.Count == 0 ? null : speedPairs.Average(x => x.b.LocalDownMbps!.Value),
            speedPairs.Count == 0 ? null : speedPairs.Average(x => x.a.LocalDownMbps!.Value));
    }
}
