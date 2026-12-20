namespace NetInfo.Services;

/// <summary>
/// En knapp under ett förslag i diagnosen. <see cref="Target"/> är antingen en sida i NetInfo
/// ("page:Nearby"), routerns webbsida ("router") eller något som Windows öppnar (en inställningssida
/// "ms-settings:…" eller ett program).
/// </summary>
public sealed record FindingAction(string Label, string Target, string Tip);

/// <summary>
/// Gör så här: kopplar förslagen i diagnosen till knappar som tar användaren rätt – till rätt sida i
/// NetInfo, till routerns inställningar eller till rätt ställe i Windows. Bara förslag som går att göra
/// något åt får knappar; bra resultat får inga.
/// </summary>
public static class FindingActions
{
    private static readonly FindingAction Router = new("Öppna routerns sida", "router", "Öppnar routerns inställningar i webbläsaren");
    private static readonly FindingAction Nearby = new("Visa bästa kanal", "page:Nearby", "Kanaldiagrammet och förslag på ledigast kanal");
    private static readonly FindingAction Heatmap = new("Täckningskartan", "page:Heatmap", "Mät i hemmet och se var routern eller en mesh-nod gör mest nytta");
    private static readonly FindingAction Wifi = new("Följ signalen live", "page:Wifi", "Signalstyrkan varje sekund – gå runt och hitta bästa platsen");
    private static readonly FindingAction Outages = new("Starta avbrottslogg", "page:Outages", "Bevaka anslutningen en kväll och se när och var det hackar");
    private static readonly FindingAction Speed = new("Hastighetstest", "page:Speed", "Mät om hastigheten");
    private static readonly FindingAction Location = new("Öppna platsinställningar", "ms-settings:privacy-location", "Slå på Plats och \"Låt skrivbordsappar komma åt din plats\"");
    private static readonly FindingAction WifiSettings = new("Wi-Fi-inställningar", "ms-settings:network-wifi", "Windows inställningar för Wi-Fi");
    private static readonly FindingAction Adapters = new("Nätverkskort", "ncpa.cpl", "Windows lista över nätverkskort – högerklicka för att inaktivera och aktivera igen");
    private static readonly FindingAction NetworkStatus = new("Felsök i Windows", "ms-settings:network-status", "Windows nätverksstatus och nätverksåterställning");
    private static readonly FindingAction DeviceManager = new("Enhetshanteraren", "devmgmt.msc", "Uppdatera drivrutinen för Wi-Fi-kortet");
    private static readonly FindingAction Tools = new("DNS-jämförelse", "page:Tools", "Jämför DNS-servrar under Nätverksverktyg");

    public static IReadOnlyList<FindingAction> For(Finding f)
    {
        if (f.Severity == Severity.Good) return [];
        var t = f.Title;
        bool Has(string s) => t.Contains(s, StringComparison.CurrentCultureIgnoreCase);

        if (Has("Ingen nätverksanslutning")) return [WifiSettings, NetworkStatus];
        if (Has("Ingen IP-adress")) return [Adapters, Router];
        if (Has("blockerade av Windows")) return [Location];
        if (Has("Hastighetstestet kunde inte")) return [Speed];
        if (Has("IPv6 är trasigt")) return [Router];
        if (Has("är flaskhalsen")) return f.Area == "Wi-Fi" ? [Heatmap, Wifi] : [Adapters];
        if (Has("Svag signal") || Has("Mycket svag signal")) return [Heatmap, Wifi];
        if (Has("2,4 GHz fast 5 GHz")) return [WifiSettings, Router];
        if (Has("sänder bara på 2,4 GHz") || Has("Äldre Wi-Fi-standard") || Has("Smal kanalbredd")) return [Router];
        if (Has("Wi-Fi-kort begränsar")) return [DeviceManager];
        if (Has("överlappar grannarna") || Has("Trång kanal") || Has("upptagen")) return [Nearby, Router];
        if (f.Area == "Säkerhet") return [Router];
        if (Has("dubbel NAT")) return [Router];
        if (Has("Kabeln är ansluten i bara")) return [Adapters];
        if (Has("till routern")) return [Outages, Heatmap];
        if (Has("Internet svarar inte") || Has("efter routern") || Has("Hög svarstid till internet") || Has("första hopp")) return [Outages];
        if (f.Area == "DNS") return [Tools, Router];
        return [];
    }

    /// <summary>Utför knappen.</summary>
    public static void Run(FindingAction a)
    {
        if (a.Target.StartsWith("page:"))
        {
            MainWindow.GoTo(a.Target[5..]);
            return;
        }
        if (a.Target == "router")
        {
            var addr = AppSettings.Current.AsusAddress.Trim();
            if (addr.Length == 0 && NetworkInfoService.GetDefaultGateway() is { } gw) addr = $"http://{gw}/";
            if (addr.Length > 0) Infrastructure.Native.Open(addr);
            return;
        }
        Infrastructure.Native.Open(a.Target);
    }
}
