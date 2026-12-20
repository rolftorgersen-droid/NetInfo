using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using NetInfo.Controls;
using NetInfo.Infrastructure;
using NetInfo.Services;

namespace NetInfo.Views;

public partial class DiagnosisView : UserControl
{
    public sealed record FindingRow(string Icon, Brush Brush, string Area, string Title, string Detail, string? Advice, Visibility AdviceVisibility,
        IReadOnlyList<FindingAction> Actions, Visibility ActionsVisibility);
    public sealed record HistoryRow(string When, string Kind, string Score, Brush ScoreBrush, string Speed, string Router, string Internet, string Loss, string Signal);

    private CancellationTokenSource? _cts;
    private DiagnosisResult? _result;

    public DiagnosisView()
    {
        InitializeComponent();
        SpeedCheck.IsChecked = AppSettings.Current.DiagnosisSpeedTest;
        BuildChain(null);
        Loaded += async (_, _) =>
        {
            if (_result is not null || _cts is not null) return;
            var id = await Task.Run(NetworkIdentity.Current);
            if (_result is null) ShowHistory(id?.Key, id?.Name);
        };
        Unloaded += (_, _) => _cts?.Cancel();
    }

    /// <summary>Om en diagnos pågår just nu.</summary>
    public bool IsRunning => _cts is not null;

    private void Action_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: FindingAction a }) FindingActions.Run(a);
    }

    private void SpeedCheck_Click(object sender, RoutedEventArgs e)
    {
        AppSettings.Current.DiagnosisSpeedTest = SpeedCheck.IsChecked == true;
        AppSettings.Current.Save();
    }

    private async void Run_Click(object sender, RoutedEventArgs e)
    {
        if (_cts is not null) { _cts.Cancel(); return; }
        await RunAsync(quick: false);
    }

    private async void Quick_Click(object sender, RoutedEventArgs e)
    {
        if (_cts is not null) return;
        await RunAsync(quick: true);
    }

    /// <summary>Startar en diagnos (används även av raden "Nytt nätverk" i huvudfönstret).</summary>
    public async Task RunAsync(bool quick)
    {
        if (_cts is not null) return;
        _cts = new CancellationTokenSource();
        RunButton.Content = "Avbryt";
        QuickButton.IsEnabled = false;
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
            _result = await DiagnosisService.RunAsync(SpeedCheck.IsChecked == true, quick, progress, _cts.Token);
            if (_result.History is { } h)
            {
                HistoryStore.Add(h);
                var known = AppSettings.Current.KnownNetworks;
                if (!known.Contains(h.NetworkKey)) { known.Add(h.NetworkKey); AppSettings.Current.Save(); }
            }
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
            QuickButton.IsEnabled = true;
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
            f.Advice is null ? Visibility.Collapsed : Visibility.Visible,
            FindingActions.For(f), FindingActions.For(f).Count > 0 ? Visibility.Visible : Visibility.Collapsed)).ToList();
        Findings.ItemsSource = rows;
        NoFindings.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        int problems = r.Findings.Count(f => f.Severity == Severity.Problem), warnings = r.Findings.Count(f => f.Severity == Severity.Warning);
        FindingCount.Text = $"{problems} problem · {warnings} förbättringar · {r.Findings.Count(f => f.Severity == Severity.Good)} bra";
        SaveButton.IsEnabled = CopyButton.IsEnabled = true;
        ShowHistory(r.History?.NetworkKey, r.History?.NetworkName);
    }

    private void ShowHistory(string? key, string? name)
    {
        IReadOnlyList<HistoryEntry> items = key is null ? [] : HistoryStore.ForNetwork(key);
        HistoryPanel.Visibility = items.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (items.Count == 0) return;
        name ??= items[0].NetworkName;
        HistoryHeading.Text = $"Mätningar på {name}";
        HistoryList.ItemsSource = items.Take(15).Select(e => new HistoryRow(
            e.When.ToString("yyyy-MM-dd HH:mm"),
            e.SpeedOnly ? "Hastighetstest" : e.Quick ? "Snabbkoll" : "Diagnos",
            e.SpeedOnly ? "–" : e.Score.ToString(),
            e.SpeedOnly ? (Brush)Application.Current.Resources["MutedBrush"] : new SolidColorBrush(ScoreRing.ColorFor(e.Score)),
            e.DownMbps is null ? "–" : $"{Format.Mbps(e.DownMbps.Value)} / {Format.Mbps(e.UpMbps ?? 0)} Mbit/s",
            Format.Ms(e.RouterMs), Format.Ms(e.InternetMs), Format.Percent(e.LossPercent),
            e.Rssi is null ? "–" : $"{e.Rssi} dBm{(e.Band is null ? "" : " · " + e.Band)}")).ToList();

        // Jämför senaste hastighetsmätningen med snittet av de tidigare.
        var speeds = items.Where(e => e.DownMbps is not null).ToList();
        if (speeds.Count >= 2)
        {
            double latest = speeds[0].DownMbps!.Value, avg = speeds.Skip(1).Take(10).Average(e => e.DownMbps!.Value);
            double diff = avg <= 0 ? 0 : (latest - avg) / avg * 100;
            HistoryTrend.Text = Math.Abs(diff) < 15
                ? $"Hastigheten är som vanligt (snitt {Format.Mbps(avg)} Mbit/s)"
                : diff < 0 ? $"Senaste mätningen är {Math.Abs(diff):0} % långsammare än vanligt ({Format.Mbps(avg)} Mbit/s)"
                           : $"Senaste mätningen är {diff:0} % snabbare än vanligt ({Format.Mbps(avg)} Mbit/s)";
        }
        else HistoryTrend.Text = $"{items.Count} mätning{(items.Count == 1 ? "" : "ar")}";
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
            FileName = $"NetInfo-rapport {_result.When:yyyy-MM-dd HHmm}",
            Filter = "Webbsida – kan skrivas ut eller sparas som PDF (*.html)|*.html|Textfil (*.txt)|*.txt",
            DefaultExt = ".html",
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            bool html = !dlg.FileName.EndsWith(".txt", StringComparison.OrdinalIgnoreCase);
            File.WriteAllText(dlg.FileName, html ? ReportHtml.Build(_result) : _result.Report, new System.Text.UTF8Encoding(true));
            if (html && MessageBox.Show("Rapporten är sparad. Vill du öppna den nu?\n\nI webbläsaren kan du skriva ut den eller spara den som PDF.",
                    AppInfo.Name, MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes)
                Infrastructure.Native.Open(dlg.FileName);
        }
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
