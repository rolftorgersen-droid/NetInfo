using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

// Samma fil som i VpnKnapp (rolftorgersen-droid/VpnKnapp) – rätta i båda.
namespace NetInfo.Services.Asus;

/// <summary>Ett begripligt fel från routern (visas för användaren).</summary>
public sealed class RouterException(string message) : Exception(message);

/// <summary>En profil i VPN Fusion (routerns nvram-variabel vpnc_clientlist).</summary>
public sealed record VpnProfile(int EntryIndex, string Name, string Protocol, string Unit, bool Active);

/// <summary>En enhet i nätet enligt routern (get_clientlist).</summary>
public sealed record NetDevice(string Mac, string Ip, string Name, bool Online);

/// <summary>En rad i VPN Fusions enhetslista (vpnc_dev_policy_list): på &gt; IP &gt; (tomt) &gt; profilens enhet &gt; …</summary>
public sealed record DevicePolicy(bool Enabled, string Ip, string Unit, string[] Fields);

/// <summary>
/// Pratar med en ASUS-router (ASUSWRT) på samma sätt som routerns egen webbsida:
/// <list type="bullet">
/// <item>Inloggning: POST /login.cgi med <c>login_authorization</c> = base64("användare:lösenord").</item>
/// <item>Läsa: GET /appGet.cgi?hook=nvram_get(vpnc_clientlist) och hook=get_vpnc_status().</item>
/// <item>Slå på/av: POST /applyapp.cgi med vpnc_clientlist där profilens aktiv-flagga (fält 6) är 1/0
///   och rc_service = restart_vpnc / stop_vpnc.</item>
/// </list>
/// Det här är inget officiellt ASUS-gränssnitt – det kan ändras i en ny programvaruversion i routern.
/// </summary>
public sealed class RouterClient : IDisposable
{
    private const int ActiveField = 5;
    private readonly Uri _base;
    private readonly CookieContainer _cookies = new();
    private readonly HttpClient _http;

