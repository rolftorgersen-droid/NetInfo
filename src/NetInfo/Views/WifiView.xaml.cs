using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using NetInfo.Infrastructure;
using NetInfo.Services;

namespace NetInfo.Views;

public partial class WifiView : UserControl
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly ObservableCollection<double?> _values = [];
    private readonly List<int> _rssi = [];
    private bool _busy, _paused;
    private string? _lastBssid;

    public WifiView()
    {
        InitializeComponent();
        Graph.Values = _values;
        _timer.Tick += async (_, _) => await TickAsync();
        Loaded += async (_, _) => { if (!_paused) _timer.Start(); await TickAsync(); };
        Unloaded += (_, _) => _timer.Stop();
    }

    private void Pause_Click(object sender, RoutedEventArgs e)
    {
        _paused = !_paused;
        PauseButton.Content = _paused ? "Fortsätt" : "Pausa";
        if (_paused) _timer.Stop(); else _timer.Start();
    }

    private async void Location_Click(object sender, RoutedEventArgs e)
    {
        await LocationAccess.EnsureAsync();
        await TickAsync();
    }

    private async Task TickAsync()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            var interfaces = await Task.Run(WlanService.GetInterfaces);
            WifiConnection? w;
            try
            {
                w = await Task.Run(WlanService.GetCurrentConnection);
                AccessCard.Visibility = Visibility.Collapsed;
            }
            catch (WifiAccessDeniedException)
            {
                WifiPanel.Visibility = Visibility.Collapsed;
                NoWifiCard.Visibility = Visibility.Collapsed;
                AccessCard.Visibility = Visibility.Visible;
                return;
            }
            if (w is null)
            {
                WifiPanel.Visibility = Visibility.Collapsed;
                NoWifiCard.Visibility = Visibility.Visible;
                NoWifiText.Text = interfaces.Count == 0
                    ? "Datorn har inget Wi-Fi-kort (eller så är tjänsten WLAN AutoConfig avstängd). Är du ansluten med kabel visas länkhastigheten under Översikt."
                    : "Wi-Fi-kortet är inte anslutet till något nätverk just nu. Se Närliggande nät för att se vilka nät som finns.";
                return;
            }
            WifiPanel.Visibility = Visibility.Visible;
            NoWifiCard.Visibility = Visibility.Collapsed;

            _lastBssid = w.Bssid;

            _values.Add(w.Rssi + 100.0);
            while (_values.Count > 120) _values.RemoveAt(0);
            _rssi.Add(w.Rssi);
            if (_rssi.Count > 120) _rssi.RemoveAt(0);

            RssiText.Text = w.Rssi.ToString();
            Bars.Bars = WlanService.RssiBars(w.Rssi);
            RssiWord.Text = WlanService.RssiText(w.Rssi) + " signal";
            RssiWord.Foreground = Res(w.Rssi >= -55 ? "GoodBrush" : w.Rssi >= -67 ? "AccentBrush" : w.Rssi >= -75 ? "WarnBrush" : "BadBrush");
            QualityText.Text = $"Signalkvalitet {w.SignalQuality} %" + (w.RssiIsEstimated ? " · dBm uppskattat" : "");
            SsidText.Text = w.Ssid;
            StatsText.Text = $"min {_rssi.Min()} · snitt {_rssi.Average():0} · max {_rssi.Max()} dBm";

            LocationHint.Visibility = w.Channel == 0 ? Visibility.Visible : Visibility.Collapsed;
            FillDetails(w);
        }
        finally { _busy = false; }
    }

    private void FillDetails(WifiConnection w)
    {
        var rows = new (string, string)[]
        {
            ("Nätverksnamn (SSID)", w.Ssid), ("Åtkomstpunkt (BSSID)", w.Bssid),
            ("Band", w.Band), ("Kanal", w.Channel > 0 ? $"{w.Channel} ({w.FrequencyMHz:0} MHz)" : "–"),
            ("Wi-Fi-standard", w.PhyType), ("Länkhastighet", $"{Format.Mbps(w.TxMbps)} sänd / {Format.Mbps(w.RxMbps)} mottag Mbit/s"),
            ("Säkerhet", w.Auth), ("Kryptering", w.Cipher),
            ("Profil", w.Profile), ("Wi-Fi-kort", w.InterfaceName),
        };
        var g = DetailsGrid;
        g.Children.Clear();
        g.RowDefinitions.Clear();
        for (int i = 0; i < rows.Length; i++)
        {
            int r = i / 2, c = (i % 2) * 2;
            if (g.RowDefinitions.Count <= r) g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var l = new TextBlock { Text = rows[i].Item1, Foreground = Res("MutedBrush"), Margin = new Thickness(0, 5, 8, 5) };
            var v = new TextBlock { Text = rows[i].Item2, Style = (Style)FindResource("Mono"), Margin = new Thickness(0, 5, 12, 5), TextWrapping = TextWrapping.Wrap };
            Grid.SetRow(l, r); Grid.SetColumn(l, c);
            Grid.SetRow(v, r); Grid.SetColumn(v, c + 1);
            g.Children.Add(l); g.Children.Add(v);
        }
    }

    private static Brush Res(string key) => (Brush)Application.Current.Resources[key];
}
