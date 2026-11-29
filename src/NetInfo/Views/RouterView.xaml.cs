using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NetInfo.Infrastructure;
using NetInfo.Services;
using NetInfo.Services.Asus;

namespace NetInfo.Views;

/// <summary>VPN Fusion på en ASUS-router: på/av, enheter via VPN och hastighet med/utan VPN.</summary>
public partial class RouterView : UserControl
{
    public sealed class DeviceItem
    {
        public required string Ip { get; init; }
        public required string Name { get; init; }
        public required string Mac { get; init; }
        public bool Online { get; init; }
        public bool ViaVpn { get; set; }
        public string OnlineText => Online ? "Ansluten" : "Inte ansluten just nu";
    }

    private List<DeviceItem> _devices = [];
    private AsusVpnState? _state;
    private bool _busy;
    private bool _started;

    public RouterView()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            if (_started) return;
            _started = true;
            LoadLogin();
            var routerTask = LoadRouterInfoAsync();
            if (AsusVpnService.IsConfigured)
            {
                await RefreshStateAsync();
                await LoadDevicesAsync();
            }
            else
            {
                StateText.Text = "Fyll i routerns inloggning längst ner";
            }
            await routerTask;
        };
    }

    /// <summary>Modell och adresser för routern (alla märken, via UPnP). Visar VPN-delen bara för ASUS.</summary>
    private async Task LoadRouterInfoAsync()
    {
        var gw = NetworkInfoService.GetDefaultGateway();
        GatewayText.Text = gw ?? "Ingen router hittades";
        UpnpDevice? dev = null;
        try { dev = await UpnpService.FindGatewayAsync(gw); } catch { /* UPnP avstängt */ }

        ModelText.Text = dev?.Model is { Length: > 0 } m ? m : dev?.FriendlyName ?? "Okänd (UPnP är avstängt i routern)";
        WanText.Text = "–";
        if (dev is not null)
        {
            try
            {
                var wan = await UpnpService.GetExternalIpAsync(dev);
                WanText.Text = string.IsNullOrEmpty(wan) ? "–" : wan;
            }
            catch { /* inte kritiskt */ }
        }

        bool? asus = dev is null ? null
            : $"{dev.Manufacturer} {dev.Model} {dev.FriendlyName}".Contains("ASUS", StringComparison.OrdinalIgnoreCase);
        bool show = AsusVpnService.IsConfigured || asus != false;
        AsusPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        ShowAsusButton.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        IntroText.Text = asus switch
        {
            true when !AsusVpnService.IsConfigured =>
                "Din router är en ASUS. Fyll i inloggningen längst ner, så kan NetInfo styra VPN Fusion: slå på och av, välja enheter och jämföra hastigheten.",
            false when !AsusVpnService.IsConfigured =>
                "Information om din router. Styrning av VPN finns för ASUS-routrar (VPN Fusion) – din router verkar vara av ett annat märke.",
            _ => IntroText.Text,
        };
    }

    private void ShowAsus_Click(object sender, RoutedEventArgs e)
    {
        AsusPanel.Visibility = Visibility.Visible;
        ShowAsusButton.Visibility = Visibility.Collapsed;
    }

    // ------------------------------------------------------------------ VPN på/av

    private void SetBusy(bool busy, string? text = null)
    {
        _busy = busy;
        ToggleButton.IsEnabled = !busy;
        RefreshButton.IsEnabled = !busy;
        CompareButton.IsEnabled = !busy;
        DevicesSaveButton.IsEnabled = !busy && _devices.Count > 0;
        DevicesLoadButton.IsEnabled = !busy;
        VpnBusy.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        if (text is not null) StateText.Text = text;
    }

    private void ShowState(AsusVpnState s)
    {
        _state = s;
        ProfileText.Text = $"PROFIL: {s.Profile.ToUpperInvariant()}";
        StateText.Text = s.Text;
        WhenText.Text = $"Kontrollerat {DateTime.Now:HH:mm:ss}  ·  routern: {s.Raw}";
        StateCircle.Fill = (Brush)FindResource(
            s.Connected ? "GoodBrush" : s.Failed ? "BadBrush" : s.Connecting ? "WarnBrush" : "Surface2Brush");
        ToggleButton.Content = s.Active ? "Slå av VPN" : "Slå på VPN";
    }

    private void ShowError(Exception ex)
    {
        StateText.Text = ex is RouterException ? ex.Message : "Något gick fel: " + ex.Message;
        StateCircle.Fill = (Brush)FindResource("BadBrush");
    }

    private async Task RefreshStateAsync()
    {
        if (_busy) return;
        SetBusy(true);
        try { ShowState(await AsusVpnService.GetStateAsync()); }
        catch (Exception ex) { ShowError(ex); }
        finally { SetBusy(false); }
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshStateAsync();

    private async void Toggle_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        bool on = _state is not { Active: true };
        SetBusy(true, on ? "Slår på VPN …" : "Slår av VPN …");
        try
        {
            ShowState(await AsusVpnService.SetAsync(on, new Progress<string>(t => StateText.Text = t)));
        }
        catch (Exception ex) { ShowError(ex); }
        finally { SetBusy(false); }
    }

    private void OpenRouter_Click(object sender, RoutedEventArgs e)
    {
        var a = AppSettings.Current.AsusAddress.Trim();
        if (a.Length == 0 && NetworkInfoService.GetDefaultGateway() is { } gw) a = $"http://{gw}/";
        if (a.Length > 0) Native.Open(a);
    }

    // ------------------------------------------------------------------ Jämför hastighet

    private async void Compare_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (!AsusVpnService.IsConfigured)
        {
            CompareText.Text = "Fyll i routerns inloggning längst ner först.";
            return;
        }
        SetBusy(true);
        CompareProgress.Value = 0;
        CompareProgress.Visibility = Visibility.Visible;
        CompareTable.Visibility = Visibility.Collapsed;
        bool? wasOn = null;
        try
        {
            CompareText.Text = "Läser av VPN …";
            var start = await AsusVpnService.GetStateAsync();
            ShowState(start);
            wasOn = start.Active;

            // 1) Med VPN
            if (!start.Connected)
            {
                CompareText.Text = "Slår på VPN …";
                ShowState(await AsusVpnService.SetAsync(true, new Progress<string>(t => CompareText.Text = t)));
            }
            await Task.Delay(2000);
            var withVpn = await MeasureAsync("Mäter med VPN", 0.05, 0.5);

            // 2) Utan VPN
            CompareText.Text = "Slår av VPN …";
            ShowState(await AsusVpnService.SetAsync(false, new Progress<string>(t => CompareText.Text = t)));
            await Task.Delay(2000);
            var direct = await MeasureAsync("Mäter utan VPN", 0.55, 0.95);

            // 3) Tillbaka som det var
            if (wasOn == true)
            {
                CompareText.Text = "Slår på VPN igen …";
                ShowState(await AsusVpnService.SetAsync(true, new Progress<string>(t => CompareText.Text = t)));
            }
            wasOn = null; // återställt
            CompareProgress.Value = 1;
            ShowComparison(withVpn, direct);
            CompareText.Text = $"Klart {DateTime.Now:HH:mm}. VPN är {(start.Active ? "påslaget" : "avslaget")} igen, som före mätningen.";
        }
        catch (Exception ex)
        {
            CompareText.Text = (ex is RouterException ? ex.Message : "Mätningen avbröts: " + ex.Message);
        }
        finally
        {
            // Försök återställa om något gick fel på vägen.
            if (wasOn is bool restore)
            {
                try { ShowState(await AsusVpnService.SetAsync(restore)); }
                catch { CompareText.Text += " VPN kunde inte återställas – kontrollera läget ovan."; }
            }
            CompareProgress.Visibility = Visibility.Collapsed;
            SetBusy(false);
        }
    }

    private async Task<SpeedResult> MeasureAsync(string label, double from, double to)
    {
        var service = new SpeedTestService
        {
            DownloadDuration = TimeSpan.FromSeconds(8),
            UploadDuration = TimeSpan.FromSeconds(6),
        };
        var progress = new Progress<SpeedProgress>(p =>
        {
            CompareProgress.Value = from + (to - from) * Math.Clamp(p.Fraction, 0, 1);
            var phase = p.Phase switch
            {
                SpeedPhase.Download => $"nedladdning {Format.Mbps(p.Mbps)} Mbit/s",
                SpeedPhase.Upload => $"uppladdning {Format.Mbps(p.Mbps)} Mbit/s",
                _ => "ansluter",
            };
            CompareText.Text = $"{label} – {phase} …";
        });
        return await service.RunAsync(progress, CancellationToken.None);
    }

    private void ShowComparison(SpeedResult vpn, SpeedResult direct)
    {
        VpnDown.Text = $"{Format.Mbps(vpn.DownloadMbps)} Mbit/s";
        VpnUp.Text = $"{Format.Mbps(vpn.UploadMbps)} Mbit/s";
        VpnPing.Text = Format.Ms(vpn.PingMs);
        VpnIsp.Text = vpn.Isp ?? "";
        DirectDown.Text = $"{Format.Mbps(direct.DownloadMbps)} Mbit/s";
        DirectUp.Text = $"{Format.Mbps(direct.UploadMbps)} Mbit/s";
        DirectPing.Text = Format.Ms(direct.PingMs);
        DirectIsp.Text = direct.Isp ?? "";

        string verdict;
        bool sameRoute = !string.IsNullOrEmpty(vpn.Isp) && vpn.Isp == direct.Isp
                         || !string.IsNullOrEmpty(vpn.PublicIp) && vpn.PublicIp == direct.PublicIp;
        if (sameRoute)
        {
            verdict = "Båda mätningarna gick samma väg (samma operatör/IP) – den här datorn går troligen inte via VPN. " +
                      "Bocka i den under Enheter via VPN nedan, spara och mät igen.";
        }
        else if (direct.DownloadMbps > 0)
        {
            double share = vpn.DownloadMbps / direct.DownloadMbps;
            verdict = share >= 0.8
                ? $"VPN kostar lite: {share:P0} av hastigheten finns kvar."
                : $"VPN är flaskhalsen: med VPN får du {share:P0} av hastigheten utan. " +
                  "Det beror oftast på routerns processor (krypteringen) eller på VPN-servern. " +
                  "Låt bara de enheter som behöver det gå via VPN, eller prova en närmare server hos VPN-leverantören.";
        }
        else verdict = "";
        CompareVerdict.Text = verdict;
        CompareTable.Visibility = Visibility.Visible;
    }

    // ------------------------------------------------------------------ Enheter

    private async void DevicesLoad_Click(object sender, RoutedEventArgs e) => await LoadDevicesAsync();

    private async Task LoadDevicesAsync()
    {
        if (!AsusVpnService.IsConfigured)
        {
            DevicesText.Text = "Fyll i routerns inloggning längst ner först.";
            return;
        }
        if (_busy) return;
        SetBusy(true);
        DevicesText.Text = "Hämtar enheter från routern …";
        try
        {
            var (rows, profile) = await AsusVpnService.LoadDevicesAsync();
            _devices = rows
                .OrderByDescending(r => r.ViaVpn).ThenByDescending(r => r.Online).ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(r => new DeviceItem { Ip = r.Ip, Name = r.Name, Mac = r.Mac, Online = r.Online, ViaVpn = r.ViaVpn })
                .ToList();
            DevicesList.ItemsSource = _devices;
            DevicesText.Text = $"{_devices.Count} enheter, {_devices.Count(d => d.ViaVpn)} via VPN-profilen \"{profile}\".";
        }
        catch (Exception ex) { DevicesText.Text = ex is RouterException ? ex.Message : "Kunde inte hämta enheterna: " + ex.Message; }
        finally { SetBusy(false); }
    }

    private async void DevicesSave_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var ips = _devices.Where(d => d.ViaVpn).Select(d => d.Ip).ToList();
        SetBusy(true);
        DevicesText.Text = "Sparar i routern …";
        try
        {
            await AsusVpnService.SaveDevicesAsync(ips);
            DevicesText.Text = ips.Count == 0
                ? "Sparat – ingen enhet går via VPN nu."
                : $"Sparat – {ips.Count} enhet{(ips.Count == 1 ? "" : "er")} går via VPN.";
        }
        catch (Exception ex) { DevicesText.Text = ex is RouterException ? ex.Message : "Kunde inte spara: " + ex.Message; }
        finally { SetBusy(false); }
    }

    // ------------------------------------------------------------------ Inloggning

    private void LoadLogin()
    {
        var s = AppSettings.Current;
        AddressBox.Text = AsusVpnService.Address;
        UserBox.Text = s.AsusUser;
        ProfileBox.Text = s.AsusProfile;
        PasswordBox.Password = "";
    }

    private async void SaveLogin_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var s = AppSettings.Current;
        var address = AddressBox.Text.Trim();
        var user = UserBox.Text.Trim();
        string password = PasswordBox.Password;
        if (password.Length == 0 && s.AsusProtectedPassword.Length > 0)
        {
            try { password = Dpapi.Unprotect(s.AsusProtectedPassword); } catch { password = ""; }
        }
        if (address.Length == 0 || user.Length == 0 || password.Length == 0)
        {
            LoginText.Text = "Fyll i adress, användarnamn och lösenord.";
            return;
        }
        SetBusy(true);
        LoginText.Text = "Loggar in på routern …";
        try
        {
            var profiles = await AsusVpnService.TestAsync(address, user, password);
            s.AsusAddress = address;
            s.AsusUser = user;
            s.AsusProtectedPassword = Dpapi.Protect(password);
            var current = ProfileBox.Text.Trim();
            ProfileBox.Items.Clear();
            foreach (var p in profiles) ProfileBox.Items.Add(p);
            s.AsusProfile = profiles.FirstOrDefault(p => string.Equals(p, current, StringComparison.OrdinalIgnoreCase))
                            ?? profiles.FirstOrDefault() ?? "";
            ProfileBox.Text = s.AsusProfile;
            s.Save();
            PasswordBox.Password = "";
            LoginText.Text = profiles.Count == 0
                ? "Inloggningen fungerar, men det finns ingen profil i VPN Fusion."
                : $"Det fungerar! Sparat – {profiles.Count} profil{(profiles.Count == 1 ? "" : "er")} i VPN Fusion.";
        }
        catch (Exception ex)
        {
            LoginText.Text = ex is RouterException ? ex.Message : "Kunde inte nå routern: " + ex.Message;
            SetBusy(false);
            return;
        }
        SetBusy(false);
        await RefreshStateAsync();
        await LoadDevicesAsync();
    }
}
