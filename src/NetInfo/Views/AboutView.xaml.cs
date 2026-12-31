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
        BuildText.Text = L.T($"Byggd {AppInfo.BuildDate:yyyy-MM-dd HH:mm}", $"Built {AppInfo.BuildDate:yyyy-MM-dd HH:mm}");
        DescriptionText.Text = L.T(AppInfo.Description,
            "Network information and network tools for Windows: Wi-Fi signal, nearby networks, devices on the network, bottleneck analysis and suggested improvements.");
        RuntimeText.Text = L.T($"Körs på {AppInfo.Runtime}", $"Running on {AppInfo.Runtime}");
        CopyrightText.Text = AppInfo.Copyright;
        ShowNews();
        ShowGlossary("");
    }

    private void GlossarySearch_TextChanged(object sender, TextChangedEventArgs e) => ShowGlossary(GlossarySearch.Text.Trim());

    /// <summary>Ordlistan, grupperad. Med sökord visas bara ord där ordet eller förklaringen innehåller det.</summary>
    private void ShowGlossary(string filter)
    {
        GlossaryList.Children.Clear();
        var muted = (System.Windows.Media.Brush)FindResource("MutedBrush");
        var terms = Services.Glossary.All
            .Where(t => filter.Length == 0
                        || t.Term.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
                        || t.Text.Contains(filter, StringComparison.CurrentCultureIgnoreCase))
            .ToList();
        foreach (var group in terms.GroupBy(t => t.Group))
        {
            var heading = new TextBlock { Text = group.Key.ToUpperInvariant(), Margin = new Thickness(0, GlossaryList.Children.Count == 0 ? 0 : 16, 0, 6) };
            heading.SetResourceReference(StyleProperty, "Label");
            GlossaryList.Children.Add(heading);
            foreach (var t in group)
            {
                var tb = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 4) };
                tb.Inlines.Add(new Run(t.Term) { FontWeight = FontWeights.SemiBold });
                tb.Inlines.Add(new Run(" – " + t.Text) { Foreground = muted });
                GlossaryList.Children.Add(tb);
            }
        }
        if (terms.Count == 0)
        {
            var none = new TextBlock { Text = L.T("Inget ord matchar sökningen.", "No term matches your search.") };
            none.SetResourceReference(StyleProperty, "Muted");
            GlossaryList.Children.Add(none);
        }
    }

    /// <summary>Visar punkterna för den aktuella versionen ur CHANGELOG.md (inbyggd i programmet).</summary>
    private void ShowNews()
    {
        try
        {
            using var s = typeof(AboutView).Assembly.GetManifestResourceStream(L.T("CHANGELOG.md", "CHANGELOG.en.md"));
            if (s is null) return;
            var text = new StreamReader(s).ReadToEnd().Replace("\r", "");
            var m = Regex.Match(text, $@"(?ms)^## \[{Regex.Escape(AppInfo.Version)}\][^\n]*?(?:–\s*(?<date>\d{4}-\d\d-\d\d))?\s*\n(?<body>.*?)(?=^## \[|\z)");
            if (!m.Success) return;

            NewsHeading.Text = m.Groups["date"].Success
                ? L.T($"Nytt i version {AppInfo.Version} ({m.Groups["date"].Value})", $"New in version {AppInfo.Version} ({m.Groups["date"].Value})")
                : L.T($"Nytt i version {AppInfo.Version}", $"New in version {AppInfo.Version}");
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
