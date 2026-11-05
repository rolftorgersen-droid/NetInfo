using System.Diagnostics;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Navigation;
using NetInfo.Infrastructure;
using NetInfo.Services;

namespace NetInfo.Views;

public partial class DevicesView : UserControl
{
    public sealed record Row(string Icon, string Kind, string Name, string Ip, string Mac, string Vendor, string Ping,
        string Services, Uri? WebUri, bool HasWeb, string? Model, Visibility ModelVisibility);

    private CancellationTokenSource? _cts;
    private IReadOnlyList<LanDevice> _devices = [];

    public DevicesView()
    {
        InitializeComponent();
        VendorCheck.IsChecked = AppSettings.Current.OnlineVendorLookup;
        if (OuiDatabase.IsAvailable) VendorCheck.Content = "Slå upp okända tillverkare online (de flesta finns i den inbyggda listan)";
        Loaded += (_, _) => ShowRange();
        Unloaded += (_, _) => _cts?.Cancel();
    }

    private void VendorCheck_Click(object sender, RoutedEventArgs e)
    {
        AppSettings.Current.OnlineVendorLookup = VendorCheck.IsChecked == true;
        AppSettings.Current.Save();
    }

    private void ShowRange()
    {
        var r = DeviceScanService.GetLocalRange();
        NetText.Text = r?.Cidr ?? "–";
        NetSub.Text = r is null ? "Inget nätverk hittades" : $"{r.AdapterName} · din adress {r.Self}";
    }

    private async void Scan_Click(object sender, RoutedEventArgs e)
    {
        if (_cts is not null) { _cts.Cancel(); return; }

        var range = DeviceScanService.GetLocalRange();
        if (range is null)
        {
            EmptyText.Text = "Datorn är inte ansluten till något lokalt nätverk.";
            return;
        }
        ShowRange();

        _cts = new CancellationTokenSource();
        ScanButton.Content = "Avbryt";
        CopyButton.IsEnabled = false;
        ProgressCard.Visibility = Visibility.Visible;
        ProgressText.Text = $"Söker igenom {range.Cidr}…";
        Progress.Value = 0;
        var live = new List<LanDevice>();
        List.ItemsSource = null;
        EmptyText.Visibility = Visibility.Collapsed;

        var progress = new Progress<(int Done, int Total, LanDevice? Found)>(p =>
        {
            Progress.Value = p.Total == 0 ? 0 : (double)p.Done / p.Total;
            ProgressCount.Text = $"{p.Done} av {p.Total} adresser";
            if (p.Found is not null && live.All(d => d.Ip != p.Found.Ip))
            {
                live.Add(p.Found);
                CountText.Text = live.Count.ToString();
                List.ItemsSource = live.OrderBy(d => Version.Parse(d.Ip)).Select(ToRow).ToList();
            }
            if (p.Done >= p.Total) ProgressText.Text = "Hämtar namn, tillverkare och typ…";
        });

        try
        {
            _devices = await DeviceScanService.ScanAsync(range, IdentifyCheck.IsChecked == true, VendorCheck.IsChecked == true, progress, _cts.Token);
            List.ItemsSource = _devices.Select(ToRow).ToList();
            CountText.Text = _devices.Count.ToString();
            int random = _devices.Count(d => d.RandomMac);
            CountSub.Text = random > 0 ? $"varav {random} med privat (slumpad) MAC" : "svarade på ping eller ARP";
            var gw = _devices.FirstOrDefault(d => d.IsGateway);
            RouterText.Text = gw?.Ip ?? range.Gateway?.ToString() ?? "–";
            RouterSub.Text = gw is null ? "" : string.Join(" · ", new[] { gw.Model ?? gw.Vendor, gw.HostName }.Where(s => !string.IsNullOrEmpty(s)).Distinct());
            EmptyText.Visibility = _devices.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            EmptyText.Text = "Inga enheter hittades.";
            CopyButton.IsEnabled = _devices.Count > 0;
        }
        catch (OperationCanceledException)
        {
            ProgressText.Text = "Avbrutet.";
        }
        finally
        {
            _cts?.Dispose();
            _cts = null;
            ScanButton.Content = "Sök enheter";
            ProgressCard.Visibility = Visibility.Collapsed;
        }
    }

    private static Row ToRow(LanDevice d)
    {
        Uri? uri = d.WebUrl is not null && Uri.TryCreate(d.WebUrl, UriKind.Absolute, out var u) ? u : null;
        var services = d.OpenPorts.Select(p => p switch
        {
            22 => "SSH", 53 => "DNS", 80 => "Webb", 443 => "Webb (S)", 445 => "Fildelning", 515 or 631 or 9100 => "Utskrift",
            548 => "AFP", 554 => "Video (RTSP)", 1900 => "UPnP", 3389 => "Fjärrskrivbord", 5000 => "NAS/UPnP",
            8009 => "Cast", 8080 => "Webb (alt)", 62078 => "iOS-synk", _ => p.ToString(),
        }).Distinct();
        string? model = d.Model is { Length: > 0 } m && !string.Equals(m, d.HostName, StringComparison.OrdinalIgnoreCase) ? m : null;
        return new Row(IconFor(d.Kind), d.Kind,
            d.HostName ?? (d.IsSelf ? Environment.MachineName : "–"),
            d.Ip, d.Mac,
            d.Vendor ?? (d.RandomMac ? "Privat MAC" : "–"),
            d.IsSelf ? "–" : Format.Ms(d.PingMs),
            string.Join(", ", services), uri, uri is not null, model,
            model is null ? Visibility.Collapsed : Visibility.Visible);
    }

    private static string IconFor(string kind) => kind switch
    {
        "Router" or "Nätverksutrustning" => "",
        "Den här datorn" or "Windows-dator" or "Mac" => "",
        "Skrivare" => "",
        "iPhone/iPad" or "Mobil" or "Mobil/surfplatta (privat MAC)" or "Apple-enhet" => "",
        "Chromecast/Google" or "TV/mediaspelare" => "",
        "Kamera" => "",
        "NAS" => "",
        "Högtalare (Sonos)" => "",
        "Smart hem" or "Raspberry Pi" => "",
        _ => "",
    };

    private void Link_RequestNavigate(object sender, RequestNavigateEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true }); }
        catch { /* ingen webbläsare */ }
        e.Handled = true;
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"{AppInfo.Name} {AppInfo.DisplayVersion} – enheter i nätet {DateTime.Now:yyyy-MM-dd HH:mm}");
        sb.AppendLine("IP\tMAC\tNamn\tTillverkare\tTyp\tPortar");
        foreach (var d in _devices)
            sb.AppendLine($"{d.Ip}\t{d.Mac}\t{d.HostName}\t{d.Vendor}\t{d.Kind}\t{string.Join(",", d.OpenPorts)}");
        try { Clipboard.SetText(sb.ToString()); } catch { /* urklipp låst */ }
    }
}
