using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using NetInfo.Infrastructure;
using NetInfo.Services;
using NetInfo.Views;

namespace NetInfo;

public partial class MainWindow : Window
{
    private readonly Dictionary<string, FrameworkElement> _views = [];

    public MainWindow()
    {
        InitializeComponent();

        Title = $"{AppInfo.Name} {AppInfo.DisplayVersion}";
        VersionBadge.Text = AppInfo.DisplayVersion;
        VersionText.Text = AppInfo.Version;
        BuildText.Text = $"Byggd {AppInfo.BuildDate:yyyy-MM-dd}";

        SourceInitialized += (_, _) =>
        {
            // Fönstret får alltid plats på skärmen (även på små laptopskärmar med hög skalning).
            Native.FitAndCenter(this, 1240, 820);
            UseDarkTitleBar();
            TaskbarIcon.Apply(this);
        };
        // Sätt ikonen en gång till när fönstret visas, ifall WPF har skrivit över den.
        Loaded += (_, _) =>
        {
            TaskbarIcon.Apply(this);
            StartUpdateChecks();
            StartNetworkWatch();
        };
        Closed += (_, _) => NetworkChange.NetworkAddressChanged -= OnNetworkChanged;
        Navigate("Overview");
    }

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        // Checked kan avfyras under InitializeComponent innan Host finns.
        if (Host is null) return;
        if (sender is RadioButton { Tag: string key }) Navigate(key);
    }

    /// <summary>Byter sida från en annan vy (t.ex. "Diagnos" från översikten).</summary>
    public static void GoTo(string key)
    {
        if (Application.Current.MainWindow is not MainWindow w) return;
        foreach (var rb in w.NavPanel.Children.OfType<RadioButton>())
            if (rb.Tag as string == key) { rb.IsChecked = true; return; }
    }

    private void VersionCard_Click(object sender, MouseButtonEventArgs e) => NavAbout.IsChecked = true;

    private T GetView<T>(string key) where T : FrameworkElement
    {
        if (!_views.TryGetValue(key, out var view))
        {
            view = key switch
            {
                "Overview" => new OverviewView(),
                "Speed" => new SpeedView(),
                "Wifi" => new WifiView(),
                "Walk" => new SignalWalkView(),
                "Heatmap" => new HeatmapView(),
                "Nearby" => new NearbyView(),
                "Devices" => new DevicesView(),
                "Diagnosis" => new DiagnosisView(),
                "Router" => new RouterView(),
                "Tools" => new ToolsView(),
                "Settings" => new SettingsView(),
                "About" => new AboutView(),
                _ => throw new ArgumentOutOfRangeException(nameof(key)),
            };
            _views[key] = view;
        }
        return (T)view;
    }

    private void Navigate(string key) => Host.Content = GetView<FrameworkElement>(key);

    // ------------------------------------------------------- Nytt nätverk

    private readonly DispatcherTimer _netDebounce = new() { Interval = TimeSpan.FromSeconds(5) };
    private string? _currentNetwork;
    private bool _checkingNetwork;

    private void StartNetworkWatch()
    {
        _netDebounce.Tick += async (_, _) =>
        {
            _netDebounce.Stop();
            await CheckNetworkAsync();
        };
        NetworkChange.NetworkAddressChanged += OnNetworkChanged;
        // Även vid start: är datorn på ett nät som NetInfo inte har sett förut?
        _ = CheckNetworkAsync();
    }

    private void OnNetworkChanged(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(() => { _netDebounce.Stop(); _netDebounce.Start(); }); // vänta tills nätet har stabiliserat sig

    private async Task CheckNetworkAsync()
    {
        if (_checkingNetwork) return;
        _checkingNetwork = true;
        try
        {
            var id = await Task.Run(NetworkIdentity.Current);
            if (id is null)
            {
                _currentNetwork = null;
                NewNetBar.Visibility = Visibility.Collapsed;
                return;
            }
            if (id.Key == _currentNetwork) return;
            _currentNetwork = id.Key;

            var settings = AppSettings.Current;
            bool known = settings.KnownNetworks.Contains(id.Key) || HistoryStore.ForNetwork(id.Key).Count > 0;
            if (known)
            {
                NewNetBar.Visibility = Visibility.Collapsed;
                return;
            }
            // Kom ihåg nätet direkt, så att frågan bara visas en gång per nät.
            bool firstStart = settings.KnownNetworks.Count == 0 && HistoryStore.All.Count == 0;
            settings.KnownNetworks.Add(id.Key);
            settings.Save();
            if (!settings.SuggestCheckOnNewNetwork) return;

            string name = id.IsWifi && !id.Name.StartsWith("Wi-Fi via") ? id.Name : $"nätverket ({id.Name})";
            NewNetHeading.Text = firstStart
                ? $"Välkommen! Vill du göra en snabbkoll av {name}?"
                : $"Ansluten till ett nytt nätverk: {name}";
            NewNetBar.Visibility = Visibility.Visible;
        }
        catch
        {
            // Inte kritiskt.
        }
        finally { _checkingNetwork = false; }
    }

    private async void NewNetCheck_Click(object sender, RoutedEventArgs e)
    {
        NewNetBar.Visibility = Visibility.Collapsed;
        var view = GetView<DiagnosisView>("Diagnosis");
        GoTo("Diagnosis");
        if (!view.IsRunning) await view.RunAsync(quick: true);
    }

    private void NewNetDismiss_Click(object sender, RoutedEventArgs e) => NewNetBar.Visibility = Visibility.Collapsed;

    // ------------------------------------------------------- Uppdateringar

    private readonly DispatcherTimer _updateTimer = new() { Interval = TimeSpan.FromHours(12) };
    private UpdateInfo? _update;
    private bool _installing;

    private void StartUpdateChecks()
    {
        Updater.RemoveDownloads();
        _updateTimer.Tick += (_, _) => _ = CheckForUpdateAsync(manual: false);
        _updateTimer.Start();
        // Lite efter starten, så att programmet hinner bli klart först.
        var first = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        first.Tick += (_, _) =>
        {
            first.Stop();
            _ = CheckForUpdateAsync(manual: false);
        };
        first.Start();
    }

    /// <summary>
    /// Letar efter en ny version. Automatiskt: tyst om inget hittas eller något går fel, och visar bara
    /// en rad överst i fönstret. Manuellt: returnerar ett svar att visa.
    /// </summary>
    public async Task<string> CheckForUpdateAsync(bool manual)
    {
        var settings = AppSettings.Current;
        if (!manual && !settings.CheckForUpdates) return "";
        if (_installing) return "En uppdatering installeras redan.";
        try
        {
            var info = await Updater.CheckAsync();
            if (info is null) return $"Du har den senaste versionen ({AppInfo.Version}).";
            if (!manual && info.Version == settings.SkippedVersion) return "";
            _update = info;
            UpdateHeading.Text = $"Ny version av NetInfo: {info.Version}  (du har {AppInfo.Version})";
            var firstLine = info.Notes.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .FirstOrDefault(l => !l.StartsWith('#')) ?? "";
            UpdateText.Text = firstLine.Length > 0
                ? firstLine.TrimStart('-', ' ').Replace("**", "")
                : "Installeras på någon minut. Inställningar och historik finns kvar.";
            UpdateButtons.IsEnabled = true;
            UpdateProgress.Visibility = Visibility.Collapsed;
            UpdateBar.Visibility = Visibility.Visible;
            return $"Version {info.Version} finns. Klicka på Installera nu överst i fönstret.";
        }
        catch (Exception ex)
        {
            return "Det gick inte att leta efter uppdateringar just nu.\n" + ex.Message;
        }
    }

    private async void UpdateInstall_Click(object sender, RoutedEventArgs e)
    {
        if (_update is not { } info || _installing) return;
        var msg = $"NetInfo {info.Version} laddas ner och installeras. Programmet stängs en kort stund och startar sedan igen.\n\n" +
                  "Inställningar, historik och signalvandring finns kvar.\n\nVill du fortsätta?";
        if (MessageBox.Show(this, msg, AppInfo.Name, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

        _installing = true;
        UpdateButtons.IsEnabled = false;
        UpdateProgress.Value = 0;
        UpdateProgress.Visibility = Visibility.Visible;
        UpdateText.Text = $"Laddar ner NetInfo {info.Version} …";
        try
        {
            var file = await Updater.DownloadAsync(info, new Progress<(double Fraction, string Text)>(p =>
            {
                UpdateProgress.Value = p.Fraction;
                UpdateText.Text = p.Text;
            }), CancellationToken.None);
            UpdateText.Text = "Installerar … programmet startar igen om en stund.";
            Updater.InstallAndExit(file);
        }
        catch (Exception ex)
        {
            _installing = false;
            UpdateButtons.IsEnabled = true;
            UpdateProgress.Visibility = Visibility.Collapsed;
            UpdateText.Text = "Uppdateringen misslyckades.";
            MessageBox.Show(this, "Uppdateringen kunde inte laddas ner eller installeras.\n\n" + ex.Message, AppInfo.Name,
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void UpdateNotes_Click(object sender, RoutedEventArgs e) =>
        Native.Open(_update?.PageUrl is { Length: > 0 } url ? url : AppInfo.DownloadPage);

    private void UpdateLater_Click(object sender, RoutedEventArgs e) => UpdateBar.Visibility = Visibility.Collapsed;

    private void UpdateSkip_Click(object sender, RoutedEventArgs e)
    {
        if (_update is not null)
        {
            AppSettings.Current.SkippedVersion = _update.Version;
            AppSettings.Current.Save();
        }
        UpdateBar.Visibility = Visibility.Collapsed;
    }

    // ----- Mörk titelrad i Windows 10 (20H1+) och Windows 11 -----

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    private void UseDarkTitleBar()
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            int on = 1;
            if (DwmSetWindowAttribute(hwnd, 20, ref on, sizeof(int)) != 0)
                DwmSetWindowAttribute(hwnd, 19, ref on, sizeof(int)); // äldre Windows 10
            int caption = 0x0020100B; // COLORREF (0x00BBGGRR) = #0B1020, samma som bakgrunden
            DwmSetWindowAttribute(hwnd, 35, ref caption, sizeof(int)); // Windows 11: titelradsfärg
        }
        catch
        {
            // Ingen fara – standardtitelrad används.
        }
    }
}
