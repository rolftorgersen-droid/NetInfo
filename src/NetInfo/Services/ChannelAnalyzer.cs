namespace NetInfo.Services;

/// <summary>Kanalrekommendation för ett band.</summary>
public sealed record ChannelAdvice(
    string Band,
    int? CurrentChannel,
    int CurrentNeighbours,       // andra nät som stör den nuvarande kanalen
    double CurrentLoad,          // 0–100, hur trång den nuvarande kanalen är
    int BestChannel,
    string BestLabel,            // t.ex. "6" eller "36–48 (80 MHz)"
    double BestLoad,
    bool BestIsDfs,
    IReadOnlyDictionary<int, int> NetworksPerChannel);

/// <summary>
/// Räknar ut hur trånga kanalerna är utifrån närliggande nät (signalstyrka och överlapp) och föreslår
/// den bästa kanalen. Det egna nätet (samma SSID) räknas inte som störning.
/// </summary>
public static class ChannelAnalyzer
{
    public static readonly int[] Channels24 = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13];
    public static readonly int[] Channels5 = [36, 40, 44, 48, 52, 56, 60, 64, 100, 104, 108, 112, 116, 120, 124, 128, 132, 136, 140, 149, 153, 157, 161, 165];

    /// <summary>Kanaler som kräver radardetektering (DFS) i Europa.</summary>
    public static bool IsDfs(int ch) => ch is >= 52 and <= 144;

    /// <summary>Kanalerna ett nät faktiskt upptar (primärkanal + bredd).</summary>
    public static IEnumerable<int> OccupiedChannels(WifiNetwork n)
    {
        if (n.Band.StartsWith("2,4"))
        {
            // 20 MHz på 2,4 GHz överlappar ±4 kanaler; 40 MHz breder ut sig ytterligare.
            int spread = n.WidthMHz >= 40 ? 6 : 4;
            return Enumerable.Range(n.Channel - spread, spread * 2 + 1).Where(c => c is >= 1 and <= 14);
        }
        var (start, count) = Block(n.Channel, n.WidthMHz, n.Band);
        return Enumerable.Range(0, count).Select(i => start + i * 4);
    }

    /// <summary>Första kanal och antal 20 MHz-kanaler i blocket för en viss bredd (5/6 GHz).</summary>
    public static (int Start, int Count) Block(int ch, int width, string band)
    {
        int n = Math.Max(1, width / 20);
        if (n == 1) return (ch, 1);
        int baseCh = band.StartsWith('6') ? 1 : ch >= 149 ? 149 : 36;
        int step = n * 4;
        int start = baseCh + (ch - baseCh) / step * step;
        return (start, n);
    }

    /// <summary>Mittfrekvens i MHz för hela kanalbredden (används i kanaldiagrammet).</summary>
    public static double CenterFrequency(WifiNetwork n)
    {
        if (n.Band.StartsWith("2,4") || n.WidthMHz <= 20) return n.FrequencyMHz;
        var (start, count) = Block(n.Channel, n.WidthMHz, n.Band);
        double centerCh = start + (count - 1) * 2;
        return n.Band.StartsWith('6') ? 5950 + centerCh * 5 : 5000 + centerCh * 5;
    }

    /// <summary>Hur mycket ett nät stör, 0–1, utifrån signalstyrkan.</summary>
    private static double Weight(int rssi) => Math.Clamp((rssi + 92) / 42.0, 0, 1);

    public static ChannelAdvice? Analyze(IReadOnlyList<WifiNetwork> all, string band, string? ownSsid, int? currentChannel, int preferredWidth = 20)
    {
        var nets = all.Where(n => n.Band == band).ToList();
        var others = nets.Where(n => ownSsid is null || n.Ssid != ownSsid).ToList();
        if (nets.Count == 0) return null;

        bool is24 = band.StartsWith("2,4");
        var perChannel = new Dictionary<int, int>();
        foreach (var n in nets) perChannel[n.Channel] = perChannel.GetValueOrDefault(n.Channel) + 1;

        double Load(IEnumerable<int> channels)
        {
            var set = channels.ToHashSet();
            double load = 0;
            foreach (var n in others)
            {
                var occ = OccupiedChannels(n).ToList();
                if (is24)
                {
                    // Överlapp avtar med avståndet mellan kanalerna.
                    int dist = set.Min(c => Math.Abs(c - n.Channel));
                    int reach = n.WidthMHz >= 40 ? 7 : 5;
                    if (dist < reach) load += Weight(n.Rssi) * (reach - dist) / reach;
                }
                else if (occ.Any(set.Contains))
                {
                    load += Weight(n.Rssi);
                }
            }
            return Math.Min(100, load * 25);
        }

        int Neighbours(IEnumerable<int> channels)
        {
            var set = channels.ToHashSet();
            return others.Count(n => n.Rssi > -82 && (is24
                ? set.Min(c => Math.Abs(c - n.Channel)) < 5
                : OccupiedChannels(n).Any(set.Contains)));
        }

        double curLoad = 0;
        int curNeighbours = 0;
        if (currentChannel is int cc && cc > 0)
        {
            var blk = Block(cc, preferredWidth, band);
            List<int> curSet = is24 ? [cc] : Enumerable.Range(0, blk.Count).Select(i => blk.Start + i * 4).ToList();
            curLoad = Load(curSet);
            curNeighbours = Neighbours(curSet);
        }

        if (is24)
        {
            // Rekommendera bara de icke-överlappande kanalerna 1, 6 och 11.
            var best = new[] { 1, 6, 11 }.Select(c => (c, load: Load([c]))).OrderBy(x => x.load).ThenBy(x => x.c == 6 ? 0 : 1).First();
            return new ChannelAdvice(band, currentChannel, curNeighbours, curLoad, best.c, best.c.ToString(), best.load, false, perChannel);
        }

        if (band.StartsWith('5'))
        {
            int width = Math.Clamp(preferredWidth, 20, 80);
            int blockLen = width / 20;
            var starts = width switch
            {
                80 => new[] { 36, 52, 100, 116, 132, 149 },
                40 => new[] { 36, 44, 52, 60, 100, 108, 116, 124, 132, 149, 157 },
                _ => Channels5,
            };
            var best = starts
                .Select(s => (s, ch: Enumerable.Range(0, blockLen).Select(i => s + i * 4).ToList()))
                .Select(x => (x.s, x.ch, load: Load(x.ch), dfs: x.ch.Any(IsDfs)))
                // Föredra icke-DFS om skillnaden är liten.
                .OrderBy(x => x.load + (x.dfs ? 6 : 0) + (x.s >= 149 ? 4 : 0))
                .First();
            string label = blockLen == 1 ? best.s.ToString() : $"{best.s}–{best.ch[^1]} ({width} MHz)";
            return new ChannelAdvice(band, currentChannel, curNeighbours, curLoad, best.s, label, best.load, best.dfs, perChannel);
        }

        // 6 GHz: oftast mycket ledigt – ingen rekommendation behövs, men visa läget.
        return new ChannelAdvice(band, currentChannel, curNeighbours, curLoad, currentChannel ?? 0, currentChannel?.ToString() ?? "–", curLoad, false, perChannel);
    }

    public static string LoadText(double load) => load switch
    {
        < 15 => L.T("Ledig", "Free"),
        < 40 => L.T("Måttlig", "Moderate"),
        < 70 => L.T("Trång", "Crowded"),
        _ => L.T("Mycket trång", "Very crowded"),
    };
}
