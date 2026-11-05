using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using NetInfo.Infrastructure;
using NetInfo.Services;

namespace NetInfo.Views;

public partial class SignalWalkView : UserControl
{
    public sealed record Row(WalkPoint Point, string Place, string Rating, Brush RatingBrush, int Bars, string Avg, string Range,
        string Link, string BandChannel, string Router, string Ap, string ApTip);

    private static readonly string[] Places = ["Vardagsrum", "Kök", "Sovrum", "Barnrum", "Kontor", "Hall", "Badrum", "Källare", "Övervåning", "Altan/balkong", "Garage"];

    private readonly DispatcherTimer _live = new() { Interval = TimeSpan.FromSeconds(1) };
    private bool _measuring, _liveBusy;

    public SignalWalkView()
    {
        InitializeComponent();
        foreach (var p in Places)
        {
            var b = new Button { Content = p, Style = (Style)FindResource("GhostButton"), Margin = new Thickness(0, 0, 4, 4) };
            b.Click += (_, _) => { PlaceInput.Text = p; PlaceInput.Focus(); PlaceInput.CaretIndex = p.Length; };
            Suggestions.Children.Add(b);
        }
        _live.Tick += async (_, _) => await LiveAsync();
        Loaded += async (_, _) => { _live.Start(); Render(); await LiveAsync(); };
        Unloaded += (_, _) => _live.Stop();
    }

    private async Task LiveAsync()
    {
        if (_liveBusy || _measuring) return;
        _liveBusy = true;
        try
        {
            WifiConnection? w = null;
            bool denied = false;
            try { w = await Task.Run(WlanService.GetCurrentConnection); }
            catch (WifiAccessDeniedException) { denied = true; }

            NoWifiCard.Visibility = w is null ? Visibility.Visible : Visibility.Collapsed;
            AccessButton.Visibility = denied ? Visibility.Visible : Visibility.Collapsed;
            NoWifiText.Text = denied
                ? "Windows döljer Wi-Fi-signalen tills NetInfo får använda platstjänsten. Tryck på Tillåt åtkomst. NetInfo läser aldrig din position."
                : "Datorn är inte ansluten via Wi-Fi. Signalvandringen mäter Wi-Fi-signalen där du står.";
            MeasureButton.IsEnabled = w is not null;
            if (w is null)
            {
                LiveRssi.Text = "–";
                LiveBars.Bars = 0;
                LiveSub.Text = "";
                return;
            }
            LiveRssi.Text = w.Rssi.ToString();
            LiveBars.Bars = WlanService.RssiBars(w.Rssi);
            LiveSub.Text = $"{WlanService.RssiText(w.Rssi)} · {w.Ssid} · {w.Band}";
        }
        finally { _liveBusy = false; }
    }

    private async void Location_Click(object sender, RoutedEventArgs e)
    {
        await LocationAccess.EnsureAsync();
        await LiveAsync();
    }

