using System.Text;
using BingLan.App.Interop;

namespace BingLan.App.Services;

/// <summary>
/// Brings a tray-resident app back without going anywhere near the notification area. Apps such
/// as QQ keep their main window merely hidden while they sit in the tray (IsWindowVisible false,
/// not minimized), so showing that window again is all it takes: no tray click and no reason for
/// Explorer to slide the auto-hide taskbar out.
/// </summary>
internal static class HiddenWindowWaker
{
    private const int MinimumWidth = 240;
    private const int MinimumHeight = 160;
    private static readonly TimeSpan ShowSettleDelay = TimeSpan.FromMilliseconds(160);

    /// <summary>
    /// Shows the frontmost hidden top-level window of one of <paramref name="processIds"/> and
    /// reports whether it actually became visible. False means the app has no such window and the
    /// caller should fall back to its tray routine.
    /// </summary>
    internal static async Task<bool> TryWakeAsync(
        IReadOnlyCollection<uint> processIds,
        CancellationToken cancellationToken = default)
    {
        if (processIds.Count == 0)
        {
            return false;
        }

        var window = FindHiddenWindow(processIds);
        if (window == 0)
        {
            return false;
        }

        if (!NativeMethods.ShowWindowAsync(window, DockNativeMethods.SwShow))
        {
            return false;
        }

        try
        {
            await Task.Delay(ShowSettleDelay, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return false;
        }

        if (!NativeMethods.IsWindowVisible(window))
        {
            return false;
        }

        // The click that started this belongs to the dock, but the window is already on screen;
        // a foreground request that Windows refuses simply leaves it visible behind the current one.
        _ = DockNativeMethods.SetForegroundWindow(window);
        return true;
    }

    private static nint FindHiddenWindow(IReadOnlyCollection<uint> processIds)
    {
        nint found = 0;
        NativeMethods.EnumWindows(
            (window, _) =>
            {
                NativeMethods.GetWindowThreadProcessId(window, out var processId);
                if (!processIds.Contains(processId))
                {
                    return true;
                }

                if (NativeMethods.IsWindowVisible(window) || NativeMethods.IsIconic(window))
                {
                    return true;
                }

                if (((long)NativeMethods.GetWindowLongPtr(window, NativeMethods.GwlExStyle)
                        & NativeMethods.WsExToolWindow) != 0)
                {
                    return true;
                }

                var title = new StringBuilder(256);
                if (DockNativeMethods.GetWindowTextW(window, title, title.Capacity) == 0)
                {
                    return true;
                }

                if (!DockNativeMethods.GetWindowRect(window, out var rectangle)
                    || rectangle.Right - rectangle.Left < MinimumWidth
                    || rectangle.Bottom - rectangle.Top < MinimumHeight)
                {
                    return true;
                }

                // EnumWindows walks top-down in z order, so the first match is the frontmost
                // hidden window: that is the app's main window, not an old chat panel behind it.
                found = window;
                return false;
            },
            0);
        return found;
    }
}
