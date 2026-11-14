using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Controls;
using System.Windows.Navigation;

namespace NetInfo.Views;

public partial class AboutView : UserControl
{
    public AboutView()
    {
        InitializeComponent();
        VersionText.Text = $"Version {AppInfo.Version}";
        BuildText.Text = $"Byggd {AppInfo.BuildDate:yyyy-MM-dd HH:mm}";
        DescriptionText.Text = AppInfo.Description;
        RuntimeText.Text = $"Körs på {AppInfo.Runtime}";
        CopyrightText.Text = AppInfo.Copyright;
        ShowNews();
    }

    /// <summary>Visar punkterna för den aktuella versionen ur CHANGELOG.md (inbyggd i programmet).</summary>
    private void ShowNews()
    {
        try
        {
            using var s = typeof(AboutView).Assembly.GetManifestResourceStream("CHANGELOG.md");
            if (s is null) return;
            var text = new StreamReader(s).ReadToEnd().Replace("\r", "");
            var m = Regex.Match(text, $@"(?ms)^## \[{Regex.Escape(AppInfo.Version)}\][^\n]*?(?:–\s*(?<date>\S+))?\s*\n(?<body>.*?)(?=^## \[|\z)");
            if (!m.Success) return;

            NewsHeading.Text = m.Groups["date"].Success
                ? $"Nytt i version {AppInfo.Version} ({m.Groups["date"].Value})"
                : $"Nytt i version {AppInfo.Version}";
            foreach (var raw in m.Groups["body"].Value.Split('\n'))
            {
                var line = raw.Trim();
                if (!line.StartsWith("- ")) continue;
                line = line[2..];
                var tb = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 4) };
                // **fetstil** blir fet, *kursiv* blir vanlig text.
                foreach (var part in Regex.Split(line, @"(\*\*[^*]+\*\*)"))
                {
                    if (part.Length == 0) continue;
                    if (part.StartsWith("**") && part.EndsWith("**") && part.Length > 4)
                        tb.Inlines.Add(new Run(part[2..^2]) { FontWeight = FontWeights.SemiBold });
                    else
                        tb.Inlines.Add(new Run(Regex.Replace(part, @"\*([^*]+)\*", "$1").Replace("`", ""))
                            { Foreground = (System.Windows.Media.Brush)FindResource("MutedBrush") });
                }
                NewsList.Children.Add(tb);
            }
            NewsPanel.Visibility = NewsList.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        catch
        {
            // Inte kritiskt – sidan fungerar utan nyheterna.
        }
    }

    private void Link_RequestNavigate(object sender, RequestNavigateEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch
        {
            // Ingen webbläsare kunde startas.
        }
        e.Handled = true;
    }
}