    public RouterClient(string address)
    {
        _base = NormalizeAddress(address);
        var routerHost = _base.Host;
        var handler = new HttpClientHandler
        {
            CookieContainer = _cookies,
            UseCookies = true,
            AllowAutoRedirect = false,
            // Routern har ett eget, självsignerat certifikat. Det godtas bara för routerns egen adress.
            ServerCertificateCustomValidationCallback = (req, _, _, _) =>
                string.Equals(req.RequestUri?.Host, routerHost, StringComparison.OrdinalIgnoreCase),
        };
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) NetInfo/" + AppInfo.Version);
        _http.DefaultRequestHeaders.Accept.ParseAdd("application/json, text/javascript, */*; q=0.01");
    }

    public void Dispose() => _http.Dispose();

    /// <summary>"192.168.50.1:8443" → "https://192.168.50.1:8443/". Utan port och schema blir det http.</summary>
    public static Uri NormalizeAddress(string address)
    {
        var a = (address ?? "").Trim().TrimEnd('/');
        if (a.Length == 0) throw new RouterException("Ange routerns adress, t.ex. https://192.168.50.1:8443.");
        if (!a.Contains("://")) a = (a.EndsWith(":8443") ? "https://" : "http://") + a;
        if (!Uri.TryCreate(a + "/", UriKind.Absolute, out var uri) || (uri.Scheme != "http" && uri.Scheme != "https"))
            throw new RouterException($"Routerns adress \"{address}\" ser inte rätt ut.");
        return uri;
    }

    // ------------------------------------------------------------------ Inloggning

    public async Task LoginAsync(string user, string password, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(user) || string.IsNullOrEmpty(password))
            throw new RouterException("Ange användarnamn och lösenord till routern under Inställningar.");

        var auth = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user}:{password}"));
        using var req = new HttpRequestMessage(HttpMethod.Post, new Uri(_base, "login.cgi"))
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["group_id"] = "",
                ["action_mode"] = "",
                ["action_script"] = "",
                ["action_wait"] = "5",
                ["current_page"] = "Main_Login.asp",
                ["next_page"] = "index.asp",
                ["login_authorization"] = auth,
            }),
        };
        req.Headers.Referrer = new Uri(_base, "Main_Login.asp");

        string body;
        try
        {
            using var resp = await _http.SendAsync(req, ct);
            body = await resp.Content.ReadAsStringAsync(ct);
        }
        catch (HttpRequestException ex)
        {
            throw new RouterException($"Kunde inte nå routern på {_base.GetLeftPart(UriPartial.Authority)}. Kontrollera adressen och att datorn är ansluten till hemnätet.\n({ex.Message})");
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new RouterException($"Routern på {_base.GetLeftPart(UriPartial.Authority)} svarade inte.");
        }

        // Nyare programvara skickar nyckeln även i svaret – lägg in den som kaka om den inte redan kom som kaka.
        if (!HasToken())
        {
            var m = Regex.Match(body, "\"(asus_s_token|asus_token)\"\\s*:\\s*\"([^\"]+)\"");
            if (m.Success)
            {
                var name = _base.Scheme == "https" ? "asus_s_token" : "asus_token";
                _cookies.Add(_base, new Cookie(name, m.Groups[2].Value, "/"));
            }
        }
        if (!HasToken()) throw new RouterException(ExplainLoginError(body));
    }

    private bool HasToken() =>
        _cookies.GetCookies(_base).Cast<Cookie>().Any(c => c.Name is "asus_token" or "asus_s_token" && c.Value.Length > 0);

    private static string ExplainLoginError(string body)
    {
        var m = Regex.Match(body, "error_status\"?\\s*[:=]\\s*\"?(\\d+)");
        return m.Success ? m.Groups[1].Value switch
        {
            "3" => "Fel användarnamn eller lösenord till routern.",
            "7" or "10" => "Routern har tillfälligt spärrat inloggningen efter för många försök. Vänta några minuter och försök igen.",
            "9" => "Routern kräver att du loggar in med en kontrollkod (captcha) i webbläsaren. Logga in där en gång och försök sedan igen.",
            _ => $"Routern godtog inte inloggningen (felkod {m.Groups[1].Value}).",
        }
        : "Inloggningen på routern misslyckades. Kontrollera användarnamn och lösenord.";
    }

    /// <summary>Loggar ut, så att routerns webbsida kan användas som vanligt.</summary>
    public async Task LogoutAsync()
    {
        if (!HasToken()) return;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, new Uri(_base, "Logout.asp"));
            req.Headers.Referrer = new Uri(_base, "index.asp");
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            using var _ = await _http.SendAsync(req, cts.Token);
        }
        catch { /* inte kritiskt */ }
    }

    // ------------------------------------------------------------------ Läsa

    private async Task<JsonDocument> GetHookAsync(string hook, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, new Uri(_base, "appGet.cgi?hook=" + hook));
        req.Headers.Referrer = new Uri(_base, "Advanced_VPNClient_Content.asp");
        using var resp = await _http.SendAsync(req, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);
        if ((int)resp.StatusCode is >= 300 and < 400 || body.Contains("Main_Login", StringComparison.OrdinalIgnoreCase))
            throw new RouterException("Routern loggade ut sessionen. Försök igen.");
        try { return JsonDocument.Parse(body); }
        catch (JsonException) { throw new RouterException("Routern svarade på ett oväntat sätt. Programvaran i routern kan ha ändrats."); }
    }

    private static string Str(JsonDocument doc, string name) =>
        doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() ?? ""
            : "";

    /// <summary>
    /// Routern kodar ofta &lt; och &gt; som "&amp;#60" och "&amp;#62" – ibland utan semikolon, som WebUtility inte klarar.
    /// </summary>
    public static string Decode(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        // Med semikolon: entydigt.
        s = Regex.Replace(s, @"&#[xX]([0-9a-fA-F]{1,6});", m => char.ConvertFromUtf32(Convert.ToInt32(m.Groups[1].Value, 16)));
        s = Regex.Replace(s, @"&#([0-9]{1,7});", m => char.ConvertFromUtf32(int.Parse(m.Groups[1].Value)));
        // Utan semikolon (ASUS skriver "&#62" direkt följt av nästa tecken, t.ex. "&#625" = ">5"):
        // bara vanliga tecken 32–126 – tre siffror om de ger 100–126, annars två.
        s = Regex.Replace(s, @"&#([0-9]{2,3})", m =>
        {
            var d = m.Groups[1].Value;
            if (d.Length == 3 && int.Parse(d) is >= 100 and <= 126) return ((char)int.Parse(d)).ToString();
            int two = int.Parse(d[..2]);
            return two is >= 32 and <= 99 ? ((char)two) + d[2..] : m.Value;
        });
        return WebUtility.HtmlDecode(s);
    }

    /// <summary>
    /// Om profillistan innehåller tecken eller poster som routern aldrig skriver själv (t.ex. efter en felaktig ändring).
    /// </summary>
    public static bool LooksCorrupt(string clientList)
    {
        if (clientList.Length == 0) return false;
        if (clientList.Any(c => c < 32 || c > 126)) return true;
        foreach (var e in clientList.Split('<'))
        {
            if (e.Length == 0) continue;
            if (!IsValidEntry(e.Split('>'))) return true;
        }
        return false;
    }

    private static bool IsValidEntry(string[] f) =>
        f.Length > 6 && f[0].Length > 0 && f[ActiveField] is "0" or "1" && int.TryParse(f[2], out _)
        && f.All(x => x.All(c => c >= 32 && c <= 126));

    /// <summary>Sattes av senaste GetProfilesAsync: listan i routern ser skadad ut.</summary>
    public bool LastListCorrupt { get; private set; }

    /// <summary>Routerns senaste svar på get_vpnc_status (t.ex. "5>0>5"), visas i fönstret för felsökning.</summary>
    public string LastStatusRaw { get; private set; } = "";

    /// <summary>Senast lästa (råa) profillistan.</summary>
    public string LastClientList { get; private set; } = "";

    /// <summary>Vad routern svarade när profillistan hämtades (sparas i felsökningsfilen om inga profiler hittas).</summary>
    public StringBuilder Diagnostics { get; } = new();

    private void Diag(string text) => Diagnostics.AppendLine(text);

    /// <summary>Kort och ofarlig beskrivning av ett svar: användarnamn och lösenord i profilerna döljs.</summary>
    private static string Describe(string decoded)
    {
        if (decoded.Length == 0) return "(tomt)";
        var entries = decoded.Split('<');
        for (int i = 0; i < entries.Length; i++)
        {
            var f = entries[i].Split('>');
            for (int j = 3; j <= 4 && j < f.Length; j++)
                if (f[j].Length > 0) f[j] = "***";
            entries[i] = string.Join(">", f);
        }
        var masked = string.Join("<", entries);
        return masked.Length > 600 ? masked[..600] + " …" : masked;
    }

    private async Task<(int Status, string Body)> GetRawAsync(string path, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, new Uri(_base, path));
        req.Headers.Referrer = new Uri(_base, "Advanced_VPNClient_Content.asp");
        using var resp = await _http.SendAsync(req, ct);
        return ((int)resp.StatusCode, await resp.Content.ReadAsStringAsync(ct));
    }

    /// <summary>Läser vpnc_clientlist och vpnc_pptp_options_x_list – först som webbsidan gör, sedan ur routerns VPN-sida.</summary>
    private async Task<(string List, string Options)> ReadClientListAsync(CancellationToken ct)
    {
        string list = "", options = "";

        // 1) Båda på en gång, 2) en i taget.
        foreach (var hook in new[]
                 {
                     "nvram_get(vpnc_clientlist);nvram_get(vpnc_pptp_options_x_list)",
                     "nvram_get(vpnc_clientlist)",
                     "nvram_get(vpnc_pptp_options_x_list)",
                 })
        {
            if (list.Length > 0 && hook == "nvram_get(vpnc_clientlist)") continue;
            if (options.Length > 0 && hook == "nvram_get(vpnc_pptp_options_x_list)") continue;
            try
            {
                var (status, body) = await GetRawAsync("appGet.cgi?hook=" + hook, ct);
                if (status is >= 300 and < 400 || body.Contains("Main_Login", StringComparison.OrdinalIgnoreCase))
                    throw new RouterException("Routern loggade ut sessionen. Försök igen.");
                using var doc = JsonDocument.Parse(body);
                var keys = doc.RootElement.ValueKind == JsonValueKind.Object
                    ? string.Join(", ", doc.RootElement.EnumerateObject().Select(p => $"{p.Name} ({p.Value.ValueKind}, {p.Value.ToString().Length} tecken)"))
                    : doc.RootElement.ValueKind.ToString();
                Diag($"appGet.cgi?hook={hook} → HTTP {status}, {body.Length} tecken, nycklar: {keys}");
                if (list.Length == 0) list = Decode(Str(doc, "vpnc_clientlist"));
                if (options.Length == 0) options = Decode(Str(doc, "vpnc_pptp_options_x_list"));
            }
            catch (RouterException) { throw; }
            catch (Exception ex)
            {
                Diag($"appGet.cgi?hook={hook} → fel: {ex.Message}");
            }
        }
        Diag("vpnc_clientlist via appGet: " + Describe(list));
        if (ParseProfiles(list).Count > 0) return (list, options);

        // 3) Reserv: listan står i routerns egen VPN-sida, t.ex. decodeURIComponent('<% nvram_char_to_ascii(...) %>').
        foreach (var page in new[] { "Advanced_VPNClient_Content.asp", "VPN_client.asp", "Advanced_VPN_Fusion.asp" })
        {
            try
            {
                var (status, body) = await GetRawAsync(page, ct);
                Diag($"{page} → HTTP {status}, {body.Length} tecken");
                if (status != 200) continue;
                var fromPage = FindInPage(body, "vpnc_clientlist");
                Diag($"vpnc_clientlist i {page}: " + Describe(fromPage));
                if (ParseProfiles(fromPage).Count == 0) continue;
                list = fromPage;
                if (options.Length == 0) options = FindInPage(body, "vpnc_pptp_options_x_list");
                return (list, options);
            }
            catch (Exception ex)
            {
                Diag($"{page} → fel: {ex.Message}");
            }
        }
        return (list, options);
    }

    /// <summary>Letar efter en nvram-variabel i en ASP-sida: första citerade texten på raden där namnet står.</summary>
    private static string FindInPage(string html, string name)
    {
        foreach (Match m in Regex.Matches(html, $@"[^\n]*{Regex.Escape(name)}[^\n]*"))
        {
            var line = m.Value;
            var q = Regex.Match(line, $@"{Regex.Escape(name)}[^'""]*?['""]([^'""]*)['""]");
            if (!q.Success) continue;
            var raw = q.Groups[1].Value;
            if (raw.Contains("<%")) continue; // inte ifylld av routern
            if (line.Contains("decodeURIComponent", StringComparison.Ordinal) || raw.Contains('%'))
            {
                try { raw = Uri.UnescapeDataString(raw); } catch { }
            }
            var value = Decode(raw);
            if (value.Contains('>')) return value;
        }
        return "";
    }

    /// <summary>Profilerna i VPN Fusion, och routerns råa listor (behövs när ändringen skickas tillbaka).</summary>
    public async Task<(IReadOnlyList<VpnProfile> Profiles, string ClientList, string OptionsList)> GetProfilesAsync(CancellationToken ct = default)
    {
        var (list, options) = await ReadClientListAsync(ct);
        var profiles = ParseProfiles(list);
        LastClientList = list;
        LastListCorrupt = LooksCorrupt(list);
        if (profiles.Count == 0 || LastListCorrupt) WriteDiagnostics();
        return (profiles, list, options);
    }

    /// <summary>Felsökningsfilen: %LocalAppData%\NetInfo\asus-felsokning.txt.</summary>
    public static string DiagnosticsFile => Path.Combine(AppInfo.DataFolder, "asus-felsokning.txt");

    private void WriteDiagnostics()
    {
        try
        {
            File.WriteAllText(DiagnosticsFile,
                $"NetInfo {AppInfo.Version} – {DateTime.Now:yyyy-MM-dd HH:mm:ss}\r\nRouter: {_base}\r\n" +
                "Användarnamn och lösenord i profilerna är dolda (***).\r\n\r\n" + Diagnostics);
        }
        catch { /* inte kritiskt */ }
    }

    public static IReadOnlyList<VpnProfile> ParseProfiles(string clientList)
    {
        var result = new List<VpnProfile>();
        var entries = clientList.Split('<');
        for (int i = 0; i < entries.Length; i++)
        {
            var f = entries[i].Split('>');
            if (!IsValidEntry(f)) continue;
            // Fält: namn > protokoll > enhet > användare > lösenord > aktiv > index > …
            string unit = f[6].Length > 0 ? f[6] : f[2];
            result.Add(new VpnProfile(i, f[0], f[1], unit, f[ActiveField] == "1"));
        }
        return result;
    }

    /// <summary>Status per profil: enhet → tillstånd (2 = ansluten, 1 = ansluter, 0/5 = av, negativt = fel).</summary>
    public async Task<IReadOnlyDictionary<string, int>> GetStatusAsync(CancellationToken ct = default)
    {
        using var doc = await GetHookAsync("get_vpnc_status()", ct);
        var raw = Decode(Str(doc, "get_vpnc_status"));
        LastStatusRaw = raw;
        var result = new Dictionary<string, int>();
        foreach (var entry in raw.Split('<', StringSplitOptions.RemoveEmptyEntries))
        {
            // Format: läge>felkod>enhet, t.ex. "2>0>5" = ansluten, "5>0>5" = avstängd (enhet 5).
            var f = entry.Split('>');
            if (f.Length >= 3 && int.TryParse(f[0], out var state))
            {
                int.TryParse(f[1], out var err);
                result[f[2]] = state != 2 && err != 0 ? -1 : state;
            }
        }
        return result;
    }

    // ------------------------------------------------------------------ Enheter (vilka som går via VPN)

    /// <summary>Alla enheter routern känner till (anslutna och nyligen anslutna).</summary>
    public async Task<IReadOnlyList<NetDevice>> GetDevicesAsync(CancellationToken ct = default)
    {
        using var doc = await GetHookAsync("get_clientlist()", ct);
        var result = new List<NetDevice>();
        if (doc.RootElement.ValueKind != JsonValueKind.Object) return result;
        foreach (var top in doc.RootElement.EnumerateObject())
        {
            if (top.Value.ValueKind != JsonValueKind.Object) continue;
            foreach (var item in top.Value.EnumerateObject())
            {
                var d = item.Value;
                if (d.ValueKind != JsonValueKind.Object) continue;
                string Get(string n) => d.TryGetProperty(n, out var v) ? Decode(v.ToString()).Trim() : "";
                var ip = Get("ip");
                if (!IsIp(ip)) continue;
                var mac = Get("mac");
                if (mac.Length == 0) mac = item.Name;
                var name = new[] { Get("nickName"), Get("name"), Get("vendor") }.FirstOrDefault(x => x.Length > 0) ?? ip;
                bool online = Get("isOnline") is "1" or "true" or "True";
                result.Add(new NetDevice(mac.ToUpperInvariant(), ip, name, online));
            }
        }
        return result
            .GroupBy(x => x.Ip)
            .Select(g => g.OrderByDescending(x => x.Online).First())
            .OrderByDescending(x => x.Online).ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public static bool IsIp(string s) =>
        IPAddress.TryParse(s, out var a) && a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && s.Count(c => c == '.') == 3;

    /// <summary>VPN Fusions enhetslista: vilka IP-adresser som går via vilken profil.</summary>
    public async Task<(IReadOnlyList<DevicePolicy> Policies, string Raw)> GetDevicePoliciesAsync(CancellationToken ct = default)
    {
        using var doc = await GetHookAsync("nvram_get(vpnc_dev_policy_list)", ct);
        var raw = Decode(Str(doc, "vpnc_dev_policy_list"));
        return (ParsePolicies(raw), raw);
    }

    public static IReadOnlyList<DevicePolicy> ParsePolicies(string raw)
    {
        var result = new List<DevicePolicy>();
        foreach (var e in raw.Split('<'))
        {
            var f = e.Split('>');
            if (f.Length < 4 || !IsIp(f[1])) continue;
            result.Add(new DevicePolicy(f[0] == "1", f[1], f[3], f));
        }
        return result;
    }

    /// <summary>
    /// Sätter vilka IP-adresser som går via profilen med enhet <paramref name="unit"/>. Rader för andra profiler lämnas orörda.
    /// </summary>
    public async Task SetDevicesForUnitAsync(string unit, IReadOnlyCollection<string> ips, CancellationToken ct = default)
    {
        var (policies, raw) = await GetDevicePoliciesAsync(ct);
        if (raw.Length > 0 && (raw.Any(c => c < 32 || c > 126) || policies.Count == 0 && raw.Contains('>')))
            throw new RouterException("Enhetslistan i routern ser inte ut som väntat, så NetInfo ändrar ingenting.");

        // Behåll allt som inte gäller den här profilen – även rader programmet inte förstår.
        var keep = raw.Split('<').Where(e => e.Length > 0).Where(e =>
        {
            var f = e.Split('>');
            return !(f.Length >= 4 && IsIp(f[1]) && f[3] == unit);
        });
        var mine = ips.Where(IsIp).Distinct().Select(ip =>
        {
            // Behåll befintlig rad (och okända fält) om den finns – sätt bara "på".
            var old = policies.FirstOrDefault(p => p.Unit == unit && p.Ip == ip);
            if (old is null) return $"1>{ip}>>{unit}>";
            var f = (string[])old.Fields.Clone();
            f[0] = "1";
            return string.Join(">", f);
        });
        var newList = string.Join("<", keep.Concat(mine));
        if (newList.Any(c => c < 32 || c > 126)) throw new RouterException("Ogiltiga tecken i enhetslistan.");

        var payload = new Dictionary<string, object>
        {
            ["action_mode"] = "apply",
            ["rc_service"] = "restart_vpnc_dev_policy;",
            ["vpnc_dev_policy_list"] = newList,
        };
        await PostApplyAsync(payload, ct);
    }

    // ------------------------------------------------------------------ Slå på/av

    /// <summary>Slår på eller av en profil. Övriga profiler lämnas som de är.</summary>
    public async Task SetActiveAsync(VpnProfile profile, bool on, string clientList, string optionsList, CancellationToken ct = default)
    {
        // Ändra bara aktiv-flaggan i rätt post – allt annat skickas tillbaka exakt som routern lämnade det.
        var entries = clientList.Split('<');
        if (profile.EntryIndex >= entries.Length) throw new RouterException("Profilen finns inte längre i routern.");
        var fields = entries[profile.EntryIndex].Split('>');
        if (fields.Length <= ActiveField || fields[0] != profile.Name) throw new RouterException("Profilen har ändrats i routern. Försök igen.");
        fields[ActiveField] = on ? "1" : "0";
        entries[profile.EntryIndex] = string.Join(">", fields);
        var newList = string.Join("<", entries);
        if (LooksCorrupt(newList))
            throw new RouterException("Profillistan från routern ser inte rätt ut, så NetInfo ändrar ingenting. Se felsökningsfilen.");
        await ApplyClientListAsync(newList, optionsList, on ? "restart_vpnc" : "stop_vpnc", ct);
    }

    /// <summary>
    /// Skriver en ren profilrad för en WireGuard-profil i VPN Fusion, när listan i routern har skadats.
    /// Själva WireGuard-inställningarna (nycklar, server) ligger på annat ställe i routern och påverkas inte.
    /// </summary>
    public async Task RepairAsync(string name, string unit, CancellationToken ct = default)
    {
        if (name.Length == 0 || name.Any(c => c < 32 || c > 126 || c is '<' or '>')) name = "Wireguard";
        if (!int.TryParse(unit, out _)) unit = "5";
        var clean = $"{name}>WireGuard>{unit}>>>0>{unit}>>>0>0>Web";
        await ApplyClientListAsync(clean, "<auto", "stop_vpnc", ct);
    }

    private async Task ApplyClientListAsync(string newList, string optionsList, string service, CancellationToken ct)
    {
        var payload = new Dictionary<string, object>
        {
            ["action_mode"] = "apply",
            ["rc_service"] = service,
            ["vpnc_unit"] = 0,
            ["vpnc_clientlist"] = newList,
            ["vpnc_pptp_options_x_list"] = optionsList,
        };
        await PostApplyAsync(payload, ct);
    }

    private async Task PostApplyAsync(Dictionary<string, object> payload, CancellationToken ct)
    {
        // Samma format som webbsidan: hela JSON-texten URL-kodad som formulärdata (och < > oförändrade i JSON).
        var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        using var req = new HttpRequestMessage(HttpMethod.Post, new Uri(_base, "applyapp.cgi"))
        {
            Content = new StringContent(Uri.EscapeDataString(json), Encoding.UTF8),
        };
        req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/x-www-form-urlencoded") { CharSet = "UTF-8" };
        req.Headers.Referrer = new Uri(_base, "Advanced_VPNClient_Content.asp");
        req.Headers.TryAddWithoutValidation("Origin", _base.GetLeftPart(UriPartial.Authority));

        using var resp = await _http.SendAsync(req, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode || body.Contains("Main_Login", StringComparison.OrdinalIgnoreCase))
            throw new RouterException($"Routern tog inte emot ändringen (svar {(int)resp.StatusCode}).");
    }
}
