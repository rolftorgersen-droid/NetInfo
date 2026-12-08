using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using NetInfo.Infrastructure;
using NetInfo.Services;
using Ellipse = System.Windows.Shapes.Ellipse;

namespace NetInfo.Views;

/// <summary>
/// Täckningskarta (heatmap): planritning, routerns plats och mätpunkter. Varje mätning läser signalen
/// till den egna anslutningen i 6 sekunder, pingar routern och skannar alla nät i närheten, så att
/// kartan kan visas både för anslutningen och per band.
/// </summary>
public partial class HeatmapView : UserControl
{
    private const double BlankWidth = 1200, BlankHeight = 800;
    private const int MeasureSteps = 12; // 12 × 0,5 s = 6 s

    private readonly DispatcherTimer _live = new() { Interval = TimeSpan.FromSeconds(1) };
    private bool _measuring, _liveBusy, _placingRouter;

    private HeatProject? _project;
    private HeatPoint? _selected;
    private Point? _pending;          // vald plats för nästa mätning (0–1)
    private HeatLayer _layer = HeatLayer.Connected;
    private double _w = BlankWidth, _h = BlankHeight;

    public HeatmapView()
    {
        InitializeComponent();
        NasFolder.Text = AppSettings.Current.LocalSpeedFolder;
        NasEachPoint.IsChecked = AppSettings.Current.HeatmapLocalSpeed;
        _live.Tick += async (_, _) => await LiveAsync();
        Loaded += async (_, _) =>
        {
            _live.Start();
            if (_project is null) Open(HeatmapStore.Items.OrderByDescending(p => p.Created).FirstOrDefault());
            await LiveAsync();
        };
        Unloaded += (_, _) => _live.Stop();
    }

    // ------------------------------------------------------------------ Kartor

    private void Open(HeatProject? project)
    {
        _project = project;
        _selected = null;
        _pending = null;
        _placingRouter = false;
        LoadPlan();
        RenderTabs();
        Render();
    }

