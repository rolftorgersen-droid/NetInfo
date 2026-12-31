using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using NetInfo.Infrastructure;

namespace NetInfo.Services;

public enum Severity { Good, Info, Warning, Problem }

public sealed record Finding(Severity Severity, string Area, string Title, string Detail, string? Advice);

/// <summary>En länk i kedjan dator → anslutning → router → operatör → internet.</summary>
public sealed record Segment(string Key, string Title, string Value, string Sub, Severity Status, bool IsBottleneck);

public sealed record PingStats(int Sent, int Received, double? Avg, double? Min, double? Max, double? Jitter)
{
    public double LossPercent => Sent == 0 ? 0 : (Sent - Received) * 100.0 / Sent;
}

public sealed record DiagnosisResult(
    DateTime When,
    int Score,
    string Verdict,
    string Bottleneck,
    IReadOnlyList<Segment> Segments,
    IReadOnlyList<Finding> Findings,
    IReadOnlyList<(string Label, string Value)> Facts,
    string Report,
    HistoryEntry? History);

/// <summary>
/// Kör en serie mätningar och letar efter flaskhalsar och förbättringar: Wi-Fi-signal och kanal,
/// länkhastighet, svarstid/jitter/paketförlust mot router och internet, dubbel NAT, DNS, säkerhet
/// och faktisk hastighet. Resultatet är en lista med fynd och råd samt vilken länk som begränsar.
/// </summary>
public static class DiagnosisService
{
    private static CultureInfo Culture => L.Culture;

    /// <summary>Rubriker som även sidorna och rapporten letar efter.</summary>
    public static string NetworkLabel => L.T("Nätverk", "Network");
    public static string CableTitle => L.T("Kabel", "Cable");

