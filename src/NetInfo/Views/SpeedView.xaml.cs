using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using NetInfo.Controls;
using NetInfo.Infrastructure;
using NetInfo.Services;

namespace NetInfo.Views;

/// <summary>
/// Hastighetstest mot Cloudflare. Resultatet jämförs med vad Wi-Fi-länken eller kabeln klarar och med
/// tidigare mätningar på samma nät, och sparas i historiken per nätverk (syns även under Diagnos).
/// </summary>
public partial class SpeedView : UserControl
{
    public sealed record HistoryRow(string When, string Ping, string Down, string Up, string Network, string Route,
        Visibility RouteVisibility, string Tip);

    private readonly ObservableCollection<HistoryRow> _rows = [];
    private CancellationTokenSource? _cts;

    private static readonly Brush DownBrush = Gradient("#FACC15", "#D97706");
    private static readonly Brush UpBrush = Gradient("#A78BFA", "#8B5CF6");

    public SpeedView()
    {
        InitializeComponent();
        HistoryList.ItemsSource = _rows;
        LoadHistory();
        Meter.Accent = DownBrush;
        Loaded += async (_, _) => { if (_cts is null) await ShowLinkAsync(); };
        Unloaded += (_, _) => _cts?.Cancel();
    }

    // ------------------------------------------------------------------ Anslutningen

    private sealed record LinkInfo(string Title, string Sub, double? CapacityMbps, string LinkName, WifiConnection? Wifi);

    private static LinkInfo? ReadLink()
    {
        var primary = NetworkInfoService.GetAdapters().FirstOrDefault(a => a.IsPrimary);
        if (primary is null) return null;
        if (primary.Type == "Wi-Fi")
        {
            // Nekar Windows åtkomst är Connection null och signalen okänd.
            if (WlanService.ReadCurrentConnection().Connection is { } w)
            {
                double link = w.RxMbps > 0 ? Math.Min(w.TxMbps, w.RxMbps) : w.TxMbps;
                return new LinkInfo($"Wi-Fi · {w.Ssid}",
                    L.T($"{w.Rssi} dBm ({WlanService.RssiText(w.Rssi).ToLowerInvariant()}) · {Format.Band(w.Band)} · länk {Format.Mbps(w.TxMbps)} Mbit/s", $"{w.Rssi} dBm ({WlanService.RssiText(w.Rssi).ToLowerInvariant()}) · {Format.Band(w.Band)} · link {Format.Mbps(w.TxMbps)} Mbit/s"),
                    link > 0 ? link * 0.65 : null, L.T("Wi-Fi-länken", "the Wi-Fi link"), w); // verklig genomströmning ≈ 60–70 % av länkhastigheten
            }
            return new LinkInfo("Wi-Fi", L.T("Signal och länkhastighet döljs av Windows (platsåtkomst)", "Signal and link speed are hidden by Windows (location access)"), null, L.T("Wi-Fi-länken", "the Wi-Fi link"), null);
        }
        return new LinkInfo(primary.Type.StartsWith("Ethernet") ? L.T("Kabel", "Cable") : primary.Type,
            L.T($"Länkhastighet {Format.LinkSpeed(primary.SpeedBps)}", $"Link speed {Format.LinkSpeed(primary.SpeedBps)}"),
            primary.SpeedBps > 0 ? primary.SpeedBps / 1_000_000.0 * 0.94 : null, L.T("kabeln/nätverksporten", "the cable/network port"), null);
    }

    private async Task<LinkInfo?> ShowLinkAsync()
    {
        var link = await Task.Run(ReadLink);
        LinkTitle.Text = link?.Title ?? L.T("Inte ansluten", "Not connected");
        LinkSub.Text = link?.Sub ?? L.T("Inget nätverkskort med router hittades.", "No network adapter with a router was found.");
        return link;
    }

    // ------------------------------------------------------------------ Testet

