namespace NetInfo.Services.Asus;

/// <summary>Läget för VPN Fusion-profilen.</summary>
public sealed record AsusVpnState(string Profile, bool Active, bool Connected, bool Connecting, bool Failed, string Text, string Raw);

/// <summary>En enhet på sidan ASUS-router.</summary>
public sealed record AsusDeviceRow(string Ip, string Name, string Mac, bool Online, bool ViaVpn);

/// <summary>
/// VPN Fusion på en ASUS-router: loggar in, gör en sak och loggar ut igen (routern tillåter bara en inloggning åt gången).
/// Samma anrop som i VpnKnapp.
/// </summary>
public static class AsusVpnService
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public static bool IsConfigured
    {
        get
        {
            var s = AppSettings.Current;
            return Address.Length > 0 && s.AsusUser.Length > 0 && s.AsusProtectedPassword.Length > 0;
        }
    }

    /// <summary>Sparad adress, annars https://&lt;standardgateway&gt;:8443.</summary>
    public static string Address
    {
        get
        {
            var a = AppSettings.Current.AsusAddress.Trim();
            if (a.Length > 0) return a;
            var gw = NetworkInfoService.GetDefaultGateway();
            return gw is null ? "" : $"https://{gw}:8443";
        }
    }

    /// <summary>Ser routern ut att vara en ASUS (via UPnP)? null = vet inte.</summary>
    public static async Task<bool?> LooksLikeAsusAsync(CancellationToken ct = default)
    {
        try
        {
            var gw = await UpnpService.FindGatewayAsync(NetworkInfoService.GetDefaultGateway(), ct);
            if (gw is null) return null;
            var text = $"{gw.Manufacturer} {gw.Model} {gw.FriendlyName}";
            return text.Contains("ASUS", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return null;
        }
    }

    // ------------------------------------------------------------------ VPN på/av

    public static Task<AsusVpnState> GetStateAsync(CancellationToken ct = default) =>
        RunAsync(async (c, t) =>
        {
            var p = await FindProfileAsync(c, t);
            return Describe(p, await c.GetStatusAsync(t), c.LastStatusRaw);
        }, ct);

    /// <summary>Slår på/av och väntar tills routern är klar (högst cirka 40 sekunder).</summary>
    public static Task<AsusVpnState> SetAsync(bool on, IProgress<string>? progress = null, CancellationToken ct = default) =>
        RunAsync(async (c, t) =>
        {
            var p = await FindProfileAsync(c, t);
            var (_, list, options) = await c.GetProfilesAsync(t);
            progress?.Report(on ? "Slår på VPN …" : "Slår av VPN …");
            await c.SetActiveAsync(p, on, list, options, t);
            var deadline = DateTime.Now.AddSeconds(40);
            AsusVpnState last;
            do
            {
                await Task.Delay(2000, t);
                var p2 = await FindProfileAsync(c, t);
                last = Describe(p2, await c.GetStatusAsync(t), c.LastStatusRaw);
                if (on && (last.Connected || last.Failed)) return last;
                if (!on && !last.Active) return last;
                progress?.Report(on ? "Ansluter …" : "Kopplar ner …");
            } while (DateTime.Now < deadline);
            if (on && !last.Connected)
                throw new RouterException("VPN anslöt inte inom 40 sekunder – kontrollera profilen i routern.");
            return last;
        }, ct);

    // ------------------------------------------------------------------ Enheter

    public static Task<(IReadOnlyList<AsusDeviceRow> Rows, string Profile)> LoadDevicesAsync(CancellationToken ct = default) =>
        RunAsync<(IReadOnlyList<AsusDeviceRow> Rows, string Profile)>(async (c, t) =>
        {
            var p = await FindProfileAsync(c, t);
            var devices = await c.GetDevicesAsync(t);
            var (policies, _) = await c.GetDevicePoliciesAsync(t);
            var mine = policies.Where(x => x.Unit == p.Unit && x.Enabled).Select(x => x.Ip).ToHashSet();
            var rows = devices.Select(d => new AsusDeviceRow(d.Ip, d.Name, d.Mac, d.Online, mine.Contains(d.Ip))).ToList();
            foreach (var ip in mine.Where(ip => rows.All(r => r.Ip != ip)))
                rows.Add(new AsusDeviceRow(ip, "Okänd enhet (inte ansluten nu)", "", false, true));
            return (rows, p.Name);
        }, ct);

    public static Task SaveDevicesAsync(IReadOnlyCollection<string> ips, CancellationToken ct = default) =>
        RunAsync(async (c, t) =>
        {
            var p = await FindProfileAsync(c, t);
            await c.SetDevicesForUnitAsync(p.Unit, ips, t);
            return true;
        }, ct);

    /// <summary>Testar inloggningen med uppgifter som inte är sparade än. Returnerar profilernas namn.</summary>
    public static async Task<IReadOnlyList<string>> TestAsync(string address, string user, string password, CancellationToken ct = default)
    {
        using var c = new RouterClient(address);
        try
        {
            await c.LoginAsync(user, password, ct);
            var (profiles, _, _) = await c.GetProfilesAsync(ct);
            if (c.LastListCorrupt)
                throw new RouterException("Profilraden i VPN Fusion ser skadad ut. Öppna VpnKnapp → Inställningar → Testa för att reparera den.");
            return profiles.Select(p => p.Name).ToList();
        }
        finally
        {
            await c.LogoutAsync();
        }
    }

    // ------------------------------------------------------------------ Hjälpare

    private static async Task<T> RunAsync<T>(Func<RouterClient, CancellationToken, Task<T>> work, CancellationToken ct)
    {
        if (!IsConfigured) throw new RouterException("Fyll i routerns inloggning längst ner på sidan först.");
        var s = AppSettings.Current;
        await Gate.WaitAsync(ct);
        try
        {
            using var c = new RouterClient(Address);
            try
            {
                await c.LoginAsync(s.AsusUser, Dpapi.Unprotect(s.AsusProtectedPassword), ct);
                return await work(c, ct);
            }
            finally
            {
                await c.LogoutAsync();
            }
        }
        finally
        {
            Gate.Release();
        }
    }

    private static async Task<VpnProfile> FindProfileAsync(RouterClient c, CancellationToken ct)
    {
        var (profiles, _, _) = await c.GetProfilesAsync(ct);
        if (c.LastListCorrupt)
            throw new RouterException("Profilraden i VPN Fusion ser skadad ut. Öppna VpnKnapp → Inställningar → Testa för att reparera den.");
        if (profiles.Count == 0)
            throw new RouterException("Det finns ingen profil i VPN Fusion. Lägg till en i routern under VPN → VPN-fusion.");
        var name = AppSettings.Current.AsusProfile;
        return profiles.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) ?? profiles[0];
    }

    private static AsusVpnState Describe(VpnProfile p, IReadOnlyDictionary<string, int> states, string raw)
    {
        int st = states.TryGetValue(p.Unit, out var v) ? v : 0;
        if (!p.Active) return new(p.Name, false, false, false, false, "VPN är avstängt", raw);
        return st switch
        {
            2 => new(p.Name, true, true, false, false, "VPN är på", raw),
            1 => new(p.Name, true, false, true, false, "Ansluter …", raw),
            < 0 => new(p.Name, true, false, false, true, "VPN är påslaget men kunde inte ansluta", raw),
            _ => new(p.Name, true, false, true, false, "Påslaget – väntar på anslutning", raw),
        };
    }
}