    /// <param name="speedTest">Med hastighetstest (cirka 15 sekunder extra).</param>
    /// <param name="quick">Snabbkoll: färre pingar och inget hastighetstest.</param>
    public static async Task<DiagnosisResult> RunAsync(bool speedTest, bool quick, IProgress<(string Step, double Fraction)> progress, CancellationToken ct)
    {
        var findings = new List<Finding>();
        var facts = new List<(string Label, string Value)>();
        if (quick) speedTest = false;
        int pingCount = quick ? 12 : 25;

        // ---------------------------------------------------------------- 1. Anslutning
        progress.Report((L.T("Läser nätverkskort…", "Reading network adapters…"), 0.02));
        var adapters = NetworkInfoService.GetAdapters();
        var primary = adapters.FirstOrDefault(a => a.IsPrimary);
        string? gateway = NetworkInfoService.GetDefaultGateway();

        if (primary is null || gateway is null)
        {
            findings.Add(new(Severity.Problem, L.T("Anslutning", "Connection"), L.T("Ingen nätverksanslutning", "No network connection"),
                L.T("Datorn har inget aktivt nätverkskort med en router (standard-gateway).", "The computer has no active network adapter with a router (default gateway)."),
                L.T("Kontrollera att Wi-Fi är påslaget eller att nätverkskabeln sitter i, och starta om routern.", "Check that Wi-Fi is turned on or that the network cable is connected, and restart the router.")));
            return Finish(findings, [], L.T("Ingen anslutning", "No connection"), facts, null);
        }

        bool isWifi = primary.Type == "Wi-Fi";
        var ipv4 = primary.IPv4.FirstOrDefault()?.Split('/')[0];
        if (ipv4 is not null && ipv4.StartsWith("169.254."))
            findings.Add(new(Severity.Problem, L.T("Anslutning", "Connection"), L.T("Ingen IP-adress från routern", "No IP address from the router"),
                L.T("Datorn har en automatisk 169.254-adress, vilket betyder att routerns DHCP inte svarade.", "The computer has an automatic 169.254 address, which means that the router's DHCP did not respond."),
                L.T("Starta om routern och datorns nätverkskort. Kontrollera att DHCP är påslaget i routern.", "Restart the router and the computer's network adapter. Check that DHCP is turned on in the router.")));

        if (adapters.Any(a => a.Type == "PPP" || a.Description.Contains("VPN", StringComparison.OrdinalIgnoreCase)
                               || a.Description.Contains("WireGuard", StringComparison.OrdinalIgnoreCase)
                               || a.Description.Contains("TAP-", StringComparison.OrdinalIgnoreCase)))
            findings.Add(new(Severity.Info, L.T("Anslutning", "Connection"), L.T("VPN är aktivt", "VPN is active"),
                L.T("Trafiken kan gå via en VPN-tunnel, vilket påverkar svarstid och hastighet i mätningen.", "The traffic may go through a VPN tunnel, which affects the response time and speed in the measurement."), null));

        // ---------------------------------------------------------------- 2. Wi-Fi
        WifiConnection? wifi = null;
        IReadOnlyList<WifiNetwork> networks = [];
        if (isWifi)
        {
            progress.Report((L.T("Läser Wi-Fi och skannar närliggande nät…", "Reading Wi-Fi and scanning nearby networks…"), 0.06));
            var reading = await Task.Run(WlanService.ReadCurrentConnection, ct);
            wifi = reading.Connection;
            var scan = await WlanService.ScanAsync(ct);
            networks = scan.Networks;
            if (reading.AccessDenied || scan.AccessDenied)
            {
                findings.Add(new(Severity.Info, "Wi-Fi", L.T("Wi-Fi-uppgifterna är blockerade av Windows", "The Wi-Fi details are blocked by Windows"),
                    L.T("Windows kräver att platstjänster är på för att program ska få se signal, kanal och andra Wi-Fi-nät. Wi-Fi- och kanalanalysen hoppades över. NetInfo använder inte din position.", "Windows requires location services to be on for programs to see the signal, channel and other Wi-Fi networks. The Wi-Fi and channel analysis was skipped. NetInfo does not use your location."),
                    L.T("Slå på Inställningar → Sekretess och säkerhet → Plats, inklusive \"Låt skrivbordsappar komma åt din plats\".", "Turn on Settings → Privacy & security → Location, including \"Let desktop apps access your location\".")));
            }
            if (wifi is not null) AnalyzeWifi(wifi, networks, findings);
        }
        else if (primary.Type.StartsWith("Ethernet"))
        {
            AnalyzeEthernet(primary, findings);
        }

        // ---------------------------------------------------------------- 3. Router
        progress.Report((L.T("Mäter svarstid till routern…", "Measuring the response time to the router…"), 0.2));
        var identityTask = Task.Run(NetworkIdentity.Current, ct);
        var gw = await PingSeriesAsync(gateway, pingCount, 80, ct);

        // ---------------------------------------------------------------- 4. Internet
        progress.Report((L.T("Mäter svarstid till internet…", "Measuring the response time to the internet…"), 0.32));
        var inet = await PingSeriesAsync("1.1.1.1", pingCount, 80, ct);

        // ---------------------------------------------------------------- 5. Vägen ut (dubbel NAT, operatör)
        progress.Report((L.T("Följer vägen ut till operatören…", "Tracing the route to your provider…"), 0.44));
        var hopsTask = FirstHopsAsync(6, ct);
        var upnpTask = UpnpService.FindGatewayAsync(gateway, ct);
        var hops = await hopsTask;
        (string? Address, double? Ms)? ispHop = null;
        foreach (var h in hops)
            if (h.Address is not null && !IsPrivate(h.Address) && !IsCgnat(h.Address)) { ispHop = h; break; }
        bool cgnatHop = hops.Any(h => h.Address is not null && IsCgnat(h.Address));

        // Routerns egen adress mot internet (UPnP) avgör säkert om det finns dubbel NAT.
        progress.Report((L.T("Frågar routern om dess adress mot internet…", "Asking the router for its internet address…"), 0.48));
        var igd = await upnpTask;
        string? wanIp = igd is null ? null : await UpnpService.GetExternalIpAsync(igd, ct);

        // Säkerhet: inloggningssida, Privat/Offentligt
        var identity = await identityTask;
        bool known = identity is not null && (AppSettings.Current.KnownNetworks.Contains(identity.Key) || HistoryStore.ForNetwork(identity.Key).Count > 0);
        var (safety, portal, category) = await NetworkSafetyService.AnalyzeAsync(wifi, known, ct);
        findings.AddRange(safety);
        if (portal == PortalState.LoginPage) speedTest = false;

        // ---------------------------------------------------------------- 6. DNS
        progress.Report((L.T("Jämför DNS-servrar…", "Comparing DNS servers…"), 0.52));
        var dns = await CompareDnsAsync(ct);

        // ---------------------------------------------------------------- 7. IPv6 + publik info
        progress.Report((L.T("Kontrollerar IPv6 och operatör…", "Checking IPv6 and provider…"), 0.58));
        var publicTask = NetworkInfoService.GetPublicInfoAsync(ct);
        bool hasGlobalV6 = primary.IPv6.Any(a => IPAddress.TryParse(a.Split('%')[0], out var ip) && IsGlobalV6(ip));
        bool v6Works = false;
        if (hasGlobalV6)
        {
            var p6 = await PingService.PingAsync("2606:4700:4700::1111", 2000, ct: ct);
            v6Works = p6.Success;
        }
        var pub = await publicTask;

        // ---------------------------------------------------------------- 8. Hastighet
        SpeedResult? speed = null;
        if (speedTest)
        {
            var svc = new SpeedTestService
            {
                DownloadDuration = TimeSpan.FromSeconds(7),
                UploadDuration = TimeSpan.FromSeconds(6),
            };
            var sp = new Progress<SpeedProgress>(p =>
            {
                double f = p.Phase switch
                {
                    SpeedPhase.Download => 0.62 + 0.18 * p.Fraction,
                    SpeedPhase.Upload => 0.80 + 0.18 * p.Fraction,
                    _ => 0.6,
                };
                string label = p.Phase switch
                {
                    SpeedPhase.Download => L.T($"Mäter nedladdning… {Format.Mbps(p.Mbps)} Mbit/s", $"Measuring download… {Format.Mbps(p.Mbps)} Mbit/s"),
                    SpeedPhase.Upload => L.T($"Mäter uppladdning… {Format.Mbps(p.Mbps)} Mbit/s", $"Measuring upload… {Format.Mbps(p.Mbps)} Mbit/s"),
                    _ => L.T("Förbereder hastighetstest…", "Preparing the speed test…"),
                };
                progress.Report((label, f));
            });
            try { speed = await svc.RunAsync(sp, ct); }
            catch (OperationCanceledException) { throw; }
            catch
            {
                findings.Add(new(Severity.Warning, L.T("Hastighet", "Speed"), L.T("Hastighetstestet kunde inte genomföras", "The speed test could not be completed"),
                    L.T("Mätservern svarade inte. Det kan bero på brandvägg, proxy eller tillfälligt avbrott.", "The test server did not respond. This may be due to a firewall, a proxy or a temporary interruption."), null));
            }
        }

        progress.Report((L.T("Sammanställer…", "Putting it all together…"), 0.99));

        // ================================================================ Bedömning
        AnalyzeLatency(gw, inet, isWifi, ispHop, findings);

        AnalyzeNat(gw, hops, igd, wanIp, pub, cgnatHop, findings);

        AnalyzeDns(dns, findings);

        if (!hasGlobalV6)
            findings.Add(new(Severity.Info, L.T("Operatör", "Provider"), L.T("IPv6 används inte", "IPv6 is not used"),
                L.T("Anslutningen har ingen publik IPv6-adress. Det påverkar sällan något i dag, men IPv6 kan ge något kortare vägar till vissa tjänster.", "The connection has no public IPv6 address. This rarely matters today, but IPv6 can give slightly shorter routes to some services."),
                L.T("Kontrollera om routern har IPv6 avslaget, eller fråga operatören om stöd.", "Check whether IPv6 is turned off in the router, or ask your provider whether it is supported.")));
        else if (!v6Works)
            findings.Add(new(Severity.Warning, L.T("Operatör", "Provider"), L.T("IPv6 är trasigt", "IPv6 is broken"),
                L.T("Datorn har en IPv6-adress men når inte internet via IPv6. Program kan då vänta några sekunder innan de faller tillbaka på IPv4.", "The computer has an IPv6 address but cannot reach the internet over IPv6. Programs may then wait a few seconds before they fall back to IPv4."),
                L.T("Starta om routern; hjälper det inte kan IPv6 stängas av i routern tills operatören har rättat felet.", "Restart the router; if that does not help, IPv6 can be turned off in the router until your provider has fixed the problem.")));
        else
            findings.Add(new(Severity.Good, L.T("Operatör", "Provider"), L.T("IPv6 fungerar", "IPv6 works"), L.T("Anslutningen har fungerande IPv6.", "The connection has working IPv6."), null));

        // ---------------------------------------------------------------- Länkkapacitet & flaskhals
        double? linkMbps = null;   // vad den lokala länken realistiskt orkar
        string linkName = isWifi ? L.T("Wi-Fi-länken", "the Wi-Fi link") : L.T("nätverkskabeln/porten", "the network cable/port");
        if (wifi is not null && wifi.TxMbps > 0)
            linkMbps = Math.Min(wifi.TxMbps, wifi.RxMbps > 0 ? wifi.RxMbps : wifi.TxMbps) * 0.65; // verklig genomströmning ≈ 60–70 % av länkhastigheten
        else if (!isWifi && primary.SpeedBps > 0)
            linkMbps = primary.SpeedBps / 1_000_000.0 * 0.94;

        string bottleneckKey;
        string bottleneck;
        bool localTrouble = gw.LossPercent >= 4 || (gw.Avg ?? 0) > (isWifi ? 30 : 8) || (gw.Jitter ?? 0) > (isWifi ? 20 : 5);
        bool ispTrouble = !localTrouble && (inet.LossPercent >= 4 || ((inet.Avg ?? 0) - (gw.Avg ?? 0)) > 60);

        if (gw.Received == 0)
        {
            bottleneckKey = "router";
            bottleneck = L.T("Routern svarar inte på ping – kan inte avgöra flaskhalsen. Vissa routrar blockerar ping.", "The router does not respond to ping – the bottleneck cannot be determined. Some routers block ping.");
        }
        else if (localTrouble)
        {
            bottleneckKey = isWifi ? "link" : "router";
            bottleneck = isWifi
                ? L.T("Wi-Fi-förbindelsen mellan datorn och routern är instabil (fördröjning/paketförlust). Det är den svagaste länken.", "The Wi-Fi connection between the computer and the router is unstable (delay/packet loss). It is the weakest link.")
                : L.T("Det lokala nätet mellan datorn och routern ger fördröjning eller paketförlust.", "The local network between the computer and the router causes delay or packet loss.");
        }
        else if (ispTrouble)
        {
            bottleneckKey = "isp";
            bottleneck = L.T("Det lokala nätet ser bra ut – problemen uppstår efter routern, hos operatören eller på vägen ut.", "The local network looks good – the problems occur after the router, at your provider or further out.");
        }
        else if (speed is not null && linkMbps is double lm && speed.DownloadMbps >= lm * 0.8)
        {
            bottleneckKey = "link";
            bottleneck = L.T($"{Cap(linkName)} begränsar: den klarar ungefär {Format.Mbps(lm)} Mbit/s och du fick {Format.Mbps(speed.DownloadMbps)} Mbit/s. Internetabonnemanget räcker troligen till mer.", $"{Cap(linkName)} is the limit: it can handle about {Format.Mbps(lm)} Mbit/s and you got {Format.Mbps(speed.DownloadMbps)} Mbit/s. Your internet plan can probably deliver more.");
            findings.Add(new(Severity.Warning, isWifi ? "Wi-Fi" : L.T("Kabel", "Cable"), L.T($"{Cap(linkName)} är flaskhalsen", $"{Cap(linkName)} is the bottleneck"),
                bottleneck,
                isWifi
                    ? L.T("Gå närmare routern, byt till 5 GHz, använd mesh/accesspunkt eller koppla in datorn med kabel.", "Move closer to the router, switch to 5 GHz, use a mesh system/access point or connect the computer by cable.")
                    : L.T("Använd Cat 5e/6-kabel och en gigabitport på routern/switchen.", "Use a Cat 5e/6 cable and a gigabit port on the router/switch.")));
        }
        else if (speed is not null)
        {
            bottleneckKey = "internet";
            bottleneck = L.T($"Internetabonnemanget sätter gränsen ({Format.Mbps(speed.DownloadMbps)}/{Format.Mbps(speed.UploadMbps)} Mbit/s). Det lokala nätet har marginal.", $"Your internet plan sets the limit ({Format.Mbps(speed.DownloadMbps)}/{Format.Mbps(speed.UploadMbps)} Mbit/s). The local network has headroom.");
        }
        else
        {
            bottleneckKey = "";
            bottleneck = L.T("Ingen tydlig flaskhals hittades (kör med hastighetstest för en säkrare bedömning).", "No clear bottleneck was found (run with the speed test for a more reliable assessment).");
        }

        if (speed is not null)
        {
            var sev = speed.DownloadMbps < 10 ? Severity.Warning : Severity.Good;
            findings.Add(new(sev, L.T("Hastighet", "Speed"), L.T($"Hastighet {Format.Mbps(speed.DownloadMbps)} ned / {Format.Mbps(speed.UploadMbps)} upp Mbit/s", $"Speed {Format.Mbps(speed.DownloadMbps)} down / {Format.Mbps(speed.UploadMbps)} up Mbit/s"),
                sev == Severity.Warning
                    ? L.T("Låg hastighet räcker för surf och e-post men kan ge problem med strömmad video i HD och videosamtal.", "A low speed is enough for browsing and email but can cause problems with HD video streaming and video calls.")
                    : L.T("Hastigheten räcker för strömmad video, videosamtal och vanlig användning.", "The speed is enough for video streaming, video calls and normal use."),
                null));
        }

        // ---------------------------------------------------------------- Segment för kedjan
        var segments = new List<Segment>
        {
            new("pc", L.T("Den här datorn", "This computer"),
                wifi?.PhyType ?? primary.Type,
                Short(primary.Description),
                wifi is { PhyGeneration: > 0 and < 5 } ? Severity.Warning : Severity.Good, false),
        };

        if (isWifi && wifi is not null)
        {
            var sigSev = wifi.Rssi >= -67 ? Severity.Good : wifi.Rssi >= -75 ? Severity.Warning : Severity.Problem;
            segments.Add(new("link", "Wi-Fi", $"{wifi.Rssi} dBm · {WlanService.RssiText(wifi.Rssi)}",
                L.T($"{Format.Band(wifi.Band)} kanal {wifi.Channel} · {Format.Mbps(wifi.TxMbps)} Mbit/s länk", $"{Format.Band(wifi.Band)} channel {wifi.Channel} · {Format.Mbps(wifi.TxMbps)} Mbit/s link"),
                Worst(sigSev, localTrouble ? Severity.Warning : Severity.Good), bottleneckKey == "link"));
        }
        else
        {
            segments.Add(new("link", CableTitle, Format.LinkSpeed(primary.SpeedBps), L.T("Länkhastighet", "Link speed"),
                primary.SpeedBps is > 0 and <= 100_000_000 ? Severity.Warning : Severity.Good, bottleneckKey == "link"));
        }

        segments.Add(new("router", "Router", gw.Avg is null ? L.T("Svarar inte", "Not responding") : $"{Format.Ms(gw.Avg)} · jitter {Format.Ms(gw.Jitter)}",
            (igd?.Model is { } rm ? $"{Short(rm)} · " : $"{gateway} · ") + L.T($"förlust {Format.Percent(gw.LossPercent)}", $"loss {Format.Percent(gw.LossPercent)}"),
            gw.Received == 0 ? Severity.Warning : Rate(gw, isWifi ? 15 : 3, isWifi ? 30 : 8), bottleneckKey == "router"));

        double? ispDelta = ispHop?.Ms is double ih && gw.Avg is double ga ? Math.Max(0, ih - ga) : null;
        segments.Add(new("isp", L.T("Operatör", "Provider"), pub?.Isp ?? L.T("Okänd operatör", "Unknown provider"),
            ispHop is null ? L.T("Första publika hopp okänt", "First public hop unknown") : L.T($"Första hopp {Format.Ms(ispHop.Value.Ms)}", $"First hop {Format.Ms(ispHop.Value.Ms)}") + (ispDelta is null ? "" : $" (+{Format.Ms(ispDelta)})"),
            ispDelta > 30 ? Severity.Warning : Severity.Good, bottleneckKey == "isp"));

        segments.Add(new("internet", "Internet",
            speed is null ? (inet.Avg is null ? L.T("Nås inte", "Unreachable") : Format.Ms(inet.Avg)) : $"{Format.Mbps(speed.DownloadMbps)} / {Format.Mbps(speed.UploadMbps)} Mbit/s",
            L.T($"1.1.1.1 {Format.Ms(inet.Avg)} · förlust {Format.Percent(inet.LossPercent)}", $"1.1.1.1 {Format.Ms(inet.Avg)} · loss {Format.Percent(inet.LossPercent)}"),
            inet.Received == 0 ? Severity.Problem : Rate(inet, 40, 90), bottleneckKey == "internet"));

        // ---------------------------------------------------------------- Uppgifter till rapporten
        if (identity is not null) facts.Add((NetworkLabel, identity.Name));
        facts.Add((L.T("Anslutning", "Connection"), $"{primary.Type} – {primary.Description}"));
        if (wifi is not null)
        {
            facts.Add(("Wi-Fi", $"{wifi.Ssid} ({wifi.Bssid})"));
            facts.Add(("Signal", L.T($"{wifi.Rssi} dBm ({wifi.SignalQuality} %) · {Format.Band(wifi.Band)} kanal {wifi.Channel}", $"{wifi.Rssi} dBm ({wifi.SignalQuality} %) · {Format.Band(wifi.Band)} channel {wifi.Channel}")));
            facts.Add((L.T("Standard och länk", "Standard and link"), L.T($"{wifi.PhyType} · {Format.Mbps(wifi.TxMbps)}/{Format.Mbps(wifi.RxMbps)} Mbit/s (sänd/mottag)", $"{wifi.PhyType} · {Format.Mbps(wifi.TxMbps)}/{Format.Mbps(wifi.RxMbps)} Mbit/s (send/receive)")));
            facts.Add((L.T("Säkerhet", "Security"), $"{wifi.Auth} / {wifi.Cipher}"));
        }
        else facts.Add((L.T("Länkhastighet", "Link speed"), Format.LinkSpeed(primary.SpeedBps)));
        if (category != NetworkCategory.Unknown) facts.Add((L.T("Nätverksprofil i Windows", "Network profile in Windows"), NetworkSafetyService.CategoryText(category)));
        facts.Add((L.T("Lokal IP", "Local IP"), ipv4 ?? "–"));
        facts.Add(("Router", igd?.Model is { } model ? $"{gateway} · {model}" : gateway));
        if (wanIp is not null) facts.Add((L.T("Routerns adress mot internet", "The router's internet address"), wanIp));
        facts.Add((L.T("Offentlig IP", "Public IP"), $"{pub?.Ip ?? L.T("okänd", "unknown")}" + (pub?.Isp is { } isp ? $" · {isp}" : "")));
        facts.Add((L.T("Svarstid router", "Response time router"), L.T($"snitt {Format.Ms(gw.Avg)}, min {Format.Ms(gw.Min)}, max {Format.Ms(gw.Max)}, jitter {Format.Ms(gw.Jitter)}, förlust {Format.Percent(gw.LossPercent)}", $"average {Format.Ms(gw.Avg)}, min {Format.Ms(gw.Min)}, max {Format.Ms(gw.Max)}, jitter {Format.Ms(gw.Jitter)}, loss {Format.Percent(gw.LossPercent)}")));
        facts.Add((L.T("Svarstid internet (1.1.1.1)", "Response time internet (1.1.1.1)"), L.T($"snitt {Format.Ms(inet.Avg)}, min {Format.Ms(inet.Min)}, max {Format.Ms(inet.Max)}, jitter {Format.Ms(inet.Jitter)}, förlust {Format.Percent(inet.LossPercent)}", $"average {Format.Ms(inet.Avg)}, min {Format.Ms(inet.Min)}, max {Format.Ms(inet.Max)}, jitter {Format.Ms(inet.Jitter)}, loss {Format.Percent(inet.LossPercent)}")));
        facts.Add((L.T("Väg ut", "Route out"), string.Join(" → ", hops.Select(h => h.Address is null ? "*" : $"{h.Address} ({Format.Ms(h.Ms)})"))));
        foreach (var d in dns) facts.Add(($"DNS {d.Name}", $"{d.Server}: {(d.Ms is null ? "svarar inte" : Format.Ms(d.Ms))}"));
        if (speed is not null) facts.Add((L.T("Hastighet", "Speed"), L.T($"{Format.Mbps(speed.DownloadMbps)} ned / {Format.Mbps(speed.UploadMbps)} upp Mbit/s, ping {Format.Ms(speed.PingMs)}", $"{Format.Mbps(speed.DownloadMbps)} down / {Format.Mbps(speed.UploadMbps)} up Mbit/s, ping {Format.Ms(speed.PingMs)}")));
        facts.Add((L.T("Flaskhals", "Bottleneck"), bottleneck));

        var history = identity is null ? null : new HistoryEntry
        {
            When = DateTime.Now,
            NetworkKey = identity.Key,
            NetworkName = identity.Name,
            Quick = quick,
            DownMbps = speed?.DownloadMbps,
            UpMbps = speed?.UploadMbps,
            RouterMs = gw.Avg,
            InternetMs = inet.Avg,
            LossPercent = Math.Max(gw.LossPercent, inet.LossPercent),
            Rssi = wifi?.Rssi,
            Band = wifi?.Band,
            Isp = pub?.Isp,
        };

        return Finish(findings, segments, bottleneck, facts, history);
    }