    private void PlaceInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) Measure_Click(sender, e);
    }

    private async void Measure_Click(object sender, RoutedEventArgs e)
    {
        if (_measuring) return;
        var place = PlaceInput.Text.Trim();
        if (place.Length == 0) place = $"Plats {SignalWalkStore.Items.Count + 1}";

        _measuring = true;
        MeasureButton.IsEnabled = false;
        ProgressPanel.Visibility = Visibility.Visible;
        Progress.Value = 0;
        try
        {
            var gw = NetworkInfoService.GetDefaultGateway();
            var samples = new List<WifiConnection>();
            var pings = new List<double?>();
            const int steps = 12; // 12 × 0,5 s = 6 s

            var pingTask = gw is null ? Task.CompletedTask : Task.Run(async () =>
            {
                for (int i = 0; i < 6; i++)
                {
                    var r = await PingService.PingAsync(gw, 1000);
                    lock (pings) pings.Add(r.Success ? r.RoundtripMs : null);
                    await Task.Delay(500);
                }
            });

            for (int i = 0; i < steps; i++)
            {
                try
                {
                    if (await Task.Run(WlanService.GetCurrentConnection) is { } w) samples.Add(w);
                }
                catch (WifiAccessDeniedException) { break; }
                Progress.Value = (i + 1) / (double)steps;
                LiveRssi.Text = samples.Count > 0 ? samples[^1].Rssi.ToString() : "–";
                await Task.Delay(500);
            }
            await pingTask;

            if (samples.Count == 0)
            {
                MessageBox.Show("Ingen Wi-Fi-signal kunde mätas. Kontrollera att datorn är ansluten via Wi-Fi.", AppInfo.Name,
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var last = samples[^1];
            var ok = pings.Where(p => p is not null).Select(p => p!.Value).ToList();
            var point = new WalkPoint
            {
                When = DateTime.Now,
                Place = place,
                Ssid = last.Ssid,
                AvgRssi = (int)Math.Round(samples.Average(s => s.Rssi)),
                MinRssi = samples.Min(s => s.Rssi),
                MaxRssi = samples.Max(s => s.Rssi),
                LinkMbps = samples.Average(s => s.TxMbps),
                Band = last.Band,
                Channel = last.Channel,
                Bssid = samples.GroupBy(s => s.Bssid).OrderByDescending(g => g.Count()).First().Key,
                RouterMs = ok.Count == 0 ? null : ok.Average(),
                RouterLoss = pings.Count == 0 ? 0 : (pings.Count - ok.Count) * 100.0 / pings.Count,
            };
            // Mät samma plats igen = ersätt den gamla mätningen.
            SignalWalkStore.Items.RemoveAll(p => p.Place.Equals(place, StringComparison.CurrentCultureIgnoreCase) && p.Ssid == point.Ssid);
            SignalWalkStore.Items.Add(point);
            SignalWalkStore.Save();
            PlaceInput.Text = "";
            Render();
        }
        finally
        {
            _measuring = false;
            MeasureButton.IsEnabled = true;
            ProgressPanel.Visibility = Visibility.Collapsed;
        }
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: WalkPoint p })
        {
            SignalWalkStore.Items.Remove(p);
            SignalWalkStore.Save();
            Render();
        }
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        if (SignalWalkStore.Items.Count == 0) return;
        if (MessageBox.Show("Ta bort alla mätpunkter?", AppInfo.Name, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        SignalWalkStore.Items.Clear();
        SignalWalkStore.Save();
        Render();
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"{AppInfo.Name} {AppInfo.DisplayVersion} – signalvandring {DateTime.Now:yyyy-MM-dd HH:mm}");
        sb.AppendLine("Plats\tNät\tSignal (dBm)\tMin\tMax\tLänk (Mbit/s)\tBand\tKanal\tRouter (ms)\tÅtkomstpunkt");
        foreach (var p in Ordered())
            sb.AppendLine($"{p.Place}\t{p.Ssid}\t{p.AvgRssi}\t{p.MinRssi}\t{p.MaxRssi}\t{p.LinkMbps:0}\t{p.Band}\t{p.Channel}\t{(p.RouterMs is null ? "–" : p.RouterMs.Value.ToString("0"))}\t{p.Bssid}");
        if (SummaryCard.Visibility == Visibility.Visible) sb.AppendLine().AppendLine(SummaryText.Text);
        try { Clipboard.SetText(sb.ToString()); } catch { /* urklipp låst */ }
    }

    private static IEnumerable<WalkPoint> Ordered() => SignalWalkStore.Items.OrderByDescending(p => p.AvgRssi);

    private void Render()
    {
        var items = Ordered().ToList();
        var bssids = items.Select(p => p.Bssid).Distinct().ToList();
        List.ItemsSource = items.Select(p =>
        {
            var (rating, key) = p.AvgRssi switch
            {
                >= -55 => ("Utmärkt", "GoodBrush"),
                >= -67 => ("Bra", "AccentBrush"),
                >= -75 => ("Svag – lägre hastighet", "WarnBrush"),
                _ => ("Mycket svag – risk för avbrott", "BadBrush"),
            };
            int apNo = bssids.IndexOf(p.Bssid) + 1;
            return new Row(p, p.Place, rating, Res(key), WlanService.RssiBars(p.AvgRssi), $"{p.AvgRssi} dBm",
                $"{p.MinRssi} – {p.MaxRssi}", $"{Format.Mbps(p.LinkMbps)} Mbit/s",
                p.Channel > 0 ? $"{p.Band} · {p.Channel}" : p.Band,
                p.RouterMs is null ? "Svarar inte" : Format.Ms(p.RouterMs) + (p.RouterLoss > 0 ? $" · {p.RouterLoss:0} % förlust" : ""),
                bssids.Count > 1 ? $"Nr {apNo} · …{p.Bssid[^5..]}" : $"…{p.Bssid[^5..]}",
                $"{p.Ssid}\n{p.Bssid}\nMätt {p.When:yyyy-MM-dd HH:mm}");
        }).ToList();
        EmptyText.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        // Sammanfattning med råd
        var weak = items.Where(p => p.AvgRssi < -67).OrderBy(p => p.AvgRssi).ToList();
        if (items.Count < 2 && weak.Count == 0)
        {
            SummaryCard.Visibility = Visibility.Collapsed;
            return;
        }
        var sb = new StringBuilder();
        if (weak.Count == 0)
            sb.Append($"Bra täckning: alla {items.Count} platser har bra signal. Bäst i {items[0].Place} ({items[0].AvgRssi} dBm).");
        else
        {
            sb.Append($"Svagast i {string.Join(", ", weak.Take(3).Select(p => $"{p.Place} ({p.AvgRssi} dBm)"))}. ");
            var best = items[0];
            if (weak.Any(p => p.AvgRssi < -75))
                sb.Append("Där räcker inte signalen för stabil video och samtal. ");
            sb.Append(bssids.Count > 1
                ? "Du har flera åtkomstpunkter – flytta närmaste nod närmare de svaga rummen, eller lägg till en till mitt emellan. "
                : $"Ställ en mesh-nod eller accesspunkt mitt emellan routern och {weak[0].Place} – ungefär där signalen fortfarande är bra (minst −65 dBm). ");
            if (weak.Any(p => p.Band.StartsWith('5')) && !weak.Any(p => p.Band.StartsWith("2,4")))
                sb.Append("5 GHz når kortare genom väggar än 2,4 GHz; längst bort kan 2,4 GHz vara stabilare. ");
            sb.Append($"Bäst är signalen i {best.Place} ({best.AvgRssi} dBm).");
        }
        SummaryText.Text = sb.ToString();
        SummaryCard.Visibility = Visibility.Visible;
    }

    private static Brush Res(string key) => (Brush)Application.Current.Resources[key];
}
