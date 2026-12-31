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
        ImageButton.IsEnabled = ExportButton.IsEnabled = DeleteButton.IsEnabled = NameBox.IsEnabled = WebExportButton.IsEnabled = _project is not null;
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
                Content = string.IsNullOrWhiteSpace(p.Name) ? L.T("Karta", "Map") : p.Name,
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
            Title = L.T("Välj planritning", "Choose a floor plan"),
            Filter = L.T("Bilder|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff|Alla filer|*.*", "Images|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff|All files|*.*"),
        };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        CreateProject(System.IO.Path.GetFileNameWithoutExtension(dlg.FileName), dlg.FileName);
    }

    private void NewBlank_Click(object sender, RoutedEventArgs e) => CreateProject(L.T("Min karta", "My map"), null);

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
            Title = L.T("Välj ny planritning", "Choose a new floor plan"),
            Filter = L.T("Bilder|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff|Alla filer|*.*", "Images|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff|All files|*.*"),
        };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        if (_project.Points.Count > 0 &&
            MessageBox.Show(L.T("Mätpunkterna ligger kvar på samma ställen i förhållande till bilden. Byt planritning?", "The measurement points stay in the same places relative to the image. Change the floor plan?"), AppInfo.Name,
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
            MessageBox.Show(L.T($"Bilden kunde inte läsas in.\n\n{ex.Message}", $"The image could not be loaded.\n\n{ex.Message}"), AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
    }

    private void DeleteMap_Click(object sender, RoutedEventArgs e)
    {
        if (_project is null) return;
        if (MessageBox.Show(L.T($"Ta bort kartan \"{_project.Name}\" och alla dess mätpunkter?", $"Delete the map \"{_project.Name}\" and all its measurement points?"), AppInfo.Name,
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
        else if (GhostAt(p, hitRadius) is { } ghost)
        {
            // Klick på en plats från "före"-mätningen: mät om exakt där.
            _selected = null;
            _pending = new Point(ghost.X, ghost.Y);
            PointName.Text = ghost.Name;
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
            var reading = await Task.Run(WlanService.ReadCurrentConnection);
            WifiConnection? w = reading.Connection;
            bool denied = reading.AccessDenied;

            NoWifiCard.Visibility = w is null ? Visibility.Visible : Visibility.Collapsed;
            AccessButton.Visibility = denied ? Visibility.Visible : Visibility.Collapsed;
            NoWifiText.Text = denied
                ? L.T("Windows döljer Wi-Fi-signalen tills NetInfo får använda platstjänsten. Tryck på Tillåt åtkomst. NetInfo läser aldrig din position.", "Windows hides the Wi-Fi signal until NetInfo is allowed to use location services. Click Allow access. NetInfo never reads your location.")
                : L.T("Datorn är inte ansluten via Wi-Fi. Täckningskartan mäter Wi-Fi-signalen där du står.", "The computer is not connected via Wi-Fi. The coverage map measures the Wi-Fi signal where you are standing.");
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
            LiveSub.Text = $"{WlanService.RssiText(w.Rssi)} · {w.Ssid} · {Format.Band(w.Band)}" + (w.Channel > 0 ? L.T($" · kanal {w.Channel}", $" · channel {w.Channel}") : "");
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
        ProgressText.Text = L.T("Mäter i 6 sekunder – stå still med datorn…", "Measuring for 6 seconds – keep the computer still…");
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
                try { return (await WlanService.ScanAsync()).Networks; }
                catch { return (IReadOnlyList<WifiNetwork>)Array.Empty<WifiNetwork>(); }
            });

            for (int i = 0; i < MeasureSteps; i++)
            {
                var reading = await Task.Run(WlanService.ReadCurrentConnection);
                if (reading.AccessDenied) break;
                if (reading.Connection is { } w) samples.Add(w);
                Progress.Value = (i + 1) / (double)MeasureSteps;
                LiveRssi.Text = samples.Count > 0 ? samples[^1].Rssi.ToString() : "–";
                await Task.Delay(500);
            }
            ProgressText.Text = L.T("Läser in närliggande nät…", "Reading nearby networks…");
            await pingTask;
            var networks = await scanTask;

            if (samples.Count == 0)
            {
                MessageBox.Show(L.T("Ingen Wi-Fi-signal kunde mätas. Kontrollera att datorn är ansluten via Wi-Fi.", "No Wi-Fi signal could be measured. Check that the computer is connected via Wi-Fi."), AppInfo.Name,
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
                    speed = await LocalSpeedService.RunAsync(folder, 4, new Progress<string>(t => ProgressText.Text = t + L.T(" stå still med datorn.", " keep the computer still.")));
                    ShowNasStatus(null);
                }
                catch (Exception ex)
                {
                    ShowNasStatus(L.T($"Hastigheten kunde inte mätas: {ex.Message}", $"The speed could not be measured: {ex.Message}"), bad: true);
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
                Networks = networks.Select(n => new HeatNetwork(n.Ssid, n.Bssid, n.Band, n.Channel, n.Rssi) { WidthMHz = n.WidthMHz }).ToList(),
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
        var dlg = new OpenFolderDialog { Title = L.T("Välj en delad mapp på NAS:en", "Choose a shared folder on the NAS") };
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
            ShowNasStatus(L.T("Kontrollerar mappen…", "Checking the folder…"));
            if (await Task.Run(() => LocalSpeedService.Validate(folder)) is { } error)
            {
                ShowNasStatus(error, bad: true);
                return;
            }
            var r = await LocalSpeedService.RunAsync(folder, 4, new Progress<string>(t => ShowNasStatus(t)));
            var sb = new StringBuilder($"↓ {Format.Mbps(r.DownMbps)} Mbit/s · ↑ {Format.Mbps(r.UpMbps)} Mbit/s");
            if (_hasWifi && LiveRssi.Text is { Length: > 1 } rssi) sb.Append(L.T($" vid {rssi} dBm", $" at {rssi} dBm"));
            sb.Append('.');
            if (!r.Uncached) sb.Append(L.T(" Nedladdningen kan delvis ha lästs från datorns cache och visa för högt.", " The download may partly have been read from the computer's cache and show too high a value."));
            if (Math.Max(r.DownMbps, r.UpMbps) is > 0 and < 2) sb.Append(L.T(" Mycket lågt – kontrollera att datorn är ansluten till hemnätet.", " Very low – check that the computer is connected to the home network."));
            ShowNasStatus(sb.ToString());
        }
        catch (Exception ex)
        {
            ShowNasStatus(L.T($"Testet misslyckades: {ex.Message}", $"The test failed: {ex.Message}"), bad: true);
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

    /// <summary>Mobilens mätningar som tillfälliga punkter, med hastigheten i <see cref="HeatPoint.LocalDownMbps"/>.</summary>
    private List<HeatPoint> MobileAsPoints() =>
        _project?.Mobile.OrderBy(m => m.When).Select(m => new HeatPoint
        {
            X = m.X, Y = m.Y, When = m.When,
            Name = (m.Name.Length > 0 ? m.Name : L.T("Mobil", "Mobile")) + (m.PingMs is double ms ? $" · {ms:0} ms" : ""),
            LocalDownMbps = m.DownMbps, LocalUpMbps = m.UpMbps,
        }).ToList() ?? [];

    private static string PointLabel(HeatPoint p, List<HeatPoint> ordered)
    {
        var no = ordered.IndexOf(p) + 1;
        return p.Name.Length > 0 ? $"{no}. {p.Name}" : L.T($"Punkt {no}", $"Point {no}");
    }

    private void Render()
    {
        Markers.Children.Clear();
        HeatImage.Source = null;
        UpdateMeasureButton();
        RouterButton.Content = _placingRouter ? L.T("Klicka där routern står…", "Click where the router is…") : _project?.RouterX is null ? L.T("Markera routern", "Mark the router") : L.T("Flytta routern", "Move the router");
        RouterButton.Style = (Style)FindResource(_placingRouter ? "PrimaryButton" : "BaseButton");
        if (_project is null)
        {
            PointCard.Visibility = SummaryCard.Visibility = LayerNote.Visibility = Visibility.Collapsed;
            return;
        }

        var s = Scale;
        var own = HeatmapMath.OwnSsid(_project);
        var ordered = Ordered();
        // Mobilens mätningar visas som tillfälliga punkter (de går inte att välja eller mäta om här).
        var source = _layer == HeatLayer.Mobile ? MobileAsPoints() : ordered;
        var values = source
            .Select(q => (p: q, v: HeatmapMath.Value(q, _layer, own)))
            .Where(x => x.v is not null)
            .Select(x => (x.p, v: x.v!.Value))
            .ToList();

        // Lagret
        Layer24.IsEnabled = HeatmapMath.LayerHasData(_project, HeatLayer.Band24, own) || _project.Points.Count == 0;
        Layer5.IsEnabled = HeatmapMath.LayerHasData(_project, HeatLayer.Band5, own) || _project.Points.Count == 0;
        Layer6.IsEnabled = HeatmapMath.LayerHasData(_project, HeatLayer.Band6, own) || _project.Points.Count == 0;
        LayerSpeed.IsEnabled = HeatmapMath.LayerHasData(_project, HeatLayer.Speed, own) || _project.Points.Count == 0;
        LayerMobile.Visibility = _project.Mobile.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        LayerNote.Visibility = Visibility.Collapsed;
        if (_layer == HeatLayer.Speed && _project.Points.Count > 0)
        {
            var missing = _project.Points.Count(q => q.LocalDownMbps is null);
            if (missing > 0)
            {
                LayerNote.Text = missing == _project.Points.Count
                    ? L.T("Ingen punkt har mätts mot NAS:en än. Ange mappen under Hastighet i hemnätet och mät igen.", "No point has been measured against the NAS yet. Enter the folder under Speed in your home network and measure again.")
                    : L.T($"{missing} punkter mättes utan hastighetstest och visas inte i det här lagret. Mät om dem för att få med dem.", $"{missing} points were measured without a speed test and are not shown in this layer. Measure them again to include them.");
                LayerNote.Visibility = Visibility.Visible;
            }
        }
        else if (_layer != HeatLayer.Connected && _project.Points.Count > 0)
        {
            if (!HeatmapMath.LayerHasData(_project, _layer, own))
            {
                LayerNote.Text = L.T($"{own} har inte hörts på {Format.Band(HeatmapMath.BandOf(_layer))} vid någon mätpunkt.", $"{own} has not been heard on {Format.Band(HeatmapMath.BandOf(_layer))} at any measurement point.");
                LayerNote.Visibility = Visibility.Visible;
            }
            else if (_project.Points.Any(q => q.Networks.Count == 0))
            {
                LayerNote.Text = L.T("Vissa punkter mättes utan skanning av närliggande nät och visas inte i det här lagret.", "Some points were measured without scanning nearby networks and are not shown in this layer.");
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
        foreach (var p in source.Where(q => values.All(x => x.p != q)))
            AddPointMarker(p, null, s, p == _selected);

        // Platser från "före"-mätningen som inte mätts om än
        foreach (var g in Ghosts())
            AddGhostMarker(g, s);

        // Förslag på kartan
        _placement = HeatmapAdvisor.SuggestRouter(_project, _w / _h);
        _mesh = HeatmapAdvisor.SuggestMesh(_project, _w / _h);
        if (ShowAdviceBox.IsChecked == true)
        {
            if (_placement is { WorthMoving: true } pl)
                AddAdviceMarker(pl.X * _w, pl.Y * _h, L.T("Ny plats för routern?", "New router position?"), s);
            if (_mesh is { } mesh && (_placement is not { WorthMoving: true } || _placement.GoodAfter < _placement.Total))
                AddAdviceMarker(mesh.X * _w, mesh.Y * _h, L.T("Mesh-nod här?", "Mesh node here?"), s);
        }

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
            ? L.T("Klicka på kartan där routern står.", "Click on the map where the router is.")
            : _pending is not null
                ? L.T("Ställ dig på den markerade platsen och tryck Mät här.", "Go to the marked spot and click Measure here.")
                : _selected is not null
                    ? L.T("Punkten är vald. Klicka på en tom plats på kartan för en ny mätning.", "The point is selected. Click an empty spot on the map for a new measurement.")
                    : L.T("Klicka på kartan där du står med datorn.", "Click on the map where you are with the computer.");

        RenderPointCard(ordered, own);
        RenderSummary(values, ordered, goodShare);
        RenderCompare();
        RenderAdvice(own, ordered);
    }

    // ------------------------------------------------------------------ Förslag och före/efter

    private PlacementAdvice? _placement;
    private MeshAdvice? _mesh;

    /// <summary>Punkter från "före"-mätningen som ännu inte har mätts om.</summary>
    private List<HeatPoint> Ghosts() =>
        _project?.Baseline is { Count: > 0 } b
            ? b.Where(g => HeatmapAdvisor.Match(g, _project.Points, _w / _h) is null).ToList()
            : [];

    private HeatPoint? GhostAt(Point p, double radius) =>
        Ghosts().Select(g => (g, d: Math.Sqrt(Math.Pow((g.X - p.X) * _w, 2) + Math.Pow((g.Y - p.Y) * _h, 2))))
            .Where(x => x.d <= radius).OrderBy(x => x.d).Select(x => x.g).FirstOrDefault();

    private void AddGhostMarker(HeatPoint g, double s)
    {
        var d = 18 * s;
        var ring = new Ellipse
        {
            Width = d, Height = d,
            Stroke = Brushes.White, StrokeThickness = 2 * s,
            StrokeDashArray = new DoubleCollection { 1.5, 1.5 },
            Fill = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)),
            Opacity = 0.8,
        };
        double x = g.X * _w, y = g.Y * _h;
        Canvas.SetLeft(ring, x - d / 2);
        Canvas.SetTop(ring, y - d / 2);
        Markers.Children.Add(ring);
        AddLabel(L.T($"före {g.AvgRssi}", $"before {g.AvgRssi}"), x, y + d / 2 + 2 * s, s, bold: false);
    }

    private void AddAdviceMarker(double x, double y, string text, double s)
    {
        var d = 34 * s;
        var ring = new Ellipse
        {
            Width = d, Height = d,
            Stroke = Res("AccentBrush"), StrokeThickness = 3 * s,
            StrokeDashArray = new DoubleCollection { 2, 1.2 },
            Fill = new SolidColorBrush(Color.FromArgb(50, 59, 130, 246)),
        };
        Canvas.SetLeft(ring, x - d / 2);
        Canvas.SetTop(ring, y - d / 2);
        Markers.Children.Add(ring);
        AddLabel(text, x, y + d / 2 + 2 * s, s, bold: true);
    }

    private void RenderCompare()
    {
        var has = _project?.Baseline is { Count: > 0 };
        ClearBaselineButton.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
        MovedButton.Content = has ? L.T("Börja om jämförelsen…", "Restart the comparison…") : L.T("Jag har ändrat något…", "I have changed something…");
        if (_project is null || !has || HeatmapAdvisor.Compare(_project, _w / _h) is not { } c)
        {
            CompareCard.Visibility = Visibility.Collapsed;
            return;
        }
        CompareCard.Visibility = Visibility.Visible;
        CompareTitle.Text = L.T($"Före och efter – jämfört med mätningen {_project.BaselineDate:d MMMM HH:mm}", $"Before and after – compared with the measurement from {_project.BaselineDate:d MMMM HH:mm}");
        if (c.Matched == 0)
        {
            CompareText.Text = L.T($"Mät om på de {c.BaselineCount} streckade platserna på kartan (klicka på en ring och tryck Mät här), så jämförs resultatet här.", $"Measure again at the {c.BaselineCount} dashed spots on the map (click a ring and then Measure here), and the result is compared here.");
            return;
        }
        var sb = new StringBuilder();
        sb.Append(L.T($"{c.Matched} av {c.BaselineCount} platser är ommätta. ", $"{c.Matched} of {c.BaselineCount} spots have been measured again. "));
        sb.Append(L.T($"Signalen är i snitt {(c.AvgDelta >= 0 ? "+" : "−")}{Math.Abs(c.AvgDelta):0} dBm {(c.AvgDelta >= 0 ? "starkare" : "svagare")}", $"The signal is on average {(c.AvgDelta >= 0 ? "+" : "−")}{Math.Abs(c.AvgDelta):0} dBm {(c.AvgDelta >= 0 ? "stronger" : "weaker")}"));
        sb.Append(L.T($" – bättre på {c.Better}, sämre på {c.Worse}, ungefär lika på {c.Matched - c.Better - c.Worse}. ", $" – better at {c.Better}, worse at {c.Worse}, about the same at {c.Matched - c.Better - c.Worse}. "));
        sb.Append(L.T($"Bra signal: {c.GoodBefore} → {c.GoodAfter} av {c.Matched}. ", $"Good signal: {c.GoodBefore} → {c.GoodAfter} of {c.Matched}. "));
        if (c.SpeedBefore is double sb0 && c.SpeedAfter is double sa)
            sb.Append(L.T($"Hastighet i hemnätet i snitt {Format.Mbps(sb0)} → {Format.Mbps(sa)} Mbit/s. ", $"Average speed in the home network {Format.Mbps(sb0)} → {Format.Mbps(sa)} Mbit/s. "));
        sb.Append(c.AvgDelta >= 3 || c.GoodAfter > c.GoodBefore ? L.T("Ändringen gav en förbättring.", "The change was an improvement.")
            : c.AvgDelta <= -3 || c.GoodAfter < c.GoodBefore ? L.T("Det blev sämre – överväg att gå tillbaka.", "It got worse – consider changing it back.")
            : L.T("Ingen tydlig skillnad.", "No clear difference."));
        if (c.Matched < c.BaselineCount) sb.Append(L.T(" Mät de återstående platserna för en säkrare jämförelse.", " Measure the remaining spots for a more reliable comparison."));
        CompareText.Text = sb.ToString();
    }

    private void RenderAdvice(string own, List<HeatPoint> ordered)
    {
        AdviceList.Children.Clear();
        _adviceItems.Clear();
        if (_project is null || _project.Points.Count == 0)
        {
            AdviceCard.Visibility = Visibility.Collapsed;
            return;
        }

        // Routerplacering
        if (_project.RouterX is null)
            AddAdvice("\uE701", L.T("Routerplacering", "Router position"), L.T("Markera var routern står, så kan NetInfo räkna fram en bättre placering.", "Mark where the router is, and NetInfo can calculate a better position."), "MutedBrush");
        else if (_placement is null)
            AddAdvice("\uE701", L.T("Routerplacering", "Router position"), L.T("Mät på minst fyra ställen (både nära och långt från routern) för ett förslag på placering.", "Measure in at least four places (both near and far from the router) to get a suggested position."), "MutedBrush");
        else if (_placement.WorthMoving)
            AddAdvice("\uE701", L.T("Flytta routern?", "Move the router?"),
                L.T($"Om routern flyttas till den streckade ringen på kartan beräknas {_placement.GoodAfter} av {_placement.Total} platser få bra signal (nu {_placement.GoodNow}), ", $"If the router is moved to the dashed ring on the map, an estimated {_placement.GoodAfter} of {_placement.Total} spots will get a good signal (now {_placement.GoodNow}), ") +
                L.T($"och den svagaste går från {_placement.WorstNow:0} till ungefär {_placement.WorstAfter:0} dBm. ", $"and the weakest one goes from {_placement.WorstNow:0} to about {_placement.WorstAfter:0} dBm. ") +
                L.T("Ställ den gärna högt och fritt – inte i ett skåp, bakom tv:n eller nära golvet.", "Preferably place it high up and in the open – not in a cupboard, behind the TV or near the floor."), "AccentBrush");
        else
            AddAdvice("\uE701", L.T("Routerplacering", "Router position"),
                _placement.GoodNow == _placement.Total
                    ? L.T("Routern står bra – alla platser som den täcker har bra signal.", "The router is well placed – all spots it covers have a good signal.")
                    : L.T("En flytt av routern inom det mätta området ger ingen tydlig förbättring. De svaga platserna ligger för långt bort eller bakom för mycket – där är en mesh-nod bättre.", "Moving the router within the measured area gives no clear improvement. The weak spots are too far away or behind too many obstacles – a mesh node is better there."),
                "GoodBrush");

        // Mesh-nod
        if (_mesh is { } mesh && (_placement is not { WorthMoving: true } || _placement.GoodAfter < _placement.Total))
            AddAdvice("\uE839", L.T("Mesh-nod eller accesspunkt", "Mesh node or access point"),
                L.T($"{mesh.WeakCount} {(mesh.WeakCount == 1 ? "plats har" : "platser har")} svag signal. Ställ en mesh-nod vid ringen nära {PointLabel(mesh.Near, ordered)} ", $"{mesh.WeakCount} {(mesh.WeakCount == 1 ? "spot has" : "spots have")} a weak signal. Place a mesh node at the ring near {PointLabel(mesh.Near, ordered)} ") +
                L.T($"({mesh.Near.AvgRssi} dBm) – där är signalen fortfarande bra, så noden får en stabil förbindelse till routern och räcker längre ut. ", $"({mesh.Near.AvgRssi} dBm) – the signal is still good there, so the node gets a stable connection to the router and reaches further. ") +
                L.T("Har routern en nätverksport ledig fungerar en kabel till noden allra bäst.", "If the router has a free network port, connecting the node by cable works best of all."), "WarnBrush");

        // Kanaler
        var channels = HeatmapAdvisor.SuggestChannels(_project, own);
        if (channels.Count == 0 && _project.Points.All(q => q.Networks.Count == 0))
            AddAdvice("\uE704", L.T("Kanaler", "Channels"), L.T("Mät igen för kanalråd – nyare mätningar skannar också grannarnas nät.", "Measure again to get channel advice – newer measurements also scan your neighbors' networks."), "MutedBrush");
        foreach (var c in channels)
        {
            var a = c.Advice;
            if (c.ShouldChange)
                AddAdvice("\uE704", L.T($"Byt kanal på {Format.Band(c.Band)}", $"Change channel on {Format.Band(c.Band)}"),
                    L.T($"Ditt nät använder kanal {a.CurrentChannel}, som är {ChannelAnalyzer.LoadText(a.CurrentLoad).ToLower()} ({a.CurrentNeighbours} grannät stör). ", $"Your network uses channel {a.CurrentChannel}, which is {ChannelAnalyzer.LoadText(a.CurrentLoad).ToLower()} ({a.CurrentNeighbours} neighboring networks interfere). ") +
                    L.T($"Kanal {a.BestLabel} är {ChannelAnalyzer.LoadText(a.BestLoad).ToLower()} i hela hemmet.", $"Channel {a.BestLabel} is {ChannelAnalyzer.LoadText(a.BestLoad).ToLower()} throughout the home.") +
                    (a.BestIsDfs ? L.T(" Det är en DFS-kanal: routern kan behöva byta kanal om den upptäcker radar, och vissa äldre enheter ser den inte.", " It is a DFS channel: the router may have to change channel if it detects radar, and some older devices cannot see it.") : "") +
                    L.T(" Byt i routerns inställningar för trådlöst nätverk.", " Change it in the router's wireless settings."), "WarnBrush");
            else
                AddAdvice("\uE704", L.T($"Kanal på {Format.Band(c.Band)}", $"Channel on {Format.Band(c.Band)}"),
                    L.T($"Kanal {a.CurrentChannel} är bra vald – {ChannelAnalyzer.LoadText(a.CurrentLoad).ToLower()} med {a.CurrentNeighbours} störande grannät. Ingen ändring behövs.", $"Channel {a.CurrentChannel} is a good choice – {ChannelAnalyzer.LoadText(a.CurrentLoad).ToLower()} with {a.CurrentNeighbours} interfering networks. No change is needed."), "GoodBrush");
        }

        AdviceCard.Visibility = AdviceList.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private readonly List<(string Title, string Text)> _adviceItems = [];

    private void AddAdvice(string glyph, string title, string text, string brushKey)
    {
        _adviceItems.Add((title, text));
        var row = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        var icon = new TextBlock
        {
            Text = glyph,
            FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            FontSize = 16,
            Foreground = Res(brushKey),
            Margin = new Thickness(0, 2, 12, 0),
            VerticalAlignment = VerticalAlignment.Top,
        };
        DockPanel.SetDock(icon, Dock.Left);
        row.Children.Add(icon);
        var body = new StackPanel();
        body.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 14 });
        body.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 13, Foreground = Res("MutedBrush"), Margin = new Thickness(0, 3, 0, 0), MaxWidth = 1000, HorizontalAlignment = HorizontalAlignment.Left });
        row.Children.Add(body);
        AdviceList.Children.Add(row);
    }

    private void ShowAdvice_Click(object sender, RoutedEventArgs e) => Render();

    private void Moved_Click(object sender, RoutedEventArgs e)
    {
        if (_project is null) return;
        if (_project.Points.Count == 0)
        {
            MessageBox.Show(L.T("Mät först på några ställen. Sedan kan du spara mätningen som \"före\" och jämföra efter en ändring.", "Measure in a few places first. Then you can save the measurement as \"before\" and compare after a change."), AppInfo.Name,
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (MessageBox.Show(
                L.T("Mätpunkterna sparas som \"före\" och kartan töms. Platserna visas som streckade ringar – klicka på en ring och mät igen, så jämförs före och efter.\n\n", "The measurement points are saved as \"before\" and the map is cleared. The spots are shown as dashed rings – click a ring and measure again to compare before and after.\n\n") +
                L.T("Har du flyttat routern? Tryck sedan på Flytta routern och markera den nya platsen.\n\nFortsätt?", "Have you moved the router? Then click Move the router and mark the new position.\n\nContinue?"),
                AppInfo.Name, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        _project.Baseline = [.. _project.Points];
        _project.BaselineDate = DateTime.Now;
        _project.BaselineRouterX = _project.RouterX;
        _project.BaselineRouterY = _project.RouterY;
        _project.Points.Clear();
        _selected = null;
        _pending = null;
        HeatmapStore.Save();
        Render();
    }

    private void ClearBaseline_Click(object sender, RoutedEventArgs e)
    {
        if (_project?.Baseline is null) return;
        if (MessageBox.Show(L.T("Ta bort \"före\"-mätningen? De nuvarande mätpunkterna ligger kvar.", "Delete the \"before\" measurement? The current measurement points are kept."), AppInfo.Name,
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        _project.Baseline = null;
        _project.BaselineDate = null;
        _project.BaselineRouterX = _project.BaselineRouterY = null;
        HeatmapStore.Save();
        Render();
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
        if (HeatmapMath.IsSpeed(_layer)) return $"{Format.Mbps(v)}" + (shortUnit ? "" : " Mbit/s");
        if (v <= HeatmapMath.Unheard) return L.T("hörs ej", "not heard");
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
        sb.AppendLine(L.T($"Länk: {Format.Mbps(p.LinkMbps)} Mbit/s", $"Link: {Format.Mbps(p.LinkMbps)} Mbit/s"));
        sb.AppendLine(L.T($"Nät: {p.Ssid} · {Format.Band(p.Band)}", $"Network: {p.Ssid} · {Format.Band(p.Band)}") + (p.Channel > 0 ? L.T($" · kanal {p.Channel}", $" · channel {p.Channel}") : ""));
        sb.AppendLine(L.T($"Åtkomstpunkt: {p.Bssid}", $"Access point: {p.Bssid}"));
        sb.AppendLine("Router: " + (p.RouterMs is null ? L.T("svarar inte", "not responding") : Format.Ms(p.RouterMs) + (p.RouterLoss > 0 ? L.T($" · {p.RouterLoss:0} % förlust", $" · {p.RouterLoss:0} % loss") : "")));
        if (p.LocalDownMbps is double down)
            sb.AppendLine(L.T($"Hemnätet (NAS): ↓ {Format.Mbps(down)} · ↑ {Format.Mbps(p.LocalUpMbps ?? 0)} Mbit/s", $"Home network (NAS): ↓ {Format.Mbps(down)} · ↑ {Format.Mbps(p.LocalUpMbps ?? 0)} Mbit/s"));

        if (p.Networks.Count > 0)
        {
            var perBand = new[] { HeatLayer.Band24, HeatLayer.Band5, HeatLayer.Band6 }
                .Select(l => (band: HeatmapMath.BandOf(l)!, v: HeatmapMath.Value(p, l, own)))
                .Where(x => x.v is not null && x.v > HeatmapMath.Unheard)
                .Select(x => $"{Format.Band(x.band)} {x.v:0} dBm")
                .ToList();
            sb.AppendLine(L.T("Ditt nät per band: ", "Your network per band: ") + (perBand.Count > 0 ? string.Join(" · ", perBand) : "–"));

            var sameChannel = p.Networks
                .Where(n => n.Channel == p.Channel && n.Band == p.Band && n.Ssid != own)
                .OrderByDescending(n => n.Rssi)
                .ToList();
            sb.Append(sameChannel.Count == 0
                ? L.T($"Inga andra nät på kanal {p.Channel}.", $"No other networks on channel {p.Channel}.")
                : L.T($"Andra nät på kanal {p.Channel}: {sameChannel.Count} (starkast {sameChannel[0].Rssi} dBm)", $"Other networks on channel {p.Channel}: {sameChannel.Count} (strongest {sameChannel[0].Rssi} dBm)"));
            sb.AppendLine();
            sb.Append(L.T($"Nät som hördes här: {p.Networks.Select(n => n.Ssid).Distinct().Count()}", $"Networks heard here: {p.Networks.Select(n => n.Ssid).Distinct().Count()}"));
        }
        else sb.Append(L.T("Ingen skanning av närliggande nät gjordes vid den här punkten.", "Nearby networks were not scanned at this point."));
        if (_project.Baseline is { Count: > 0 } && HeatmapAdvisor.Match(p, _project.Baseline, _w / _h) is { } before)
        {
            var delta = p.AvgRssi - before.AvgRssi;
            sb.AppendLine().Append(L.T($"Före: {before.AvgRssi} dBm → nu {p.AvgRssi} dBm ({(delta >= 0 ? "+" : "−")}{Math.Abs(delta)})", $"Before: {before.AvgRssi} dBm → now {p.AvgRssi} dBm ({(delta >= 0 ? "+" : "−")}{Math.Abs(delta)})"));
            if (before.LocalDownMbps is double bd && p.LocalDownMbps is double ad)
                sb.Append(L.T($", hemnätet {Format.Mbps(bd)} → {Format.Mbps(ad)} Mbit/s", $", home network {Format.Mbps(bd)} → {Format.Mbps(ad)} Mbit/s"));
        }
        sb.AppendLine().Append(L.T($"Mätt {p.When:yyyy-MM-dd HH:mm}", $"Measured {p.When:yyyy-MM-dd HH:mm}"));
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
        var speed = HeatmapMath.IsSpeed(_layer);
        var limit = HeatmapMath.GoodFor(_layer);
        var what = speed ? L.T("hastighet", "speed") : "signal";
        var good = values.Count(x => x.v >= limit);
        sb.Append(L.T($"{values.Count} mätpunkter, {good} med bra {what} (minst {(speed ? $"{limit:0} Mbit/s" : $"{limit:0} dBm")}). ", $"{values.Count} measurement points, {good} with good {what} (at least {(speed ? $"{limit:0} Mbit/s" : $"{limit:0} dBm")}). "));
        if (values.Count >= 3)
            sb.Append(L.T($"Ungefär {goodShare * 100:0} % av det mätta området har bra {what}. ", $"About {goodShare * 100:0} % of the measured area has good {what}. "));
        if (speed)
            sb.Append(L.T($"Snabbast {Format.Mbps(values.Max(x => x.v))} Mbit/s, långsammast {Format.Mbps(values.Min(x => x.v))} Mbit/s. ", $"Fastest {Format.Mbps(values.Max(x => x.v))} Mbit/s, slowest {Format.Mbps(values.Min(x => x.v))} Mbit/s. "));

        var weak = values.Where(x => x.v < limit).OrderBy(x => x.v).ToList();
        if (weak.Count > 0)
        {
            sb.Append((speed ? L.T("Långsammast: ", "Slowest: ") : L.T("Svagast: ", "Weakest: ")) + string.Join(", ", weak.Take(3).Select(x =>
                $"{PointLabel(x.p, ordered)} ({ValueText(x.v)})")) + ". ");

            if (_project.RouterX is double rx && _project.RouterY is double ry)
            {
                // Åt vilket håll från routern ligger de svaga punkterna?
                double dx = weak.Average(x => x.p.X - rx) * _w, dy = weak.Average(x => x.p.Y - ry) * _h;
                var dir = Math.Abs(dx) > Math.Abs(dy) * 1.5 ? (dx > 0 ? L.T("åt höger", "to the right of") : L.T("åt vänster", "to the left of"))
                    : Math.Abs(dy) > Math.Abs(dx) * 1.5 ? (dy > 0 ? L.T("nedåt", "below") : L.T("uppåt", "above"))
                    : L.T($"{(dy > 0 ? "ned" : "upp")} åt {(dx > 0 ? "höger" : "vänster")}", $"{(dy > 0 ? "below" : "above")} and {(dx > 0 ? "to the right of" : "to the left of")}");
                sb.Append(L.T($"De svaga platserna ligger främst {dir} från routern på kartan – där gör en flytt av routern eller en mesh-nod mest nytta.", $"The weak spots are mainly {dir} the router on the map – moving the router or adding a mesh node there helps the most."));
            }
            else sb.Append(L.T("Markera var routern står, så ser du bättre åt vilket håll täckningen behöver förbättras.", "Mark where the router is to see in which direction the coverage needs to be improved."));
        }
        else sb.Append(values.Count >= 2 ? L.T("Bra täckning vid alla mätpunkter.", "Good coverage at all measurement points.") : L.T("Mät på fler ställen för att se hur täckningen ser ut.", "Measure in more places to see what the coverage looks like."));

        SummaryText.Text = sb.ToString();
        SummaryCard.Visibility = Visibility.Visible;
    }

    private static (string, string) Rate(int rssi) => rssi switch
    {
        >= -55 => (L.T("Utmärkt", "Excellent"), "GoodBrush"),
        >= -67 => (L.T("Bra", "Good"), "AccentBrush"),
        >= -75 => (L.T("Svag – lägre hastighet", "Weak – lower speed"), "WarnBrush"),
        _ => (L.T("Mycket svag – risk för avbrott", "Very weak – risk of dropouts"), "BadBrush"),
    };

    // ------------------------------------------------------------------ Webben (rolfit.se/tackning)

    private void WebExport_Click(object sender, RoutedEventArgs e)
    {
        if (_project is null) return;
        var dlg = new SaveFileDialog
        {
            Title = L.T("Spara kartan för webben", "Save the map for the web"),
            Filter = L.T("Täckningskarta (*.json)|*.json", "Coverage map (*.json)|*.json"),
            FileName = L.T($"Täckningskarta {(_project.Name.Length > 0 ? _project.Name : "karta")}.json", $"Coverage map {(_project.Name.Length > 0 ? _project.Name : "map")}.json"),
        };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            File.WriteAllText(dlg.FileName, HeatmapWeb.Export(_project, _adviceItems, _placement, _mesh));
        }
        catch (Exception ex)
        {
            MessageBox.Show(L.T($"Filen kunde inte sparas.\n\n{ex.Message}", $"The file could not be saved.\n\n{ex.Message}"), AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (MessageBox.Show(
                L.T($"Kartan är sparad.\n\nÖppna {HeatmapWeb.WebUrl} i mobilen eller på en annan dator och välj Öppna karta från NetInfo. ", $"The map has been saved.\n\nOpen {HeatmapWeb.WebUrl} on your phone or another computer and open the map there (the web page is in Swedish: choose Öppna karta från NetInfo). ") +
                L.T("Lägg filen där du når den, t.ex. i OneDrive, iCloud eller Google Drive, eller skicka den till dig själv.\n\n", "Put the file somewhere you can reach it, for example in OneDrive, iCloud or Google Drive, or send it to yourself.\n\n") +
                L.T("Mät med mobilen och tryck Spara fil – sedan hämtar du in mätningarna här med Från webben….\n\nÖppna webbsidan nu?", "Measure with your phone and save the file there (Spara fil) – then import the measurements here with From the web….\n\nOpen the web page now?"),
                AppInfo.Name, MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes)
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(HeatmapWeb.WebUrl) { UseShellExecute = true }); }
            catch { /* ingen webbläsare */ }
        }
    }

    private void WebImport_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = L.T("Hämta mätningar från webben", "Get measurements from the web"),
            Filter = L.T("Täckningskarta (*.json)|*.json|Alla filer|*.*", "Coverage map (*.json)|*.json|All files|*.*"),
        };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;

        HeatmapWeb.WebMap web;
        try { web = HeatmapWeb.Read(File.ReadAllText(dlg.FileName)); }
        catch (Exception ex)
        {
            MessageBox.Show(L.T($"Filen kunde inte läsas.\n\n{ex.Message}", $"The file could not be read.\n\n{ex.Message}"), AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        // Samma karta som finns här: hämta bara in mobilens nya mätningar.
        var existing = HeatmapStore.Items.FirstOrDefault(p => web.Id is Guid id && p.Id == id);
        if (existing is not null)
        {
            var added = HeatmapWeb.MergeMobile(existing, web.Mobile);
            HeatmapStore.Save();
            Open(existing);
            if (added > 0) LayerMobile.IsChecked = true;
            MessageBox.Show(added == 0 ? L.T("Filen innehöll inga nya mätningar från mobilen.", "The file contained no new measurements from the phone.")
                    : L.T($"{added} {(added == 1 ? "mätning" : "mätningar")} från mobilen hämtades in. De visas i lagret Mobil.", $"{added} {(added == 1 ? "measurement" : "measurements")} imported from the phone. Shown in the Mobile layer."),
                AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        // En karta som skapats på webben (eller på en annan dator): lägg till som ny karta.
        var project = new HeatProject
        {
            Id = web.Id ?? Guid.NewGuid(),
            Name = web.Name,
            RouterX = web.RouterX,
            RouterY = web.RouterY,
            Points = web.Points,
            Mobile = web.Mobile,
        };
        if (web.Image is not null)
        {
            try
            {
                var file = $"{project.Id:N}{web.ImageExtension ?? ".jpg"}";
                File.WriteAllBytes(System.IO.Path.Combine(HeatmapStore.Folder, file), web.Image);
                project.ImageFile = file;
            }
            catch { /* tom ruta i stället */ }
        }
        HeatmapStore.Items.Add(project);
        HeatmapStore.Save();
        Open(project);
        if (project.Points.Count == 0 && project.Mobile.Count > 0) LayerMobile.IsChecked = true;
    }

    // ------------------------------------------------------------------ Export

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        if (_project is null) return;
        var dlg = new SaveFileDialog
        {
            Title = L.T("Spara täckningskartan som bild", "Save the coverage map as an image"),
            Filter = L.T("PNG-bild|*.png", "PNG image|*.png"),
            FileName = L.T($"Täckningskarta {(_project.Name.Length > 0 ? _project.Name + " " : "")}{DateTime.Now:yyyy-MM-dd}.png", $"Coverage map {(_project.Name.Length > 0 ? _project.Name + " " : "")}{DateTime.Now:yyyy-MM-dd}.png"),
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
            MessageBox.Show(L.T($"Bilden kunde inte sparas.\n\n{ex.Message}", $"The image could not be saved.\n\n{ex.Message}"), AppInfo.Name, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            MapRoot.InvalidateMeasure(); // låt Viewbox ordna om kartan
        }
    }

    private static Brush Res(string key) => (Brush)Application.Current.Resources[key];
}
