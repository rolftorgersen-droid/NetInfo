using System.Windows;
using System.Windows.Controls;
using NetInfo.Infrastructure;
using NetInfo.Services;

namespace NetInfo.Views;

/// <summary>Modell och adresser för routern (alla märken, via UPnP).</summary>
public partial class RouterView : UserControl
{
    private bool _started;

    public RouterView()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            if (_started) return;
            _started = true;
            await LoadRouterInfoAsync();
        };
    }

    private async Task LoadRouterInfoAsync()
    {
        var gw = NetworkInfoService.GetDefaultGateway();
        GatewayText.Text = gw ?? L.T("Ingen router hittades", "No router found");
        UpnpDevice? dev = null;
        try { dev = await UpnpService.FindGatewayAsync(gw); } catch { /* UPnP avstängt */ }

        ModelText.Text = dev?.Model is { Length: > 0 } m ? m : dev?.FriendlyName ?? L.T("Okänd (UPnP är avstängt i routern)", "Unknown (UPnP is turned off in the router)");
        WanText.Text = "–";
        if (dev is not null)
        {
            try
            {
                var wan = await UpnpService.GetExternalIpAsync(dev);
                WanText.Text = string.IsNullOrEmpty(wan) ? "–" : wan;
            }
            catch { /* inte kritiskt */ }
        }
    }

    private void OpenRouter_Click(object sender, RoutedEventArgs e)
    {
        if (NetworkInfoService.GetDefaultGateway() is { } gw) Native.Open($"http://{gw}/");
    }
}
