using System.Collections;
using System.Collections.Specialized;
using System.Windows;
using System.Windows.Media;

namespace NetInfo.Controls;

/// <summary>Liten linjegraf för latens. Null-värden (timeout) ritas som röda markeringar.</summary>
public sealed class Sparkline : FrameworkElement
{
    public static readonly DependencyProperty ValuesProperty = DependencyProperty.Register(
        nameof(Values), typeof(IEnumerable), typeof(Sparkline),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnValuesChanged));

    public static readonly DependencyProperty StrokeProperty = DependencyProperty.Register(
        nameof(Stroke), typeof(Brush), typeof(Sparkline),
        new FrameworkPropertyMetadata(Brushes.DeepSkyBlue, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Antal punkter som får plats i grafen (äldsta till vänster).</summary>
    public static readonly DependencyProperty CapacityProperty = DependencyProperty.Register(
        nameof(Capacity), typeof(int), typeof(Sparkline),
        new FrameworkPropertyMetadata(60, FrameworkPropertyMetadataOptions.AffectsRender));

    public IEnumerable? Values { get => (IEnumerable?)GetValue(ValuesProperty); set => SetValue(ValuesProperty, value); }
    public Brush Stroke { get => (Brush)GetValue(StrokeProperty); set => SetValue(StrokeProperty, value); }
    public int Capacity { get => (int)GetValue(CapacityProperty); set => SetValue(CapacityProperty, value); }

    private static readonly Brush TimeoutBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xF8, 0x71, 0x71)));
    private static readonly Pen GridPen = FrozenPen(new Pen(new SolidColorBrush(Color.FromArgb(0x30, 0x8E, 0x99, 0xB8)), 1));

    private static Brush Frozen(Brush b) { b.Freeze(); return b; }
    private static Pen FrozenPen(Pen p) { p.Freeze(); return p; }

    private static void OnValuesChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var self = (Sparkline)d;
        if (e.OldValue is INotifyCollectionChanged oldC) oldC.CollectionChanged -= self.OnCollectionChanged;
        if (e.NewValue is INotifyCollectionChanged newC) newC.CollectionChanged += self.OnCollectionChanged;
    }

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => InvalidateVisual();

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 4 || h < 4) return;

        // Transparent bakgrund så att hela ytan kan få tooltips/klick
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
        dc.DrawLine(GridPen, new Point(0, h - 0.5), new Point(w, h - 0.5));

        var values = Values?.Cast<object?>().Select(o => o as double?).ToList();
        if (values is null || values.Count == 0) return;

        int cap = Math.Max(2, Capacity);
        if (values.Count > cap) values = values.Skip(values.Count - cap).ToList();

        double max = values.Where(v => v.HasValue).Select(v => v!.Value).DefaultIfEmpty(1).Max();
        max = Math.Max(max * 1.15, 5);
        double step = w / (cap - 1);
        double xOffset = (cap - values.Count) * step;

        var pen = new Pen(Stroke, 1.6) { LineJoin = PenLineJoin.Round };
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            bool open = false;
            for (int i = 0; i < values.Count; i++)
            {
                double x = xOffset + i * step;
                if (values[i] is not double v) { open = false; continue; }
                var p = new Point(x, h - 2 - (h - 4) * Math.Min(1, v / max));
                if (!open) { ctx.BeginFigure(p, false, false); open = true; }
                else ctx.LineTo(p, true, true);
            }
        }
        geo.Freeze();
        dc.DrawGeometry(null, pen, geo);

        for (int i = 0; i < values.Count; i++)
        {
            if (values[i] is null)
            {
                double x = xOffset + i * step;
                dc.DrawRectangle(TimeoutBrush, null, new Rect(x - 1.5, h - 6, 3, 6));
            }
        }
    }
}