    // ==================================================================== Analyser

    private static void AnalyzeWifi(WifiConnection w, IReadOnlyList<WifiNetwork> nets, List<Finding> f)
    {
        // Signal
        if (w.Rssi >= -55)
            f.Add(new(Severity.Good, "Wi-Fi", L.T($"Utmärkt signal ({w.Rssi} dBm)", $"Excellent signal ({w.Rssi} dBm)"), L.T("Signalen räcker för full hastighet.", "The signal is strong enough for full speed."), null));
        else if (w.Rssi >= -67)
            f.Add(new(Severity.Good, "Wi-Fi", L.T($"Bra signal ({w.Rssi} dBm)", $"Good signal ({w.Rssi} dBm)"), L.T("Signalen räcker för videosamtal och strömmad video.", "The signal is strong enough for video calls and video streaming."), null));
        else if (w.Rssi >= -75)
            f.Add(new(Severity.Warning, "Wi-Fi", L.T($"Svag signal ({w.Rssi} dBm)", $"Weak signal ({w.Rssi} dBm)"),
                L.T("Med svag signal sänker Wi-Fi hastigheten och fler paket måste skickas om.", "With a weak signal, Wi-Fi lowers the speed and more packets have to be sent again."),
                L.T("Flytta datorn eller routern närmare varandra, placera routern högt och fritt (inte i ett skåp) eller komplettera med mesh/accesspunkt.", "Move the computer and the router closer together, place the router high up and in the open (not in a cupboard) or add a mesh system/access point.")));
        else
            f.Add(new(Severity.Problem, "Wi-Fi", L.T($"Mycket svag signal ({w.Rssi} dBm)", $"Very weak signal ({w.Rssi} dBm)"),
                L.T("Anslutningen är på gränsen till att tappas. Hastigheten blir låg och ojämn.", "The connection is close to being lost. The speed will be low and uneven."),
                L.T("Använd kabel, en mesh-nod eller en accesspunkt närmare datorn.", "Use a cable, a mesh node or an access point closer to the computer.")));

        // Band
        var ownBands = nets.Where(n => n.Ssid == w.Ssid).GroupBy(n => n.Band).ToDictionary(g => g.Key, g => g.Max(n => n.Rssi));
        if (w.Band.StartsWith("2,4"))
        {
            var better = ownBands.Where(kv => !kv.Key.StartsWith("2,4") && kv.Value > -72).Select(kv => kv.Key).FirstOrDefault();
            if (better is not null)
                f.Add(new(Severity.Warning, "Wi-Fi", L.T("Ansluten på 2,4 GHz fast 5 GHz finns", "Connected on 2.4 GHz although 5 GHz is available"),
                    L.T($"Ditt nät sänder även på {Format.Band(better)} med bra signal ({ownBands[better]} dBm). 2,4 GHz är långsammare och mer störkänsligt.", $"Your network also broadcasts on {Format.Band(better)} with a good signal ({ownBands[better]} dBm). 2.4 GHz is slower and more sensitive to interference."),
                    L.T("Anslut till 5 GHz-nätet, eller ställ in \"Föredraget band: 5 GHz\" i nätverkskortets avancerade egenskaper i Enhetshanteraren.", "Connect to the 5 GHz network, or set \"Preferred Band: 5 GHz\" in the network adapter's advanced properties in Device Manager.")));
            else if (!ownBands.Keys.Any(k => !k.StartsWith("2,4")) && nets.Count > 0)
                f.Add(new(Severity.Info, "Wi-Fi", L.T("Routern sänder bara på 2,4 GHz", "The router only broadcasts on 2.4 GHz"),
                    L.T("Inget 5 GHz-nät med samma namn syns. 2,4 GHz når längre men är betydligt långsammare.", "No 5 GHz network with the same name is visible. 2.4 GHz reaches further but is considerably slower."),
                    L.T("En router med 5 GHz (Wi-Fi 5/6) ger ofta flera gånger högre hastighet nära routern.", "A router with 5 GHz (Wi-Fi 5/6) often gives several times higher speed near the router.")));
        }

        // Standard – är det routern eller datorn som begränsar?
        var ap = nets.FirstOrDefault(n => n.IsConnected);
        if (w.PhyGeneration is > 0 and < 6)
        {
            if (ap is not null && ap.Generation > w.PhyGeneration)
                f.Add(new(Severity.Warning, L.T("Dator", "Computer"), L.T($"Datorns Wi-Fi-kort begränsar ({w.PhyType})", $"The computer's Wi-Fi adapter is the limit ({w.PhyType})"),
                    L.T($"Routern klarar {ap.Standard}, men anslutningen använder bara {w.PhyType}. Det är datorns nätverkskort eller drivrutin som sätter gränsen.", $"The router supports {ap.Standard}, but the connection only uses {w.PhyType}. The computer's network adapter or driver sets the limit."),
                    L.T("Uppdatera Wi-Fi-drivrutinen från tillverkaren. Hjälper inte det ger ett nytt Wi-Fi 6-kort (eller USB-adapter) märkbart högre hastighet.", "Update the Wi-Fi driver from the manufacturer. If that does not help, a new Wi-Fi 6 card (or USB adapter) gives noticeably higher speed.")));
            else if (w.PhyGeneration < 5)
                f.Add(new(Severity.Warning, "Router", L.T($"Äldre Wi-Fi-standard ({w.PhyType})", $"Older Wi-Fi standard ({w.PhyType})"),
                    L.T("Wi-Fi 4 och äldre är betydligt långsammare och klarar många samtidiga enheter sämre.", "Wi-Fi 4 and older are considerably slower and handle many simultaneous devices less well."),
                    L.T("En router med Wi-Fi 5 eller Wi-Fi 6 ger högre hastighet och bättre räckvidd.", "A router with Wi-Fi 5 or Wi-Fi 6 gives higher speed and better range.")));
        }
        else if (w.PhyGeneration >= 6)
            f.Add(new(Severity.Good, "Wi-Fi", $"Modern standard ({w.PhyType})", L.T("Både router och dator använder en modern Wi-Fi-standard.", "Both the router and the computer use a modern Wi-Fi standard."), null));

        // Kanalbredd
        if (ap is not null && ap.Band == "5 GHz" && ap.WidthMHz <= 20)
            f.Add(new(Severity.Info, "Router", L.T("Smal kanalbredd på 5 GHz (20 MHz)", "Narrow channel width on 5 GHz (20 MHz)"),
                L.T("Routern använder bara 20 MHz kanalbredd på 5 GHz, vilket begränsar maxhastigheten.", "The router only uses 20 MHz channel width on 5 GHz, which limits the maximum speed."),
                L.T("Ställ in 80 MHz kanalbredd för 5 GHz i routern (om grannarna inte är för många).", "Set 80 MHz channel width for 5 GHz in the router (unless you have too many neighbors).")));

        // Kanalträngsel
        if (nets.Count > 0 && w.Channel > 0)
        {
            int width = ap?.WidthMHz ?? 20;
            var adv = ChannelAnalyzer.Analyze(nets, w.Band, w.Ssid, w.Channel, width);
            if (adv is not null)
            {
                if (w.Band.StartsWith("2,4") && w.Channel is not (1 or 6 or 11) && adv.CurrentNeighbours > 0)
                    f.Add(new(Severity.Warning, "Router", L.T($"Kanal {w.Channel} överlappar grannarna", $"Channel {w.Channel} overlaps the neighbors"),
                        L.T("På 2,4 GHz är bara kanal 1, 6 och 11 helt fria från varandra. Mellankanaler stör flera grannkanaler samtidigt.", "On 2.4 GHz, only channels 1, 6 and 11 are completely separate from each other. The channels in between interfere with several neighboring channels at once."),
                        L.T($"Byt till kanal {adv.BestLabel} i routerns inställningar.", $"Change to channel {adv.BestLabel} in the router's settings.")));
                else if (adv.CurrentLoad >= 40 && adv.BestLoad + 15 < adv.CurrentLoad && adv.BestChannel != w.Channel)
                    f.Add(new(Severity.Warning, "Router", L.T($"Trång kanal ({adv.CurrentNeighbours} grannar på kanal {w.Channel})", $"Crowded channel ({adv.CurrentNeighbours} neighbors on channel {w.Channel})"),
                        L.T($"Kanalen delas med {adv.CurrentNeighbours} andra nät som hörs tydligt. Alla som sänder på samma kanal turas om, vilket sänker hastigheten.", $"The channel is shared with {adv.CurrentNeighbours} other networks that are clearly heard. Everyone on the same channel takes turns, which lowers the speed."),
                        L.T($"Byt till kanal {adv.BestLabel}{(adv.BestIsDfs ? " (DFS-kanal – kan ge korta avbrott om radar upptäcks)" : "")}.", $"Change to channel {adv.BestLabel}{(adv.BestIsDfs ? " (DFS channel – may cause short interruptions if radar is detected)" : "")}.")));
                else
                    f.Add(new(Severity.Good, "Wi-Fi", L.T($"Kanal {w.Channel}: {ChannelAnalyzer.LoadText(adv.CurrentLoad).ToLowerInvariant()}", $"Channel {w.Channel}: {ChannelAnalyzer.LoadText(adv.CurrentLoad).ToLowerInvariant()}"),
                        adv.CurrentNeighbours == 0 ? L.T("Inga andra nät stör kanalen.", "No other networks interfere with the channel.") : L.T($"{adv.CurrentNeighbours} andra nät hörs på kanalen, men inte så mycket att ett byte lönar sig.", $"{adv.CurrentNeighbours} other networks are heard on the channel, but not enough to make a change worthwhile."), null));
            }
        }

        // Åtkomstpunktens egen belastning
        if (ap?.ChannelUtilization is int util && util >= 60)
            f.Add(new(Severity.Warning, "Router", L.T($"Kanalen är upptagen {util} % av tiden", $"The channel is busy {util} % of the time"),
                L.T($"Routern rapporterar att radiokanalen är upptagen {util} % av tiden{(ap.Stations is int st ? $" med {st} anslutna enheter" : "")}.", $"The router reports that the radio channel is busy {util} % of the time{(ap.Stations is int count ? $" with {count} connected devices" : "")}."),
                L.T("Byt kanal, flytta enheter till 5/6 GHz eller koppla in stillastående enheter (TV, dator) med kabel.", "Change channel, move devices to 5/6 GHz or connect stationary devices (TV, computer) by cable.")));

        // Säkerhet
        var auth = w.Auth;
        if (WlanService.IsOpen(auth))
            f.Add(new(Severity.Problem, L.T("Säkerhet", "Security"), L.T("Nätet är okrypterat", "The network is unencrypted"),
                L.T("Trafik som inte redan är krypterad kan läsas av andra i närheten. Webbsidor med https (hänglåset) är fortfarande skyddade.", "Traffic that is not already encrypted can be read by others nearby. Websites with https (the padlock) are still protected."),
                L.T("Är det ditt eget nät: slå på WPA2- eller WPA3-kryptering med ett starkt lösenord i routern. På främmande nät: undvik känsliga inloggningar, eller använd mobilens surfzon eller ett VPN.", "If it is your own network: turn on WPA2 or WPA3 encryption with a strong password in the router. On other people's networks: avoid sensitive sign-ins, or use your phone's hotspot or a VPN.")));
        else if (auth.StartsWith("WEP") || w.Cipher == "WEP")
            f.Add(new(Severity.Problem, L.T("Säkerhet", "Security"), L.T("WEP-kryptering", "WEP encryption"),
                L.T("WEP kan knäckas på några minuter och ska inte användas.", "WEP can be cracked in a few minutes and should not be used."),
                L.T("Byt till WPA2-AES eller WPA3 i routern.", "Change to WPA2-AES or WPA3 in the router.")));
        else if (auth.StartsWith("WPA-") || w.Cipher == "TKIP")
            f.Add(new(Severity.Warning, L.T("Säkerhet", "Security"), L.T("Föråldrad kryptering (WPA/TKIP)", "Outdated encryption (WPA/TKIP)"),
                L.T("WPA/TKIP är föråldrat, osäkrare och begränsar dessutom hastigheten till 54 Mbit/s.", "WPA/TKIP is outdated, less secure and also limits the speed to 54 Mbit/s."),
                L.T("Ställ in WPA2-AES (eller WPA2/WPA3) i routern.", "Set WPA2-AES (or WPA2/WPA3) in the router.")));
        else if (auth.StartsWith("WPA2"))
            f.Add(new(Severity.Good, L.T("Säkerhet", "Security"), L.T($"{auth} med {w.Cipher}", $"{auth} with {w.Cipher}"),
                L.T("Säker kryptering.", "Secure encryption."), ap?.Security.Contains("WPA3") == true ? null : L.T("Har routern stöd för WPA3 är det ännu säkrare (WPA2/WPA3 blandat läge).", "If the router supports WPA3, that is even more secure (WPA2/WPA3 mixed mode).")));
        else if (auth.StartsWith("WPA3"))
            f.Add(new(Severity.Good, L.T("Säkerhet", "Security"), $"{auth}", L.T("Den modernaste krypteringen används.", "The most modern encryption is used."), null));
    }

