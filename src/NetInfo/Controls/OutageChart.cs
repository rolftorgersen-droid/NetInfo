using System.Globalization;
using System.Windows;
using System.Windows.Media;
using NetInfo.Services;

namespace NetInfo.Controls;

/// <summary>
/// Grafen i avbrottsloggen: svarstid per minut till routern och ut på internet, med röda fält där
/// internet inte svarade och orange fält där det var långsamt. Tidsaxeln går från start till slut.
/// </summary>
public sealed class OutageChart : FrameworkElement
{
    private List<OutageMinute> _minutes = [];
    private List<OutageEvent> _events = [];
    private DateTime _from, _to;

    public Brush InternetBrush { get; set; } = Brushes.MediumPurple;
    public Brush RouterBrush { get; set; } = Brushes.SteelBlue;
    public Brush TextBrush { get; set; } = Brushes.Gray;

    private static readonly Brush OutageFill = Frozen(new SolidColorBrush(Color.FromArgb(0x55, 0xE0, 0x44, 0x5F)));
    private static readonly Brush SlowFill = Frozen(new SolidColorBrush(Color.FromArgb(0x40, 0xD0, 0x84, 0x20)));
    private static readonly Pen GridPen = FrozenPen(new Pen(new SolidColorBrush(Color.FromArgb(0x30, 0x8E, 0x99, 0xB8)), 1));

    private static Brush Frozen(Brush b) { b.Freeze(); return b; }
    private static Pen FrozenPen(Pen p) { p.Freeze(); return p; }

    public void SetData(IReadOnlyList<OutageMinute> minutes, IReadOnlyList<OutageEvent> events, DateTime from, DateTime to)
    {
        _minutes = minutes.ToList();
        _events = events.ToList();
        _from = from;
        _to = to > from.AddMinutes(1) ? to : from.AddMinutes(1);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 40 || h < 40) return;
        const double left = 44, bottom = 20, top = 6;
        double plotW = w - left - 6, plotH = h - bottom - top;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));

        // Skala: upp till 200 ms räcker nästan alltid – högre värden kapas i toppen.
        double max = _minutes.Select(m => Math.Max(m.InternetMs ?? 0, m.RouterMs ?? 0)).DefaultIfEmpty(0).Max();
        max = max <= 50 ? 50 : max <= 100 ? 100 : 200;
        double span = (_to - _from).TotalSeconds;
        double X(DateTime t) => left + plotW * Math.Clamp((t - _from).TotalSeconds / span, 0, 1);
        double Y(double ms) => top + plotH * (1 - Math.Min(ms, max) / max);

        var typeface = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        void Label(string text, double x, double y, bool right = false)
        {
            var ft = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, 10.5, TextBrush, dpi);
            dc.DrawText(ft, new Point(right ? x - ft.Width : x, y));
        }

        // Rutnät och skala till vänster.
        foreach (var f in new[] { 0.0, 0.5, 1.0 })
        {
            double y = top + plotH * (1 - f);
            dc.DrawLine(GridPen, new Point(left, y), new Point(left + plotW, y));
            Label($"{max * f:0} ms", left - 6, y - 7, right: true);
        }

        // Händelserna som fält bakom linjerna.
        foreach (var e in _events)
        {
            double x1 = X(e.Start), x2 = Math.Max(X(e.End), x1 + 2);
            dc.DrawRectangle(e.IsOutage ? OutageFill : SlowFill, null, new Rect(x1, top, x2 - x1, plotH));
        }

        DrawLine(dc, _minutes.Select(m => (m.Time.AddSeconds(30), m.RouterMs)).ToList(), RouterBrush, 1.4, X, Y);
        DrawLine(dc, _minutes.Select(m => (m.Time.AddSeconds(30), m.InternetMs)).ToList(), InternetBrush, 2, X, Y);

        // Tidsaxeln: start, mitten och slut.
        string Fmt(DateTime t) => span > 20 * 3600 ? t.ToString("ddd HH:mm") : t.ToString("HH:mm");
        Label(Fmt(_from), left, h - bottom + 4);
        Label(Fmt(_from.AddSeconds(span / 2)), left + plotW / 2 - 14, h - bottom + 4);
        Label(Fmt(_to), left + plotW, h - bottom + 4, right: true);
    }

    private static void DrawLine(DrawingContext dc, List<(DateTime T, double? V)> points, Brush brush, double width,
        Func<DateTime, double> x, Func<double, double> y)
    {
        var pen = new Pen(brush, width) { LineJoin = PenLineJoin.Round };
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            bool open = false;
            foreach (var (t, v) in points)
            {
                if (v is not double ms) { open = false; continue; }
                var p = new Point(x(t), y(ms));
                if (!open) { ctx.BeginFigure(p, false, false); open = true; }
                else ctx.LineTo(p, true, true);
            }
        }
        geo.Freeze();
        dc.DrawGeometry(null, pen, geo);
        // En ensam punkt (t.ex. första minuten) syns som en prick.
        if (points.Count(p => p.V is not null) == 1 && points.First(p => p.V is not null) is var one)
            dc.DrawEllipse(brush, null, new Point(x(one.T), y(one.V!.Value)), 2.5, 2.5);
    }
}