    private async void Start_Click(object sender, RoutedEventArgs e)
    {
        if (_cts is not null)
        {
            _cts.Cancel();
            return;
        }

        _cts = new CancellationTokenSource();
        StartButton.Content = L.T("Avbryt", "Cancel");
        PingValue.Text = DownValue.Text = UpValue.Text = "–";
        JitterValue.Text = "Jitter –";
        DownPeak.Text = UpPeak.Text = "";
        Verdict.Text = "";
        InsightBox.Visibility = Visibility.Collapsed;
        SetMeter(0);

        var progress = new Progress<SpeedProgress>(OnProgress);
        try
        {
            var linkTask = ShowLinkAsync();
            var idTask = Task.Run(NetworkIdentity.Current);
            var result = await new SpeedTestService().RunAsync(progress, _cts.Token);
            var link = await linkTask;
            var id = await idTask;

            ShowResult(result);
            ShowInsight(result, link, id);
            Save(result, link, id);
            LoadHistory();
        }
        catch (OperationCanceledException)
        {
            PhaseText.Text = L.T("AVBRUTET", "CANCELED");
            SetMeter(0);
        }
        catch (Exception ex)
        {
            PhaseText.Text = L.T("FEL", "ERROR");
            SetMeter(0);
            Verdict.Text = L.T($"Testet kunde inte genomföras: {ex.Message}\nKontrollera att du är ansluten till internet.", $"The test could not be completed: {ex.Message}\nCheck that you are connected to the internet.");
        }
        finally
        {
            _cts?.Dispose();
            _cts = null;
            StartButton.Content = L.T("Starta igen", "Start again");
            TestProgress.Value = 0;
        }
    }

    private void OnProgress(SpeedProgress p)
    {
        switch (p.Phase)
        {
            case SpeedPhase.Connecting:
                PhaseText.Text = L.T("ANSLUTER", "CONNECTING");
                break;
            case SpeedPhase.Latency:
                PhaseText.Text = L.T("MÄTER PING", "MEASURING PING");
                TestProgress.Value = p.Fraction * 0.1;
                break;
            case SpeedPhase.Download:
                if (Meter.Accent != DownBrush) Meter.Accent = DownBrush;
                PhaseText.Text = L.T("NEDLADDNING", "DOWNLOAD");
                TestProgress.Value = 0.1 + p.Fraction * 0.5;
                SetMeter(p.Mbps);
                DownValue.Text = Format.Mbps(p.Mbps);
                break;
            case SpeedPhase.Upload:
                if (Meter.Accent != UpBrush) Meter.Accent = UpBrush;
                PhaseText.Text = L.T("UPPLADDNING", "UPLOAD");
                TestProgress.Value = 0.6 + p.Fraction * 0.4;
                SetMeter(p.Mbps);
                UpValue.Text = Format.Mbps(p.Mbps);
                break;
            case SpeedPhase.Done:
                TestProgress.Value = 1;
                break;
        }
    }

    private void ShowResult(SpeedResult r)
    {
        PhaseText.Text = L.T("KLART – SNITT NEDLADDNING", "DONE – AVERAGE DOWNLOAD");
        Meter.Accent = DownBrush;
        SetMeter(r.DownloadMbps);
        PingValue.Text = r.PingMs < 10 ? r.PingMs.ToString("0.0") : r.PingMs.ToString("0");
        JitterValue.Text = $"Jitter {Format.Ms(r.JitterMs)}";
        DownValue.Text = Format.Mbps(r.DownloadMbps);
        UpValue.Text = Format.Mbps(r.UploadMbps);
        DownPeak.Text = r.DownloadPeakMbps > 0 ? L.T($"Snitt · topp {Format.Mbps(r.DownloadPeakMbps)} Mbit/s", $"Average · peak {Format.Mbps(r.DownloadPeakMbps)} Mbit/s") : L.T("Snitt", "Average");
        UpPeak.Text = r.UploadPeakMbps > 0 ? L.T($"Snitt · topp {Format.Mbps(r.UploadPeakMbps)} Mbit/s", $"Average · peak {Format.Mbps(r.UploadPeakMbps)} Mbit/s") : L.T("Snitt", "Average");
        ServerText.Text = r.Server is null ? "Cloudflare" : $"Cloudflare – {r.Server}";
        IspText.Text = string.Join("\n", new[] { r.Isp, r.PublicIp }.Where(s => !string.IsNullOrEmpty(s)));
        Verdict.Text = Describe(r);
    }

