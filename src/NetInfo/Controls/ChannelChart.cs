using System.Globalization;
using System.Windows;
using System.Windows.Media;
using NetInfo.Services;

namespace NetInfo.Controls;

/// <summary>
/// Kanaldiagram i stil med inSSIDer: varje nät ritas som en "kulle" över de kanaler det upptar,
/// med höjden efter signalstyrkan. Det egna nätet ritas tjockare.
/// </summary>
public sealed class ChannelChart : FrameworkElement
{
    public static readonly DependencyProperty NetworksProperty = DependencyProperty.Register(
        nameof(Networks), typeof(IReadOnlyList<WifiNetwork>), typeof(ChannelChart),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty BandProperty = DependencyProperty.Register(
        nameof(Band), typeof(string), typeof(ChannelChart),
        new FrameworkPropertyMetadata("2,4 GHz", FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty HighlightSsidProperty = DependencyProperty.Register(
        nameof(HighlightSsid), typeof(string), typeof(ChannelChart),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<WifiNetwork>? Networks { get => (IReadOnlyList<WifiNetwork>?)GetValue(NetworksProperty); set => SetValue(NetworksProperty, value); }
    public string Band { get => (string)GetValue(BandProperty); set => SetValue(BandProperty, value); }
    public string? HighlightSsid { get => (string?)GetValue(HighlightSsidProperty); set => SetValue(HighlightSsidProperty, value); }

    private static readonly Color[] Palette =
    [
        Color.FromRgb(0x22, 0xD3, 0xEE), Color.FromRgb(0x8B, 0x5C, 0xF6), Color.FromRgb(0x34, 0xD3, 0x99),
        Color.FromRgb(0xFB, 0xBF, 0x24), Color.FromRgb(0xF4, 0x72, 0xB6), Color.FromRgb(0x60, 0xA5, 0xFA),
        Color.FromRgb(0xF8, 0x71, 0x71), Color.FromRgb(0xA3, 0xE6, 0x35), Color.FromRgb(0xFB, 0x92, 0x3C),
        Color.FromRgb(0x2D, 0xD4, 0xBF), Color.FromRgb(0xC0, 0x84, 0xFC), Color.FromRgb(0xE8, 0x79, 0xF9),
    ];

    private static readonly Brush Muted = Freeze(new SolidColorBrush(Color.FromRgb(0x8E, 0x99, 0xB8)));
    private static readonly Pen GridPen = FreezePen(new Pen(new SolidColorBrush(Color.FromArgb(0x30, 0x8E, 0x99, 0xB8)), 1));
    private static readonly Typeface Face = new("Segoe UI");

    private static Brush Freeze(Brush b) { b.Freeze(); return b; }
    private static Pen FreezePen(Pen p) { p.Freeze(); return p; }

    public static Color ColorFor(string ssid)
    {
        int h = 17;
        foreach (char c in ssid) h = unchecked(h * 31 + c);
        return Palette[(int)((uint)h % Palette.Length)];
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 50 || h < 50) return;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));

        const double left = 38, bottom = 24, top = 8, right = 10;
        double plotW = w - left - right, plotH = h - top - bottom;
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        var (fMin, fMax, ticks) = Axis(Band);
        double X(double f) => left + (f - fMin) / (fMax - fMin) * plotW;
        double Y(double dbm) => top + (1 - Math.Clamp((dbm + 100) / 70.0, 0, 1)) * plotH; // -100..-30 dBm

        // Rutnät och y-axel
        foreach (var dbm in new[] { -30, -50, -70, -90 })
        {
            double y = Y(dbm);
            dc.DrawLine(GridPen, new Point(left, y), new Point(w - right, y));
            Text(dc, $"{dbm}", 10, Muted, new Point(4, y - 7), dpi);
        }
        dc.DrawLine(GridPen, new Point(left, top + plotH), new Point(w - right, top + plotH));

        // X-axel: kanalnummer
        foreach (var (ch, f) in ticks)
        {
            double x = X(f);
            dc.DrawLine(GridPen, new Point(x, top + plotH), new Point(x, top + plotH + 4));
            var ft = MakeText(ch.ToString(), 10, Muted, dpi);
            dc.DrawText(ft, new Point(x - ft.Width / 2, top + plotH + 6));
        }

        var nets = Networks?.Where(n => n.Band == Band).OrderBy(n => n.Rssi).ToList();
        if (nets is null || nets.Count == 0)
        {
            var ft = MakeText(L.T("Inga nät på det här bandet", "No networks on this band"), 13, Muted, dpi);
            dc.DrawText(ft, new Point(left + (plotW - ft.Width) / 2, top + plotH / 2 - 10));
            return;
        }

        dc.PushClip(new RectangleGeometry(new Rect(left, 0, plotW, h)));
        var labels = new List<(Rect r, FormattedText t, Point p)>();
        foreach (var n in nets)
        {
            double width = Band.StartsWith("2,4") ? Math.Max(22, n.WidthMHz + 2) : n.WidthMHz;
            double center = ChannelAnalyzer.CenterFrequency(n);
            double x0 = X(center - width / 2), x1 = X(center + width / 2), y = Y(n.Rssi), yb = top + plotH;
            double ramp = Math.Min((x1 - x0) * 0.18, 14);

            bool own = HighlightSsid is not null && n.Ssid == HighlightSsid;
            var color = ColorFor(n.Ssid);
            var fill = new SolidColorBrush(Color.FromArgb(own ? (byte)0x55 : (byte)0x26, color.R, color.G, color.B));
            var pen = new Pen(new SolidColorBrush(color), own ? 2.6 : 1.3);

            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                ctx.BeginFigure(new Point(x0, yb), true, false);
                ctx.BezierTo(new Point(x0 + ramp * 0.6, yb), new Point(x0 + ramp * 0.4, y), new Point(x0 + ramp, y), true, true);
                ctx.LineTo(new Point(x1 - ramp, y), true, true);
                ctx.BezierTo(new Point(x1 - ramp * 0.4, y), new Point(x1 - ramp * 0.6, yb), new Point(x1, yb), true, true);
            }
            geo.Freeze();
            dc.DrawGeometry(fill, pen, geo);

            // Etikett om den inte krockar med en annan
            var ft = MakeText(n.Ssid, own ? 12 : 10.5, new SolidColorBrush(color), dpi, own);
            var p = new Point((x0 + x1) / 2 - ft.Width / 2, y - ft.Height - 1);
            var r = new Rect(p, new Size(ft.Width, ft.Height));
            if (own || !labels.Any(l => l.r.IntersectsWith(r)))
                labels.Add((r, ft, p));
        }
        foreach (var l in labels) dc.DrawText(l.t, l.p);
        dc.Pop();
    }

    private static (double Min, double Max, List<(int Ch, double F)> Ticks) Axis(string band)
    {
        if (band.StartsWith("2,4"))
            return (2397, 2487, Enumerable.Range(1, 13).Select(c => (c, 2407.0 + c * 5)).ToList());
        if (band.StartsWith('5'))
            return (5160, 5845, ChannelAnalyzer.Channels5.Where(c => c % 8 == 4 || c >= 149 && c % 8 == 5 || c == 36)
                .Distinct().Select(c => (c, 5000.0 + c * 5)).ToList());
        return (5945, 7125, Enumerable.Range(0, 15).Select(i => 1 + i * 16).Select(c => (c, 5950.0 + c * 5)).ToList());
    }

    private static FormattedText MakeText(string s, double size, Brush b, double dpi, bool bold = false) =>
        new(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            bold ? new Typeface(Face.FontFamily, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal) : Face, size, b, dpi);

    private static void Text(DrawingContext dc, string s, double size, Brush b, Point p, double dpi) =>
        dc.DrawText(MakeText(s, size, b, dpi), p);
}
