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
        BuildText.Text = L.T($"Byggd {AppInfo.BuildDate:yyyy-MM-dd}", $"Built {AppInfo.BuildDate:yyyy-MM-dd}");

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
        Closed += (_, _) =>
        {
            NetworkChange.NetworkAddressChanged -= OnNetworkChanged;
            OutageMonitor.Stop(); // sparar en pågående avbrottslogg
        };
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
                "Heatmap" => new HeatmapView(),
                "Nearby" => new NearbyView(),
                "Devices" => new DevicesView(),
                "Diagnosis" => new DiagnosisView(),
                "Router" => new RouterView(),
                "Tools" => new ToolsView(),
                "Outages" => new OutageView(),
                "Settings" => new SettingsView(),
                "About" => new AboutView(),
                _ => throw new ArgumentOutOfRangeException(nameof(key)),
            };
            _views[key] = view;
        }
        return (T)view;
    }

    private void Navigate(string key)
    {
        var view = GetView<FrameworkElement>(key);
        Host.Content = view;
        if (App.IsSoftTheme) Infrastructure.SoftMotion.FadeIn(view);
    }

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

            string name = id.IsWifi && !id.Name.StartsWith("Wi-Fi via") ? id.Name : L.T($"nätverket ({id.Name})", $"the network ({id.Name})");
            NewNetHeading.Text = firstStart
                ? L.T($"Välkommen! Vill du göra en snabbkoll av {name}?", $"Welcome! Would you like to run a quick check of {name}?")
                : L.T($"Ansluten till ett nytt nätverk: {name}", $"Connected to a new network: {name}");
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
        if (_installing) return L.T("En uppdatering installeras redan.", "An update is already being installed.");
        try
        {
            var info = await Updater.CheckAsync();
            if (info is null) return L.T($"Du har den senaste versionen ({AppInfo.Version}).", $"You have the latest version ({AppInfo.Version}).");
            if (!manual && info.Version == settings.SkippedVersion) return "";
            _update = info;
            UpdateHeading.Text = L.T($"Ny version av NetInfo: {info.Version}  (du har {AppInfo.Version})", $"New version of NetInfo: {info.Version}  (you have {AppInfo.Version})");
            var firstLine = info.Notes.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .FirstOrDefault(l => !l.StartsWith('#')) ?? "";
            UpdateText.Text = firstLine.Length > 0
                ? firstLine.TrimStart('-', ' ').Replace("**", "")
                : L.T("Installeras på någon minut. Inställningar och historik finns kvar.", "Installs in about a minute. Your settings and history are kept.");
            UpdateButtons.IsEnabled = true;
            UpdateProgress.Visibility = Visibility.Collapsed;
            UpdateBar.Visibility = Visibility.Visible;
            return L.T($"Version {info.Version} finns. Klicka på Installera nu överst i fönstret.", $"Version {info.Version} is available. Click Install now at the top of the window.");
        }
        catch (Exception ex)
        {
            return L.T("Det gick inte att leta efter uppdateringar just nu.\n", "Could not check for updates right now.\n") + ex.Message;
        }
    }

    private async void UpdateInstall_Click(object sender, RoutedEventArgs e)
    {
        if (_update is not { } info || _installing) return;
        var msg = L.T($"NetInfo {info.Version} laddas ner och installeras. Programmet stängs en kort stund och startar sedan igen.\n\n", $"NetInfo {info.Version} will be downloaded and installed. The program closes for a short while and then starts again.\n\n") +
                  L.T("Inställningar, historik och täckningskartor finns kvar.\n\nVill du fortsätta?", "Your settings, history and coverage maps are kept.\n\nDo you want to continue?");
        if (MessageBox.Show(this, msg, AppInfo.Name, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

        _installing = true;
        UpdateButtons.IsEnabled = false;
        UpdateProgress.Value = 0;
        UpdateProgress.Visibility = Visibility.Visible;
        UpdateText.Text = L.T($"Laddar ner NetInfo {info.Version} …", $"Downloading NetInfo {info.Version} …");
        try
        {
            var file = await Updater.DownloadAsync(info, new Progress<(double Fraction, string Text)>(p =>
            {
                UpdateProgress.Value = p.Fraction;
                UpdateText.Text = p.Text;
            }), CancellationToken.None);
            UpdateText.Text = L.T("Installerar … programmet startar igen om en stund.", "Installing … the program will start again in a moment.");
            Updater.InstallAndExit(file);
        }
        catch (Exception ex)
        {
            _installing = false;
            UpdateButtons.IsEnabled = true;
            UpdateProgress.Visibility = Visibility.Collapsed;
            UpdateText.Text = L.T("Uppdateringen misslyckades.", "The update failed.");
            MessageBox.Show(this, L.T("Uppdateringen kunde inte laddas ner eller installeras.\n\n", "The update could not be downloaded or installed.\n\n") + ex.Message, AppInfo.Name,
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

    // ----- Titelrad i temats färger (se Infrastructure/ThemedTitleBar.cs) -----

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    private void UseDarkTitleBar()
    {
        global::NetInfo.Infrastructure.ThemedTitleBar.Anvand(this);
    }
}
