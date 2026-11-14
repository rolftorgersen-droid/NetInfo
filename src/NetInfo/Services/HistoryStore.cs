using System.Text.Json;

namespace NetInfo.Services;

/// <summary>Sammanfattning av en diagnos, sparad per nätverk.</summary>
public sealed record HistoryEntry
{
    public DateTime When { get; init; }
    public string NetworkKey { get; init; } = "";
    public string NetworkName { get; init; } = "";
    public bool Quick { get; init; }
    /// <summary>Bara hastighetstest (sidan Hastighetstest), ingen diagnos – har inget betyg.</summary>
    public bool SpeedOnly { get; init; }
    public string? Isp { get; init; }
    public int Score { get; init; }
    public double? DownMbps { get; init; }
    public double? UpMbps { get; init; }
    public double? RouterMs { get; init; }
    public double? InternetMs { get; init; }
    public double LossPercent { get; init; }
    public int? Rssi { get; init; }
    public string? Band { get; init; }
}

/// <summary>Diagnoshistorik i %LocalAppData%\NetInfo\history.json (högst 300 mätningar).</summary>
public static class HistoryStore
{
    private static readonly string FilePath = Path.Combine(AppInfo.DataFolder, "history.json");
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };
    private static List<HistoryEntry>? _items;

    private static List<HistoryEntry> Items => _items ??= Load();

    public static IReadOnlyList<HistoryEntry> All => Items;

    /// <summary>Tidigare mätningar på ett visst nät, nyast först.</summary>
    public static IReadOnlyList<HistoryEntry> ForNetwork(string key) =>
        Items.Where(e => e.NetworkKey == key).OrderByDescending(e => e.When).ToList();

    public static void Add(HistoryEntry entry)
    {
        Items.Add(entry);
        if (Items.Count > 300) Items.RemoveRange(0, Items.Count - 300);
        Save();
    }

    public static void RemoveAll(Predicate<HistoryEntry> match)
    {
        Items.RemoveAll(match);
        Save();
    }

    public static void Clear()
    {
        Items.Clear();
        Save();
    }

    private static List<HistoryEntry> Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<List<HistoryEntry>>(File.ReadAllText(FilePath)) ?? [];
        }
        catch { /* trasig fil – börja om */ }
        return [];
    }

    private static void Save()
    {
        try { File.WriteAllText(FilePath, JsonSerializer.Serialize(Items, Json)); }
        catch { /* inte kritiskt */ }
    }
}
