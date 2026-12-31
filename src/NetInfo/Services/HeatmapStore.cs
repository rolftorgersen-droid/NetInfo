using System.Text.Json;

namespace NetInfo.Services;

/// <summary>Ett Wi-Fi-nät (en åtkomstpunkt) som hördes vid en mätpunkt på täckningskartan.</summary>
public sealed record HeatNetwork(string Ssid, string Bssid, string Band, int Channel, int Rssi)
{
    /// <summary>Kanalbredd i MHz (20, 40, 80 …), används för kanalråden.</summary>
    public int WidthMHz { get; init; } = 20;
}

/// <summary>En mätpunkt på täckningskartan. X och Y är andelar (0–1) av kartans bredd och höjd.</summary>
public sealed class HeatPoint
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public double X { get; set; }
    public double Y { get; set; }
    public string Name { get; set; } = "";
    public DateTime When { get; set; }

    // Den egna anslutningen medan mätningen pågick.
    public string Ssid { get; set; } = "";
    public string Bssid { get; set; } = "";
    public string Band { get; set; } = "";
    public int Channel { get; set; }
    public int AvgRssi { get; set; }
    public int MinRssi { get; set; }
    public int MaxRssi { get; set; }
    public double LinkMbps { get; set; }
    public double? RouterMs { get; set; }
    public double RouterLoss { get; set; }

    /// <summary>Hastighet i hemnätet mot NAS-mappen (Mbit/s), om den mättes.</summary>
    public double? LocalDownMbps { get; set; }
    public double? LocalUpMbps { get; set; }

    /// <summary>Alla nät som hördes vid punkten (egna och grannarnas), från en Wi-Fi-skanning.</summary>
    public List<HeatNetwork> Networks { get; set; } = [];
}

/// <summary>En mätning gjord med mobilen på rolfit.se/tackning/ (svarstid och hastighet ut till rolfit.se).</summary>
public sealed class MobilePoint
{
    public string Id { get; set; } = "";
    public double X { get; set; }
    public double Y { get; set; }
    public string Name { get; set; } = "";
    public DateTime When { get; set; }
    public string Device { get; set; } = "";
    public double? PingMs { get; set; }
    public double? JitterMs { get; set; }
    public double? DownMbps { get; set; }
    public double? UpMbps { get; set; }
}

/// <summary>En täckningskarta: en planritning (eller tom ruta), routerns plats och mätpunkterna.</summary>
public sealed class HeatProject
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public DateTime Created { get; set; } = DateTime.Now;

    /// <summary>Filnamnet på planritningen i kartmappen, eller null för en tom ruta.</summary>
    public string? ImageFile { get; set; }

    public double? RouterX { get; set; }
    public double? RouterY { get; set; }
    public List<HeatPoint> Points { get; set; } = [];

    /// <summary>Mätningar gjorda med mobilen på webben och importerade hit.</summary>
    public List<MobilePoint> Mobile { get; set; } = [];

    /// <summary>Mätningen före en ändring (t.ex. att routern flyttades), för jämförelse. Null = ingen jämförelse.</summary>
    public List<HeatPoint>? Baseline { get; set; }
    public DateTime? BaselineDate { get; set; }
    public double? BaselineRouterX { get; set; }
    public double? BaselineRouterY { get; set; }
}

/// <summary>En mätpunkt från den gamla sidan Signalvandring (läses bara vid flytten till en täckningskarta).</summary>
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

/// <summary>Täckningskartorna, sparas i %LocalAppData%\NetInfo\tackningskarta\.</summary>
public static class HeatmapStore
{
    public static string Folder
    {
        get
        {
            var dir = Path.Combine(AppInfo.DataFolder, "tackningskarta");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    private static string FilePath => Path.Combine(Folder, "kartor.json");
    private static List<HeatProject>? _items;

    public static List<HeatProject> Items => _items ??= LoadAndMigrate();

    private static List<HeatProject> LoadAndMigrate()
    {
        var items = Load();
        if (MigrateSignalWalk(items)) { _items = items; Save(); }
        return items;
    }

    /// <summary>
    /// Sidan Signalvandring finns inte längre (Täckningskartan gör samma sak och mer). Gamla mätpunkter
    /// flyttas en gång till en egen karta med tom ruta, där rummen ställs upp i ett rutnät. Filen döps om
    /// så att flytten inte görs igen.
    /// </summary>
    private static bool MigrateSignalWalk(List<HeatProject> items)
    {
        var old = Path.Combine(AppInfo.DataFolder, "signalvandring.json");
        if (!File.Exists(old)) return false;
        try
        {
            var points = JsonSerializer.Deserialize<List<WalkPoint>>(File.ReadAllText(old)) ?? [];
            File.Move(old, old + ".flyttad", overwrite: true);
            if (points.Count == 0) return false;

            var project = new HeatProject { Name = L.T("Signalvandring (flyttad)", "Signal walk (moved)"), Created = points.Min(p => p.When) };
            int cols = (int)Math.Ceiling(Math.Sqrt(points.Count));
            int rows = (int)Math.Ceiling(points.Count / (double)cols);
            for (int i = 0; i < points.Count; i++)
            {
                var w = points[i];
                project.Points.Add(new HeatPoint
                {
                    X = (i % cols + 0.5) / cols,
                    Y = (i / cols + 0.5) / rows,
                    Name = w.Place,
                    When = w.When,
                    Ssid = w.Ssid,
                    Bssid = w.Bssid,
                    Band = w.Band,
                    Channel = w.Channel,
                    AvgRssi = w.AvgRssi,
                    MinRssi = w.MinRssi,
                    MaxRssi = w.MaxRssi,
                    LinkMbps = w.LinkMbps,
                    RouterMs = w.RouterMs,
                    RouterLoss = w.RouterLoss,
                });
            }
            items.Add(project);
            return true;
        }
        catch
        {
            return false; // inte kritiskt – den gamla filen ligger kvar
        }
    }

    public static void Save()
    {
        try { File.WriteAllText(FilePath, JsonSerializer.Serialize(Items, new JsonSerializerOptions { WriteIndented = true })); }
        catch { /* inte kritiskt */ }
    }

    /// <summary>Kopierar planritningen till kartmappen och returnerar filnamnet.</summary>
    public static string ImportImage(Guid projectId, string sourcePath)
    {
        var name = $"{projectId:N}{Path.GetExtension(sourcePath).ToLowerInvariant()}";
        File.Copy(sourcePath, Path.Combine(Folder, name), overwrite: true);
        return name;
    }

    public static string? ImagePath(HeatProject p) =>
        p.ImageFile is { Length: > 0 } f && File.Exists(Path.Combine(Folder, f)) ? Path.Combine(Folder, f) : null;

    public static void Delete(HeatProject p)
    {
        Items.Remove(p);
        if (ImagePath(p) is { } img && !Items.Any(x => x.ImageFile == p.ImageFile))
        {
            try { File.Delete(img); } catch { /* låst – låt den ligga */ }
        }
        Save();
    }

    private static List<HeatProject> Load()
    {
        try
        {
            if (File.Exists(FilePath)) return JsonSerializer.Deserialize<List<HeatProject>>(File.ReadAllText(FilePath)) ?? [];
        }
        catch { /* börja om */ }
        return [];
    }
}
