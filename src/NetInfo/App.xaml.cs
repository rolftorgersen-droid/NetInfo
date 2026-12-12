using System.Windows;
using System.Windows.Threading;

namespace NetInfo;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandled;

        // Titelraden i temats färger (alla fönster).
        global::NetInfo.Infrastructure.ThemedTitleBar.AnvandForAllaFonster("SidebarBrush", "TextBrush", "AccentBrush", morkt: true);
    }

    private static void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show($"Ett oväntat fel inträffade:\n\n{e.Exception.Message}",
            $"{AppInfo.Name} {AppInfo.DisplayVersion}", MessageBoxButton.OK, MessageBoxImage.Warning);
        e.Handled = true;
    }
}