    /// <summary>
    /// Dubbel NAT och CGNAT. Säkrast via routerns egen WAN-adress (UPnP); annars en försiktig gissning
    /// utifrån vägen ut – privata 10.x-adresser hos operatören räknas inte som en andra router hemma.
    /// </summary>
    private static void AnalyzeNat(PingStats gw, List<(string? Address, double? Ms)> hops, UpnpDevice? igd, string? wanIp,
        PublicInfo? pub, bool cgnatHop, List<Finding> f)
    {
        var doubleNatAdvice = L.T("Sätt operatörens box i bryggläge (bridge), eller använd bara en av routrarna som router och den andra som accesspunkt.", "Set your provider's box to bridge mode, or use only one of the routers as a router and the other as an access point.");
        string routerName = igd?.Model is { } m ? L.T($"Routern ({m})", $"The router ({m})") : L.T("Routern", "The router");

        if (wanIp is not null)
        {
            if (IsPrivate(wanIp))
                f.Add(new(Severity.Warning, "Router", L.T("Dubbel NAT", "Double NAT"),
                    L.T($"{routerName} har den privata adressen {wanIp} mot internet, alltså sitter den bakom ännu en router (ofta operatörens box). Det ger extra fördröjning och kan störa spel, videosamtal och portvidarebefordran.", $"{routerName} has the private address {wanIp} towards the internet, so it is behind yet another router (often your provider's box). This adds delay and can interfere with games, video calls and port forwarding."),
                    doubleNatAdvice));
            else if (IsCgnat(wanIp))
                f.Add(new(Severity.Info, L.T("Operatör", "Provider"), L.T("Operatören använder CGNAT", "Your provider uses CGNAT"),
                    L.T($"{routerName} har adressen {wanIp} (100.64.0.0/10), som delas med andra kunder. Vanlig surf fungerar, men portvidarebefordran och egna servrar fungerar inte.", $"{routerName} has the address {wanIp} (100.64.0.0/10), which is shared with other customers. Normal browsing works, but port forwarding and your own servers do not."),
                    L.T("Fråga operatören om en publik IPv4-adress om du behöver nå något hemma utifrån.", "Ask your provider for a public IPv4 address if you need to reach something at home from outside.")));
            else if (pub?.Ip is { } p && p == wanIp)
                f.Add(new(Severity.Good, "Router", L.T("Ingen dubbel NAT", "No double NAT"),
                    L.T($"{routerName} har den offentliga adressen {wanIp} direkt mot internet.", $"{routerName} has the public address {wanIp} directly towards the internet."), null));
            return;
        }

        if (cgnatHop)
        {
            f.Add(new(Severity.Info, L.T("Operatör", "Provider"), L.T("Operatören använder troligen CGNAT", "Your provider probably uses CGNAT"),
                L.T("På vägen ut finns en adress i 100.64.0.0/10, som operatörer använder när kunder delar offentlig IPv4-adress.", "On the way out there is an address in 100.64.0.0/10, which providers use when customers share a public IPv4 address."),
                L.T("Fråga operatören om en publik IPv4-adress om du behöver nå något hemma utifrån.", "Ask your provider for a public IPv4 address if you need to reach something at home from outside.")));
            return;
        }

        // Utan UPnP: hopp 2 med en typisk hemrouteradress (192.168.x eller 172.16–31.x) som svarar nästan lika snabbt
        // som den egna routern tyder på en andra router i hemmet.
        if (hops.Count >= 2 && hops[1].Address is { } h2 && IsPrivate(h2) && !h2.StartsWith("10.")
            && hops[1].Ms is double ms2 && gw.Avg is double ga && ms2 - ga < 3)
            f.Add(new(Severity.Warning, "Router", L.T("Troligen dubbel NAT", "Probably double NAT"),
                L.T($"Efter routern kommer ännu en router med hemnätsadress ({h2}) innan trafiken når operatören. Det kunde inte bekräftas eftersom routern inte svarar på UPnP.", $"After the router there is another router with a home network address ({h2}) before the traffic reaches your provider. This could not be confirmed because the router does not respond to UPnP."),
                doubleNatAdvice));
    }

