using System.Text.Json;

namespace NetInfo.Services;

/// <summary>Programinställningar, sparas i %LocalAppData%\NetInfo\settings.json.</summary>
public sealed class AppSettings
{
    private static readonly string FilePath = Path.Combine(AppInfo.DataFolder, "settings.json");
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static AppSettings Current { get; } = Load();

    /// <summary>Leta efter nya versioner vid start och var tolfte timme.</summary>
    public bool CheckForUpdates { get; set; } = true;
    /// <summary>Egen adress till versionsfilen (tom = rolfit.se).</summary>
    public string UpdateUrl { get; set; } = "";
    /// <summary>Version som användaren valt att hoppa över.</summary>
    public string SkippedVersion { get; set; } = "";

    /// <summary>Föreslå en snabbkoll när datorn ansluter till ett nät den inte har sett förut.</summary>
    public bool SuggestCheckOnNewNetwork { get; set; } = true;
    /// <summary>Nät som programmet redan har sett (nyckel från <see cref="NetworkIdentity"/>).</summary>
    public List<string> KnownNetworks { get; set; } = [];

    /// <summary>Slå upp tillverkare online om den inte finns i den inbyggda listan.</summary>
    public bool OnlineVendorLookup { get; set; } = true;

    /// <summary>Hastighetstest ingår i diagnosen.</summary>
    public bool DiagnosisSpeedTest { get; set; } = true;

    private static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings();
        }
        catch { /* trasig fil – använd standardvärden */ }
        return new AppSettings();
    }

    public void Save()
    {
        try { File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json)); }
        catch { /* inte kritiskt */ }
    }
}
