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
/// något åt får knappar; bra resultat får inga. Reglerna letar efter en del av rubriken i
/// <see cref="DiagnosisService"/> på det valda språket – ändras en rubrik måste regeln ändras på båda språken.
/// </summary>
public static class FindingActions
{
    private static readonly FindingAction Router = new(L.T("Öppna routerns sida", "Open the router's page"), "router", L.T("Öppnar routerns inställningar i webbläsaren", "Opens the router's settings in the browser"));
    private static readonly FindingAction Nearby = new(L.T("Visa bästa kanal", "Show best channel"), "page:Nearby", L.T("Kanaldiagrammet och förslag på ledigast kanal", "The channel chart and a suggestion for the least crowded channel"));
    private static readonly FindingAction Heatmap = new(L.T("Täckningskartan", "Coverage map"), "page:Heatmap", L.T("Mät i hemmet och se var routern eller en mesh-nod gör mest nytta", "Measure at home and see where the router or a mesh node helps the most"));
    private static readonly FindingAction Wifi = new(L.T("Följ signalen live", "Follow the signal live"), "page:Wifi", L.T("Signalstyrkan varje sekund – gå runt och hitta bästa platsen", "The signal strength every second – walk around and find the best spot"));
    private static readonly FindingAction Outages = new(L.T("Starta avbrottslogg", "Start outage log"), "page:Outages", L.T("Bevaka anslutningen en kväll och se när och var det hackar", "Monitor the connection for an evening and see when and where it breaks up"));
    private static readonly FindingAction Speed = new(L.T("Hastighetstest", "Speed test"), "page:Speed", L.T("Mät om hastigheten", "Measure the speed again"));
    private static readonly FindingAction Location = new(L.T("Öppna platsinställningar", "Open location settings"), "ms-settings:privacy-location", L.T("Slå på Plats och \"Låt skrivbordsappar komma åt din plats\"", "Turn on Location and \"Let desktop apps access your location\""));
    private static readonly FindingAction WifiSettings = new(L.T("Wi-Fi-inställningar", "Wi-Fi settings"), "ms-settings:network-wifi", L.T("Windows inställningar för Wi-Fi", "Windows settings for Wi-Fi"));
    private static readonly FindingAction Adapters = new(L.T("Nätverkskort", "Network adapters"), "ncpa.cpl", L.T("Windows lista över nätverkskort – högerklicka för att inaktivera och aktivera igen", "The Windows list of network adapters – right-click to disable and enable again"));
    private static readonly FindingAction NetworkStatus = new(L.T("Felsök i Windows", "Troubleshoot in Windows"), "ms-settings:network-status", L.T("Windows nätverksstatus och nätverksåterställning", "Windows network status and network reset"));
    private static readonly FindingAction DeviceManager = new(L.T("Enhetshanteraren", "Device Manager"), "devmgmt.msc", L.T("Uppdatera drivrutinen för Wi-Fi-kortet", "Update the driver for the Wi-Fi adapter"));
    private static readonly FindingAction Tools = new(L.T("DNS-jämförelse", "DNS comparison"), "page:Tools", L.T("Jämför DNS-servrar under Nätverksverktyg", "Compare DNS servers under Network tools"));

    public static IReadOnlyList<FindingAction> For(Finding f)
    {
        if (f.Severity == Severity.Good) return [];
        var t = f.Title;
        bool Has(string sv, string en) => t.Contains(L.T(sv, en), StringComparison.CurrentCultureIgnoreCase);

        if (Has("Ingen nätverksanslutning", "No network connection")) return [WifiSettings, NetworkStatus];
        if (Has("Ingen IP-adress", "No IP address")) return [Adapters, Router];
        if (Has("blockerade av Windows", "blocked by Windows")) return [Location];
        if (Has("Hastighetstestet kunde inte", "speed test could not")) return [Speed];
        if (Has("IPv6 är trasigt", "IPv6 is broken")) return [Router];
        if (Has("är flaskhalsen", "is the bottleneck")) return f.Area == "Wi-Fi" ? [Heatmap, Wifi] : [Adapters];
        if (Has("Svag signal", "Weak signal") || Has("Mycket svag signal", "Very weak signal")) return [Heatmap, Wifi];
        if (Has("2,4 GHz fast 5 GHz", "2.4 GHz although 5 GHz")) return [WifiSettings, Router];
        if (Has("sänder bara på 2,4 GHz", "only broadcasts on 2.4 GHz") || Has("Äldre Wi-Fi-standard", "Older Wi-Fi standard") || Has("Smal kanalbredd", "Narrow channel width")) return [Router];
        if (Has("Wi-Fi-kort begränsar", "Wi-Fi adapter is the limit")) return [DeviceManager];
        if (Has("överlappar grannarna", "overlaps the neighbors") || Has("Trång kanal", "Crowded channel") || Has("upptagen", "is busy")) return [Nearby, Router];
        if (f.Area == L.T("Säkerhet", "Security")) return [Router];
        if (Has("dubbel NAT", "double NAT")) return [Router];
        if (Has("Kabeln är ansluten i bara", "cable is connected at only")) return [Adapters];
        if (Has("till routern", "to the router")) return [Outages, Heatmap];
        if (Has("Internet svarar inte", "internet is not responding") || Has("efter routern", "after the router") || Has("Hög svarstid till internet", "High response time to the internet") || Has("första hopp", "first hop")) return [Outages];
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
            if (NetworkInfoService.GetDefaultGateway() is { } gw) Infrastructure.Native.Open($"http://{gw}/");
            return;
        }
        Infrastructure.Native.Open(a.Target);
    }
}