    /// <summary>Är det den lokala länken eller abonnemanget som begränsar, och hur står sig resultatet mot tidigare?</summary>
    private void ShowInsight(SpeedResult r, LinkInfo? link, NetworkIdentity? id)
    {
        var parts = new List<string>();

        if (r.DownloadPeakMbps > r.DownloadMbps * 1.4 && r.DownloadMbps > 0)
            parts.Add(L.T($"Hastigheten varierade mycket under testet (bästa sekunden {Format.Mbps(r.DownloadPeakMbps)} Mbit/s, snitt {Format.Mbps(r.DownloadMbps)} Mbit/s). ", $"The speed varied a lot during the test (best second {Format.Mbps(r.DownloadPeakMbps)} Mbit/s, average {Format.Mbps(r.DownloadMbps)} Mbit/s). ") +
                      L.T("Det tyder på en ojämn förbindelse – vanligt via VPN, på Wi-Fi med störningar eller när andra använder nätet samtidigt.", "This suggests an uneven connection – common over a VPN, on Wi-Fi with interference or when others use the network at the same time."));

        if (link?.CapacityMbps is double cap)
        {
            if (r.DownloadMbps >= cap * 0.8)
            {
                parts.Add(L.T($"{Cap(link.LinkName)} begränsar: den klarar ungefär {Format.Mbps(cap)} Mbit/s och du fick {Format.Mbps(r.DownloadMbps)} Mbit/s. ", $"{Cap(link.LinkName)} is the limit: it can handle about {Format.Mbps(cap)} Mbit/s and you got {Format.Mbps(r.DownloadMbps)} Mbit/s. ") +
                          (link.Wifi is not null
                              ? L.T("Abonnemanget räcker troligen till mer – gå närmare routern, använd 5 GHz eller koppla in datorn med kabel.", "Your internet plan can probably deliver more – move closer to the router, use 5 GHz or connect the computer by cable.")
                              : L.T("Använd en Cat 5e/6-kabel och en gigabitport på routern/switchen.", "Use a Cat 5e/6 cable and a gigabit port on the router/switch.")));
            }
            else if (link.Wifi is { Rssi: < -67 } w)
            {
                parts.Add(L.T($"Wi-Fi-signalen är svag ({w.Rssi} dBm). Med bättre signal kan hastigheten bli högre – se Täckningskartan för var den är bäst.", $"The Wi-Fi signal is weak ({w.Rssi} dBm). A better signal could give a higher speed – see the Coverage map for where it is best."));
            }
            else
            {
                parts.Add(L.T($"{Cap(link.LinkName)} har marginal (klarar ungefär {Format.Mbps(cap)} Mbit/s), så det är troligen internetabonnemanget som sätter gränsen.", $"{Cap(link.LinkName)} has headroom (can handle about {Format.Mbps(cap)} Mbit/s), so your internet plan is probably what sets the limit."));
            }
        }

        if (id is not null)
        {
            var all = HistoryStore.ForNetwork(id.Key).Where(e => e.DownMbps is not null).ToList();

            // Annan operatör än vanligt på samma nät = troligen VPN (t.ex. i routern). Jämför bara med
            // mätningar via samma väg, annars blir "som vanligt" missvisande.
            var usualIsp = NetworkInfoService.UsualIsp(all.Select(e => e.Isp));
            bool otherIsp = !string.IsNullOrEmpty(r.Isp) && usualIsp is not null && usualIsp != r.Isp;
            if (otherIsp || NetworkInfoService.LooksLikeVpnProvider(r.Isp))
                parts.Add((otherIsp
                              ? L.T($"Trafiken går ut via {r.Isp} i stället för {usualIsp} som brukar synas på det här nätet – troligen via VPN. ", $"The traffic goes out via {r.Isp} instead of {usualIsp}, which is usually seen on this network – probably through a VPN. ")
                              : L.T($"Trafiken går ut via {r.Isp}, som ser ut som en VPN-tjänst. ", $"The traffic goes out via {r.Isp}, which looks like a VPN service. ")) +
                          L.T("Då begränsas hastigheten ofta av routerns kryptering och VPN-serverns kapacitet, och mätservern kan ligga längre bort", "The speed is then often limited by the router's encryption and the VPN server's capacity, and the test server may be further away") +
                          (r.Server is null ? "." : L.T($" (nu {r.Server}).", $" (now {r.Server}).")));

            var earlier = all.Where(e => string.IsNullOrEmpty(r.Isp) || e.Isp is null || e.Isp == r.Isp).Take(10).ToList();
            if (earlier.Count >= 2)
            {
                double avg = earlier.Average(e => e.DownMbps!.Value);
                double diff = avg <= 0 ? 0 : (r.DownloadMbps - avg) / avg * 100;
                string via = string.IsNullOrEmpty(r.Isp) ? id.Name : $"{id.Name} via {r.Isp}";
                parts.Add(Math.Abs(diff) < 15
                    ? L.T($"Som vanligt på {via} (snitt {Format.Mbps(avg)} Mbit/s).", $"As usual on {via} (average {Format.Mbps(avg)} Mbit/s).")
                    : diff < 0
                        ? L.T($"{Math.Abs(diff):0} % långsammare än vanligt på {via} (snitt {Format.Mbps(avg)} Mbit/s). Kör en diagnos för att se var det tar stopp.", $"{Math.Abs(diff):0} % slower than usual on {via} (average {Format.Mbps(avg)} Mbit/s). Run a diagnosis to see where the problem is.")
                        : L.T($"{diff:0} % snabbare än vanligt på {via} (snitt {Format.Mbps(avg)} Mbit/s).", $"{diff:0} % faster than usual on {via} (average {Format.Mbps(avg)} Mbit/s)."));
            }
        }

        InsightText.Text = string.Join("\n\n", parts);
        InsightBox.Visibility = parts.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private static void Save(SpeedResult r, LinkInfo? link, NetworkIdentity? id)
    {
        var name = id?.Name ?? link?.Title ?? L.T("Okänt nät", "Unknown network");
        HistoryStore.Add(new HistoryEntry
        {
            When = r.When,
            NetworkKey = id?.Key ?? "okänt",
            NetworkName = name,
            SpeedOnly = true,
            DownMbps = r.DownloadMbps,
            UpMbps = r.UploadMbps,
            InternetMs = r.PingMs,
            Rssi = link?.Wifi?.Rssi,
            Band = link?.Wifi?.Band,
            Isp = r.Isp,
        });
        if (id is not null && !AppSettings.Current.KnownNetworks.Contains(id.Key))
        {
            AppSettings.Current.KnownNetworks.Add(id.Key);
            AppSettings.Current.Save();
        }
    }

    private void SetMeter(double mbps)
    {
        ValueText.Text = Format.Mbps(mbps);
        Meter.BeginAnimation(Gauge.ValueProperty,
            new DoubleAnimation(mbps, TimeSpan.FromMilliseconds(350)) { EasingFunction = new QuadraticEase() });
    }

    /// <summary>Enkel tolkning av resultatet i klartext.</summary>
    private static string Describe(SpeedResult r)
    {
        var uses = new List<string>();
        if (r.DownloadMbps >= 25) uses.Add(L.T("4K-streaming", "4K streaming"));
        else if (r.DownloadMbps >= 5) uses.Add(L.T("HD-streaming", "HD streaming"));
        if (r.UploadMbps >= 3 && r.PingMs < 100) uses.Add(L.T("videosamtal", "video calls"));
        if (r.PingMs < 40 && r.JitterMs < 15) uses.Add(L.T("onlinespel", "online gaming"));
        if (r.DownloadMbps >= 100) uses.Add(L.T("snabba nedladdningar av stora filer", "fast downloads of large files"));

        string level = r.DownloadMbps switch
        {
            >= 500 => L.T("Mycket snabb anslutning!", "Very fast connection!"),
            >= 100 => L.T("Snabb anslutning.", "Fast connection."),
            >= 25 => L.T("Bra anslutning.", "Good connection."),
            >= 5 => L.T("Godkänd anslutning.", "Acceptable connection."),
            _ => L.T("Långsam anslutning.", "Slow connection."),
        };
        return uses.Count == 0 ? level : L.T($"{level} Räcker för {JoinSv(uses)}.", $"{level} Good enough for {JoinSv(uses)}.");
    }

    private static string JoinSv(List<string> items) =>
        items.Count == 1 ? items[0] : string.Join(", ", items.Take(items.Count - 1)) + L.T(" och ", " and ") + items[^1];

    private static string Cap(string s) => s.Length == 0 ? s : char.ToUpper(s[0]) + s[1..];

    // ------------------------------------------------------------------ Historik

    /// <summary>Alla mätningar med hastighet – från hastighetstestet och från diagnoser.</summary>
    private void LoadHistory()
    {
        _rows.Clear();
        var entries = HistoryStore.All.Where(e => e.DownMbps is not null).OrderByDescending(e => e.When).Take(50).ToList();
        // Vanligaste operatören per nät – avviker en mätning är den troligen gjord via VPN.
        var usual = HistoryStore.All.Where(e => !string.IsNullOrEmpty(e.Isp)).GroupBy(e => e.NetworkKey)
            .ToDictionary(g => g.Key, g => NetworkInfoService.UsualIsp(g.Select(e => e.Isp)));
        foreach (var e in entries)
        {
            string network = e.NetworkName + (e.Band is null ? "" : $" · {Format.Band(e.Band)}") + (e.SpeedOnly ? "" : L.T(" · diagnos", " · diagnosis"));
            bool vpn = !string.IsNullOrEmpty(e.Isp)
                       && ((usual.TryGetValue(e.NetworkKey, out var u) && u is not null && u != e.Isp) || NetworkInfoService.LooksLikeVpnProvider(e.Isp));
            string route = string.IsNullOrEmpty(e.Isp) ? "" : vpn ? L.T($"{e.Isp} · troligen VPN", $"{e.Isp} · probably VPN") : e.Isp;
            _rows.Add(new HistoryRow(
                e.When.ToString("yyyy-MM-dd HH:mm"),
                Format.Ms(e.InternetMs),
                $"{Format.Mbps(e.DownMbps!.Value)} Mbit/s",
                $"{Format.Mbps(e.UpMbps ?? 0)} Mbit/s",
                network, route,
                route.Length == 0 ? Visibility.Collapsed : Visibility.Visible,
                route.Length == 0 ? network : $"{network}\n{route}"));
        }
        NoHistory.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ClearHistory_Click(object sender, RoutedEventArgs e)
    {
        if (!HistoryStore.All.Any(x => x.SpeedOnly)) return;
        if (MessageBox.Show(L.T("Vill du radera alla sparade hastighetstester?\n\nDiagnoserna finns kvar.", "Do you want to delete all saved speed tests?\n\nThe diagnoses are kept."), L.T("Rensa historik", "Clear history"),
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        HistoryStore.RemoveAll(x => x.SpeedOnly);
        LoadHistory();
    }

    private static Brush Gradient(string a, string b)
    {
        var brush = new LinearGradientBrush(
            (Color)ColorConverter.ConvertFromString(a), (Color)ColorConverter.ConvertFromString(b), 0);
        brush.Freeze();
        return brush;
    }
}
