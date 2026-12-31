using System.Net.NetworkInformation;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NetInfo.Infrastructure;
using NetInfo.Services;

namespace NetInfo.Views;

public partial class OverviewView : UserControl
{
    public sealed record AdapterRow(
        string Name, string Description, string Type, string Speed, string Mac,
        string IPv4, string IPv6, string Gateway, string Dns, string Dhcp, Visibility PrimaryVisibility);

    private bool _busy;
    private DateTime _lastAutoRefresh;
    private string _report = "";

    public OverviewView()
    {
        InitializeComponent();
        Loaded += OverviewView_Loaded;
        Unloaded += (_, _) => NetworkChange.NetworkAddressChanged -= OnNetworkChanged;
    }

    private async void OverviewView_Loaded(object sender, RoutedEventArgs e)
    {
        NetworkChange.NetworkAddressChanged -= OnNetworkChanged;
        NetworkChange.NetworkAddressChanged += OnNetworkChanged;
        if (_report.Length == 0) await RefreshAsync();
    }

    private void OnNetworkChanged(object? sender, EventArgs e)
    {
        Dispatcher.InvokeAsync(async () =>
        {
            if ((DateTime.Now - _lastAutoRefresh).TotalSeconds < 3) return;
            _lastAutoRefresh = DateTime.Now;
            await Task.Delay(1500); // låt nätverket stabilisera sig
            await RefreshAsync();
        });
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshAsync();

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (_report.Length == 0) return;
        try
        {
            Clipboard.SetText(_report);
        }
        catch
        {
            // Urklipp kan vara låst av annat program.
        }
    }

    private async Task RefreshAsync()
    {
        if (_busy) return;
        _busy = true;
        RefreshButton.IsEnabled = false;
        try
        {
            // --- Lokala uppgifter (snabbt) ---
            var adapters = NetworkInfoService.GetAdapters();
            Adapters.ItemsSource = adapters.Select(ToRow).ToList();
            NoAdapters.Visibility = adapters.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            var primary = adapters.FirstOrDefault(a => a.IsPrimary) ?? adapters.FirstOrDefault();
            LocalIpText.Text = primary?.IPv4.FirstOrDefault()?.Split('/')[0] ?? "–";
            LocalSub.Text = primary is null ? "" : $"{primary.Type} · {primary.Name}";

            var gw = NetworkInfoService.GetDefaultGateway();
            GatewayText.Text = gw ?? L.T("Ingen", "None");
            GatewaySub.Text = gw is null ? L.T("Ingen router hittades", "No router found") : L.T("Mäter svarstid…", "Measuring response time…");

            OnlineText.Text = L.T("Kontrollerar…", "Checking…");
            OnlineDot.Fill = Res("MutedBrush");
            OnlineSub.Text = "";
            PublicIpText.Text = L.T("Hämtar…", "Loading…");
            IspText.Text = "";

            // --- Anslutning (Wi-Fi eller kabel) ---
            WifiConnection? wifi = null;
            bool denied = false;
            if (primary?.Type == "Wi-Fi")
            {
                var reading = await Task.Run(WlanService.ReadCurrentConnection);
                wifi = reading.Connection;
                denied = reading.AccessDenied;
            }
            ShowConnection(primary, wifi, denied);

            // Routerns modell och webbsida (UPnP) – i bakgrunden, det tar några sekunder.
            _routerUrl = gw is null ? null : $"http://{gw}/";
            RouterLink.IsEnabled = gw is not null;
            RouterModel.Visibility = Visibility.Collapsed;
            if (gw is not null) _ = ShowRouterModelAsync(gw);

            // --- Nätverksanrop parallellt ---
            var onlineTask = NetworkInfoService.HasInternetAsync();
            var publicTask = NetworkInfoService.GetPublicInfoAsync();
            var gwTask = gw is null ? Task.FromResult<PingResult?>(null)
                : PingService.PingAsync(gw, 1500).ContinueWith(t => t.IsCompletedSuccessfully ? t.Result : (PingResult?)null);

            await Task.WhenAll(onlineTask, publicTask, gwTask);

            bool online = onlineTask.Result;
            OnlineText.Text = online ? L.T("Ansluten", "Connected") : L.T("Ingen kontakt", "No connection");
            OnlineDot.Fill = Res(online ? "GoodBrush" : "BadBrush");
            OnlineSub.Text = online ? L.T("Internet nås utan problem", "The internet works without problems") : L.T("Kontrollera kabel/Wi-Fi och router", "Check the cable/Wi-Fi and the router");

            var pub = publicTask.Result;
            PublicIpText.Text = pub?.Ip ?? L.T("Okänd", "Unknown");
            IspText.Text = pub is null ? "" : string.Join(" · ", new[] { pub.Isp, pub.City }.Where(s => !string.IsNullOrEmpty(s)));

            var gp = gwTask.Result;
            if (gw is not null)
                GatewaySub.Text = gp is { Success: true } ? L.T($"Svarar på {Format.Ms(gp.Value.RoundtripMs)}", $"Responds in {Format.Ms(gp.Value.RoundtripMs)}") : L.T("Svarar inte på ping", "Does not respond to ping");

            _report = BuildReport(online, pub, gw, gp, adapters);
        }
        finally
        {
            RefreshButton.IsEnabled = true;
            _busy = false;
        }
    }