    private static void AnalyzeEthernet(AdapterInfo a, List<Finding> f)
    {
        if (a.SpeedBps is > 0 and <= 100_000_000)
            f.Add(new(Severity.Warning, L.T("Kabel", "Cable"), L.T($"Kabeln är ansluten i bara {Format.LinkSpeed(a.SpeedBps)}", $"The cable is connected at only {Format.LinkSpeed(a.SpeedBps)}"),
                L.T("Nätverkskortet förhandlade fram 100 Mbit/s. Det begränsar hastigheten om ditt abonnemang är snabbare. Vanligaste orsaken är en gammal eller skadad kabel (bara 4 av 8 ledare kopplade) eller en 100 Mbit-port.", "The network adapter negotiated 100 Mbit/s. This limits the speed if your internet plan is faster. The most common cause is an old or damaged cable (only 4 of 8 wires connected) or a 100 Mbit port."),
                L.T("Byt till en Cat 5e/Cat 6-kabel och kontrollera att routern/switchen har gigabitportar.", "Change to a Cat 5e/Cat 6 cable and check that the router/switch has gigabit ports.")));
        else if (a.SpeedBps >= 1_000_000_000)
            f.Add(new(Severity.Good, L.T("Kabel", "Cable"), L.T($"Kabelanslutning {Format.LinkSpeed(a.SpeedBps)}", $"Cable connection {Format.LinkSpeed(a.SpeedBps)}"), L.T("Kabeln ger full fart och stabil förbindelse.", "The cable gives full speed and a stable connection."), null));
    }

