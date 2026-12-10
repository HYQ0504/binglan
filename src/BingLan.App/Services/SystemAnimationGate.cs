using System.Runtime.InteropServices;
using System.Windows.Threading;
using BingLan.App.Interop;

namespace BingLan.App.Services;

/// <summary>
/// Turns Windows' own minimize/maximize animation off for a moment so the dock can draw
/// its own motion. The setting lives in the current session only (no registry write) and is
/// put back as soon as the short hold expires, so nothing is left disabled if the caller
/// stops responding.
/// </summary>
internal static class SystemAnimationGate
{
    private static readonly TimeSpan HoldDuration = TimeSpan.FromMilliseconds(700);
    private static DispatcherTimer? _timer;
    private static bool _holdsAnimation;

    /// <summary>Whether "animate windows when minimizing and maximizing" is currently on.</summary>
    internal static bool IsAnimationEnabled()
    {
        var buffer = Marshal.AllocHGlobal(sizeof(int));
        try
        {
            Marshal.WriteInt32(buffer, 1);
            if (!DockNativeMethods.SystemParametersInfoAnimation(
                    DockNativeMethods.SpiGetAnimation, 0, buffer, 0))
            {
                return true;
            }

            return Marshal.ReadInt32(buffer) != 0;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    /// <summary>Switches the animation off now and back on after <see cref="HoldDuration"/>.</summary>
    internal static void SuppressFor(TimeSpan hold)
    {
        if (!IsAnimationEnabled())
        {
            // Already off by the user's own choice; nothing to restore.
            return;
        }

        Write(false);
        _holdsAnimation = true;

        if (_timer is null)
        {
            _timer = new DispatcherTimer(
                hold,
                DispatcherPriority.Background,
                (_, _) => Restore(),
                Dispatcher.CurrentDispatcher);
        }
        else
        {
            _timer.Stop();
            _timer.Interval = hold;
        }

        _timer.Start();
    }

    internal static void Suppress() => SuppressFor(HoldDuration);

    private static void Restore()
    {
        _timer?.Stop();
        if (_holdsAnimation)
        {
            Write(true);
            _holdsAnimation = false;
        }
    }

    private static void Write(bool enabled) =>
        DockNativeMethods.SystemParametersInfoAnimation(
            DockNativeMethods.SpiSetAnimation, enabled ? 1u : 0u, 0, 0);
}