    private void Diagnose_Click(object sender, RoutedEventArgs e) => MainWindow.GoTo("Diagnosis");

    private string? _routerUrl;

    private async Task ShowRouterModelAsync(string gw)
    {
        try
        {
            var igd = await UpnpService.FindGatewayAsync(gw);
            if (igd is null) return;
            if (igd.Model is { Length: > 0 } m)
            {
                RouterModel.Text = m;
                RouterModel.ToolTip = string.Join("\n", new[] { igd.FriendlyName, igd.Manufacturer, igd.ModelName, igd.ModelNumber }
                    .Where(x => !string.IsNullOrWhiteSpace(x)).Distinct());
                RouterModel.Visibility = Visibility.Visible;
            }
            if (igd.PresentationUrl is { Length: > 0 } url && igd.Ip == gw) _routerUrl = url;
        }
        catch { /* UPnP avstängt */ }
    }

    private void RouterLink_Click(object sender, RoutedEventArgs e)
    {
        if (_routerUrl is not null) Infrastructure.Native.Open(_routerUrl);
    }

    private void ShowConnection(AdapterInfo? primary, WifiConnection? wifi, bool denied = false)
    {
        ConnFacts.Children.Clear();
        if (denied && primary is not null)
        {
            ConnLabel.Text = "WI-FI";
            ConnTitle.Text = L.T("Ansluten via Wi-Fi", "Connected via Wi-Fi");
            ConnSub.Text = L.T("Windows döljer signal och nätverksnamn tills platsåtkomst är tillåten – se Wi-Fi & signal.", "Windows hides the signal and network name until location access is allowed – see Wi-Fi & signal.");
            ConnBars.Bars = 0;
            Fact(L.T("Kort", "Adapter"), primary.Description);
            return;
        }
        if (primary is null)
        {
            ConnLabel.Text = L.T("ANSLUTNING", "CONNECTION");
            ConnTitle.Text = L.T("Inte ansluten", "Not connected");
            ConnSub.Text = L.T("Inget nätverkskort med router hittades.", "No network adapter with a router was found.");
            ConnBars.Bars = 0;
            return;
        }
        if (wifi is not null)
        {
            ConnLabel.Text = "WI-FI";
            ConnTitle.Text = wifi.Ssid;
            ConnSub.Text = $"{wifi.Rssi} dBm · {WlanService.RssiText(wifi.Rssi)} signal ({wifi.SignalQuality} %)";
            ConnBars.Bars = WlanService.RssiBars(wifi.Rssi);
            Fact("Band", Format.Band(wifi.Band));
            Fact(L.T("Kanal", "Channel"), wifi.Channel > 0 ? wifi.Channel.ToString() : "–");
            Fact("Standard", wifi.PhyType);
            Fact(L.T("Länk", "Link"), $"{Format.Mbps(wifi.TxMbps)} Mbit/s");
            Fact(L.T("Säkerhet", "Security"), wifi.Auth);
            return;
        }
        ConnLabel.Text = primary.Type.ToUpperInvariant();
        ConnTitle.Text = primary.Type.StartsWith("Ethernet") ? L.T($"Kabel · {Format.LinkSpeed(primary.SpeedBps)}", $"Cable · {Format.LinkSpeed(primary.SpeedBps)}") : primary.Type;
        ConnSub.Text = primary.Description;
        ConnBars.Bars = primary.SpeedBps >= 1_000_000_000 ? 4 : primary.SpeedBps >= 100_000_000 ? 2 : 1;
        Fact(L.T("Kort", "Adapter"), primary.Name);
        Fact("MAC", primary.Mac);
    }

