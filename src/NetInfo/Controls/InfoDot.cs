using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using NetInfo.Services;

namespace NetInfo.Controls;

/// <summary>
/// Vad betyder det? En liten i-knapp bredvid ett ord. För musen över den så visas förklaringen ur
/// <see cref="Glossary"/>; klickar man öppnas hela ordlistan på sidan Om NetInfo.
/// Användning i XAML: &lt;ctl:InfoDot Term="dBm" /&gt;
/// </summary>
public sealed class InfoDot : TextBlock
{
    public static readonly DependencyProperty TermProperty = DependencyProperty.Register(
        nameof(Term), typeof(string), typeof(InfoDot), new PropertyMetadata("", (d, _) => ((InfoDot)d).Update()));

    public string Term { get => (string)GetValue(TermProperty); set => SetValue(TermProperty, value); }

    public InfoDot()
    {
        Text = "\uE946"; // Info
        FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        FontSize = 12;
        Margin = new Thickness(6, 0, 0, 0);
        VerticalAlignment = VerticalAlignment.Center;
        Cursor = Cursors.Help;
        SetResourceReference(ForegroundProperty, "MutedBrush");
        ToolTipService.SetInitialShowDelay(this, 150);
        ToolTipService.SetShowDuration(this, 60000);
        MouseEnter += (_, _) => SetResourceReference(ForegroundProperty, "AccentBrush");
        MouseLeave += (_, _) => SetResourceReference(ForegroundProperty, "MutedBrush");
        MouseLeftButtonUp += (_, e) =>
        {
            MainWindow.GoTo("About");
            e.Handled = true;
        };
    }

    private void Update()
    {
        var t = Glossary.Find(Term);
        if (t is null) { ToolTip = null; return; }
        var panel = new StackPanel { MaxWidth = 340 };
        panel.Children.Add(new TextBlock { Text = t.Term, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) });
        panel.Children.Add(new TextBlock { Text = t.Text, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(new TextBlock
        {
            Text = L.T("Klicka för hela ordlistan", "Click for the full glossary"),
            FontSize = 11,
            Opacity = 0.7,
            Margin = new Thickness(0, 6, 0, 0),
        });
        ToolTip = panel;
    }
}
