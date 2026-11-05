using System.Text.Json;

namespace NetInfo.Services;

/// <summary>En mätpunkt i signalvandringen (ett rum eller en plats).</summary>
public sealed record WalkPoint
{
    public DateTime When { get; init; }
    public string Place { get; init; } = "";
    public string Ssid { get; init; } = "";
    public int AvgRssi { get; init; }
    public int MinRssi { get; init; }
    public int MaxRssi { get; init; }
    public double LinkMbps { get; init; }
    public string Band { get; init; } = "";
    public int Channel { get; init; }
    public string Bssid { get; init; } = "";
    public double? RouterMs { get; init; }
    public double RouterLoss { get; init; }
}

/// <summary>Signalvandringens mätpunkter, sparas i %LocalAppData%\NetInfo\signalvandring.json.</summary>
public static class SignalWalkStore
{
    private static readonly string FilePath = Path.Combine(AppInfo.DataFolder, "signalvandring.json");
    private static List<WalkPoint>? _items;

    public static List<WalkPoint> Items => _items ??= Load();

    public static void Save()
    {
        try { File.WriteAllText(FilePath, JsonSerializer.Serialize(Items)); }
        catch { /* inte kritiskt */ }
    }

    private static List<WalkPoint> Load()
    {
        try
        {
            if (File.Exists(FilePath)) return JsonSerializer.Deserialize<List<WalkPoint>>(File.ReadAllText(FilePath)) ?? [];
        }
        catch { /* börja om */ }
        return [];
    }
}