    private void RenderTabs()
    {
        MapTabs.Children.Clear();
        var has = HeatmapStore.Items.Count > 0;
        EmptyCard.Visibility = has ? Visibility.Collapsed : Visibility.Visible;
        MapArea.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
        ImageButton.IsEnabled = ExportButton.IsEnabled = DeleteButton.IsEnabled = NameBox.IsEnabled = _project is not null;
        NameBox.Text = _project?.Name ?? "";
        if (!has) return;

        var bar = new Border { Style = (Style)FindResource("SegmentBar") };
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var p in HeatmapStore.Items.OrderBy(q => q.Created))
        {
            var rb = new RadioButton
            {
                Style = (Style)FindResource("Segment"),
                GroupName = "Map",
                Content = string.IsNullOrWhiteSpace(p.Name) ? "Karta" : p.Name,
                IsChecked = p == _project,
                Tag = p,
            };
            rb.Checked += (s, _) =>
            {
                if (s is RadioButton { Tag: HeatProject hp } && hp != _project) Open(hp);
            };
            panel.Children.Add(rb);
        }
        bar.Child = panel;
        MapTabs.Children.Add(bar);
    }

    private void New_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Välj planritning",
            Filter = "Bilder|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff|Alla filer|*.*",
        };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        CreateProject(System.IO.Path.GetFileNameWithoutExtension(dlg.FileName), dlg.FileName);
    }

    private void NewBlank_Click(object sender, RoutedEventArgs e) => CreateProject("Min karta", null);

    private void CreateProject(string name, string? imagePath)
    {
        var p = new HeatProject { Name = name };
        if (imagePath is not null && !TryImport(p, imagePath)) return;
        HeatmapStore.Items.Add(p);
        HeatmapStore.Save();
        Open(p);
    }

    private void ChangeImage_Click(object sender, RoutedEventArgs e)
    {
        if (_project is null) return;
        var dlg = new OpenFileDialog
        {
            Title = "Välj ny planritning",
            Filter = "Bilder|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff|Alla filer|*.*",
        };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        if (_project.Points.Count > 0 &&
            MessageBox.Show("Mätpunkterna ligger kvar på samma ställen i förhållande till bilden. Byt planritning?", AppInfo.Name,
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        if (!TryImport(_project, dlg.FileName)) return;
        HeatmapStore.Save();
        Open(_project);
    }

    private static bool TryImport(HeatProject p, string path)
    {
        try
        {
            // Kontrollera att bilden går att läsa innan den kopieras.
            _ = LoadBitmap(path);
            p.ImageFile = HeatmapStore.ImportImage(p.Id, path);
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Bilden kunde inte läsas in.\n\n{ex.Message}", AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
    }

    private void DeleteMap_Click(object sender, RoutedEventArgs e)
    {
        if (_project is null) return;
        if (MessageBox.Show($"Ta bort kartan \"{_project.Name}\" och alla dess mätpunkter?", AppInfo.Name,
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        HeatmapStore.Delete(_project);
        Open(HeatmapStore.Items.OrderByDescending(p => p.Created).FirstOrDefault());
    }

    private void NameBox_LostFocus(object sender, RoutedEventArgs e) => SaveName();

    private void NameBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) SaveName();
    }

    private void SaveName()
    {
        if (_project is null) return;
        var name = NameBox.Text.Trim();
        if (name.Length == 0 || name == _project.Name) return;
        _project.Name = name;
        HeatmapStore.Save();
        RenderTabs();
    }

    // ------------------------------------------------------------------ Planritning

    private static BitmapImage LoadBitmap(string path)
    {
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad; // låser inte filen
        bmp.UriSource = new Uri(path);
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }

    private void LoadPlan()
    {
        BitmapImage? bmp = null;
        if (_project is not null && HeatmapStore.ImagePath(_project) is { } path)
        {
            try { bmp = LoadBitmap(path); } catch { /* visa tom ruta */ }
        }

        if (bmp is not null)
        {
            _w = bmp.PixelWidth;
            _h = bmp.PixelHeight;
            PlanImage.Source = bmp;
            BlankFill.Visibility = BlankGrid.Visibility = Visibility.Collapsed;
        }
        else
        {
            _w = BlankWidth;
            _h = BlankHeight;
            PlanImage.Source = null;
            BlankFill.Visibility = BlankGrid.Visibility = Visibility.Visible;
            var line = new GeometryDrawing(null, new Pen(Res("BorderBrush"), 1), new RectangleGeometry(new Rect(0, 0, 50, 50)));
            BlankGrid.Fill = new DrawingBrush(line)
            {
                TileMode = TileMode.Tile,
                Viewport = new Rect(0, 0, 50, 50),
                ViewportUnits = BrushMappingMode.Absolute,
            };
        }
        MapRoot.Width = _w;
        MapRoot.Height = _h;
        Markers.Width = _w;
        Markers.Height = _h;
    }

    /// <summary>Storlek på markörer och text i förhållande till kartans storlek, så de ser lika stora ut oavsett bild.</summary>
    private double Scale => Math.Max(_w, _h) / 1000.0;

    // ------------------------------------------------------------------ Klick på kartan

    private void Map_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_project is null || _measuring) return;
        var pos = e.GetPosition(MapRoot);
        var p = new Point(Math.Clamp(pos.X / _w, 0, 1), Math.Clamp(pos.Y / _h, 0, 1));

        if (_placingRouter)
        {
            _project.RouterX = p.X;
            _project.RouterY = p.Y;
            _placingRouter = false;
            HeatmapStore.Save();
            Render();
            return;
        }

        // Klick nära en befintlig punkt väljer den.
        var hitRadius = 18 * Scale;
        var hit = _project.Points
            .Select(pt => (pt, d: Math.Sqrt(Math.Pow((pt.X - p.X) * _w, 2) + Math.Pow((pt.Y - p.Y) * _h, 2))))
            .Where(x => x.d <= hitRadius)
            .OrderBy(x => x.d)
            .Select(x => x.pt)
            .FirstOrDefault();
        if (hit is not null)
        {
            _selected = hit;
            _pending = null;
        }
        else
        {
            _selected = null;
            _pending = p;
        }
        Render();
        if (_pending is not null) PointName.Focus();
    }

    private void Router_Click(object sender, RoutedEventArgs e)
    {
        _placingRouter = !_placingRouter;
        Render();
    }

    // ------------------------------------------------------------------ Mätning

    private async Task LiveAsync()
    {
        if (_liveBusy || _measuring) return;
        _liveBusy = true;
        try
        {
            WifiConnection? w = null;
            bool denied = false;
            try { w = await Task.Run(WlanService.GetCurrentConnection); }
            catch (WifiAccessDeniedException) { denied = true; }

            NoWifiCard.Visibility = w is null ? Visibility.Visible : Visibility.Collapsed;
            AccessButton.Visibility = denied ? Visibility.Visible : Visibility.Collapsed;
            NoWifiText.Text = denied
                ? "Windows döljer Wi-Fi-signalen tills NetInfo får använda platstjänsten. Tryck på Tillåt åtkomst. NetInfo läser aldrig din position."
                : "Datorn är inte ansluten via Wi-Fi. Täckningskartan mäter Wi-Fi-signalen där du står.";
            _hasWifi = w is not null;
            UpdateMeasureButton();
            if (w is null)
            {
                LiveRssi.Text = "–";
                LiveBars.Bars = 0;
                LiveSub.Text = "";
                return;
            }
            LiveRssi.Text = w.Rssi.ToString();
            LiveBars.Bars = WlanService.RssiBars(w.Rssi);
            LiveSub.Text = $"{WlanService.RssiText(w.Rssi)} · {w.Ssid} · {w.Band}" + (w.Channel > 0 ? $" · kanal {w.Channel}" : "");
        }
        finally { _liveBusy = false; }
    }

    private bool _hasWifi;

    private void UpdateMeasureButton() =>
        MeasureButton.IsEnabled = _hasWifi && !_measuring && _project is not null && (_pending is not null || _selected is not null);

    private async void Location_Click(object sender, RoutedEventArgs e)
    {
        await LocationAccess.EnsureAsync();
        await LiveAsync();
    }

    private void PointName_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && MeasureButton.IsEnabled) Measure_Click(sender, e);
    }

    private async void Measure_Click(object sender, RoutedEventArgs e)
    {
        if (_measuring || _project is null) return;
        var project = _project;
        var target = _pending ?? (_selected is null ? (Point?)null : new Point(_selected.X, _selected.Y));
        if (target is null) return;
        var replacing = _pending is null ? _selected : null;

        _measuring = true;
        UpdateMeasureButton();
        ProgressPanel.Visibility = Visibility.Visible;
        ProgressText.Text = "Mäter i 6 sekunder – stå still med datorn…";
        Progress.Value = 0;
        try
        {
            var gw = NetworkInfoService.GetDefaultGateway();
            var samples = new List<WifiConnection>();
            var pings = new List<double?>();

            var pingTask = gw is null ? Task.CompletedTask : Task.Run(async () =>
            {
                for (int i = 0; i < 6; i++)
                {
                    var r = await PingService.PingAsync(gw, 1000);
                    lock (pings) pings.Add(r.Success ? r.RoundtripMs : null);
                    await Task.Delay(500);
                }
            });

            // Skanningen av närliggande nät körs samtidigt – den ger signalen per band.
            var scanTask = Task.Run(async () =>
            {
                try { return await WlanService.ScanAsync(); }
                catch { return (IReadOnlyList<WifiNetwork>)Array.Empty<WifiNetwork>(); }
            });

            for (int i = 0; i < MeasureSteps; i++)
            {
                try
                {
                    if (await Task.Run(WlanService.GetCurrentConnection) is { } w) samples.Add(w);
                }
                catch (WifiAccessDeniedException) { break; }
                Progress.Value = (i + 1) / (double)MeasureSteps;
                LiveRssi.Text = samples.Count > 0 ? samples[^1].Rssi.ToString() : "–";
                await Task.Delay(500);
            }
            ProgressText.Text = "Läser in närliggande nät…";
            await pingTask;
            var networks = await scanTask;

            if (samples.Count == 0)
            {
                MessageBox.Show("Ingen Wi-Fi-signal kunde mätas. Kontrollera att datorn är ansluten via Wi-Fi.", AppInfo.Name,
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            // Hastigheten i hemnätet mot NAS:en (efter skanningen, som annars stör mätningen).
            LocalSpeedResult? speed = null;
            var folder = AppSettings.Current.LocalSpeedFolder;
            if (NasEachPoint.IsChecked == true && folder.Length > 0)
            {
                Progress.IsIndeterminate = true;
                try
                {
                    speed = await LocalSpeedService.RunAsync(folder, 4, new Progress<string>(t => ProgressText.Text = t + " stå still med datorn."));
                    ShowNasStatus(null);
                }
                catch (Exception ex)
                {
                    ShowNasStatus($"Hastigheten kunde inte mätas: {ex.Message}", bad: true);
                }
                finally { Progress.IsIndeterminate = false; }
            }

            var last = samples[^1];
            List<double> ok;
            lock (pings) ok = pings.Where(p => p is not null).Select(p => p!.Value).ToList();
            var name = PointName.Text.Trim();
            var point = new HeatPoint
            {
                X = target.Value.X,
                Y = target.Value.Y,
                Name = name.Length > 0 ? name : replacing?.Name ?? "",
                When = DateTime.Now,
                Ssid = last.Ssid,
                Bssid = samples.GroupBy(s => s.Bssid).OrderByDescending(g => g.Count()).First().Key,
                Band = last.Band,
                Channel = last.Channel,
                AvgRssi = (int)Math.Round(samples.Average(s => s.Rssi)),
                MinRssi = samples.Min(s => s.Rssi),
                MaxRssi = samples.Max(s => s.Rssi),
                LinkMbps = samples.Average(s => s.TxMbps),
                RouterMs = ok.Count == 0 ? null : ok.Average(),
                RouterLoss = pings.Count == 0 ? 0 : (pings.Count - ok.Count) * 100.0 / pings.Count,
                Networks = networks.Select(n => new HeatNetwork(n.Ssid, n.Bssid, n.Band, n.Channel, n.Rssi)).ToList(),
                LocalDownMbps = speed?.DownMbps,
                LocalUpMbps = speed?.UpMbps,
            };
            if (replacing is not null) project.Points.Remove(replacing);
            project.Points.Add(point);
            HeatmapStore.Save();

            PointName.Text = "";
            _pending = null;
            _selected = point;
            if (project == _project) Render();
        }
        finally
        {
            _measuring = false;
            ProgressPanel.Visibility = Visibility.Collapsed;
            UpdateMeasureButton();
        }
    }

    // ------------------------------------------------------------------ Hastighet i hemnätet

    private void SaveNasFolder()
    {
        var folder = NasFolder.Text.Trim().TrimEnd('\\');
        if (folder == AppSettings.Current.LocalSpeedFolder) return;
        AppSettings.Current.LocalSpeedFolder = folder;
        AppSettings.Current.Save();
        ShowNasStatus(null);
    }

    private void NasFolder_LostFocus(object sender, RoutedEventArgs e) => SaveNasFolder();

    private void NasEachPoint_Click(object sender, RoutedEventArgs e)
    {
        AppSettings.Current.HeatmapLocalSpeed = NasEachPoint.IsChecked == true;
        AppSettings.Current.Save();
    }

    private void NasBrowse_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "Välj en delad mapp på NAS:en" };
        if (NasFolder.Text.Trim() is { Length: > 0 } current && Directory.Exists(current)) dlg.InitialDirectory = current;
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        NasFolder.Text = dlg.FolderName;
        SaveNasFolder();
    }

    private async void NasTest_Click(object sender, RoutedEventArgs e)
    {
        SaveNasFolder();
        var folder = AppSettings.Current.LocalSpeedFolder;
        NasTestButton.IsEnabled = false;
        try
        {
            ShowNasStatus("Kontrollerar mappen…");
            if (await Task.Run(() => LocalSpeedService.Validate(folder)) is { } error)
            {
                ShowNasStatus(error, bad: true);
                return;
            }
            var r = await LocalSpeedService.RunAsync(folder, 4, new Progress<string>(t => ShowNasStatus(t)));
            var sb = new StringBuilder($"↓ {Format.Mbps(r.DownMbps)} Mbit/s · ↑ {Format.Mbps(r.UpMbps)} Mbit/s");
            if (_hasWifi && LiveRssi.Text is { Length: > 1 } rssi) sb.Append($" vid {rssi} dBm");
            sb.Append('.');
            if (!r.Uncached) sb.Append(" Nedladdningen kan delvis ha lästs från datorns cache och visa för högt.");
            if (Math.Max(r.DownMbps, r.UpMbps) is > 0 and < 2) sb.Append(" Mycket lågt – kontrollera att datorn är ansluten till hemnätet.");
            ShowNasStatus(sb.ToString());
        }
        catch (Exception ex)
        {
            ShowNasStatus($"Testet misslyckades: {ex.Message}", bad: true);
        }
        finally { NasTestButton.IsEnabled = true; }
    }

    private void ShowNasStatus(string? text, bool bad = false)
    {
        NasStatus.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
        NasStatus.Text = text ?? "";
        NasStatus.Foreground = bad ? Res("BadBrush") : Res("MutedBrush");
    }

    private void RemovePoint_Click(object sender, RoutedEventArgs e)
    {
        if (_project is null || _selected is null) return;
        _project.Points.Remove(_selected);
        _selected = null;
        HeatmapStore.Save();
        Render();
    }

    private void Layer_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Tag: string tag } && Enum.TryParse<HeatLayer>(tag, out var layer))
        {
            _layer = layer;
            if (IsLoaded) Render();
        }
    }

    // ------------------------------------------------------------------ Rita

    /// <summary>Punkterna i ordning, numrerade från 1.</summary>
    private List<HeatPoint> Ordered() => _project?.Points.OrderBy(p => p.When).ToList() ?? [];

    private static string PointLabel(HeatPoint p, List<HeatPoint> ordered)
    {
        var no = ordered.IndexOf(p) + 1;
        return p.Name.Length > 0 ? $"{no}. {p.Name}" : $"Punkt {no}";
    }

    private void Render()
    {
        Markers.Children.Clear();
        HeatImage.Source = null;
        UpdateMeasureButton();
        RouterButton.Content = _placingRouter ? "Klicka där routern står…" : _project?.RouterX is null ? "Markera routern" : "Flytta routern";
        RouterButton.Style = (Style)FindResource(_placingRouter ? "PrimaryButton" : "BaseButton");
        if (_project is null)
        {
            PointCard.Visibility = SummaryCard.Visibility = LayerNote.Visibility = Visibility.Collapsed;
            return;
        }

        var s = Scale;
        var own = HeatmapMath.OwnSsid(_project);
        var ordered = Ordered();
        var values = ordered
            .Select(q => (p: q, v: HeatmapMath.Value(q, _layer, own)))
            .Where(x => x.v is not null)
            .Select(x => (x.p, v: x.v!.Value))
            .ToList();

        // Lagret
        Layer24.IsEnabled = HeatmapMath.LayerHasData(_project, HeatLayer.Band24, own) || _project.Points.Count == 0;
        Layer5.IsEnabled = HeatmapMath.LayerHasData(_project, HeatLayer.Band5, own) || _project.Points.Count == 0;
        Layer6.IsEnabled = HeatmapMath.LayerHasData(_project, HeatLayer.Band6, own) || _project.Points.Count == 0;
        LayerSpeed.IsEnabled = HeatmapMath.LayerHasData(_project, HeatLayer.Speed, own) || _project.Points.Count == 0;
        LayerNote.Visibility = Visibility.Collapsed;
        if (_layer == HeatLayer.Speed && _project.Points.Count > 0)
        {
            var missing = _project.Points.Count(q => q.LocalDownMbps is null);
            if (missing > 0)
            {
                LayerNote.Text = missing == _project.Points.Count
                    ? "Ingen punkt har mätts mot NAS:en än. Ange mappen under Hastighet i hemnätet och mät igen."
                    : $"{missing} punkter mättes utan hastighetstest och visas inte i det här lagret. Mät om dem för att få med dem.";
                LayerNote.Visibility = Visibility.Visible;
            }
        }
        else if (_layer != HeatLayer.Connected && _project.Points.Count > 0)
        {
            if (!HeatmapMath.LayerHasData(_project, _layer, own))
            {
                LayerNote.Text = $"{own} har inte hörts på {HeatmapMath.BandOf(_layer)} vid någon mätpunkt.";
                LayerNote.Visibility = Visibility.Visible;
            }
            else if (_project.Points.Any(q => q.Networks.Count == 0))
            {
                LayerNote.Text = "Vissa punkter mättes utan skanning av närliggande nät och visas inte i det här lagret.";
                LayerNote.Visibility = Visibility.Visible;
            }
        }

        // Värmekartan
        double goodShare = 0;
        if (values.Count > 0)
        {
            var r = HeatmapMath.Render(values.Select(x => (x.p.X, x.p.Y, x.v)).ToList(), _w / _h, _layer);
            HeatImage.Source = r.Bitmap;
            goodShare = r.GoodShare;
        }

        // Routern
        if (_project.RouterX is double rx && _project.RouterY is double ry)
            AddRouterMarker(rx * _w, ry * _h, s);

        // Mätpunkterna
        foreach (var (p, v) in values)
            AddPointMarker(p, v, s, p == _selected);
        foreach (var p in ordered.Where(q => values.All(x => x.p != q)))
            AddPointMarker(p, null, s, p == _selected);

        // Vald plats för nästa mätning
        if (_pending is Point pend)
        {
            var d = 26 * s;
            var ring = new Ellipse
            {
                Width = d, Height = d,
                Stroke = Brushes.White, StrokeThickness = 3 * s,
                StrokeDashArray = new DoubleCollection { 2, 1.5 },
                Fill = new SolidColorBrush(Color.FromArgb(60, 255, 255, 255)),
            };
            Canvas.SetLeft(ring, pend.X * _w - d / 2);
            Canvas.SetTop(ring, pend.Y * _h - d / 2);
            Markers.Children.Add(ring);
        }

        HintText.Text = _placingRouter
            ? "Klicka på kartan där routern står."
            : _pending is not null
                ? "Ställ dig på den markerade platsen och tryck Mät här."
                : _selected is not null
                    ? "Punkten är vald. Klicka på en tom plats på kartan för en ny mätning."
                    : "Klicka på kartan där du står med datorn.";

        RenderPointCard(ordered, own);
        RenderSummary(values, ordered, goodShare);
    }

    private void AddRouterMarker(double x, double y, double s)
    {
        var d = 34 * s;
        var marker = new Grid { Width = d, Height = d };
        marker.Children.Add(new Ellipse { Fill = Res("AccentBrush"), Stroke = Brushes.White, StrokeThickness = 2.5 * s });
        marker.Children.Add(new TextBlock
        {
            Text = "",
            FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            FontSize = 17 * s,
            Foreground = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        });
        Canvas.SetLeft(marker, x - d / 2);
        Canvas.SetTop(marker, y - d / 2);
        Markers.Children.Add(marker);
        AddLabel("Router", x, y + d / 2 + 2 * s, s, bold: true);
    }

    private void AddPointMarker(HeatPoint p, double? value, double s, bool selected)
    {
        var d = (selected ? 24 : 18) * s;
        var dot = new Ellipse
        {
            Width = d, Height = d,
            Fill = value is double v ? new SolidColorBrush(HeatmapMath.ColorFor(_layer, v)) : Res("MutedBrush"),
            Stroke = selected ? Res("AccentBrush") : Brushes.White,
            StrokeThickness = (selected ? 4 : 2.5) * s,
        };
        double x = p.X * _w, y = p.Y * _h;
        Canvas.SetLeft(dot, x - d / 2);
        Canvas.SetTop(dot, y - d / 2);
        Markers.Children.Add(dot);
        AddLabel(value is double vv ? ValueText(vv, shortUnit: true) : "–", x, y + d / 2 + 2 * s, s, bold: selected);
    }

    /// <summary>Ett värde i det valda lagrets enhet som text.</summary>
    private string ValueText(double v, bool shortUnit = false)
    {
        if (_layer == HeatLayer.Speed) return $"{Format.Mbps(v)}" + (shortUnit ? "" : " Mbit/s");
        if (v <= HeatmapMath.Unheard) return "hörs ej";
        return shortUnit ? $"{v:0}" : $"{v:0} dBm";
    }

    private void AddLabel(string text, double cx, double top, double s, bool bold)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontSize = 13 * s,
            FontWeight = bold ? FontWeights.Bold : FontWeights.SemiBold,
            Foreground = Brushes.White,
            Padding = new Thickness(5 * s, 1 * s, 5 * s, 1 * s),
        };
        var box = new Border
        {
            Child = tb,
            Background = new SolidColorBrush(Color.FromArgb(190, 10, 16, 28)),
            CornerRadius = new CornerRadius(4 * s),
        };
        box.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Canvas.SetLeft(box, cx - box.DesiredSize.Width / 2);
        Canvas.SetTop(box, top);
        Markers.Children.Add(box);
    }

    private void RenderPointCard(List<HeatPoint> ordered, string own)
    {
        if (_selected is not { } p || _project is null)
        {
            PointCard.Visibility = Visibility.Collapsed;
            return;
        }
        PointCard.Visibility = Visibility.Visible;
        PointTitle.Text = PointLabel(p, ordered);
        var (rating, key) = Rate(p.AvgRssi);
        PointRating.Text = rating;
        PointRating.Foreground = Res(key);

        var sb = new StringBuilder();
        sb.AppendLine($"Signal: {p.AvgRssi} dBm (min {p.MinRssi}, max {p.MaxRssi})");
        sb.AppendLine($"Länk: {Format.Mbps(p.LinkMbps)} Mbit/s");
        sb.AppendLine($"Nät: {p.Ssid} · {p.Band}" + (p.Channel > 0 ? $" · kanal {p.Channel}" : ""));
        sb.AppendLine($"Åtkomstpunkt: {p.Bssid}");
        sb.AppendLine("Router: " + (p.RouterMs is null ? "svarar inte" : Format.Ms(p.RouterMs) + (p.RouterLoss > 0 ? $" · {p.RouterLoss:0} % förlust" : "")));
        if (p.LocalDownMbps is double down)
            sb.AppendLine($"Hemnätet (NAS): ↓ {Format.Mbps(down)} · ↑ {Format.Mbps(p.LocalUpMbps ?? 0)} Mbit/s");

        if (p.Networks.Count > 0)
        {
            var perBand = new[] { HeatLayer.Band24, HeatLayer.Band5, HeatLayer.Band6 }
                .Select(l => (band: HeatmapMath.BandOf(l)!, v: HeatmapMath.Value(p, l, own)))
                .Where(x => x.v is not null && x.v > HeatmapMath.Unheard)
                .Select(x => $"{x.band} {x.v:0} dBm")
                .ToList();
            sb.AppendLine("Ditt nät per band: " + (perBand.Count > 0 ? string.Join(" · ", perBand) : "–"));

            var sameChannel = p.Networks
                .Where(n => n.Channel == p.Channel && n.Band == p.Band && n.Ssid != own)
                .OrderByDescending(n => n.Rssi)
                .ToList();
            sb.Append(sameChannel.Count == 0
                ? $"Inga andra nät på kanal {p.Channel}."
                : $"Andra nät på kanal {p.Channel}: {sameChannel.Count} (starkast {sameChannel[0].Rssi} dBm)");
            sb.AppendLine();
            sb.Append($"Nät som hördes här: {p.Networks.Select(n => n.Ssid).Distinct().Count()}");
        }
        else sb.Append("Ingen skanning av närliggande nät gjordes vid den här punkten.");
        sb.AppendLine().Append($"Mätt {p.When:yyyy-MM-dd HH:mm}");
        PointDetails.Text = sb.ToString();
    }

    private void RenderSummary(List<(HeatPoint p, double v)> values, List<HeatPoint> ordered, double goodShare)
    {
        if (_project is null || values.Count == 0)
        {
            SummaryCard.Visibility = Visibility.Collapsed;
            return;
        }
        var sb = new StringBuilder();
        var speed = _layer == HeatLayer.Speed;
        var limit = HeatmapMath.GoodFor(_layer);
        var what = speed ? "hastighet" : "signal";
        var good = values.Count(x => x.v >= limit);
        sb.Append($"{values.Count} mätpunkter, {good} med bra {what} (minst {(speed ? $"{limit:0} Mbit/s" : $"{limit:0} dBm")}). ");
        if (values.Count >= 3)
            sb.Append($"Ungefär {goodShare * 100:0} % av det mätta området har bra {what}. ");
        if (speed)
            sb.Append($"Snabbast {Format.Mbps(values.Max(x => x.v))} Mbit/s, långsammast {Format.Mbps(values.Min(x => x.v))} Mbit/s. ");

        var weak = values.Where(x => x.v < limit).OrderBy(x => x.v).ToList();
        if (weak.Count > 0)
        {
            sb.Append((speed ? "Långsammast: " : "Svagast: ") + string.Join(", ", weak.Take(3).Select(x =>
                $"{PointLabel(x.p, ordered)} ({ValueText(x.v)})")) + ". ");

            if (_project.RouterX is double rx && _project.RouterY is double ry)
            {
                // Åt vilket håll från routern ligger de svaga punkterna?
                double dx = weak.Average(x => x.p.X - rx) * _w, dy = weak.Average(x => x.p.Y - ry) * _h;
                var dir = Math.Abs(dx) > Math.Abs(dy) * 1.5 ? (dx > 0 ? "åt höger" : "åt vänster")
                    : Math.Abs(dy) > Math.Abs(dx) * 1.5 ? (dy > 0 ? "nedåt" : "uppåt")
                    : $"{(dy > 0 ? "ned" : "upp")} åt {(dx > 0 ? "höger" : "vänster")}";
                sb.Append($"De svaga platserna ligger främst {dir} från routern på kartan – där gör en flytt av routern eller en mesh-nod mest nytta.");
            }
            else sb.Append("Markera var routern står, så ser du bättre åt vilket håll täckningen behöver förbättras.");
        }
        else sb.Append(values.Count >= 2 ? "Bra täckning vid alla mätpunkter." : "Mät på fler ställen för att se hur täckningen ser ut.");

        SummaryText.Text = sb.ToString();
        SummaryCard.Visibility = Visibility.Visible;
    }

    private static (string, string) Rate(int rssi) => rssi switch
    {
        >= -55 => ("Utmärkt", "GoodBrush"),
        >= -67 => ("Bra", "AccentBrush"),
        >= -75 => ("Svag – lägre hastighet", "WarnBrush"),
        _ => ("Mycket svag – risk för avbrott", "BadBrush"),
    };

    // ------------------------------------------------------------------ Export

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        if (_project is null) return;
        var dlg = new SaveFileDialog
        {
            Title = "Spara täckningskartan som bild",
            Filter = "PNG-bild|*.png",
            FileName = $"Täckningskarta {(_project.Name.Length > 0 ? _project.Name + " " : "")}{DateTime.Now:yyyy-MM-dd}.png",
        };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            // Stora planritningar sparas i högst 2400 bildpunkters bredd.
            var factor = Math.Min(1, 2400 / Math.Max(_w, _h));
            int pw = Math.Max(1, (int)Math.Round(_w * factor)), ph = Math.Max(1, (int)Math.Round(_h * factor));
            MapRoot.Measure(new Size(_w, _h));
            MapRoot.Arrange(new Rect(0, 0, _w, _h));
            var rtb = new RenderTargetBitmap(pw, ph, 96 * factor, 96 * factor, PixelFormats.Pbgra32);
            var bg = new DrawingVisual();
            using (var dc = bg.RenderOpen())
                dc.DrawRectangle(Res("BgBrush"), null, new Rect(0, 0, _w, _h));
            rtb.Render(bg);
            rtb.Render(MapRoot);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            using var fs = File.Create(dlg.FileName);
            enc.Save(fs);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Bilden kunde inte sparas.\n\n{ex.Message}", AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            MapRoot.InvalidateMeasure(); // låt Viewbox ordna om kartan
        }
    }

    private static Brush Res(string key) => (Brush)Application.Current.Resources[key];
}
