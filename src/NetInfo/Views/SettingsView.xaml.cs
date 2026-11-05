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
    }

    private void Refresh()
    {
        var s = AppSettings.Current;
        UpdatesBox.IsChecked = s.CheckForUpdates;
        NewNetworkBox.IsChecked = s.SuggestCheckOnNewNetwork;
        VendorBox.IsChecked = s.OnlineVendorLookup;
        KnownText.Text = s.KnownNetworks.Count == 0 ? "Inga kända nät ännu." : $"{s.KnownNetworks.Count} kända nät";
        VendorText.Text = OuiDatabase.IsAvailable
            ? "De flesta tillverkare finns i programmets inbyggda lista. Bara okända slås upp på api.macvendors.com – och då skickas bara de sex första tecknen i MAC-adressen (tillverkarkoden)."
            : "Tillverkare slås upp på api.macvendors.com. Bara de sex första tecknen i MAC-adressen (tillverkarkoden) skickas.";
        int nets = HistoryStore.All.Select(e => e.NetworkKey).Distinct().Count();
        DataText.Text = $"{HistoryStore.All.Count} diagnoser på {nets} nät och {SignalWalkStore.Items.Count} mätpunkter i signalvandringen. Allt sparas bara på den här datorn.";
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
        UpdateStatus.Text = "Letar …";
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
        if (MessageBox.Show("Ta bort alla sparade diagnoser?", AppInfo.Name, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        HistoryStore.Clear();
        Refresh();
    }

    private void ClearWalk_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show("Ta bort alla mätpunkter i signalvandringen?", AppInfo.Name, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        SignalWalkStore.Items.Clear();
        SignalWalkStore.Save();
        Refresh();
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e) => Native.Open(AppInfo.DataFolder);
}