    private static void AnalyzeLatency(PingStats gw, PingStats inet, bool wifi, (string? Address, double? Ms)? ispHop, List<Finding> f)
    {
        if (gw.Received == 0)
            f.Add(new(Severity.Info, "Router", L.T("Routern svarar inte på ping", "The router does not respond to ping"),
                L.T("Vissa routrar blockerar ping. Det är inget fel i sig, men svarstiden i det lokala nätet kan då inte mätas.", "Some routers block ping. This is not a problem in itself, but the response time in the local network cannot be measured."), null));
        else
        {
            double warnAvg = wifi ? 15 : 3, badAvg = wifi ? 40 : 10;
            if (gw.LossPercent >= 4)
                f.Add(new(Severity.Problem, "Router", L.T($"Paketförlust till routern ({Format.Percent(gw.LossPercent)})", $"Packet loss to the router ({Format.Percent(gw.LossPercent)})"),
                    L.T("Paket försvinner redan i det lokala nätet. Det ger hack i samtal, spel och strömning.", "Packets are lost already in the local network. This causes stuttering in calls, games and streaming."),
                    wifi ? L.T("Förbättra Wi-Fi-signalen eller byt kanal. Prova kabel för att se om felet försvinner.", "Improve the Wi-Fi signal or change channel. Try a cable to see whether the problem disappears.") : L.T("Byt nätverkskabel och prova en annan port på routern.", "Change the network cable and try another port on the router.")));
            else if (gw.LossPercent > 0)
                f.Add(new(Severity.Warning, "Router", L.T($"Enstaka paketförlust till routern ({Format.Percent(gw.LossPercent)})", $"Occasional packet loss to the router ({Format.Percent(gw.LossPercent)})"),
                    L.T("Något enstaka paket tappades i det lokala nätet.", "A few packets were lost in the local network."), wifi ? L.T("Vanligt på Wi-Fi med störningar; följ råden om signal och kanal.", "Common on Wi-Fi with interference; follow the advice on signal and channel.") : null));

            if (gw.Avg > badAvg || gw.Jitter > (wifi ? 25 : 8))
                f.Add(new(Severity.Problem, "Router", L.T($"Hög och ojämn svarstid till routern ({Format.Ms(gw.Avg)}, jitter {Format.Ms(gw.Jitter)})", $"High and uneven response time to the router ({Format.Ms(gw.Avg)}, jitter {Format.Ms(gw.Jitter)})"),
                    L.T("Svarstiden inom hemmet borde vara under ", "The response time within the home should be below ") + (wifi ? L.T("5–10 ms på Wi-Fi.", "5–10 ms on Wi-Fi.") : L.T("1–2 ms med kabel.", "1–2 ms by cable.")),
                    wifi ? L.T("Orsaken är oftast störningar, svag signal eller att många enheter delar kanalen.", "The cause is usually interference, a weak signal or many devices sharing the channel.") : L.T("Kontrollera kabel och switchar mellan datorn och routern.", "Check cables and switches between the computer and the router.")));
            else if (gw.Avg > warnAvg || gw.Jitter > (wifi ? 10 : 3))
                f.Add(new(Severity.Warning, "Router", L.T($"Något förhöjd svarstid till routern ({Format.Ms(gw.Avg)}, jitter {Format.Ms(gw.Jitter)})", $"Slightly high response time to the router ({Format.Ms(gw.Avg)}, jitter {Format.Ms(gw.Jitter)})"),
                    L.T("Det lokala nätet ger lite extra fördröjning.", "The local network adds a little extra delay."), wifi ? L.T("Bättre signal eller ledigare kanal brukar hjälpa.", "A better signal or a less crowded channel usually helps.") : null));
            else
                f.Add(new(Severity.Good, "Router", L.T($"Snabb svarstid till routern ({Format.Ms(gw.Avg)})", $"Fast response time to the router ({Format.Ms(gw.Avg)})"), L.T("Det lokala nätet ger ingen märkbar fördröjning.", "The local network adds no noticeable delay."), null));
        }

        if (inet.Received == 0)
        {
            f.Add(new(Severity.Problem, "Internet", L.T("Internet svarar inte", "The internet is not responding"),
                L.T("Ingen kontakt med 1.1.1.1. Antingen saknas internet eller så blockeras ping.", "No contact with 1.1.1.1. Either there is no internet connection or ping is blocked."),
                L.T("Starta om routern/operatörsboxen. Kvarstår felet, kontakta operatören.", "Restart the router/your provider's box. If the problem remains, contact your provider.")));
            return;
        }

        double extra = (inet.Avg ?? 0) - (gw.Avg ?? 0);
        if (inet.LossPercent >= 4 && gw.LossPercent < 2)
            f.Add(new(Severity.Problem, L.T("Operatör", "Provider"), L.T($"Paketförlust efter routern ({Format.Percent(inet.LossPercent)})", $"Packet loss after the router ({Format.Percent(inet.LossPercent)})"),
                L.T("Det lokala nätet är stabilt men paket försvinner på vägen ut. Felet ligger troligen hos operatören eller i fiber-/bredbandsboxen.", "The local network is stable but packets are lost on the way out. The fault is probably at your provider or in the fiber/broadband box."),
                L.T("Starta om operatörsboxen, kontrollera kablar till uttaget och kontakta operatören om felet kvarstår.", "Restart your provider's box, check the cables to the wall socket and contact your provider if the problem remains.")));
        if (extra > 60)
            f.Add(new(Severity.Warning, L.T("Operatör", "Provider"), L.T($"Hög svarstid till internet ({Format.Ms(inet.Avg)})", $"High response time to the internet ({Format.Ms(inet.Avg)})"),
                L.T($"Ungefär {Format.Ms(extra)} av fördröjningen uppstår efter routern. Det märks i spel och videosamtal.", $"About {Format.Ms(extra)} of the delay occurs after the router. It is noticeable in games and video calls."),
                L.T("Vanligt på mobilt bredband/4G och satellit. På fiber eller kabel-tv kan operatören felsöka linjen.", "Common on mobile broadband/4G and satellite. On fiber or cable, your provider can troubleshoot the line.")));
        else if (inet.Avg <= 25 && inet.LossPercent < 1)
            f.Add(new(Severity.Good, "Internet", L.T($"Snabb svarstid till internet ({Format.Ms(inet.Avg)})", $"Fast response time to the internet ({Format.Ms(inet.Avg)})"), L.T("Bra för spel och videosamtal.", "Good for games and video calls."), null));

        if (ispHop is { Ms: double ih } && gw.Avg is double ga && ih - ga > 30)
            f.Add(new(Severity.Info, L.T("Operatör", "Provider"), L.T($"Långsamt första hopp hos operatören (+{Format.Ms(ih - ga)})", $"Slow first hop at your provider (+{Format.Ms(ih - ga)})"),
                L.T("Redan första routern hos operatören tar lång tid att nå. Typiskt för DSL, 4G/5G-routrar och satellit.", "Even your provider's first router takes a long time to reach. Typical for DSL, 4G/5G routers and satellite."), null));
    }

