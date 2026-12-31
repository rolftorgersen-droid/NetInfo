using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using NetInfo.Controls;
using NetInfo.Infrastructure;
using NetInfo.Services;

namespace NetInfo.Views;

public partial class NearbyView : UserControl
{
    public sealed record Row(
        string Ssid, string Bssid, int Bars, string Rssi, int Channel, string Band, string Width, string Standard,
        string Security, Brush SecurityBrush, string Load, Brush Color, Visibility ConnectedVisibility);

    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(10) };
    private IReadOnlyList<WifiNetwork> _nets = [];
    private string _band = "2,4 GHz";
    private bool _busy, _scannedOnce;

    public NearbyView()
    {
        InitializeComponent();
        _timer.Tick += async (_, _) => await ScanAsync();
        Loaded += async (_, _) =>
        {
            if (AutoCheck.IsChecked == true) _timer.Start();
            if (!_scannedOnce) await ScanAsync();
        };
        Unloaded += (_, _) => _timer.Stop();
    }

    private async void Scan_Click(object sender, RoutedEventArgs e) => await ScanAsync();

    private void Auto_Changed(object sender, RoutedEventArgs e)
    {
        if (AutoCheck.IsChecked == true) _timer.Start(); else _timer.Stop();
    }

    private void Band_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Tag: string b }) _band = b;
        if (Chart is null) return;
        Chart.Band = _band;
        Render();
    }

    private void Filter_Changed(object sender, RoutedEventArgs e) => Render();

    private async void Location_Click(object sender, RoutedEventArgs e)
    {
        if (await LocationAccess.EnsureAsync()) await ScanAsync();
    }

    private async Task ScanAsync()
    {
        if (_busy) return;
        _busy = true;
        ScanButton.IsEnabled = false;
        ScanButton.Content = L.T("Skannar…", "Scanning…");
        try
        {
            if (WlanService.GetInterfaces().Count == 0)
            {
                NoWifiCard.Visibility = Visibility.Visible;
                return;
            }
            NoWifiCard.Visibility = Visibility.Collapsed;

            // Visa det som redan finns direkt, och uppdatera efter ny skanning.
            if (!_scannedOnce)
            {
                var known = await Task.Run(WlanService.ReadNetworks);
                if (!known.AccessDenied) { _nets = known.Networks; Render(); }
            }
            var scan = await WlanService.ScanAsync();
            if (scan.AccessDenied)
            {
                LocationHint.Visibility = Visibility.Visible;
                AutoCheck.IsChecked = false;
                return;
            }
            _nets = scan.Networks;
            LocationHint.Visibility = Visibility.Collapsed;
            _scannedOnce = true;
            Render();
        }
        finally
        {
            ScanButton.IsEnabled = true;
            ScanButton.Content = L.T("Skanna", "Scan");
            _busy = false;
        }
    }

    private void Render()
    {
        var own = _nets.FirstOrDefault(n => n.IsConnected);
        Chart.Networks = _nets;
        Chart.HighlightSsid = own?.Ssid;

        int n24 = _nets.Count(n => n.Band == "2,4 GHz"), n5 = _nets.Count(n => n.Band == "5 GHz"), n6 = _nets.Count(n => n.Band == "6 GHz");
        int ssids = _nets.Select(n => n.Ssid).Distinct().Count();
        CountText.Text = ssids.ToString();
        CountSub.Text = L.T($"{_nets.Count} åtkomstpunkter · {n24} på 2,4 · {n5} på 5", $"{_nets.Count} access points · {n24} on 2.4 · {n5} on 5") + (n6 > 0 ? L.T($" · {n6} på 6 GHz", $" · {n6} on 6 GHz") : "");

        if (own is not null)
        {
            var adv = ChannelAnalyzer.Analyze(_nets, own.Band, own.Ssid, own.Channel, own.WidthMHz);
            OwnText.Text = $"{own.Channel}";
            OwnSub.Text = adv is null ? Format.Band(own.Band)
                : L.T($"{Format.Band(own.Band)} · {ChannelAnalyzer.LoadText(adv.CurrentLoad)} · {adv.CurrentNeighbours} grannar", $"{Format.Band(own.Band)} · {ChannelAnalyzer.LoadText(adv.CurrentLoad)} · {adv.CurrentNeighbours} neighbors");
        }
        else
        {
            OwnText.Text = "–";
            OwnSub.Text = L.T("Inte ansluten via Wi-Fi", "Not connected via Wi-Fi");
        }

        var a24 = ChannelAnalyzer.Analyze(_nets, "2,4 GHz", own?.Ssid, own?.Band == "2,4 GHz" ? own.Channel : null);
        Best24Text.Text = a24?.BestLabel ?? "–";
        Best24Sub.Text = a24 is null ? L.T("Inga nät på 2,4 GHz", "No networks on 2.4 GHz") : ChannelAnalyzer.LoadText(a24.BestLoad) + (own?.Band == "2,4 GHz" && own.Channel == a24.BestChannel ? L.T(" · du använder den redan", " · you are already using it") : "");

        int width5 = own?.Band == "5 GHz" ? Math.Max(own.WidthMHz, 40) : 80;
        var a5 = ChannelAnalyzer.Analyze(_nets, "5 GHz", own?.Ssid, own?.Band == "5 GHz" ? own.Channel : null, width5);
        Best5Text.Text = a5?.BestLabel ?? "–";
        Best5Sub.Text = a5 is null ? L.T("Inga nät på 5 GHz", "No networks on 5 GHz") : ChannelAnalyzer.LoadText(a5.BestLoad) + (a5.BestIsDfs ? L.T(" · DFS-kanal", " · DFS channel") : "");

        var list = OnlyBandCheck.IsChecked == true ? _nets.Where(x => x.Band == _band) : _nets;
        var rows = list.Select(ToRow).ToList();
        List.ItemsSource = rows;
        EmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Text = _scannedOnce ? L.T("Inga nät hittades.", "No networks found.") : L.T("Skannar…", "Scanning…");
    }

    private static Row ToRow(WifiNetwork n)
    {
        var sec = n.Security;
        string secKey = WlanService.IsOpen(sec) || sec == "WEP" ? "BadBrush" : sec.Contains("TKIP") || sec.StartsWith("WPA/") ? "WarnBrush" : "TextBrush";
        string load = n.ChannelUtilization is int u ? $"{u} %" + (n.Stations is int s ? $" · {s} st" : "") : "–";
        return new Row(n.Ssid, n.Bssid, WlanService.RssiBars(n.Rssi), $"{n.Rssi} dBm", n.Channel, Format.Band(n.Band), $"{n.WidthMHz} MHz",
            n.Standard, sec, Res(secKey), load, new SolidColorBrush(ChannelChart.ColorFor(n.Ssid)),
            n.IsConnected ? Visibility.Visible : Visibility.Collapsed);
    }

    private static Brush Res(string key) => (Brush)Application.Current.Resources[key];
}
