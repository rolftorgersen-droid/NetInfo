using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace NetInfo.Infrastructure;

/// <summary>Win32-anrop för fönsterplacering och att öppna länkar.</summary>
public static class Native
{
    /// <summary>
    /// Ger fönstret en storlek som får plats på skärmen och centrerar det på arbetsytan, så att
    /// titelraden (med minimera/stäng) alltid syns – oavsett upplösning, skalning och skärmformat.
    /// Anropas i SourceInitialized.
    /// </summary>
    public static void FitAndCenter(Window w, double preferredWidth, double preferredHeight, double margin = 0.94)
    {
        try
        {
            GetCursorPos(out var p);
            var mon = MonitorFromPoint(p, MONITOR_DEFAULTTONEAREST);
            var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (!GetMonitorInfo(mon, ref info)) return;
            var work = info.rcWork;
            int ww = work.Right - work.Left, wh = work.Bottom - work.Top;
            if (ww <= 0 || wh <= 0) return;

            double scale = 1;
            try { if (GetDpiForMonitor(mon, 0, out var dx, out _) == 0 && dx > 0) scale = dx / 96.0; }
            catch { /* äldre Windows */ }

            double maxW = ww / scale * margin, maxH = wh / scale * margin;
            w.MinWidth = Math.Min(w.MinWidth, maxW);
            w.MinHeight = Math.Min(w.MinHeight, maxH);
            w.Width = Math.Min(preferredWidth, maxW);
            w.Height = Math.Min(preferredHeight, maxH);

            void Center()
            {
                var hwnd = new WindowInteropHelper(w).EnsureHandle();
                GetWindowRect(hwnd, out var r);
                int pw = Math.Min(r.Right - r.Left, ww), ph = Math.Min(r.Bottom - r.Top, wh);
                SetWindowPos(hwnd, IntPtr.Zero, work.Left + (ww - pw) / 2, work.Top + (wh - ph) / 2, 0, 0,
                    SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOSIZE);
            }
            Center();
            // En gång till när fönstret har fått sin slutliga storlek.
            w.Dispatcher.BeginInvoke(Center, System.Windows.Threading.DispatcherPriority.Loaded);
        }
        catch
        {
            // Inte kritiskt – Windows standardplacering används.
        }
    }

    /// <summary>Öppnar en webbadress eller en ms-settings:-sida.</summary>
    public static void Open(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
        catch { /* inget program kunde öppna adressen */ }
    }

    private const uint MONITOR_DEFAULTTONEAREST = 2;
    private const uint SWP_NOSIZE = 0x1, SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10;

    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(POINT p, uint flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr mon, ref MONITORINFO info);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT r);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr mon, int type, out uint dpiX, out uint dpiY);
}
