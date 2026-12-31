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
        if (OuiDatabase.IsAvailable) VendorCheck.Content = L.T("Slå upp okända tillverkare online (de flesta finns i den inbyggda listan)", "Look up unknown manufacturers online (most are in the built-in list)");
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
        NetSub.Text = r is null ? L.T("Inget nätverk hittades", "No network found") : L.T($"{r.AdapterName} · din adress {r.Self}", $"{r.AdapterName} · your address {r.Self}");
    }

    private async void Scan_Click(object sender, RoutedEventArgs e)
    {
        if (_cts is not null) { _cts.Cancel(); return; }

        var range = DeviceScanService.GetLocalRange();
        if (range is null)
        {
            EmptyText.Text = L.T("Datorn är inte ansluten till något lokalt nätverk.", "The computer is not connected to a local network.");
            return;
        }
        ShowRange();

        _cts = new CancellationTokenSource();
        ScanButton.Content = L.T("Avbryt", "Cancel");
        CopyButton.IsEnabled = false;
        ProgressCard.Visibility = Visibility.Visible;
        ProgressText.Text = L.T($"Söker igenom {range.Cidr}…", $"Scanning {range.Cidr}…");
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
            ProgressCount.Text = L.T($"{p.Done} av {p.Total} adresser", $"{p.Done} of {p.Total} addresses");
            if (p.Found is not null && live.All(d => d.Ip != p.Found.Ip))
            {
                live.Add(p.Found);
                CountText.Text = live.Count.ToString();
                List.ItemsSource = live.OrderBy(d => Version.Parse(d.Ip)).Select(ToRow).ToList();
            }
            if (p.Done >= p.Total) ProgressText.Text = L.T("Hämtar namn, tillverkare och typ…", "Getting names, manufacturers and types…");
        });

        try
        {
            _devices = await DeviceScanService.ScanAsync(range, IdentifyCheck.IsChecked == true, VendorCheck.IsChecked == true, progress, _cts.Token);
            await CompareWithEarlierAsync();
            ShowList();
            CountText.Text = _devices.Count.ToString();
            int random = _devices.Count(d => d.RandomMac);
            CountSub.Text = random > 0 ? L.T($"varav {random} med privat (slumpad) MAC", $"{random} of them with a private (random) MAC") : L.T("svarade på ping eller ARP", "responded to ping or ARP");
            var gw = _devices.FirstOrDefault(d => d.IsGateway);
            RouterText.Text = gw?.Ip ?? range.Gateway?.ToString() ?? "–";
            RouterSub.Text = gw is null ? "" : string.Join(" · ", new[] { gw.Model ?? gw.Vendor, gw.HostName }.Where(s => !string.IsNullOrEmpty(s)).Distinct());
            EmptyText.Visibility = _devices.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            EmptyText.Text = L.T("Inga enheter hittades.", "No devices found.");
            CopyButton.IsEnabled = _devices.Count > 0;
        }
        catch (OperationCanceledException)
        {
            ProgressText.Text = L.T("Avbrutet.", "Canceled.");
        }
        finally
        {
            _cts?.Dispose();
            _cts = null;
            ScanButton.Content = L.T("Sök enheter", "Find devices");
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
            : s.HostName ?? (s.Vendor is { Length: > 0 } v ? $"{DeviceScanService.KindText(s.Kind)} ({v})" : $"{DeviceScanService.KindText(s.Kind)} {s.Ip}");

        if (r.FirstScan)
        {
            ChangeIcon.Text = "\uE946";
            ChangeTitle.Text = L.T("Första sökningen i det här nätet", "First scan of this network");
            ChangeText.Text = L.T("NetInfo kommer ihåg enheterna. Nästa gång markeras nya enheter med NY, och du ser vilka som inte svarade.", "NetInfo remembers the devices. Next time, new devices are marked NEW, and you can see which ones did not respond.");
        }
        else
        {
            var when = r.PreviousScan is { } p ? $" ({p:d MMM HH:mm})" : "";
            ChangeIcon.Text = _new.Count > 0 ? "\uE7BA" : "\uE73E";
            ChangeTitle.Text = _new.Count switch
            {
                0 => L.T($"Inga nya enheter sedan förra sökningen{when}", $"No new devices since the last scan{when}"),
                1 => L.T($"1 ny enhet sedan förra sökningen{when}", $"1 new device since the last scan{when}"),
                _ => L.T($"{_new.Count} nya enheter sedan förra sökningen{when}", $"{_new.Count} new devices since the last scan{when}"),
            };
            var parts = new List<string>();
            if (_new.Count > 0)
                parts.Add(L.T("Känner du inte igen en ny enhet kan det vara en gäst, en ny pryl – eller någon som inte ska vara i nätet. Byt då Wi-Fi-lösenordet i routern.", "If you do not recognize a new device, it may be a guest, a new gadget – or someone who should not be on the network. In that case, change the Wi-Fi password in the router."));
            if (r.Missing.Count > 0)
            {
                var names = r.Missing.Take(6).Select(Name).ToList();
                var more = r.Missing.Count > 6 ? L.T($" och {r.Missing.Count - 6} till", $" and {r.Missing.Count - 6} more") : "";
                parts.Add(L.T($"Svarade inte nu: {string.Join(", ", names)}{more}. De kan vara avstängda, sova eller vara borta från hemmet.", $"Did not respond now: {string.Join(", ", names)}{more}. They may be turned off, asleep or away from home."));
            }
            if (parts.Count == 0) parts.Add(L.T("Alla enheter som NetInfo känner till svarade.", "All devices known to NetInfo responded."));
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
            ? L.T("Den här enheten använder en privat (slumpad) MAC-adress. Byter den adress följer namnet inte med.", "This device uses a private (random) MAC address. If it changes its address, the name does not follow.")
            : L.T($"Namnet sparas för MAC-adressen {d.Mac} och syns även i NetLens, NatVakt och NetTester. Lämna tomt för att ta bort det.", $"The name is saved for the MAC address {d.Mac} and is also shown in NetLens. Leave empty to remove it.");
        var name = TextPrompt.Show(L.T("Eget namn", "Custom name"), L.T($"Vad ska {d.HostName ?? d.Ip} heta?", $"What should {d.HostName ?? d.Ip} be called?"), current ?? d.HostName ?? "", hint);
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
            22 => "SSH", 53 => "DNS", 80 => L.T("Webb", "Web"), 443 => L.T("Webb (S)", "Web (S)"), 445 => L.T("Fildelning", "File sharing"), 515 or 631 or 9100 => L.T("Utskrift", "Printing"),
            548 => "AFP", 554 => "Video (RTSP)", 1900 => "UPnP", 3389 => L.T("Fjärrskrivbord", "Remote Desktop"), 5000 => "NAS/UPnP",
            8009 => "Cast", 8080 => L.T("Webb (alt)", "Web (alt)"), 62078 => L.T("iOS-synk", "iOS sync"), _ => p.ToString(),
        }).Distinct();
        string? model = d.Model is { Length: > 0 } m && !string.Equals(m, d.HostName, StringComparison.OrdinalIgnoreCase) ? m : null;
        var key = SharedNames.Normalize(d.Mac);
        string? custom = d.Mac.Length > 0 && _names.TryGetValue(key, out var n) ? n : null;
        string original = d.HostName ?? (d.IsSelf ? Environment.MachineName : "–");
        if (custom is not null && original != "–" && !string.Equals(custom, original, StringComparison.CurrentCultureIgnoreCase))
            model = model is null ? original : $"{original} · {model}";
        return new Row(IconFor(d.Kind), DeviceScanService.KindText(d.Kind),
            custom ?? original,
            d.Ip, d.Mac,
            d.Vendor ?? (d.RandomMac ? L.T("Privat MAC", "Private MAC") : "–"),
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
        sb.AppendLine(L.T($"{AppInfo.Name} {AppInfo.DisplayVersion} – enheter i nätet {DateTime.Now:yyyy-MM-dd HH:mm}", $"{AppInfo.Name} {AppInfo.DisplayVersion} – devices on the network {DateTime.Now:yyyy-MM-dd HH:mm}"));
        sb.AppendLine(L.T("IP\tMAC\tNamn\tEget namn\tTillverkare\tTyp\tPortar", "IP\tMAC\tName\tCustom name\tManufacturer\tType\tPorts"));
        foreach (var d in _devices)
        {
            _names.TryGetValue(SharedNames.Normalize(d.Mac), out var custom);
            sb.AppendLine($"{d.Ip}\t{d.Mac}\t{d.HostName}\t{custom}\t{d.Vendor}\t{DeviceScanService.KindText(d.Kind)}\t{string.Join(",", d.OpenPorts)}");
        }
        try { Clipboard.SetText(sb.ToString()); } catch { /* urklipp låst */ }
    }
}
