using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using NetInfo.Controls;
using NetInfo.Services;

namespace NetInfo.Views;

public partial class DiagnosisView : UserControl
{
    public sealed record FindingRow(string Icon, Brush Brush, string Area, string Title, string Detail, string? Advice, Visibility AdviceVisibility);

    private CancellationTokenSource? _cts;
    private DiagnosisResult? _result;

    public DiagnosisView()
    {
        InitializeComponent();
        BuildChain(null);
        Unloaded += (_, _) => _cts?.Cancel();
    }

    private async void Run_Click(object sender, RoutedEventArgs e)
    {
        if (_cts is not null) { _cts.Cancel(); return; }
        _cts = new CancellationTokenSource();
        RunButton.Content = "Avbryt";
        SaveButton.IsEnabled = CopyButton.IsEnabled = false;
        ProgressPanel.Visibility = Visibility.Visible;
        Ring.Active = true;
        ScoreText.Text = "…";
        VerdictText.Text = "Mäter…";
        BottleneckText.Text = "Mätning pågår – använd gärna inte nätet samtidigt (strömning, nedladdningar) så blir resultatet rättvisare.";

        var progress = new Progress<(string Step, double Fraction)>(p =>
        {
            StepText.Text = p.Step;
            Progress.Value = p.Fraction;
            Ring.Value = p.Fraction * 100;
        });

        try
        {
            _result = await DiagnosisService.RunAsync(SpeedCheck.IsChecked == true, progress, _cts.Token);
            Show(_result);
        }
        catch (OperationCanceledException)
        {
            VerdictText.Text = "Avbruten";
            BottleneckText.Text = "Diagnosen avbröts.";
            Ring.Value = 0;
            ScoreText.Text = "–";
        }
        finally
        {
            _cts?.Dispose();
            _cts = null;
            RunButton.Content = "Starta diagnos";
            ProgressPanel.Visibility = Visibility.Collapsed;
            Ring.Active = false;
        }
    }

    private void Show(DiagnosisResult r)
    {
        Ring.Active = false;
        Ring.Value = r.Score;
        ScoreText.Text = r.Score.ToString();
        ScoreText.Foreground = new SolidColorBrush(ScoreRing.ColorFor(r.Score));
        VerdictText.Text = r.Verdict;
        WhenText.Text = $"Mätt {r.When:HH:mm}";
        BottleneckText.Text = r.Bottleneck;
        BuildChain(r.Segments);

        var rows = r.Findings.Select(f => new FindingRow(
            f.Severity switch { Severity.Good => "", Severity.Info => "", Severity.Warning => "", _ => "" },
            SeverityBrush(f.Severity), f.Area, f.Title, f.Detail, f.Advice,
            f.Advice is null ? Visibility.Collapsed : Visibility.Visible)).ToList();
        Findings.ItemsSource = rows;
        NoFindings.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        int problems = r.Findings.Count(f => f.Severity == Severity.Problem), warnings = r.Findings.Count(f => f.Severity == Severity.Warning);
        FindingCount.Text = $"{problems} problem · {warnings} förbättringar · {r.Findings.Count(f => f.Severity == Severity.Good)} bra";
        SaveButton.IsEnabled = CopyButton.IsEnabled = true;
    }

    /// <summary>Ritar kedjan dator → länk → router → operatör → internet.</summary>
    private void BuildChain(IReadOnlyList<Segment>? segments)
    {
        segments ??=
        [
            new("pc", "Den här datorn", "–", "", Severity.Info, false),
            new("link", "Wi-Fi / kabel", "–", "", Severity.Info, false),
            new("router", "Router", "–", "", Severity.Info, false),
            new("isp", "Operatör", "–", "", Severity.Info, false),
            new("internet", "Internet", "–", "", Severity.Info, false),
        ];

        ChainGrid.Children.Clear();
        ChainGrid.ColumnDefinitions.Clear();
        for (int i = 0; i < segments.Count; i++)
        {
            if (i > 0) ChainGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
            ChainGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }

        for (int i = 0; i < segments.Count; i++)
        {
            var s = segments[i];
            var brush = s.Status == Severity.Info ? Res("BorderBrush") : SeverityBrush(s.Status);
            string glyph = s.Key switch
            {
                "pc" => "\uE7F8",
                "link" => s.Title == "Kabel" ? "\uE839" : "\uE701",
                "router" => "\uE704",
                "isp" => "\uE774",
                _ => "\uE909",
            };

            var stack = new StackPanel();
            var head = new DockPanel();
            var icon = new TextBlock
            {
                Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 18, Foreground = s.Status == Severity.Info ? Res("MutedBrush") : brush, Margin = new Thickness(0, 0, 8, 0),
            };
            head.Children.Add(icon);
            if (s.IsBottleneck)
            {
                var badge = new Border
                {
                    CornerRadius = new CornerRadius(5), Padding = new Thickness(6, 1, 6, 1), Background = Res("WarnBrush"),
                    HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock { Text = "FLASKHALS", FontSize = 10, FontWeight = FontWeights.Bold, Foreground = Res("BgBrush") },
                };
                DockPanel.SetDock(badge, Dock.Right);
                head.Children.Insert(0, badge);
            }
            head.Children.Add(new TextBlock { Text = s.Title.ToUpperInvariant(), Style = (Style)FindResource("Label"), VerticalAlignment = VerticalAlignment.Center });
            stack.Children.Add(head);
            stack.Children.Add(new TextBlock { Text = s.Value, FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 10, 0, 0), TextWrapping = TextWrapping.Wrap });
            stack.Children.Add(new TextBlock { Text = s.Sub, Style = (Style)FindResource("Muted"), Margin = new Thickness(0, 4, 0, 0) });

            var card = new Border
            {
                Style = (Style)FindResource("Card"),
                Padding = new Thickness(14),
                BorderBrush = brush,
                BorderThickness = new Thickness(s.IsBottleneck ? 2 : 1),
                Child = stack,
            };
            Grid.SetColumn(card, i * 2);
            ChainGrid.Children.Add(card);

            if (i < segments.Count - 1)
            {
                var arrow = new TextBlock
                {
                    Text = "", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 14,
                    Foreground = Res("MutedBrush"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                };
                Grid.SetColumn(arrow, i * 2 + 1);
                ChainGrid.Children.Add(arrow);
            }
        }
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (_result is null) return;
        try { Clipboard.SetText(_result.Report); } catch { /* urklipp låst */ }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_result is null) return;
        var dlg = new SaveFileDialog
        {
            Title = "Spara nätverksrapport",
            FileName = $"NetInfo-rapport {_result.When:yyyy-MM-dd HHmm}.txt",
            Filter = "Textfil (*.txt)|*.txt",
            DefaultExt = ".txt",
        };
        if (dlg.ShowDialog() != true) return;
        try { File.WriteAllText(dlg.FileName, _result.Report, System.Text.Encoding.UTF8); }
        catch (Exception ex) { MessageBox.Show($"Kunde inte spara filen:\n{ex.Message}", AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private static Brush SeverityBrush(Severity s) => Res(s switch
    {
        Severity.Good => "GoodBrush",
        Severity.Info => "AccentBrush",
        Severity.Warning => "WarnBrush",
        _ => "BadBrush",
    });

    private static Brush Res(string key) => (Brush)Application.Current.Resources[key];
}
