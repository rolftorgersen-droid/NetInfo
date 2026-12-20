using System.Text.Json;

namespace NetInfo.Services;

/// <summary>En enhet som NetInfo har sett i ett visst nät.</summary>
public sealed class SeenDevice
{
    public string Mac { get; set; } = "";
    public string Ip { get; set; } = "";
    public string? HostName { get; set; }
    public string? Vendor { get; set; }
    public string Kind { get; set; } = "";
    public DateTime FirstSeen { get; set; }
    public DateTime LastSeen { get; set; }
}

/// <summary>Vad en ny sökning visade jämfört med de tidigare.</summary>
public sealed record SeenResult(bool FirstScan, HashSet<string> NewMacs, List<SeenDevice> Missing, DateTime? PreviousScan);

/// <summary>
/// Minns vilka enheter som har setts i varje nät (nyckel från <see cref="NetworkIdentity"/>), så att en ny
/// sökning kan markera enheter som inte fanns förut och visa vilka som inte svarade den här gången.
/// Sparas i %LocalAppData%\NetInfo\enheter-sedda.json – bara på den här datorn.
/// </summary>
public static class SeenDevices
{
    private static readonly string FilePath = Path.Combine(AppInfo.DataFolder, "enheter-sedda.json");

    private sealed class NetEntry
    {
        public DateTime LastScan { get; set; }
        public List<SeenDevice> Devices { get; set; } = [];
    }

    private static Dictionary<string, NetEntry>? _data;
    private static Dictionary<string, NetEntry> Data => _data ??= Load();

    public static int Count => Data.Values.Sum(n => n.Devices.Count);

    /// <summary>Jämför sökningen med tidigare sökningar i samma nät och sparar resultatet.</summary>
    public static SeenResult Record(string networkKey, IReadOnlyList<LanDevice> devices)
    {
        var now = DateTime.Now;
        bool first = !Data.TryGetValue(networkKey, out var net);
        net ??= new NetEntry();
        DateTime? previous = first ? null : net.LastScan;

        var found = devices.Where(d => !string.IsNullOrEmpty(d.Mac) && !d.IsSelf)
            .GroupBy(d => SharedNames.Normalize(d.Mac)).ToDictionary(g => g.Key, g => g.First());
        var known = net.Devices.ToDictionary(d => SharedNames.Normalize(d.Mac));

        var fresh = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (mac, d) in found)
        {
            if (!known.TryGetValue(mac, out var s))
            {
                s = new SeenDevice { Mac = mac, FirstSeen = now };
                net.Devices.Add(s);
                // Enheter med privat (slumpad) MAC byter adress ibland – räkna dem inte som "nya" första gången.
                if (!first && !d.RandomMac) fresh.Add(mac);
            }
            s.Ip = d.Ip;
            s.HostName = d.HostName ?? s.HostName;
            s.Vendor = d.Vendor ?? s.Vendor;
            s.Kind = d.Kind;
            s.LastSeen = now;
        }
        var missing = first ? [] : net.Devices.Where(s => !found.ContainsKey(SharedNames.Normalize(s.Mac))).OrderByDescending(s => s.LastSeen).ToList();

        net.LastScan = now;
        Data[networkKey] = net;
        Save();
        return new SeenResult(first, fresh, missing, previous);
    }

    /// <summary>Glömmer en enhet (t.ex. en gammal mobil som inte finns längre).</summary>
    public static void Forget(string networkKey, string mac)
    {
        if (!Data.TryGetValue(networkKey, out var net)) return;
        net.Devices.RemoveAll(d => SharedNames.Normalize(d.Mac) == SharedNames.Normalize(mac));
        Save();
    }

    public static void Clear()
    {
        Data.Clear();
        Save();
    }

    private static void Save()
    {
        try { File.WriteAllText(FilePath, JsonSerializer.Serialize(Data, new JsonSerializerOptions { WriteIndented = true })); }
        catch { /* inte kritiskt */ }
    }

    private static Dictionary<string, NetEntry> Load()
    {
        try
        {
            if (File.Exists(FilePath)) return JsonSerializer.Deserialize<Dictionary<string, NetEntry>>(File.ReadAllText(FilePath)) ?? [];
        }
        catch { /* börja om */ }
        return [];
    }
}
