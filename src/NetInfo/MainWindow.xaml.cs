using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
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
            UseDarkTitleBar();
            Infrastructure.TaskbarIcon.Apply(this);
        };
        // Sätt ikonen en gång till när fönstret visas, ifall WPF har skrivit över den.
        Loaded += (_, _) => Infrastructure.TaskbarIcon.Apply(this);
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
        foreach (var rb in FindNav(w.NavPanel))
            if (rb.Tag as string == key) { rb.IsChecked = true; return; }
    }

    private static IEnumerable<RadioButton> FindNav(Panel panel) => panel.Children.OfType<RadioButton>();

    private void VersionCard_Click(object sender, MouseButtonEventArgs e) => NavAbout.IsChecked = true;

    private void Navigate(string key)
    {
        if (!_views.TryGetValue(key, out var view))
        {
            view = key switch
            {
                "Overview" => new OverviewView(),
                "Wifi" => new WifiView(),
                "Nearby" => new NearbyView(),
                "Devices" => new DevicesView(),
                "Diagnosis" => new DiagnosisView(),
                "Tools" => new ToolsView(),
                "About" => new AboutView(),
                _ => throw new ArgumentOutOfRangeException(nameof(key)),
            };
            _views[key] = view;
        }
        Host.Content = view;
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