    private void Fact(string label, string value)
    {
        var sp = new StackPanel { Margin = new Thickness(0, 0, 22, 4) };
        sp.Children.Add(new TextBlock { Text = label.ToUpperInvariant(), Style = (Style)FindResource("Label") });
        sp.Children.Add(new TextBlock { Text = value, FontSize = 13.5, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 2, 0, 0) });
        ConnFacts.Children.Add(sp);
    }

    private static AdapterRow ToRow(AdapterInfo a) => new(
        a.Name, a.Description, a.Type, Format.LinkSpeed(a.SpeedBps), a.Mac,
        a.IPv4.Count == 0 ? "–" : string.Join("\n", a.IPv4),
        a.IPv6.Count == 0 ? "–" : string.Join("\n", a.IPv6),
        a.Gateways.Count == 0 ? "–" : string.Join("\n", a.Gateways),
        a.DnsServers.Count == 0 ? "–" : string.Join("\n", a.DnsServers),
        a.Dhcp switch { true => L.T("Ja (automatisk)", "Yes (automatic)"), false => L.T("Nej (statisk)", "No (static)"), null => "–" },
        a.IsPrimary ? Visibility.Visible : Visibility.Collapsed);

    private static string BuildReport(bool online, PublicInfo? pub, string? gw, PingResult? gp, IReadOnlyList<AdapterInfo> adapters)
    {
        var sb = new StringBuilder();
        sb.AppendLine(L.T($"{AppInfo.Name} {AppInfo.DisplayVersion} – nätverksrapport {DateTime.Now:yyyy-MM-dd HH:mm}", $"{AppInfo.Name} {AppInfo.DisplayVersion} – network report {DateTime.Now:yyyy-MM-dd HH:mm}"));
        sb.AppendLine(new string('-', 60));
        sb.AppendLine(L.T($"Internet:      {(online ? "Ansluten" : "Ingen kontakt")}", $"Internet:      {(online ? "Connected" : "No connection")}"));
        sb.AppendLine(L.T($"Offentlig IP:  {pub?.Ip ?? "okänd"} {(pub?.Isp is null ? "" : $"({pub.Isp})")}", $"Public IP:     {pub?.Ip ?? "unknown"} {(pub?.Isp is null ? "" : $"({pub.Isp})")}"));
        sb.AppendLine(L.T($"Router:        {gw ?? "ingen"} {(gp is { Success: true } ? $"– {Format.Ms(gp.Value.RoundtripMs)}" : "")}", $"Router:        {gw ?? "none"} {(gp is { Success: true } ? $"– {Format.Ms(gp.Value.RoundtripMs)}" : "")}"));
        foreach (var a in adapters)
        {
            sb.AppendLine();
            sb.AppendLine($"[{a.Name}] {a.Type} – {a.Description}");
            sb.AppendLine(L.T($"  Hastighet: {Format.LinkSpeed(a.SpeedBps)}   MAC: {a.Mac}   DHCP: {a.Dhcp?.ToString() ?? "–"}", $"  Speed:     {Format.LinkSpeed(a.SpeedBps)}   MAC: {a.Mac}   DHCP: {a.Dhcp?.ToString() ?? "–"}"));
            sb.AppendLine($"  IPv4:      {string.Join(", ", a.IPv4)}");
            sb.AppendLine($"  IPv6:      {string.Join(", ", a.IPv6)}");
            sb.AppendLine($"  Gateway:   {string.Join(", ", a.Gateways)}");
            sb.AppendLine($"  DNS:       {string.Join(", ", a.DnsServers)}");
        }
        return sb.ToString();
    }

    private static Brush Res(string key) => (Brush)Application.Current.Resources[key];
}
