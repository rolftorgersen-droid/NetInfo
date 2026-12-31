using System.Net;
using System.Runtime.InteropServices;

namespace NetInfo.Services;

public enum PortalState { Online, LoginPage, NoInternet }

/// <summary>Hur Windows behandlar nätet (brandvägg och synlighet).</summary>
public enum NetworkCategory { Unknown = -1, Public = 0, Private = 1, Domain = 2 }

/// <summary>Vilket nät datorn sitter på – används för att känna igen nät och spara historik.</summary>
public sealed record NetworkIdentity(string Key, string Name, bool IsWifi)
{
    /// <summary>Bestämmer det aktuella nätet: SSID för Wi-Fi, annars routerns MAC-adress.</summary>
    public static NetworkIdentity? Current()
    {
        var primary = NetworkInfoService.GetAdapters().FirstOrDefault(a => a.IsPrimary);
        if (primary is null) return null;
        var gw = NetworkInfoService.GetDefaultGateway();

        if (primary.Type == "Wi-Fi")
        {
            // Nekar Windows åtkomst är namnet okänt – då används routern nedan.
            if (WlanService.ReadCurrentConnection().Connection is { } w && w.Ssid.Length > 0)
                return new NetworkIdentity("wifi:" + w.Ssid, w.Ssid, true);
        }

        if (gw is null) return null;
        var mac = DeviceScanService.MacFor(gw);
        var key = (primary.Type == "Wi-Fi" ? "wifi-gw:" : "lan:") + (mac ?? gw);
        var name = primary.Type == "Wi-Fi" ? $"Wi-Fi via {gw}" : L.T($"Kabel via {gw}", $"Cable via {gw}");
        return new NetworkIdentity(key, name, primary.Type == "Wi-Fi");
    }
}

