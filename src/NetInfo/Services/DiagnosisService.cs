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
    private static readonly CultureInfo Sv = CultureInfo.GetCultureInfo("sv-SE");

    /// <param name="speedTest">Med hastighetstest (cirka 15 sekunder extra).</param>
    /// <param name="quick">Snabbkoll: färre pingar och inget hastighetstest.</param>
    public static async Task<DiagnosisResult> RunAsync(bool speedTest, bool quick, IProgress<(string Step, double Fraction)> progress, CancellationToken ct)
    {
        var findings = new List<Finding>();
        var facts = new List<(string Label, string Value)>();
        if (quick) speedTest = false;
        int pingCount = quick ? 12 : 25;

        // ---------------------------------------------------------------- 1. Anslutning
        progress.Report(("Läser nätverkskort…", 0.02));
        var adapters = NetworkInfoService.GetAdapters();
        var primary = adapters.FirstOrDefault(a => a.IsPrimary);
        string? gateway = NetworkInfoService.GetDefaultGateway();

        if (primary is null || gateway is null)
        {
            findings.Add(new(Severity.Problem, "Anslutning", "Ingen nätverksanslutning",
                "Datorn har inget aktivt nätverkskort med en router (standard-gateway).",
                "Kontrollera att Wi-Fi är påslaget eller att nätverkskabeln sitter i, och starta om routern."));
            return Finish(findings, [], "Ingen anslutning", facts, null);
        }

        bool isWifi = primary.Type == "Wi-Fi";
        var ipv4 = primary.IPv4.FirstOrDefault()?.Split('/')[0];
        if (ipv4 is not null && ipv4.StartsWith("169.254."))
            findings.Add(new(Severity.Problem, "Anslutning", "Ingen IP-adress från routern",
                "Datorn har en automatisk 169.254-adress, vilket betyder att routerns DHCP inte svarade.",
                "Starta om routern och datorns nätverkskort. Kontrollera att DHCP är påslaget i routern."));

        if (adapters.Any(a => a.Type == "PPP" || a.Description.Contains("VPN", StringComparison.OrdinalIgnoreCase)
                               || a.Description.Contains("WireGuard", StringComparison.OrdinalIgnoreCase)
                               || a.Description.Contains("TAP-", StringComparison.OrdinalIgnoreCase)))
            findings.Add(new(Severity.Info, "Anslutning", "VPN är aktivt",
                "Trafiken kan gå via en VPN-tunnel, vilket påverkar svarstid och hastighet i mätningen.", null));

        // ---------------------------------------------------------------- 2. Wi-Fi
        WifiConnection? wifi = null;
        IReadOnlyList<WifiNetwork> networks = [];
        if (isWifi)
        {
            progress.Report(("Läser Wi-Fi och skannar närliggande nät…", 0.06));
            var reading = await Task.Run(WlanService.ReadCurrentConnection, ct);
            wifi = reading.Connection;
            var scan = await WlanService.ScanAsync(ct);
            networks = scan.Networks;
            if (reading.AccessDenied || scan.AccessDenied)
            {
                findings.Add(new(Severity.Info, "Wi-Fi", "Wi-Fi-uppgifterna är blockerade av Windows",
                    "Windows kräver att platstjänster är på för att program ska få se signal, kanal och andra Wi-Fi-nät. Wi-Fi- och kanalanalysen hoppades över. NetInfo använder inte din position.",
                    "Slå på Inställningar → Sekretess och säkerhet → Plats, inklusive \"Låt skrivbordsappar komma åt din plats\"."));
            }
            if (wifi is not null) AnalyzeWifi(wifi, networks, findings);
        }
        else if (primary.Type.StartsWith("Ethernet"))
        {
            AnalyzeEthernet(primary, findings);
        }

        // ---------------------------------------------------------------- 3. Router
        progress.Report(("Mäter svarstid till routern…", 0.2));
        var identityTask = Task.Run(NetworkIdentity.Current, ct);
        var gw = await PingSeriesAsync(gateway, pingCount, 80, ct);

        // ---------------------------------------------------------------- 4. Internet
        progress.Report(("Mäter svarstid till internet…", 0.32));
        var inet = await PingSeriesAsync("1.1.1.1", pingCount, 80, ct);

        // ---------------------------------------------------------------- 5. Vägen ut (dubbel NAT, operatör)
        progress.Report(("Följer vägen ut till operatören…", 0.44));
        var hopsTask = FirstHopsAsync(6, ct);
        var upnpTask = UpnpService.FindGatewayAsync(gateway, ct);
        var hops = await hopsTask;
        (string? Address, double? Ms)? ispHop = null;
        foreach (var h in hops)
            if (h.Address is not null && !IsPrivate(h.Address) && !IsCgnat(h.Address)) { ispHop = h; break; }
        bool cgnatHop = hops.Any(h => h.Address is not null && IsCgnat(h.Address));

        // Routerns egen adress mot internet (UPnP) avgör säkert om det finns dubbel NAT.
        progress.Report(("Frågar routern om dess adress mot internet…", 0.48));
        var igd = await upnpTask;
        string? wanIp = igd is null ? null : await UpnpService.GetExternalIpAsync(igd, ct);

        // Säkerhet: inloggningssida, Privat/Offentligt
        var identity = await identityTask;
        bool known = identity is not null && (AppSettings.Current.KnownNetworks.Contains(identity.Key) || HistoryStore.ForNetwork(identity.Key).Count > 0);
        var (safety, portal, category) = await NetworkSafetyService.AnalyzeAsync(wifi, known, ct);
        findings.AddRange(safety);
        if (portal == PortalState.LoginPage) speedTest = false;

        // ---------------------------------------------------------------- 6. DNS
        progress.Report(("Jämför DNS-servrar…", 0.52));
        var dns = await CompareDnsAsync(ct);

        // ---------------------------------------------------------------- 7. IPv6 + publik info
        progress.Report(("Kontrollerar IPv6 och operatör…", 0.58));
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
                    SpeedPhase.Download => $"Mäter nedladdning… {Format.Mbps(p.Mbps)} Mbit/s",
                    SpeedPhase.Upload => $"Mäter uppladdning… {Format.Mbps(p.Mbps)} Mbit/s",
                    _ => "Förbereder hastighetstest…",
                };
                progress.Report((label, f));
            });
            try { speed = await svc.RunAsync(sp, ct); }
            catch (OperationCanceledException) { throw; }
            catch
            {
                findings.Add(new(Severity.Warning, "Hastighet", "Hastighetstestet kunde inte genomföras",
                    "Mätservern svarade inte. Det kan bero på brandvägg, proxy eller tillfälligt avbrott.", null));
            }
        }

        progress.Report(("Sammanställer…", 0.99));

        // ================================================================ Bedömning
        AnalyzeLatency(gw, inet, isWifi, ispHop, findings);

        AnalyzeNat(gw, hops, igd, wanIp, pub, cgnatHop, findings);

        AnalyzeDns(dns, findings);

        if (!hasGlobalV6)
            findings.Add(new(Severity.Info, "Operatör", "IPv6 används inte",
                "Anslutningen har ingen publik IPv6-adress. Det påverkar sällan något i dag, men IPv6 kan ge något kortare vägar till vissa tjänster.",
                "Kontrollera om routern har IPv6 avslaget, eller fråga operatören om stöd."));
        else if (!v6Works)
            findings.Add(new(Severity.Warning, "Operatör", "IPv6 är trasigt",
                "Datorn har en IPv6-adress men når inte internet via IPv6. Program kan då vänta några sekunder innan de faller tillbaka på IPv4.",
                "Starta om routern; hjälper det inte kan IPv6 stängas av i routern tills operatören har rättat felet."));
        else
            findings.Add(new(Severity.Good, "Operatör", "IPv6 fungerar", "Anslutningen har fungerande IPv6.", null));

        // ---------------------------------------------------------------- Länkkapacitet & flaskhals
        double? linkMbps = null;   // vad den lokala länken realistiskt orkar
        string linkName = isWifi ? "Wi-Fi-länken" : "nätverkskabeln/porten";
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
            bottleneck = "Routern svarar inte på ping – kan inte avgöra flaskhalsen. Vissa routrar blockerar ping.";
        }
        else if (localTrouble)
        {
            bottleneckKey = isWifi ? "link" : "router";
            bottleneck = isWifi
                ? "Wi-Fi-förbindelsen mellan datorn och routern är instabil (fördröjning/paketförlust). Det är den svagaste länken."
                : "Det lokala nätet mellan datorn och routern ger fördröjning eller paketförlust.";
        }
        else if (ispTrouble)
        {
            bottleneckKey = "isp";
            bottleneck = "Det lokala nätet ser bra ut – problemen uppstår efter routern, hos operatören eller på vägen ut.";
        }
        else if (speed is not null && linkMbps is double lm && speed.DownloadMbps >= lm * 0.8)
        {
            bottleneckKey = "link";
            bottleneck = $"{Cap(linkName)} begränsar: den klarar ungefär {Format.Mbps(lm)} Mbit/s och du fick {Format.Mbps(speed.DownloadMbps)} Mbit/s. Internetabonnemanget räcker troligen till mer.";
            findings.Add(new(Severity.Warning, isWifi ? "Wi-Fi" : "Kabel", $"{Cap(linkName)} är flaskhalsen",
                bottleneck,
                isWifi
                    ? "Gå närmare routern, byt till 5 GHz, använd mesh/accesspunkt eller koppla in datorn med kabel."
                    : "Använd Cat 5e/6-kabel och en gigabitport på routern/switchen."));
        }
        else if (speed is not null)
        {
            bottleneckKey = "internet";
            bottleneck = $"Internetabonnemanget sätter gränsen ({Format.Mbps(speed.DownloadMbps)}/{Format.Mbps(speed.UploadMbps)} Mbit/s). Det lokala nätet har marginal.";
        }
        else
        {
            bottleneckKey = "";
            bottleneck = "Ingen tydlig flaskhals hittades (kör med hastighetstest för en säkrare bedömning).";
        }

        if (speed is not null)
        {
            var sev = speed.DownloadMbps < 10 ? Severity.Warning : Severity.Good;
            findings.Add(new(sev, "Hastighet", $"Hastighet {Format.Mbps(speed.DownloadMbps)} ned / {Format.Mbps(speed.UploadMbps)} upp Mbit/s",
                sev == Severity.Warning
                    ? "Låg hastighet räcker för surf och e-post men kan ge problem med strömmad video i HD och videosamtal."
                    : "Hastigheten räcker för strömmad video, videosamtal och vanlig användning.",
                null));
        }

        // ---------------------------------------------------------------- Segment för kedjan
        var segments = new List<Segment>
        {
            new("pc", "Den här datorn",
                wifi?.PhyType ?? primary.Type,
                Short(primary.Description),
                wifi is { PhyGeneration: > 0 and < 5 } ? Severity.Warning : Severity.Good, false),
        };

        if (isWifi && wifi is not null)
        {
            var sigSev = wifi.Rssi >= -67 ? Severity.Good : wifi.Rssi >= -75 ? Severity.Warning : Severity.Problem;
            segments.Add(new("link", "Wi-Fi", $"{wifi.Rssi} dBm · {WlanService.RssiText(wifi.Rssi)}",
                $"{wifi.Band} kanal {wifi.Channel} · {Format.Mbps(wifi.TxMbps)} Mbit/s länk",
                Worst(sigSev, localTrouble ? Severity.Warning : Severity.Good), bottleneckKey == "link"));
        }
        else
        {
            segments.Add(new("link", "Kabel", Format.LinkSpeed(primary.SpeedBps), "Länkhastighet",
                primary.SpeedBps is > 0 and <= 100_000_000 ? Severity.Warning : Severity.Good, bottleneckKey == "link"));
        }

        segments.Add(new("router", "Router", gw.Avg is null ? "Svarar inte" : $"{Format.Ms(gw.Avg)} · jitter {Format.Ms(gw.Jitter)}",
            (igd?.Model is { } rm ? $"{Short(rm)} · " : $"{gateway} · ") + $"förlust {Format.Percent(gw.LossPercent)}",
            gw.Received == 0 ? Severity.Warning : Rate(gw, isWifi ? 15 : 3, isWifi ? 30 : 8), bottleneckKey == "router"));

        double? ispDelta = ispHop?.Ms is double ih && gw.Avg is double ga ? Math.Max(0, ih - ga) : null;
        segments.Add(new("isp", "Operatör", pub?.Isp ?? "Okänd operatör",
            ispHop is null ? "Första publika hopp okänt" : $"Första hopp {Format.Ms(ispHop.Value.Ms)}" + (ispDelta is null ? "" : $" (+{Format.Ms(ispDelta)})"),
            ispDelta > 30 ? Severity.Warning : Severity.Good, bottleneckKey == "isp"));

        segments.Add(new("internet", "Internet",
            speed is null ? (inet.Avg is null ? "Nås inte" : Format.Ms(inet.Avg)) : $"{Format.Mbps(speed.DownloadMbps)} / {Format.Mbps(speed.UploadMbps)} Mbit/s",
            $"1.1.1.1 {Format.Ms(inet.Avg)} · förlust {Format.Percent(inet.LossPercent)}",
            inet.Received == 0 ? Severity.Problem : Rate(inet, 40, 90), bottleneckKey == "internet"));

        // ---------------------------------------------------------------- Uppgifter till rapporten
        if (identity is not null) facts.Add(("Nätverk", identity.Name));
        facts.Add(("Anslutning", $"{primary.Type} – {primary.Description}"));
        if (wifi is not null)
        {
            facts.Add(("Wi-Fi", $"{wifi.Ssid} ({wifi.Bssid})"));
            facts.Add(("Signal", $"{wifi.Rssi} dBm ({wifi.SignalQuality} %) · {wifi.Band} kanal {wifi.Channel}"));
            facts.Add(("Standard och länk", $"{wifi.PhyType} · {Format.Mbps(wifi.TxMbps)}/{Format.Mbps(wifi.RxMbps)} Mbit/s (sänd/mottag)"));
            facts.Add(("Säkerhet", $"{wifi.Auth} / {wifi.Cipher}"));
        }
        else facts.Add(("Länkhastighet", Format.LinkSpeed(primary.SpeedBps)));
        if (category != NetworkCategory.Unknown) facts.Add(("Nätverksprofil i Windows", NetworkSafetyService.CategoryText(category)));
        facts.Add(("Lokal IP", ipv4 ?? "–"));
        facts.Add(("Router", igd?.Model is { } model ? $"{gateway} · {model}" : gateway));
        if (wanIp is not null) facts.Add(("Routerns adress mot internet", wanIp));
        facts.Add(("Offentlig IP", $"{pub?.Ip ?? "okänd"}" + (pub?.Isp is { } isp ? $" · {isp}" : "")));
        facts.Add(("Svarstid router", $"snitt {Format.Ms(gw.Avg)}, min {Format.Ms(gw.Min)}, max {Format.Ms(gw.Max)}, jitter {Format.Ms(gw.Jitter)}, förlust {Format.Percent(gw.LossPercent)}"));
        facts.Add(("Svarstid internet (1.1.1.1)", $"snitt {Format.Ms(inet.Avg)}, min {Format.Ms(inet.Min)}, max {Format.Ms(inet.Max)}, jitter {Format.Ms(inet.Jitter)}, förlust {Format.Percent(inet.LossPercent)}"));
        facts.Add(("Väg ut", string.Join(" → ", hops.Select(h => h.Address is null ? "*" : $"{h.Address} ({Format.Ms(h.Ms)})"))));
        foreach (var d in dns) facts.Add(($"DNS {d.Name}", $"{d.Server}: {(d.Ms is null ? "svarar inte" : Format.Ms(d.Ms))}"));
        if (speed is not null) facts.Add(("Hastighet", $"{Format.Mbps(speed.DownloadMbps)} ned / {Format.Mbps(speed.UploadMbps)} upp Mbit/s, ping {Format.Ms(speed.PingMs)}"));
        facts.Add(("Flaskhals", bottleneck));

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
            f.Add(new(Severity.Good, "Wi-Fi", $"Utmärkt signal ({w.Rssi} dBm)", "Signalen räcker för full hastighet.", null));
        else if (w.Rssi >= -67)
            f.Add(new(Severity.Good, "Wi-Fi", $"Bra signal ({w.Rssi} dBm)", "Signalen räcker för videosamtal och strömmad video.", null));
        else if (w.Rssi >= -75)
            f.Add(new(Severity.Warning, "Wi-Fi", $"Svag signal ({w.Rssi} dBm)",
                "Med svag signal sänker Wi-Fi hastigheten och fler paket måste skickas om.",
                "Flytta datorn eller routern närmare varandra, placera routern högt och fritt (inte i ett skåp) eller komplettera med mesh/accesspunkt."));
        else
            f.Add(new(Severity.Problem, "Wi-Fi", $"Mycket svag signal ({w.Rssi} dBm)",
                "Anslutningen är på gränsen till att tappas. Hastigheten blir låg och ojämn.",
                "Använd kabel, en mesh-nod eller en accesspunkt närmare datorn."));

        // Band
        var ownBands = nets.Where(n => n.Ssid == w.Ssid).GroupBy(n => n.Band).ToDictionary(g => g.Key, g => g.Max(n => n.Rssi));
        if (w.Band.StartsWith("2,4"))
        {
            var better = ownBands.Where(kv => !kv.Key.StartsWith("2,4") && kv.Value > -72).Select(kv => kv.Key).FirstOrDefault();
            if (better is not null)
                f.Add(new(Severity.Warning, "Wi-Fi", "Ansluten på 2,4 GHz fast 5 GHz finns",
                    $"Ditt nät sänder även på {better} med bra signal ({ownBands[better]} dBm). 2,4 GHz är långsammare och mer störkänsligt.",
                    "Anslut till 5 GHz-nätet, eller ställ in \"Föredraget band: 5 GHz\" i nätverkskortets avancerade egenskaper i Enhetshanteraren."));
            else if (!ownBands.Keys.Any(k => !k.StartsWith("2,4")) && nets.Count > 0)
                f.Add(new(Severity.Info, "Wi-Fi", "Routern sänder bara på 2,4 GHz",
                    "Inget 5 GHz-nät med samma namn syns. 2,4 GHz når längre men är betydligt långsammare.",
                    "En router med 5 GHz (Wi-Fi 5/6) ger ofta flera gånger högre hastighet nära routern."));
        }

        // Standard – är det routern eller datorn som begränsar?
        var ap = nets.FirstOrDefault(n => n.IsConnected);
        if (w.PhyGeneration is > 0 and < 6)
        {
            if (ap is not null && ap.Generation > w.PhyGeneration)
                f.Add(new(Severity.Warning, "Dator", $"Datorns Wi-Fi-kort begränsar ({w.PhyType})",
                    $"Routern klarar {ap.Standard}, men anslutningen använder bara {w.PhyType}. Det är datorns nätverkskort eller drivrutin som sätter gränsen.",
                    "Uppdatera Wi-Fi-drivrutinen från tillverkaren. Hjälper inte det ger ett nytt Wi-Fi 6-kort (eller USB-adapter) märkbart högre hastighet."));
            else if (w.PhyGeneration < 5)
                f.Add(new(Severity.Warning, "Router", $"Äldre Wi-Fi-standard ({w.PhyType})",
                    "Wi-Fi 4 och äldre är betydligt långsammare och klarar många samtidiga enheter sämre.",
                    "En router med Wi-Fi 5 eller Wi-Fi 6 ger högre hastighet och bättre räckvidd."));
        }
        else if (w.PhyGeneration >= 6)
            f.Add(new(Severity.Good, "Wi-Fi", $"Modern standard ({w.PhyType})", "Både router och dator använder en modern Wi-Fi-standard.", null));

        // Kanalbredd
        if (ap is not null && ap.Band == "5 GHz" && ap.WidthMHz <= 20)
            f.Add(new(Severity.Info, "Router", "Smal kanalbredd på 5 GHz (20 MHz)",
                "Routern använder bara 20 MHz kanalbredd på 5 GHz, vilket begränsar maxhastigheten.",
                "Ställ in 80 MHz kanalbredd för 5 GHz i routern (om grannarna inte är för många)."));

        // Kanalträngsel
        if (nets.Count > 0 && w.Channel > 0)
        {
            int width = ap?.WidthMHz ?? 20;
            var adv = ChannelAnalyzer.Analyze(nets, w.Band, w.Ssid, w.Channel, width);
            if (adv is not null)
            {
                if (w.Band.StartsWith("2,4") && w.Channel is not (1 or 6 or 11) && adv.CurrentNeighbours > 0)
                    f.Add(new(Severity.Warning, "Router", $"Kanal {w.Channel} överlappar grannarna",
                        "På 2,4 GHz är bara kanal 1, 6 och 11 helt fria från varandra. Mellankanaler stör flera grannkanaler samtidigt.",
                        $"Byt till kanal {adv.BestLabel} i routerns inställningar."));
                else if (adv.CurrentLoad >= 40 && adv.BestLoad + 15 < adv.CurrentLoad && adv.BestChannel != w.Channel)
                    f.Add(new(Severity.Warning, "Router", $"Trång kanal ({adv.CurrentNeighbours} grannar på kanal {w.Channel})",
                        $"Kanalen delas med {adv.CurrentNeighbours} andra nät som hörs tydligt. Alla som sänder på samma kanal turas om, vilket sänker hastigheten.",
                        $"Byt till kanal {adv.BestLabel}{(adv.BestIsDfs ? " (DFS-kanal – kan ge korta avbrott om radar upptäcks)" : "")}."));
                else
                    f.Add(new(Severity.Good, "Wi-Fi", $"Kanal {w.Channel}: {ChannelAnalyzer.LoadText(adv.CurrentLoad).ToLowerInvariant()}",
                        adv.CurrentNeighbours == 0 ? "Inga andra nät stör kanalen." : $"{adv.CurrentNeighbours} andra nät hörs på kanalen, men inte så mycket att ett byte lönar sig.", null));
            }
        }

        // Åtkomstpunktens egen belastning
        if (ap?.ChannelUtilization is int util && util >= 60)
            f.Add(new(Severity.Warning, "Router", $"Kanalen är upptagen {util} % av tiden",
                $"Routern rapporterar att radiokanalen är upptagen {util} % av tiden{(ap.Stations is int st ? $" med {st} anslutna enheter" : "")}.",
                "Byt kanal, flytta enheter till 5/6 GHz eller koppla in stillastående enheter (TV, dator) med kabel."));

        // Säkerhet
        var auth = w.Auth;
        if (auth.StartsWith("Öppet"))
            f.Add(new(Severity.Problem, "Säkerhet", "Nätet är okrypterat",
                "Trafik som inte redan är krypterad kan läsas av andra i närheten. Webbsidor med https (hänglåset) är fortfarande skyddade.",
                "Är det ditt eget nät: slå på WPA2- eller WPA3-kryptering med ett starkt lösenord i routern. På främmande nät: undvik känsliga inloggningar, eller använd mobilens surfzon eller ett VPN."));
        else if (auth.StartsWith("WEP") || w.Cipher == "WEP")
            f.Add(new(Severity.Problem, "Säkerhet", "WEP-kryptering",
                "WEP kan knäckas på några minuter och ska inte användas.",
                "Byt till WPA2-AES eller WPA3 i routern."));
        else if (auth.StartsWith("WPA-") || w.Cipher == "TKIP")
            f.Add(new(Severity.Warning, "Säkerhet", "Föråldrad kryptering (WPA/TKIP)",
                "WPA/TKIP är föråldrat, osäkrare och begränsar dessutom hastigheten till 54 Mbit/s.",
                "Ställ in WPA2-AES (eller WPA2/WPA3) i routern."));
        else if (auth.StartsWith("WPA2"))
            f.Add(new(Severity.Good, "Säkerhet", $"{auth} med {w.Cipher}",
                "Säker kryptering.", ap?.Security.Contains("WPA3") == true ? null : "Har routern stöd för WPA3 är det ännu säkrare (WPA2/WPA3 blandat läge)."));
        else if (auth.StartsWith("WPA3"))
            f.Add(new(Severity.Good, "Säkerhet", $"{auth}", "Den modernaste krypteringen används.", null));
    }

    /// <summary>
    /// Dubbel NAT och CGNAT. Säkrast via routerns egen WAN-adress (UPnP); annars en försiktig gissning
    /// utifrån vägen ut – privata 10.x-adresser hos operatören räknas inte som en andra router hemma.
    /// </summary>
    private static void AnalyzeNat(PingStats gw, List<(string? Address, double? Ms)> hops, UpnpDevice? igd, string? wanIp,
        PublicInfo? pub, bool cgnatHop, List<Finding> f)
    {
        const string doubleNatAdvice = "Sätt operatörens box i bryggläge (bridge), eller använd bara en av routrarna som router och den andra som accesspunkt.";
        string routerName = igd?.Model is { } m ? $"Routern ({m})" : "Routern";

        if (wanIp is not null)
        {
            if (IsPrivate(wanIp))
                f.Add(new(Severity.Warning, "Router", "Dubbel NAT",
                    $"{routerName} har den privata adressen {wanIp} mot internet, alltså sitter den bakom ännu en router (ofta operatörens box). Det ger extra fördröjning och kan störa spel, videosamtal och portvidarebefordran.",
                    doubleNatAdvice));
            else if (IsCgnat(wanIp))
                f.Add(new(Severity.Info, "Operatör", "Operatören använder CGNAT",
                    $"{routerName} har adressen {wanIp} (100.64.0.0/10), som delas med andra kunder. Vanlig surf fungerar, men portvidarebefordran och egna servrar fungerar inte.",
                    "Fråga operatören om en publik IPv4-adress om du behöver nå något hemma utifrån."));
            else if (pub?.Ip is { } p && p == wanIp)
                f.Add(new(Severity.Good, "Router", "Ingen dubbel NAT",
                    $"{routerName} har den offentliga adressen {wanIp} direkt mot internet.", null));
            return;
        }

        if (cgnatHop)
        {
            f.Add(new(Severity.Info, "Operatör", "Operatören använder troligen CGNAT",
                "På vägen ut finns en adress i 100.64.0.0/10, som operatörer använder när kunder delar offentlig IPv4-adress.",
                "Fråga operatören om en publik IPv4-adress om du behöver nå något hemma utifrån."));
            return;
        }

        // Utan UPnP: hopp 2 med en typisk hemrouteradress (192.168.x eller 172.16–31.x) som svarar nästan lika snabbt
        // som den egna routern tyder på en andra router i hemmet.
        if (hops.Count >= 2 && hops[1].Address is { } h2 && IsPrivate(h2) && !h2.StartsWith("10.")
            && hops[1].Ms is double ms2 && gw.Avg is double ga && ms2 - ga < 3)
            f.Add(new(Severity.Warning, "Router", "Troligen dubbel NAT",
                $"Efter routern kommer ännu en router med hemnätsadress ({h2}) innan trafiken når operatören. Det kunde inte bekräftas eftersom routern inte svarar på UPnP.",
                doubleNatAdvice));
    }

    private static void AnalyzeEthernet(AdapterInfo a, List<Finding> f)
    {
        if (a.SpeedBps is > 0 and <= 100_000_000)
            f.Add(new(Severity.Warning, "Kabel", $"Kabeln är ansluten i bara {Format.LinkSpeed(a.SpeedBps)}",
                "Nätverkskortet förhandlade fram 100 Mbit/s. Det begränsar hastigheten om ditt abonnemang är snabbare. Vanligaste orsaken är en gammal eller skadad kabel (bara 4 av 8 ledare kopplade) eller en 100 Mbit-port.",
                "Byt till en Cat 5e/Cat 6-kabel och kontrollera att routern/switchen har gigabitportar."));
        else if (a.SpeedBps >= 1_000_000_000)
            f.Add(new(Severity.Good, "Kabel", $"Kabelanslutning {Format.LinkSpeed(a.SpeedBps)}", "Kabeln ger full fart och stabil förbindelse.", null));
    }

    private static void AnalyzeLatency(PingStats gw, PingStats inet, bool wifi, (string? Address, double? Ms)? ispHop, List<Finding> f)
    {
        if (gw.Received == 0)
            f.Add(new(Severity.Info, "Router", "Routern svarar inte på ping",
                "Vissa routrar blockerar ping. Det är inget fel i sig, men svarstiden i det lokala nätet kan då inte mätas.", null));
        else
        {
            double warnAvg = wifi ? 15 : 3, badAvg = wifi ? 40 : 10;
            if (gw.LossPercent >= 4)
                f.Add(new(Severity.Problem, "Router", $"Paketförlust till routern ({Format.Percent(gw.LossPercent)})",
                    "Paket försvinner redan i det lokala nätet. Det ger hack i samtal, spel och strömning.",
                    wifi ? "Förbättra Wi-Fi-signalen eller byt kanal. Prova kabel för att se om felet försvinner." : "Byt nätverkskabel och prova en annan port på routern."));
            else if (gw.LossPercent > 0)
                f.Add(new(Severity.Warning, "Router", $"Enstaka paketförlust till routern ({Format.Percent(gw.LossPercent)})",
                    "Något enstaka paket tappades i det lokala nätet.", wifi ? "Vanligt på Wi-Fi med störningar; följ råden om signal och kanal." : null));

            if (gw.Avg > badAvg || gw.Jitter > (wifi ? 25 : 8))
                f.Add(new(Severity.Problem, "Router", $"Hög och ojämn svarstid till routern ({Format.Ms(gw.Avg)}, jitter {Format.Ms(gw.Jitter)})",
                    "Svarstiden inom hemmet borde vara under " + (wifi ? "5–10 ms på Wi-Fi." : "1–2 ms med kabel."),
                    wifi ? "Orsaken är oftast störningar, svag signal eller att många enheter delar kanalen." : "Kontrollera kabel och switchar mellan datorn och routern."));
            else if (gw.Avg > warnAvg || gw.Jitter > (wifi ? 10 : 3))
                f.Add(new(Severity.Warning, "Router", $"Något förhöjd svarstid till routern ({Format.Ms(gw.Avg)}, jitter {Format.Ms(gw.Jitter)})",
                    "Det lokala nätet ger lite extra fördröjning.", wifi ? "Bättre signal eller ledigare kanal brukar hjälpa." : null));
            else
                f.Add(new(Severity.Good, "Router", $"Snabb svarstid till routern ({Format.Ms(gw.Avg)})", "Det lokala nätet ger ingen märkbar fördröjning.", null));
        }

        if (inet.Received == 0)
        {
            f.Add(new(Severity.Problem, "Internet", "Internet svarar inte",
                "Ingen kontakt med 1.1.1.1. Antingen saknas internet eller så blockeras ping.",
                "Starta om routern/operatörsboxen. Kvarstår felet, kontakta operatören."));
            return;
        }

        double extra = (inet.Avg ?? 0) - (gw.Avg ?? 0);
        if (inet.LossPercent >= 4 && gw.LossPercent < 2)
            f.Add(new(Severity.Problem, "Operatör", $"Paketförlust efter routern ({Format.Percent(inet.LossPercent)})",
                "Det lokala nätet är stabilt men paket försvinner på vägen ut. Felet ligger troligen hos operatören eller i fiber-/bredbandsboxen.",
                "Starta om operatörsboxen, kontrollera kablar till uttaget och kontakta operatören om felet kvarstår."));
        if (extra > 60)
            f.Add(new(Severity.Warning, "Operatör", $"Hög svarstid till internet ({Format.Ms(inet.Avg)})",
                $"Ungefär {Format.Ms(extra)} av fördröjningen uppstår efter routern. Det märks i spel och videosamtal.",
                "Vanligt på mobilt bredband/4G och satellit. På fiber eller kabel-tv kan operatören felsöka linjen."));
        else if (inet.Avg <= 25 && inet.LossPercent < 1)
            f.Add(new(Severity.Good, "Internet", $"Snabb svarstid till internet ({Format.Ms(inet.Avg)})", "Bra för spel och videosamtal.", null));

        if (ispHop is { Ms: double ih } && gw.Avg is double ga && ih - ga > 30)
            f.Add(new(Severity.Info, "Operatör", $"Långsamt första hopp hos operatören (+{Format.Ms(ih - ga)})",
                "Redan första routern hos operatören tar lång tid att nå. Typiskt för DSL, 4G/5G-routrar och satellit.", null));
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
            return new DnsTiming(s.IsSystem ? "Nuvarande" : s.Name, s.Server, best, s.IsSystem);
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
            f.Add(new(Severity.Warning, "DNS", "DNS-servern svarar inte på direkta frågor",
                $"Den inställda DNS-servern ({system[0].Server}) svarade inte. Namnuppslag kan gå via en annan väg, men det kan också betyda att sidor laddar långsamt.",
                pub is null ? null : $"Prova att ställa in {pub.Name} ({pub.Server}) som DNS i routern eller i Windows."));
            return;
        }
        if (pub is not null && sysBest.Ms - pub.Ms > 25)
            f.Add(new(Severity.Info, "DNS", $"Snabbare DNS finns ({pub.Name} {Format.Ms(pub.Ms)} mot {Format.Ms(sysBest.Ms)})",
                "Varje ny webbadress kräver ett DNS-uppslag. En snabbare DNS-server gör att sidor börjar laddas lite tidigare.",
                $"Ställ in {pub.Name} ({pub.Server}) som DNS-server i routern eller i nätverkskortets inställningar."));
        else
            f.Add(new(Severity.Good, "DNS", $"DNS svarar snabbt ({Format.Ms(sysBest.Ms)})", $"Den inställda DNS-servern ({sysBest.Server}) är snabb.", null));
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
            >= 90 => "Mycket bra",
            >= 75 => "Bra",
            >= 55 => "Godkänt – förbättringar möjliga",
            >= 35 => "Bristfälligt",
            _ => "Dåligt",
        };

        var ordered = findings
            .OrderByDescending(f => f.Severity == Severity.Good ? -1 : (int)f.Severity)
            .ToList();

        var sb = new StringBuilder();
        sb.AppendLine($"{AppInfo.Name} {AppInfo.DisplayVersion} – nätverksdiagnos {DateTime.Now.ToString("yyyy-MM-dd HH:mm", Sv)}");
        sb.AppendLine(new string('=', 64));
        sb.AppendLine($"Betyg: {score}/100 – {verdict}");
        sb.AppendLine();
        int w = facts.Count == 0 ? 0 : Math.Min(30, facts.Max(f => f.Label.Length) + 2);
        foreach (var (label, value) in facts) sb.AppendLine((label + ":").PadRight(w) + value);
        sb.AppendLine();
        sb.AppendLine("Fynd och förslag");
        sb.AppendLine(new string('-', 64));
        foreach (var f in ordered)
        {
            string tag = f.Severity switch { Severity.Problem => "[PROBLEM]", Severity.Warning => "[VARNING]", Severity.Info => "[INFO]   ", _ => "[OK]     " };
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

    private static string Cap(string s) => s.Length == 0 ? s : char.ToUpper(s[0], Sv) + s[1..];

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
