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
        string Services, Uri? WebUri, bool HasWeb, string? Model, Visibility ModelVisibility,
        Visibility NewVisibility, Visibility RenameVisibility, LanDevice Device);

    private CancellationTokenSource? _cts;
    private IReadOnlyList<LanDevice> _devices = [];
    private Dictionary<string, string> _names = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string> _new = new(StringComparer.OrdinalIgnoreCase);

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
        _names = SharedNames.ReadAll();
        _new.Clear();
        ChangeCard.Visibility = Visibility.Collapsed;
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
            await CompareWithEarlierAsync();
            ShowList();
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

    /// <summary>Jämför med tidigare sökningar i samma nät: vilka enheter är nya och vilka svarade inte?</summary>
    private async Task CompareWithEarlierAsync()
    {
        var id = await Task.Run(NetworkIdentity.Current);
        if (id is null) return;
        var r = SeenDevices.Record(id.Key, _devices);
        _new = r.NewMacs;

        string Name(SeenDevice s) =>
            _names.TryGetValue(SharedNames.Normalize(s.Mac), out var n) ? n
            : s.HostName ?? (s.Vendor is { Length: > 0 } v ? $"{s.Kind} ({v})" : $"{s.Kind} {s.Ip}");

        if (r.FirstScan)
        {
            ChangeIcon.Text = "\uE946";
            ChangeTitle.Text = "Första sökningen i det här nätet";
            ChangeText.Text = "NetInfo kommer ihåg enheterna. Nästa gång markeras nya enheter med NY, och du ser vilka som inte svarade.";
        }
        else
        {
            var when = r.PreviousScan is { } p ? $" ({p:d MMM HH:mm})" : "";
            ChangeIcon.Text = _new.Count > 0 ? "\uE7BA" : "\uE73E";
            ChangeTitle.Text = _new.Count switch
            {
                0 => $"Inga nya enheter sedan förra sökningen{when}",
                1 => $"1 ny enhet sedan förra sökningen{when}",
                _ => $"{_new.Count} nya enheter sedan förra sökningen{when}",
            };
            var parts = new List<string>();
            if (_new.Count > 0)
                parts.Add("Känner du inte igen en ny enhet kan det vara en gäst, en ny pryl – eller någon som inte ska vara i nätet. Byt då Wi-Fi-lösenordet i routern.");
            if (r.Missing.Count > 0)
            {
                var names = r.Missing.Take(6).Select(Name).ToList();
                var more = r.Missing.Count > 6 ? $" och {r.Missing.Count - 6} till" : "";
                parts.Add($"Svarade inte nu: {string.Join(", ", names)}{more}. De kan vara avstängda, sova eller vara borta från hemmet.");
            }
            if (parts.Count == 0) parts.Add("Alla enheter som NetInfo känner till svarade.");
            ChangeText.Text = string.Join("\n", parts);
        }
        ChangeIcon.Foreground = (System.Windows.Media.Brush)FindResource(_new.Count > 0 ? "WarnBrush" : "AccentBrush");
        ChangeCard.Visibility = Visibility.Visible;
    }

    private void ShowList() =>
        List.ItemsSource = _devices.OrderByDescending(d => _new.Contains(SharedNames.Normalize(d.Mac))).ThenBy(d => Version.Parse(d.Ip)).Select(ToRow).ToList();

    private void Rename_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: Row row }) return;
        var d = row.Device;
        var key = SharedNames.Normalize(d.Mac);
        _names.TryGetValue(key, out var current);
        var hint = d.RandomMac
            ? "Den här enheten använder en privat (slumpad) MAC-adress. Byter den adress följer namnet inte med."
            : $"Namnet sparas för MAC-adressen {d.Mac} och syns även i NetLens, NatVakt och NetTester. Lämna tomt för att ta bort det.";
        var name = TextPrompt.Show("Eget namn", $"Vad ska {d.HostName ?? d.Ip} heta?", current ?? d.HostName ?? "", hint);
        if (name is null) return;
        SharedNames.Set(d.Mac, name);
        _names = SharedNames.ReadAll();
        ShowList();
    }

    private Row ToRow(LanDevice d)
    {
        Uri? uri = d.WebUrl is not null && Uri.TryCreate(d.WebUrl, UriKind.Absolute, out var u) ? u : null;
        var services = d.OpenPorts.Select(p => p switch
        {
            22 => "SSH", 53 => "DNS", 80 => "Webb", 443 => "Webb (S)", 445 => "Fildelning", 515 or 631 or 9100 => "Utskrift",
            548 => "AFP", 554 => "Video (RTSP)", 1900 => "UPnP", 3389 => "Fjärrskrivbord", 5000 => "NAS/UPnP",
            8009 => "Cast", 8080 => "Webb (alt)", 62078 => "iOS-synk", _ => p.ToString(),
        }).Distinct();
        string? model = d.Model is { Length: > 0 } m && !string.Equals(m, d.HostName, StringComparison.OrdinalIgnoreCase) ? m : null;
        var key = SharedNames.Normalize(d.Mac);
        string? custom = d.Mac.Length > 0 && _names.TryGetValue(key, out var n) ? n : null;
        string original = d.HostName ?? (d.IsSelf ? Environment.MachineName : "–");
        if (custom is not null && original != "–" && !string.Equals(custom, original, StringComparison.CurrentCultureIgnoreCase))
            model = model is null ? original : $"{original} · {model}";
        return new Row(IconFor(d.Kind), d.Kind,
            custom ?? original,
            d.Ip, d.Mac,
            d.Vendor ?? (d.RandomMac ? "Privat MAC" : "–"),
            d.IsSelf ? "–" : Format.Ms(d.PingMs),
            string.Join(", ", services), uri, uri is not null, model,
            model is null ? Visibility.Collapsed : Visibility.Visible,
            _new.Contains(key) ? Visibility.Visible : Visibility.Collapsed,
            d.Mac.Length > 0 && !d.IsSelf ? Visibility.Visible : Visibility.Collapsed,
            d);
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
        sb.AppendLine("IP\tMAC\tNamn\tEget namn\tTillverkare\tTyp\tPortar");
        foreach (var d in _devices)
        {
            _names.TryGetValue(SharedNames.Normalize(d.Mac), out var custom);
            sb.AppendLine($"{d.Ip}\t{d.Mac}\t{d.HostName}\t{custom}\t{d.Vendor}\t{d.Kind}\t{string.Join(",", d.OpenPorts)}");
        }
        try { Clipboard.SetText(sb.ToString()); } catch { /* urklipp låst */ }
    }
}
