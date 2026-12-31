using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NetInfo.Services;

namespace NetInfo.Views;

/// <summary>
/// Avbrottsloggen: startar och stoppar bevakningen i <see cref="OutageMonitor"/> och visar läget,
/// grafen, händelserna och slutsatsen. Bevakningen fortsätter när man byter sida.
/// </summary>
public partial class OutageView : UserControl
{
    public sealed record EventRow(string When, string Length, string What, string Where, Brush Brush);
    public sealed record HistoryRow(OutageSession Session, string Title, string Summary, Brush Brush);

    /// <summary>Den bevakning som visas: den pågående, eller en tidigare som man har klickat på.</summary>
    private OutageSession? _shown;

    public OutageView()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            OutageMonitor.Changed += Refresh;
            _shown ??= OutageMonitor.Current ?? OutageMonitor.History.FirstOrDefault();
            Refresh();
        };
        Unloaded += (_, _) => OutageMonitor.Changed -= Refresh;
    }

    private Brush B(string key) => (Brush)FindResource(key);

    private void Start_Click(object sender, RoutedEventArgs e)
    {
        if (OutageMonitor.IsRunning)
        {
            OutageMonitor.Stop();
            return;
        }
        var tag = LenPanel.Children.OfType<RadioButton>().FirstOrDefault(r => r.IsChecked == true)?.Tag as string;
        var toMidnight = DateTime.Today.AddDays(1) - DateTime.Now;
        TimeSpan? duration = tag switch
        {
            // Sent på kvällen blir "till midnatt" för kort – då bevakas två timmar i stället.
            "midnight" => toMidnight.TotalMinutes >= 30 ? toMidnight : TimeSpan.FromHours(2),
            "0" or null => null,
            _ => TimeSpan.FromMinutes(int.Parse(tag)),
        };
        OutageMonitor.Start(duration);
        _shown = OutageMonitor.Current;
        Refresh();
    }

    private void Refresh()
    {
        bool running = OutageMonitor.IsRunning;
        StartButton.Content = running ? L.T("Stoppa", "Stop") : L.T("Starta bevakning", "Start monitoring");
        DurationCard.IsEnabled = !running;

        var s = _shown;
        bool live = running && s == OutageMonitor.Current;

        // Status och livevärden
        if (live)
        {
            var last = OutageMonitor.Last;
            bool bad = !last.Connected || last.InternetMs is null;
            StatusDot.Fill = B(bad ? "BadBrush" : "GoodBrush");
            StatusText.Text = bad ? L.T("Avbrott nu", "Outage now") : L.T("Bevakar", "Monitoring");
            StatusSub.Text = OutageMonitor.StopAt is { } stop
                ? L.T($"Pågått {OutageMonitor.Format(s!.Length)} · slutar {stop:HH:mm}", $"Running for {OutageMonitor.Format(s!.Length)} · ends {stop:HH:mm}")
                : L.T($"Pågått {OutageMonitor.Format(s!.Length)} · tills du stoppar", $"Running for {OutageMonitor.Format(s!.Length)} · until you stop");
            RouterText.Text = last.RouterMs is { } r ? $"{r:0} ms" : last.Connected ? L.T("Svarar inte", "Not responding") : L.T("Inget nät", "No network");
            RouterText.Foreground = B(last.RouterMs is null ? "BadBrush" : last.RouterMs > OutageMonitor.HighRouterMs ? "WarnBrush" : "TextBrush");
            RouterSub.Text = last.Rssi is { } rssi ? L.T($"Wi-Fi-signal {rssi} dBm", $"Wi-Fi signal {rssi} dBm") : L.T("Wi-Fi eller kabeln i hemmet", "Wi-Fi or the cable at home");
            InternetText.Text = last.InternetMs is { } i ? $"{i:0} ms" : L.T("Svarar inte", "Not responding");
            InternetText.Foreground = B(last.InternetMs is null ? "BadBrush" : last.InternetMs > OutageMonitor.HighInternetMs ? "WarnBrush" : "TextBrush");
            InternetSub.Text = L.T("Via operatören", "Via your provider");
        }
        else
        {
            StatusDot.Fill = B("MutedBrush");
            StatusText.Text = s is null ? L.T("Inte igång", "Not running") : L.T("Klar", "Finished");
            StatusSub.Text = s is null ? L.T("Välj hur länge och tryck Starta", "Choose how long and click Start") : $"{s.Start:d MMM HH:mm}–{s.End:HH:mm} · {s.Network}";
            RouterText.Foreground = InternetText.Foreground = B("TextBrush");
            if (s is { Samples: > 0 })
            {
                RouterText.Text = $"{100.0 * (s.Samples - s.RouterLost) / s.Samples:0.#} %";
                RouterSub.Text = L.T("av proven fick svar", "of the probes got a response");
                InternetText.Text = $"{100.0 * (s.Samples - s.InternetLost) / s.Samples:0.#} %";
                InternetSub.Text = L.T("av proven fick svar", "of the probes got a response");
            }
            else
            {
                RouterText.Text = InternetText.Text = "–";
                RouterSub.Text = L.T("Wi-Fi eller kabeln i hemmet", "Wi-Fi or the cable at home");
                InternetSub.Text = L.T("Via operatören", "Via your provider");
            }
        }

        if (s is null)
        {
            CountText.Text = "–";
            CountSub.Text = "";
            ConclusionCard.Visibility = Visibility.Collapsed;
            EventList.ItemsSource = null;
            EmptyText.Visibility = Visibility.Visible;
            Chart.SetData([], [], DateTime.Now, DateTime.Now.AddMinutes(30));
            CopyButton.IsEnabled = SaveButton.IsEnabled = false;
        }
        else
        {
            var events = OutageMonitor.EventsOf(s);
            int outages = events.Count(e => e.IsOutage), slow = events.Count - outages;
            CountText.Text = outages.ToString();
            CountText.Foreground = B(outages > 0 ? "BadBrush" : "GoodBrush");
            CountSub.Text = slow == 0 ? L.T("inga långsamma perioder", "no slow periods") : slow == 1 ? L.T("+ 1 långsam period", "+ 1 slow period") : L.T($"+ {slow} långsamma perioder", $"+ {slow} slow periods");

            var (title, text, level) = OutageMonitor.Conclusion(s);
            ConclusionTitle.Text = live ? L.T("Hittills: ", "So far: ") + title : title;
            ConclusionText.Text = text;
            ConclusionIcon.Text = level switch { 0 => "\uE73E", 1 => "\uE7BA", _ => "\uE783" };
            ConclusionIcon.Foreground = B(level switch { 0 => "GoodBrush", 1 => "WarnBrush", _ => "BadBrush" });
            ConclusionCard.Visibility = Visibility.Visible;

            EventList.ItemsSource = events.OrderByDescending(e => e.Start).Select(e => new EventRow(
                e.Start.Date == DateTime.Today ? e.Start.ToString("HH:mm:ss") : e.Start.ToString("d MMM HH:mm"),
                OutageMonitor.Format(e.Duration),
                e.IsOutage ? L.T("Avbrott", "Outage") : e.WorstMs is { } w ? L.T($"Långsamt ({w:0} ms)", $"Slow ({w:0} ms)") : L.T("Långsamt", "Slow"),
                OutageMonitor.WhereText(e.Where, s.IsWifi) + (e.Rssi is { } r ? $" · signal {r} dBm" : ""),
                B(e.IsOutage ? "BadBrush" : "WarnBrush"))).ToList();
            EmptyText.Visibility = events.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            EmptyText.Text = live ? L.T("Inga händelser än – bra!", "No events yet – good!") : L.T("Inga händelser under bevakningen.", "No events during the monitoring.");

            var to = live && OutageMonitor.StopAt is { } st ? st : s.End ?? DateTime.Now;
            Chart.SetData(OutageMonitor.MinutesOf(s), events, s.Start, to);
            CopyButton.IsEnabled = SaveButton.IsEnabled = s.Samples > 0;
        }
        Chart.InternetBrush = B("AccentBrush");
        Chart.RouterBrush = B("Accent2Brush");
        Chart.TextBrush = B("MutedBrush");

        // Tidigare bevakningar (utom den pågående)
        var history = OutageMonitor.History.Where(h => !(running && h.Start == OutageMonitor.Current?.Start)).ToList();
        HistoryList.ItemsSource = history.Select(h =>
        {
            int n = h.Events.Count(e => e.IsOutage);
            return new HistoryRow(h,
                $"{h.Start:ddd d MMM HH:mm} · {OutageMonitor.Format(h.Length)} · {h.Network}" + (h == _shown ? L.T("  (visas)", "  (shown)") : ""),
                n == 0 ? L.T("Inga avbrott", "No outages") : n == 1 ? L.T("1 avbrott", "1 outage") : L.T($"{n} avbrott", $"{n} outages"),
                B(n == 0 ? "GoodBrush" : "BadBrush"));
        }).ToList();
        HistoryPanel.Visibility = history.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void History_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: OutageSession s })
        {
            _shown = s;
            Refresh();
        }
    }

    private void ClearHistory_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(L.T("Ta bort alla tidigare bevakningar?", "Delete all earlier monitoring sessions?"), AppInfo.Name, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        OutageMonitor.ClearHistory();
        _shown = OutageMonitor.IsRunning ? OutageMonitor.Current : null;
        Refresh();
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_shown is not { } s) return;
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = L.T("Spara avbrottslogg", "Save outage log"),
            FileName = L.T($"NetInfo-avbrottslogg {s.Start:yyyy-MM-dd HHmm}", $"NetInfo outage log {s.Start:yyyy-MM-dd HHmm}"),
            Filter = L.T("Webbsida – kan skrivas ut eller sparas som PDF (*.html)|*.html|Textfil (*.txt)|*.txt", "Web page – can be printed or saved as PDF (*.html)|*.html|Text file (*.txt)|*.txt"),
            DefaultExt = ".html",
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            bool html = !dlg.FileName.EndsWith(".txt", StringComparison.OrdinalIgnoreCase);
            File.WriteAllText(dlg.FileName, html ? OutageReportHtml.Build(s) : ReportText(s), new UTF8Encoding(true));
            if (html && MessageBox.Show(L.T("Rapporten är sparad. Vill du öppna den nu?\n\nI webbläsaren väljer du Skriv ut → Spara som PDF för att få en PDF att skicka till operatören.", "The report has been saved. Do you want to open it now?\n\nIn the browser, choose Print → Save as PDF to get a PDF to send to your provider."),
                    AppInfo.Name, MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes)
                Infrastructure.Native.Open(dlg.FileName);
        }
        catch (Exception ex)
        {
            MessageBox.Show(L.T($"Kunde inte spara filen:\n{ex.Message}", $"Could not save the file:\n{ex.Message}"), AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (_shown is not { } s) return;
        try { Clipboard.SetText(ReportText(s)); } catch { /* urklipp låst */ }
    }

    /// <summary>Rapporten som ren text (för urklipp och .txt).</summary>
    private static string ReportText(OutageSession s)
    {
        var sb = new StringBuilder();
        sb.AppendLine(L.T($"Avbrottslogg från {AppInfo.Name} {AppInfo.DisplayVersion}", $"Outage log from {AppInfo.Name} {AppInfo.DisplayVersion}"));
        sb.AppendLine(L.T($"Nät: {s.Network} ({(s.IsWifi ? "Wi-Fi" : "kabel")})", $"Network: {s.Network} ({(s.IsWifi ? "Wi-Fi" : "cable")})"));
        sb.AppendLine(L.T($"Tid: {s.Start:yyyy-MM-dd HH:mm} – {(s.End ?? DateTime.Now):yyyy-MM-dd HH:mm} ({OutageMonitor.Format(s.Length)})", $"Time: {s.Start:yyyy-MM-dd HH:mm} – {(s.End ?? DateTime.Now):yyyy-MM-dd HH:mm} ({OutageMonitor.Format(s.Length)})"));
        if (s.Samples > 0)
        {
            sb.AppendLine(L.T($"Prov var {OutageMonitor.IntervalMs / 1000}:e sekund: {s.Samples} st. ", $"One probe every {OutageMonitor.IntervalMs / 1000} seconds: {s.Samples} probes. ") +
                          L.T($"Routern svarade på {100.0 * (s.Samples - s.RouterLost) / s.Samples:0.#} %, internet (1.1.1.1/8.8.8.8) på {100.0 * (s.Samples - s.InternetLost) / s.Samples:0.#} %.", $"The router responded to {100.0 * (s.Samples - s.RouterLost) / s.Samples:0.#} %, the internet (1.1.1.1/8.8.8.8) to {100.0 * (s.Samples - s.InternetLost) / s.Samples:0.#} %."));
        }
        var (title, text, _) = OutageMonitor.Conclusion(s);
        sb.AppendLine();
        sb.AppendLine(title);
        sb.AppendLine(text);
        sb.AppendLine();
        sb.AppendLine(L.T("Start\t\tSlut\t\tLängd\tVad\tVar låg felet?", "Start\t\tEnd\t\tLength\tWhat\tWhere was the fault?"));
        foreach (var ev in OutageMonitor.EventsOf(s).OrderBy(x => x.Start))
        {
            sb.AppendLine($"{ev.Start:yyyy-MM-dd HH:mm:ss}\t{ev.End:HH:mm:ss}\t{OutageMonitor.Format(ev.Duration)}\t" +
                          $"{(ev.IsOutage ? L.T("Avbrott", "Outage") : L.T("Långsamt", "Slow"))}\t{OutageMonitor.WhereText(ev.Where, s.IsWifi)}");
        }
        return sb.ToString();
    }
}
