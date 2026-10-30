using System.Windows;
using System.Windows.Media;

namespace NetInfo.Controls;

/// <summary>Fyra staplar som visar signalstyrka (0–4 tända), färgade efter styrkan.</summary>
public sealed class SignalBars : FrameworkElement
{
    public static readonly DependencyProperty BarsProperty = DependencyProperty.Register(
        nameof(Bars), typeof(int), typeof(SignalBars),
        new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsRender));

    public int Bars { get => (int)GetValue(BarsProperty); set => SetValue(BarsProperty, value); }

    private static readonly Brush Off = Freeze(new SolidColorBrush(Color.FromArgb(0x40, 0x8E, 0x99, 0xB8)));
    private static readonly Brush Good = Freeze(new SolidColorBrush(Color.FromRgb(0x34, 0xD3, 0x99)));
    private static readonly Brush Ok = Freeze(new SolidColorBrush(Color.FromRgb(0x22, 0xD3, 0xEE)));
    private static readonly Brush Warn = Freeze(new SolidColorBrush(Color.FromRgb(0xFB, 0xBF, 0x24)));
    private static readonly Brush Bad = Freeze(new SolidColorBrush(Color.FromRgb(0xF8, 0x71, 0x71)));

    private static Brush Freeze(Brush b) { b.Freeze(); return b; }

    protected override Size MeasureOverride(Size availableSize) => new(
        double.IsInfinity(availableSize.Width) ? 28 : Math.Min(availableSize.Width, 28),
        double.IsInfinity(availableSize.Height) ? 22 : Math.Min(availableSize.Height, 22));

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;
        double gap = w * 0.08, bw = (w - gap * 3) / 4;
        var on = Bars switch { >= 4 => Good, 3 => Ok, 2 => Warn, _ => Bad };
        for (int i = 0; i < 4; i++)
        {
            double bh = h * (i + 1) / 4.0;
            dc.DrawRoundedRectangle(i < Bars ? on : Off, null, new Rect(i * (bw + gap), h - bh, bw, bh), 1.5, 1.5);
        }
    }
}