/// <summary>
/// Säkerhetskoll för nätet datorn är ansluten till – extra viktigt på främmande nät (hotell, café, tåg):
/// inloggningssida (captive portal), om Windows behandlar nätet som Privat eller Offentligt, och
/// okrypterat Wi-Fi.
/// </summary>
public static class NetworkSafetyService
{
    /// <summary>Kontrollerar om internet nås direkt eller om ett nät kräver inloggning först.</summary>
    public static async Task<PortalState> CheckPortalAsync(CancellationToken ct = default)
    {
        try
        {
            using var handler = new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false };
            using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(6) };
            using var resp = await http.GetAsync("http://www.msftconnecttest.com/connecttest.txt", ct);
            if ((int)resp.StatusCode is >= 300 and < 400) return PortalState.LoginPage;
            var body = await resp.Content.ReadAsStringAsync(ct);
            return body.Trim() == "Microsoft Connect Test" ? PortalState.Online : PortalState.LoginPage;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch
        {
            return PortalState.NoInternet;
        }
    }

    /// <summary>Hur Windows klassar de anslutna näten (via Network List Manager).</summary>
    public static IReadOnlyList<(string Name, NetworkCategory Category)> GetConnectedNetworks()
    {
        var list = new List<(string, NetworkCategory)>();
        try
        {
            var type = Type.GetTypeFromCLSID(new Guid("DCB00C01-570F-4A9B-8D69-199FDBA5723B"));
            if (type is null || Activator.CreateInstance(type) is not INetworkListManager nlm) return list;
            var networks = nlm.GetNetworks(1 /* NLM_ENUM_NETWORK_CONNECTED */);
            var buffer = new INetwork[1];
            while (networks.Next(1, buffer, out var fetched) == 0 && fetched == 1)
            {
                var n = buffer[0];
                list.Add((n.GetName(), (NetworkCategory)n.GetCategory()));
                Marshal.ReleaseComObject(n);
            }
            Marshal.ReleaseComObject(networks);
            Marshal.ReleaseComObject(nlm);
        }
        catch { /* inte tillgängligt */ }
        return list;
    }

    /// <summary>Klassningen för det nät datorn använder just nu (första anslutna om flera).</summary>
    public static NetworkCategory CurrentCategory(string? ssid)
    {
        var nets = GetConnectedNetworks();
        if (nets.Count == 0) return NetworkCategory.Unknown;
        if (ssid is not null)
        {
            var match = nets.FirstOrDefault(n => n.Name == ssid || n.Name.StartsWith(ssid + " "));
            if (match.Name is not null) return match.Category;
        }
        return nets[0].Category;
    }

    public static string CategoryText(NetworkCategory c) => c switch
    {
        NetworkCategory.Private => L.T("Privat", "Private"),
        NetworkCategory.Public => L.T("Offentligt", "Public"),
        NetworkCategory.Domain => L.T("Domän (arbetsplats)", "Domain (workplace)"),
        _ => L.T("Okänt", "Unknown"),
    };

    /// <summary>Fynd om nätets säkerhet. <paramref name="wifi"/> är null vid kabel.</summary>
    public static async Task<(List<Finding> Findings, PortalState Portal, NetworkCategory Category)> AnalyzeAsync(
        WifiConnection? wifi, bool knownNetwork, CancellationToken ct)
    {
        var f = new List<Finding>();
        var portal = await CheckPortalAsync(ct);
        var cat = CurrentCategory(wifi?.Ssid);
        bool open = wifi is not null && WlanService.IsOpen(wifi.Auth);

        if (portal == PortalState.LoginPage)
            f.Add(new(Severity.Warning, L.T("Säkerhet", "Security"), L.T("Nätet kräver inloggning (inloggningssida)", "The network requires sign-in (sign-in page)"),
                L.T("Internet nås först när du har loggat in eller godkänt villkoren på nätets webbsida. Det är vanligt på hotell, caféer och tåg. Mätningar mot internet blir missvisande tills dess.", "You can only reach the internet once you have signed in or accepted the terms on the network's web page. This is common at hotels, cafés and on trains. Measurements against the internet are misleading until then."),
                L.T("Öppna webbläsaren och gå till valfri webbsida – då visas inloggningssidan. Kör sedan diagnosen igen.", "Open your browser and go to any website – the sign-in page is then shown. After that, run the diagnosis again.")));

        if (cat == NetworkCategory.Private && (open || portal == PortalState.LoginPage || (!knownNetwork && wifi is not null)))
            f.Add(new(open ? Severity.Problem : Severity.Warning, L.T("Säkerhet", "Security"), L.T("Främmande nät är satt som Privat", "An unfamiliar network is set to Private"),
                L.T("Windows behandlar nätet som ett betrott hemnät. Då kan andra på samma nät se datorn, och fildelning och skrivardelning kan vara öppna.", "Windows treats the network as a trusted home network. Others on the same network can then see the computer, and file and printer sharing may be open."),
                L.T("Ändra till Offentligt: Inställningar → Nätverk och internet → Wi-Fi → (nätets namn) → Nätverksprofiltyp → Offentligt.", "Change to Public: Settings → Network & internet → Wi-Fi → (the network's name) → Network profile type → Public.")));
        else if (cat == NetworkCategory.Public && knownNetwork && !open)
            f.Add(new(Severity.Info, L.T("Säkerhet", "Security"), L.T("Nätet är satt som Offentligt", "The network is set to Public"),
                L.T("Säkrast på främmande nät. På ditt eget hemnät gör det att andra datorer, skrivare och mediaspelare kanske inte hittar den här datorn.", "The safest choice on unfamiliar networks. On your own home network it means that other computers, printers and media players may not find this computer."),
                L.T("Är det ditt eget nät och du vill dela filer eller skrivare: välj Privat under nätets inställningar i Windows.", "If it is your own network and you want to share files or printers: choose Private in the network's settings in Windows.")));
        else if (cat != NetworkCategory.Unknown)
            f.Add(new(Severity.Good, L.T("Säkerhet", "Security"), L.T($"Windows behandlar nätet som {CategoryText(cat)}", $"Windows treats the network as {CategoryText(cat)}"),
                cat == NetworkCategory.Public ? L.T("Datorn är dold för andra på nätet.", "The computer is hidden from others on the network.") : L.T("Rätt inställning för ett nät du litar på.", "The right setting for a network you trust."), null));

        return (f, portal, cat);
    }

    // ------------------------------------------------------------------ COM (Network List Manager)

    [ComImport, Guid("DCB00000-570F-4A9B-8D69-199FDBA5723B"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface INetworkListManager
    {
        IEnumNetworks GetNetworks(int flags);
    }

    [ComImport, Guid("DCB00003-570F-4A9B-8D69-199FDBA5723B"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface IEnumNetworks
    {
        [return: MarshalAs(UnmanagedType.IUnknown)] object GetNewEnum();
        [PreserveSig] int Next(uint celt, [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] INetwork[] rgelt, out uint fetched);
    }

    [ComImport, Guid("DCB00002-570F-4A9B-8D69-199FDBA5723B"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface INetwork
    {
        [return: MarshalAs(UnmanagedType.BStr)] string GetName();
        void SetName([MarshalAs(UnmanagedType.BStr)] string name);
        [return: MarshalAs(UnmanagedType.BStr)] string GetDescription();
        void SetDescription([MarshalAs(UnmanagedType.BStr)] string description);
        Guid GetNetworkId();
        int GetDomainType();
        [return: MarshalAs(UnmanagedType.IUnknown)] object GetNetworkConnections();
        void GetTimeCreatedAndConnected(out uint lowCreated, out uint highCreated, out uint lowConnected, out uint highConnected);
        [DispId(7)] bool IsConnectedToInternet { [return: MarshalAs(UnmanagedType.VariantBool)] get; }
        [DispId(8)] bool IsConnected { [return: MarshalAs(UnmanagedType.VariantBool)] get; }
        int GetConnectivity();
        int GetCategory();
    }
}
