using System.Text.Json;
using System.Text.Json.Serialization;

namespace NetInfo.Services;

/// <summary>
/// Enhetsnamn som användaren själv satt, delade mellan Rolfs program (NetInfo, NetLens, NatVakt, NetTester).
/// Döper man en enhet i ett av programmen syns namnet i alla.
///
/// Fil: %AppData%\RolfIT\enheter.json
/// {
///   "format": "RolfIT enhetsnamn",
///   "version": 1,
///   "enheter": [
///     { "mac": "a4:83:e7:12:34:56", "namn": "Min telefon", "andrad": "2026-12-20T18:40:00+01:00", "av": "NetInfo" }
///   ]
/// }
/// MAC-adressen skrivs med små bokstäver och kolon. En post utan namn tas bort.
/// Samma format som i NetLens (Devices/SharedNames.cs) – håll dem lika.
/// </summary>
public static class SharedNames
{
    public static string FilePath { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RolfIT", "enheter.json");

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>Läser alla namn (MAC → namn). Läses om varje gång, så att namn från andra program kommer med.</summary>
    public static Dictionary<string, string> ReadAll()
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in ReadFile().Enheter)
            if (!string.IsNullOrWhiteSpace(e.Mac) && !string.IsNullOrWhiteSpace(e.Namn)) d[Normalize(e.Mac)] = e.Namn.Trim();
        return d;
    }

    /// <summary>Sätter (eller tar bort, om namnet är tomt) ett namn och sparar direkt.</summary>
    public static void Set(string mac, string? name)
    {
        var key = Normalize(mac);
        name = name?.Trim();
        // Läs om först, så att ändringar från andra program inte skrivs över.
        var file = ReadFile();
        file.Enheter.RemoveAll(e => Normalize(e.Mac) == key);
        if (!string.IsNullOrEmpty(name))
            file.Enheter.Add(new Entry { Mac = key, Namn = name, Andrad = DateTimeOffset.Now.ToString("yyyy-MM-ddTHH:mm:sszzz"), Av = AppInfo.Name });
        file.Enheter.Sort((a, b) => string.Compare(a.Namn, b.Namn, StringComparison.CurrentCultureIgnoreCase));

        for (int attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                var tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(file, Json));
                File.Move(tmp, FilePath, overwrite: true);
                return;
            }
            catch (IOException) { Thread.Sleep(80); }
            catch { return; }
        }
    }

    private static NamesFile ReadFile()
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                if (!File.Exists(FilePath)) return new NamesFile();
                using var fs = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                return JsonSerializer.Deserialize<NamesFile>(fs, Json) ?? new NamesFile();
            }
            catch (IOException) { Thread.Sleep(60); }
            catch { return new NamesFile(); } // trasig fil – skrivs om vid nästa namnbyte
        }
        return new NamesFile();
    }

    public static string Normalize(string mac) => mac.Trim().Replace('-', ':').ToLowerInvariant();

    private sealed class NamesFile
    {
        [JsonPropertyName("format")] public string Format { get; set; } = "RolfIT enhetsnamn";
        [JsonPropertyName("version")] public int Version { get; set; } = 1;
        [JsonPropertyName("enheter")] public List<Entry> Enheter { get; set; } = [];
    }

    private sealed class Entry
    {
        [JsonPropertyName("mac")] public string Mac { get; set; } = "";
        [JsonPropertyName("namn")] public string Namn { get; set; } = "";
        [JsonPropertyName("andrad")] public string? Andrad { get; set; }
        [JsonPropertyName("av")] public string? Av { get; set; }
    }
}