    private sealed record DnsTiming(string Name, string Server, double? Ms, bool IsSystem);

    private static async Task<List<DnsTiming>> CompareDnsAsync(CancellationToken ct)
    {
        var servers = NetworkInfoService.GetDnsServers()
            .Where(s => IPAddress.TryParse(s, out var ip) && ip.AddressFamily == AddressFamily.InterNetwork)
            .Take(2)
            .Select(s => (Name: "din", Server: s, IsSystem: true))
            .ToList();
        var known = new[] { ("Cloudflare", "1.1.1.1"), ("Google", "8.8.8.8"), ("Quad9", "9.9.9.9") };
        foreach (var (name, ip) in known)
            if (!servers.Any(s => s.Server == ip)) servers.Add((name, ip, false));

        var results = await Task.WhenAll(servers.Select(async s =>
        {
            var ip = IPAddress.Parse(s.Server);
            double? best = null;
            for (int i = 0; i < 3; i++)
            {
                // Unikt namn första gången (ej cachat), sedan samma (cachat) – vi tar bästa värdet.
                var ms = await DnsService.QueryServerAsync(ip, i == 0 ? $"netinfo-{Random.Shared.Next(100000)}.example.com" : "www.google.com", 1500, ct);
                if (ms is double v) best = best is null ? v : Math.Min(best.Value, v);
            }
            return new DnsTiming(s.IsSystem ? L.T("Nuvarande", "Current") : s.Name, s.Server, best, s.IsSystem);
        }));
        return results.ToList();
    }

