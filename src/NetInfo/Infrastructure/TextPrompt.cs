using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace NetInfo.Infrastructure;

/// <summary>En liten ruta där användaren skriver en rad text, t.ex. ett eget namn på en enhet.</summary>
public static class TextPrompt
{
    /// <summary>Visar rutan. Returnerar texten, eller null om användaren avbröt.</summary>
    public static string? Show(string title, string question, string initial, string? hint = null)
    {
        var owner = Application.Current.MainWindow;
        var w = new Window
        {
            Title = title,
            Owner = owner,
            Width = 440,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
        };
        w.SetResourceReference(Control.BackgroundProperty, "BgBrush");
        w.SetResourceReference(Control.ForegroundProperty, "TextBrush");

        var panel = new StackPanel { Margin = new Thickness(22) };
        var q = new TextBlock { Text = question, TextWrapping = TextWrapping.Wrap, FontSize = 14 };
        panel.Children.Add(q);
        if (hint is { Length: > 0 })
        {
            var h = new TextBlock { Text = hint, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
            h.SetResourceReference(FrameworkElement.StyleProperty, "Muted");
            panel.Children.Add(h);
        }
        var box = new TextBox { Text = initial, Margin = new Thickness(0, 14, 0, 0) };
        panel.Children.Add(box);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        var ok = new Button { Content = L.T("Spara", "Save"), IsDefault = true, MinWidth = 90 };
        ok.SetResourceReference(FrameworkElement.StyleProperty, "PrimaryButton");
        var cancel = new Button { Content = L.T("Avbryt", "Cancel"), IsCancel = true, MinWidth = 90, Margin = new Thickness(8, 0, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        panel.Children.Add(buttons);
        w.Content = panel;

        string? result = null;
        ok.Click += (_, _) => { result = box.Text.Trim(); w.DialogResult = true; };
        w.Loaded += (_, _) =>
        {
            ThemedTitleBar.Anvand(w);
            box.Focus();
            box.SelectAll();
            Keyboard.Focus(box);
        };
        return w.ShowDialog() == true ? result : null;
    }
}
