using System.Runtime.InteropServices;
using BingLan.App.Interop;

namespace BingLan.App.Services;

/// <summary>
/// Reads the real state of Explorer's own taskbar. Auto-hide and full-hide both push the
/// window to the screen edge, and showing it for a tray interaction makes Explorer slide it
/// back into view, so callers need to know whether it is currently collapsed rather than
/// whether a particular hide mode is active.
/// </summary>
internal static class NativeTaskbarProbe
{
    private const uint MonitorDefaultToNearest = 2;
    private const int CollapsedTolerancePixels = 6;

    internal static bool IsCollapsed()
    {
        var bar = NativeMethods.FindWindowW("Shell_TrayWnd", null);
        if (bar == 0)
        {
            return false;
        }

        if (!NativeMethods.IsWindowVisible(bar))
        {
            return true;
        }

        if (!DockNativeMethods.GetWindowRect(bar, out var rect))
        {
            return false;
        }

        var monitor = DockNativeMethods.MonitorFromWindow(bar, MonitorDefaultToNearest);
        if (monitor == 0)
        {
            return false;
        }

        var info = new DockNativeMethods.MonitorInfo
        {
            Size = (uint)Marshal.SizeOf<DockNativeMethods.MonitorInfo>()
        };
        if (!DockNativeMethods.GetMonitorInfoW(monitor, ref info))
        {
            return false;
        }

        return rect.Top >= info.Monitor.Bottom - CollapsedTolerancePixels;
    }
}
