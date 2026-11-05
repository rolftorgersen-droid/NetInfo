using System.Runtime.InteropServices;

namespace NetInfo.Services;

/// <summary>
/// Windows 11 (24H2 och senare) räknar Wi-Fi-information som platsinformation. Här visas Windows
/// egen fråga om platsåtkomst (Geolocator.RequestAccessAsync) utan att dra in hela WinRT-biblioteket,
/// och annars öppnas rätt sida i Inställningar. NetInfo läser aldrig själva positionen.
/// </summary>
public static class LocationAccess
{
    public const string SettingsPage = "ms-settings:privacy-location";

    private static readonly Guid IID_IGeolocatorStatics = new("9A8E7571-2DF5-4591-9F87-EB5FD894E9B7");
    private static readonly Guid IID_IAsyncInfo = new("00000036-0000-0000-C000-000000000046");

    /// <summary>Får NetInfo läsa Wi-Fi-uppgifter just nu?</summary>
    public static bool WifiAllowed()
    {
        try { WlanService.GetNetworks(); return true; }
        catch (WifiAccessDeniedException) { return false; }
    }

    /// <summary>
    /// Ber om platsåtkomst: först Windows egen fråga, och är åtkomsten fortfarande nekad öppnas
    /// sidan Plats i Inställningar. Returnerar true om Wi-Fi-uppgifterna kan läsas efteråt.
    /// </summary>
    public static async Task<bool> EnsureAsync()
    {
        if (await Task.Run(WifiAllowed)) return true;
        await RequestAsync();
        if (await Task.Run(WifiAllowed)) return true;
        Infrastructure.Native.Open(SettingsPage);
        return false;
    }

    /// <summary>
    /// Visar Windows fråga om platsåtkomst och väntar på svaret. Returnerar false om frågan inte
    /// kunde visas (då bör inställningssidan öppnas). Måste anropas från UI-tråden.
    /// </summary>
    public static async Task<bool> RequestAsync()
    {
        IntPtr op = IntPtr.Zero, info = IntPtr.Zero;
        try
        {
            op = StartRequest();
            if (op == IntPtr.Zero) return false;
            var iid = IID_IAsyncInfo;
            if (Marshal.QueryInterface(op, in iid, out info) != 0 || info == IntPtr.Zero) return false;

            // Vänta tills frågan är besvarad (högst två minuter).
            for (int i = 0; i < 600; i++)
            {
                if (GetStatus(info) != 0) return true; // 0 = Started
                await Task.Delay(200);
            }
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (info != IntPtr.Zero) Marshal.Release(info);
            if (op != IntPtr.Zero) Marshal.Release(op);
        }
    }

    private static unsafe IntPtr StartRequest()
    {
        const string cls = "Windows.Devices.Geolocation.Geolocator";
        if (WindowsCreateString(cls, cls.Length, out var hs) != 0) return IntPtr.Zero;
        IntPtr statics = IntPtr.Zero;
        try
        {
            var iid = IID_IGeolocatorStatics;
            if (RoGetActivationFactory(hs, ref iid, out statics) != 0 || statics == IntPtr.Zero) return IntPtr.Zero;
            // IUnknown (3) + IInspectable (3) → RequestAccessAsync är metod nummer 7 (index 6).
            var vtbl = *(IntPtr**)statics;
            var fn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)vtbl[6];
            IntPtr op;
            return fn(statics, &op) == 0 ? op : IntPtr.Zero;
        }
        finally
        {
            if (statics != IntPtr.Zero) Marshal.Release(statics);
            WindowsDeleteString(hs);
        }
    }

    private static unsafe int GetStatus(IntPtr asyncInfo)
    {
        // IAsyncInfo: IUnknown (3) + IInspectable (3) + get_Id → get_Status har index 7.
        var vtbl = *(IntPtr**)asyncInfo;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, int*, int>)vtbl[7];
        int status;
        return fn(asyncInfo, &status) == 0 ? status : 3; // 3 = Error
    }

    [DllImport("combase.dll", CharSet = CharSet.Unicode)]
    private static extern int WindowsCreateString(string sourceString, int length, out IntPtr hstring);

    [DllImport("combase.dll")]
    private static extern int WindowsDeleteString(IntPtr hstring);

    [DllImport("combase.dll")]
    private static extern int RoGetActivationFactory(IntPtr activatableClassId, ref Guid iid, out IntPtr factory);
}
