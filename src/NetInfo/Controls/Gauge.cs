using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace NetInfo.Controls;

/// <summary>Hastighetsmätare (270°) med icke-linjär skala 0–1000 Mbit/s.</summary>
public sealed class Gauge : FrameworkElement
{
    private static readonly double[] Ticks = [0, 5, 10, 25, 50, 100, 250, 500, 1000];
    private const double StartAngle = 135, Sweep = 270;

    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(double), typeof(Gauge),
        new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty AccentProperty = DependencyProperty.Register(
        nameof(Accent), typeof(Brush), typeof(Gauge),
        new FrameworkPropertyMetadata(Brushes.DeepSkyBlue, FrameworkPropertyMetadataOptions.AffectsRender));

    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public Brush Accent { get => (Brush)GetValue(AccentProperty); set => SetValue(AccentProperty, value); }

    // Ljusare spår och skala i stilen Mjuk
    private static readonly Brush Track = Frozen(new SolidColorBrush(App.IsSoftTheme ? Color.FromRgb(0xE6, 0xE2, 0xF3) : Color.FromRgb(0x1F, 0x29, 0x47)));
    private static readonly Brush TickBrush = Frozen(new SolidColorBrush(App.IsSoftTheme ? Color.FromRgb(0xB4, 0xB0, 0xC8) : Color.FromRgb(0x5B, 0x67, 0x8A)));
    private static readonly Brush LabelBrush = Frozen(new SolidColorBrush(App.IsSoftTheme ? Color.FromRgb(0x5D, 0x60, 0x72) : Color.FromRgb(0x8E, 0x99, 0xB8)));

    private static Brush Frozen(Brush b) { b.Freeze(); return b; }

    /// <summary>Värde → andel av skalan (0..1).</summary>
    public static double ToFraction(double v)
    {
        if (v <= 0) return 0;
        if (v >= Ticks[^1]) return 1;
        for (int i = 0; i < Ticks.Length - 1; i++)
        {
            if (v <= Ticks[i + 1])
            {
                double local = (v - Ticks[i]) / (Ticks[i + 1] - Ticks[i]);
                return (i + local) / (Ticks.Length - 1);
            }
        }
        return 1;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double size = Math.Min(ActualWidth, ActualHeight);
        if (size < 40) return;
        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        double thickness = size * 0.065;
        double r = size / 2 - thickness / 2 - 2;

        var trackPen = new Pen(Track, thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        dc.DrawGeometry(null, trackPen, Arc(center, r, StartAngle, Sweep));

        double frac = ToFraction(Value);
        if (frac > 0.002)
        {
            var valuePen = new Pen(Accent, thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            dc.DrawGeometry(null, valuePen, Arc(center, r, StartAngle, Sweep * frac));

            // Glödande punkt i änden
            var end = PointAt(center, r, StartAngle + Sweep * frac);
            dc.DrawEllipse(Brushes.White, null, end, thickness * 0.28, thickness * 0.28);
        }

        // Skalstreck och etiketter
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var tickPen = new Pen(TickBrush, 1.5);
        var typeface = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        for (int i = 0; i < Ticks.Length; i++)
        {
            double a = StartAngle + Sweep * i / (Ticks.Length - 1);
            var p1 = PointAt(center, r - thickness * 0.85, a);
            var p2 = PointAt(center, r - thickness * 1.35, a);
            dc.DrawLine(tickPen, p1, p2);

            var ft = new FormattedText(Ticks[i].ToString(CultureInfo.InvariantCulture), CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight, typeface, Math.Max(9, size * 0.042), LabelBrush, dpi);
            var lp = PointAt(center, r - thickness * 2.3, a);
            dc.DrawText(ft, new Point(lp.X - ft.Width / 2, lp.Y - ft.Height / 2));
        }
    }

    private static Point PointAt(Point c, double r, double angleDeg)
    {
        double rad = angleDeg * Math.PI / 180;
        return new Point(c.X + r * Math.Cos(rad), c.Y + r * Math.Sin(rad));
    }

    private static Geometry Arc(Point c, double r, double startDeg, double sweepDeg)
    {
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(PointAt(c, r, startDeg), false, false);
            ctx.ArcTo(PointAt(c, r, startDeg + sweepDeg), new Size(r, r), 0, sweepDeg > 180,
                SweepDirection.Clockwise, true, false);
        }
        g.Freeze();
        return g;
    }
}
