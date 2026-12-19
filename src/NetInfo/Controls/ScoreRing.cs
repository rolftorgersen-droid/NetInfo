using System.Windows;
using System.Windows.Media;

namespace NetInfo.Controls;

/// <summary>Ring som fylls 0–100 (betyg) med färg efter värdet.</summary>
public sealed class ScoreRing : FrameworkElement
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(double), typeof(ScoreRing),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ActiveProperty = DependencyProperty.Register(
        nameof(Active), typeof(bool), typeof(ScoreRing),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }

    /// <summary>Visar ringen i accentfärg medan en mätning pågår.</summary>
    public bool Active { get => (bool)GetValue(ActiveProperty); set => SetValue(ActiveProperty, value); }

    private static readonly Pen Track = Freeze(new Pen(new SolidColorBrush(App.IsSoftTheme ? Color.FromRgb(0xE6, 0xE2, 0xF3) : Color.FromRgb(0x1B, 0x24, 0x40)), 12));

    private static Pen Freeze(Pen p) { p.Freeze(); return p; }

    public static Color ColorFor(double v) => v switch
    {
        >= 85 => Color.FromRgb(0x34, 0xD3, 0x99),
        >= 65 => Color.FromRgb(0x22, 0xD3, 0xEE),
        >= 45 => Color.FromRgb(0xFB, 0xBF, 0x24),
        _ => Color.FromRgb(0xF8, 0x71, 0x71),
    };

    protected override void OnRender(DrawingContext dc)
    {
        double size = Math.Min(ActualWidth, ActualHeight);
        if (size < 20) return;
        const double t = 12;
        var c = new Point(ActualWidth / 2, ActualHeight / 2);
        double r = size / 2 - t / 2 - 1;
        dc.DrawEllipse(null, Track, c, r, r);

        double v = Math.Clamp(Value, 0, 100) / 100.0;
        if (v <= 0) return;
        var color = Active ? Color.FromRgb(0x3B, 0x82, 0xF6) : ColorFor(Value);
        var pen = new Pen(new SolidColorBrush(color), t) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };

        if (v >= 0.999)
        {
            dc.DrawEllipse(null, pen, c, r, r);
            return;
        }
        double a0 = -Math.PI / 2, a1 = a0 + v * 2 * Math.PI;
        var start = new Point(c.X + r * Math.Cos(a0), c.Y + r * Math.Sin(a0));
        var end = new Point(c.X + r * Math.Cos(a1), c.Y + r * Math.Sin(a1));
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(start, false, false);
            ctx.ArcTo(end, new Size(r, r), 0, v > 0.5, SweepDirection.Clockwise, true, true);
        }
        geo.Freeze();
        dc.DrawGeometry(null, pen, geo);
    }
}
