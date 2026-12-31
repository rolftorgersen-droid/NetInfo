using System.Windows;
using System.Windows.Controls;
using NetInfo.Infrastructure;
using NetInfo.Services;

namespace NetInfo.Views;

public partial class SettingsView : UserControl
{
    public SettingsView()
    {
        InitializeComponent();
        Loaded += (_, _) => Refresh();

        // Det valda utseendet visas som en ifylld knapp
        var selected = App.IsSoftTheme ? SoftThemeButton : DarkThemeButton;
        selected.Style = (Style)FindResource("PrimaryButton");
        (L.IsEnglish ? EnglishButton : SwedishButton).Style = (Style)FindResource("PrimaryButton");
    }

    private void LanguageSwedish_Click(object sender, RoutedEventArgs e) => ChangeLanguage(L.Swedish);
    private void LanguageEnglish_Click(object sender, RoutedEventArgs e) => ChangeLanguage(L.English);

    /// <summary>Sparar valt språk och startar om programmet, eftersom språket läses in vid start.</summary>
    private static void ChangeLanguage(string language)
    {
        if (language == L.Language) return;
        // Frågan ställs på båda språken: den som byter kanske inte förstår det nuvarande.
        var running = OutageMonitor.IsRunning
            ? "Bevakningen i avbrottsloggen avslutas och sparas.\nThe monitoring in the outage log will be stopped and saved.\n\n"
            : "";
        var answer = MessageBox.Show(running + "NetInfo behöver starta om för att byta språk. Starta om nu?\n\nNetInfo needs to restart to change the language. Restart now?",
            AppInfo.Name, MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;

        AppSettings.Current.Language = language;
        AppSettings.Current.Save();
        Restart("Starta NetInfo igen för att byta språk.\n\nStart NetInfo again to change the language.");
    }

    private void ThemeSoft_Click(object sender, RoutedEventArgs e) => ChangeTheme("soft");
    private void ThemeDark_Click(object sender, RoutedEventArgs e) => ChangeTheme("dark");

    /// <summary>Sparar valt tema och startar om programmet, eftersom temat läses in vid start.</summary>
    private static void ChangeTheme(string theme)
    {
        if ((theme == "soft") == App.IsSoftTheme) return;
        var answer = MessageBox.Show(L.T("NetInfo behöver starta om för att byta utseende. Starta om nu?", "NetInfo needs to restart to change the appearance. Restart now?"),
            AppInfo.Name, MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;

        AppSettings.Current.Theme = theme;
        AppSettings.Current.Save();
        Restart(L.T("Starta NetInfo igen för att se det nya utseendet.", "Start NetInfo again to see the new appearance."));
    }

    private static void Restart(string failed)
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe))
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = true });
            Application.Current.Shutdown();
        }
        catch
        {
            MessageBox.Show(failed, AppInfo.Name);
        }
    }

    private void Refresh()
    {
        var s = AppSettings.Current;
        UpdatesBox.IsChecked = s.CheckForUpdates;
        NewNetworkBox.IsChecked = s.SuggestCheckOnNewNetwork;
        VendorBox.IsChecked = s.OnlineVendorLookup;
        KnownText.Text = s.KnownNetworks.Count == 0 ? L.T("Inga kända nät ännu.", "No known networks yet.") : L.T($"{s.KnownNetworks.Count} kända nät", $"{s.KnownNetworks.Count} known networks");
        VendorText.Text = OuiDatabase.IsAvailable
            ? L.T("De flesta tillverkare finns i programmets inbyggda lista. Bara okända slås upp på api.macvendors.com – och då skickas bara de sex första tecknen i MAC-adressen (tillverkarkoden).", "Most manufacturers are in the program's built-in list. Only unknown ones are looked up at api.macvendors.com – and then only the first six characters of the MAC address (the manufacturer code) are sent.")
            : L.T("Tillverkare slås upp på api.macvendors.com. Bara de sex första tecknen i MAC-adressen (tillverkarkoden) skickas.", "Manufacturers are looked up at api.macvendors.com. Only the first six characters of the MAC address (the manufacturer code) are sent.");
        int nets = HistoryStore.All.Select(e => e.NetworkKey).Distinct().Count();
        DataText.Text = L.T($"{HistoryStore.All.Count} diagnoser på {nets} nät, {SeenDevices.Count} kända enheter och {OutageMonitor.History.Count} bevakningar i avbrottsloggen. Allt sparas bara på den här datorn.", $"{HistoryStore.All.Count} diagnoses on {nets} networks, {SeenDevices.Count} known devices and {OutageMonitor.History.Count} sessions in the outage log. Everything is saved only on this computer.");
    }

    private void Updates_Click(object sender, RoutedEventArgs e)
    {
        AppSettings.Current.CheckForUpdates = UpdatesBox.IsChecked == true;
        AppSettings.Current.Save();
    }

    private async void CheckNow_Click(object sender, RoutedEventArgs e)
    {
        if (Application.Current.MainWindow is not MainWindow w) return;
        CheckNowButton.IsEnabled = false;
        UpdateStatus.Text = L.T("Letar …", "Checking …");
        try { UpdateStatus.Text = await w.CheckForUpdateAsync(manual: true); }
        finally { CheckNowButton.IsEnabled = true; }
    }

    private void DownloadPage_Click(object sender, RoutedEventArgs e) => Native.Open(AppInfo.DownloadPage);

    private void NewNetwork_Click(object sender, RoutedEventArgs e)
    {
        AppSettings.Current.SuggestCheckOnNewNetwork = NewNetworkBox.IsChecked == true;
        AppSettings.Current.Save();
    }

    private void ForgetNetworks_Click(object sender, RoutedEventArgs e)
    {
        AppSettings.Current.KnownNetworks.Clear();
        AppSettings.Current.Save();
        Refresh();
    }

    private void Vendor_Click(object sender, RoutedEventArgs e)
    {
        AppSettings.Current.OnlineVendorLookup = VendorBox.IsChecked == true;
        AppSettings.Current.Save();
    }

    private void ClearHistory_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(L.T("Ta bort alla sparade diagnoser?", "Delete all saved diagnoses?"), AppInfo.Name, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        HistoryStore.Clear();
        Refresh();
    }

    private void ForgetDevices_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(L.T("Glömma alla enheter som NetInfo har sett? Nästa sökning blir då en första sökning, utan markeringen NY.\n\nEgna namn på enheter finns kvar.", "Forget all devices that NetInfo has seen? The next scan will then be a first scan, without the NEW label.\n\nCustom device names are kept."),
                AppInfo.Name, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        SeenDevices.Clear();
        Refresh();
    }

    private void ClearOutages_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(L.T("Ta bort alla tidigare bevakningar i avbrottsloggen?", "Delete all earlier sessions in the outage log?"), AppInfo.Name, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        OutageMonitor.ClearHistory();
        Refresh();
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e) => Native.Open(AppInfo.DataFolder);
}
