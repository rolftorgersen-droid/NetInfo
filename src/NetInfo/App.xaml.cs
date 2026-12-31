using System.Globalization;
using System.Windows;
using System.Windows.Threading;

namespace NetInfo;

public partial class App : Application
{
    /// <summary>True när stilen "Mjuk" (ljus) används, annars det mörka temat.</summary>
    public static bool IsSoftTheme { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        // På engelska visas tal och datum med engelska regler. På svenska gäller datorns egna inställningar som förut.
        if (L.IsEnglish)
        {
            CultureInfo.CurrentCulture = CultureInfo.DefaultThreadCurrentCulture = L.Culture;
            CultureInfo.CurrentUICulture = CultureInfo.DefaultThreadCurrentUICulture = L.Culture;
        }

        // Temat måste läggas in innan huvudfönstret skapas, eftersom vyerna använder StaticResource.
        IsSoftTheme = global::NetInfo.Services.AppSettings.Current.Theme != "dark";
        var theme = IsSoftTheme ? "Themes/SoftTheme.xaml" : "Themes/Theme.xaml";
        Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/" + theme, UriKind.Absolute) });

        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandled;

        // Titelraden i temats färger (alla fönster).
        if (IsSoftTheme)
            global::NetInfo.Infrastructure.ThemedTitleBar.AnvandForAllaFonster("BgBrush", "TextBrush", "BorderBrush", morkt: false);
        else
            global::NetInfo.Infrastructure.ThemedTitleBar.AnvandForAllaFonster("SidebarBrush", "TextBrush", "AccentBrush", morkt: true);
    }

    private static void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show(L.T($"Ett oväntat fel inträffade:\n\n{e.Exception.Message}", $"An unexpected error occurred:\n\n{e.Exception.Message}"),
            $"{AppInfo.Name} {AppInfo.DisplayVersion}", MessageBoxButton.OK, MessageBoxImage.Warning);
        e.Handled = true;
    }
}