    private static void AnalyzeDns(List<DnsTiming> dns, List<Finding> f)
    {
        var system = dns.Where(d => d.IsSystem).ToList();
        var pub = dns.Where(d => !d.IsSystem && d.Ms is not null).OrderBy(d => d.Ms).FirstOrDefault();
        if (system.Count == 0) return;

        var sysBest = system.Where(d => d.Ms is not null).OrderBy(d => d.Ms).FirstOrDefault();
        if (sysBest is null)
        {
            f.Add(new(Severity.Warning, "DNS", L.T("DNS-servern svarar inte på direkta frågor", "The DNS server does not respond to direct queries"),
                L.T($"Den inställda DNS-servern ({system[0].Server}) svarade inte. Namnuppslag kan gå via en annan väg, men det kan också betyda att sidor laddar långsamt.", $"The configured DNS server ({system[0].Server}) did not respond. Name lookups may take another route, but it can also mean that pages load slowly."),
                pub is null ? null : L.T($"Prova att ställa in {pub.Name} ({pub.Server}) som DNS i routern eller i Windows.", $"Try setting {pub.Name} ({pub.Server}) as DNS in the router or in Windows.")));
            return;
        }
        if (pub is not null && sysBest.Ms - pub.Ms > 25)
            f.Add(new(Severity.Info, "DNS", L.T($"Snabbare DNS finns ({pub.Name} {Format.Ms(pub.Ms)} mot {Format.Ms(sysBest.Ms)})", $"A faster DNS is available ({pub.Name} {Format.Ms(pub.Ms)} vs. {Format.Ms(sysBest.Ms)})"),
                L.T("Varje ny webbadress kräver ett DNS-uppslag. En snabbare DNS-server gör att sidor börjar laddas lite tidigare.", "Every new web address requires a DNS lookup. A faster DNS server makes pages start loading slightly sooner."),
                L.T($"Ställ in {pub.Name} ({pub.Server}) som DNS-server i routern eller i nätverkskortets inställningar.", $"Set {pub.Name} ({pub.Server}) as the DNS server in the router or in the network adapter's settings.")));
        else
            f.Add(new(Severity.Good, "DNS", L.T($"DNS svarar snabbt ({Format.Ms(sysBest.Ms)})", $"DNS responds quickly ({Format.Ms(sysBest.Ms)})"), L.T($"Den inställda DNS-servern ({sysBest.Server}) är snabb.", $"The configured DNS server ({sysBest.Server}) is fast."), null));
    }

    // ==================================================================== Mätverktyg

    public static async Task<PingStats> PingSeriesAsync(string host, int count, int intervalMs, CancellationToken ct)
    {
        var times = new List<double>();
        for (int i = 0; i < count; i++)
        {
            var r = await PingService.PingAsync(host, 1000, ct: ct);
            if (r.Success && r.RoundtripMs is double ms) times.Add(ms);
            await Task.Delay(intervalMs, ct);
        }
        if (times.Count == 0) return new PingStats(count, 0, null, null, null, null);
        double jitter = times.Count < 2 ? 0 : times.Zip(times.Skip(1), (a, b) => Math.Abs(a - b)).Average();
        return new PingStats(count, times.Count, times.Average(), times.Min(), times.Max(), jitter);
    }

    private static async Task<List<(string? Address, double? Ms)>> FirstHopsAsync(int max, CancellationToken ct)
    {
        var hops = new List<(string?, double?)>();
        for (int ttl = 1; ttl <= max; ttl++)
        {
            string? addr = null;
            double? best = null;
            for (int probe = 0; probe < 2; probe++)
            {
                var r = await PingService.PingAsync("1.1.1.1", 1500, ttl, ct);
                if (r.Address is not null && r.Status is IPStatus.Success or IPStatus.TtlExpired or IPStatus.TimeExceeded)
                {
                    addr ??= r.Address.ToString();
                    if (r.RoundtripMs is double ms) best = best is null ? ms : Math.Min(best.Value, ms);
                }
            }
            hops.Add((addr, best));
            if (addr == "1.1.1.1") break;
        }
        return hops;
    }

    // ==================================================================== Hjälpare

    private static DiagnosisResult Finish(List<Finding> findings, List<Segment> segments, string bottleneck,
        List<(string Label, string Value)> facts, HistoryEntry? history)
    {
        int score = 100;
        foreach (var f in findings)
            score -= f.Severity switch { Severity.Problem => 22, Severity.Warning => 8, _ => 0 };
        score = Math.Clamp(score, 0, 100);
        string verdict = score switch
        {
            >= 90 => L.T("Mycket bra", "Very good"),
            >= 75 => L.T("Bra", "Good"),
            >= 55 => L.T("Godkänt – förbättringar möjliga", "Acceptable – can be improved"),
            >= 35 => L.T("Bristfälligt", "Poor"),
            _ => L.T("Dåligt", "Bad"),
        };

        var ordered = findings
            .OrderByDescending(f => f.Severity == Severity.Good ? -1 : (int)f.Severity)
            .ToList();

        var sb = new StringBuilder();
        sb.AppendLine(L.T($"{AppInfo.Name} {AppInfo.DisplayVersion} – nätverksdiagnos {DateTime.Now.ToString("yyyy-MM-dd HH:mm", Culture)}", $"{AppInfo.Name} {AppInfo.DisplayVersion} – network diagnosis {DateTime.Now.ToString("yyyy-MM-dd HH:mm", Culture)}"));
        sb.AppendLine(new string('=', 64));
        sb.AppendLine(L.T($"Betyg: {score}/100 – {verdict}", $"Score: {score}/100 – {verdict}"));
        sb.AppendLine();
        int w = facts.Count == 0 ? 0 : Math.Min(30, facts.Max(f => f.Label.Length) + 2);
        foreach (var (label, value) in facts) sb.AppendLine((label + ":").PadRight(w) + value);
        sb.AppendLine();
        sb.AppendLine(L.T("Fynd och förslag", "Findings and suggestions"));
        sb.AppendLine(new string('-', 64));
        foreach (var f in ordered)
        {
            string tag = f.Severity switch { Severity.Problem => "[PROBLEM]", Severity.Warning => L.T("[VARNING]", "[WARNING]"), Severity.Info => "[INFO]   ", _ => "[OK]     " };
            sb.AppendLine($"{tag} {f.Area}: {f.Title}");
            sb.AppendLine($"          {f.Detail}");
            if (f.Advice is not null) sb.AppendLine($"          → {f.Advice}");
        }
        sb.AppendLine();
        sb.AppendLine(AppInfo.RepoUrl);

        if (history is not null) history = history with { Score = score };
        return new DiagnosisResult(DateTime.Now, score, verdict, bottleneck, segments, ordered, facts, sb.ToString(), history);
    }

    private static Severity Rate(PingStats s, double warnAvg, double badAvg)
    {
        if (s.Received == 0 || s.LossPercent >= 4 || s.Avg > badAvg) return Severity.Problem;
        if (s.LossPercent > 0 || s.Avg > warnAvg) return Severity.Warning;
        return Severity.Good;
    }

    private static Severity Worst(Severity a, Severity b) => (Severity)Math.Max((int)a, (int)b);

    private static string Cap(string s) => s.Length == 0 ? s : char.ToUpper(s[0], Culture) + s[1..];

    private static string Short(string s) => s.Length > 44 ? s[..42] + "…" : s;

    public static bool IsPrivate(string ip)
    {
        if (!IPAddress.TryParse(ip, out var a) || a.AddressFamily != AddressFamily.InterNetwork) return false;
        var b = a.GetAddressBytes();
        return b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254);
    }

    private static bool IsCgnat(string ip)
    {
        if (!IPAddress.TryParse(ip, out var a) || a.AddressFamily != AddressFamily.InterNetwork) return false;
        var b = a.GetAddressBytes();
        return b[0] == 100 && b[1] is >= 64 and <= 127;
    }

    private static bool IsGlobalV6(IPAddress ip) =>
        ip.AddressFamily == AddressFamily.InterNetworkV6 && !ip.IsIPv6LinkLocal && !ip.IsIPv6SiteLocal
        && !ip.IsIPv6UniqueLocal && !ip.Equals(IPAddress.IPv6Loopback) && !ip.IsIPv6Teredo;
}
