using BingLan.App.Interop;
using BingLan.App.Services;

namespace BingLan.App.Windows;

public partial class WidgetWindowBase
{
    /// <summary>
    /// Puts the card behind all ordinary windows without activating it. Does nothing
    /// while the card is raised for "show desktop": the bottom of the ordinary band
    /// is behind the raised desktop surface there, so dropping would hide the card
    /// until the next toggle. <see cref="ReturnBelowOrdinaryWindows"/> ends the state.
    /// </summary>
    internal void SendToBack()
    {
        if (_raisedAboveDesktop)
        {
            return;
        }
        SendToBackCore();
    }

    /// <summary>
    /// Ends the raised state and puts the card back below every ordinary window, for
    /// when the shell stops showing the desktop. Also runs for hidden cards, so a
    /// card hidden while raised cannot keep the state and float when re-shown.
    /// </summary>
    internal void ReturnBelowOrdinaryWindows()
    {
        if (_foregroundBoost)
        {
            return;
        }
        _raisedAboveDesktop = false;
        SendToBackCore();
    }

    internal static void ReturnBelowOrdinaryWindows(IReadOnlyList<WidgetWindowBase> windows)
    {
        if (windows.Count == 0)
        {
            return;
        }

        // 临时浮起的卡片不受“沉回桌面层”影响：watcher 会在指针离开时自己把它收回去。
        var restack = windows.Where(window => !window._foregroundBoost).ToList();
        if (restack.Count == 0)
        {
            return;
        }

        // Clear the desktop-layer flags before Win32 applies the shared Z-order change.
        foreach (var window in restack)
        {
            window._raisedAboveDesktop = false;
        }

        // A temporary boost can leave the window in the topmost band; sending that window to the
        // bottom of the topmost band would keep it above every ordinary window, so drop the band
        // first. Not part of the deferred batch: that one only changes Z-order within a band.
        foreach (var window in restack)
        {
            DesktopLayerArbiter.DemoteFromTopmost(window.WindowHandle);
        }

        var handles = restack.Select(window => window.WindowHandle).ToArray();
        if (DesktopLayerArbiter.SendToBackBatch(handles))
        {
            return;
        }

        foreach (var window in restack)
        {
            window.SendToBackCore();
        }
    }

    private void SendToBackCore()
    {
        if (_source is { IsDisposed: false } source)
        {
            DesktopLayerArbiter.SendToBack(source.Handle);
        }
    }

    /// <summary>The card's window handle; 0 before the window exists or after it closed.</summary>
    internal nint WindowHandle => _source is { IsDisposed: false } source ? source.Handle : 0;

    /// <summary>
    /// Places the card above the wallpaper in the shell desktop's current Z-order band.
    /// </summary>
    internal void RaiseAboveDesktop(nint insertAfter, bool topmost = true, bool keepDesktopOrder = false)
    {
        if (insertAfter == DockNativeMethods.HwndBottom)
        {
            ReturnBelowOrdinaryWindows();
            return;
        }

        _raisedAboveDesktop = true;
        _keepRaisedDesktopOrder = false;
        if (_source is { IsDisposed: false } source)
        {
            if (NativeMethods.IsIconic(source.Handle) || !NativeMethods.IsWindowVisible(source.Handle))
            {
                NativeMethods.ShowWindow(source.Handle, NativeMethods.SwShowNoActivate);
            }

            DesktopLayerArbiter.RaiseAboveDesktop(source.Handle, insertAfter, topmost);
        }
        // 置顶摆放必须解除“保持桌面层顺序”，否则后续每个 WM_WINDOWPOSCHANGING 都会被塞
        // SWP_NOZORDER，之后想再抬到 topmost 带就抬不动了。
        _keepRaisedDesktopOrder = topmost ? false : keepDesktopOrder;
        OnRaisedAboveDesktop();
    }

    /// <summary>
    /// Called right after the card was pushed to the front of its band. Popups the card owns (the
    /// right-click menu) have to be lifted again here: both end up in the topmost band, and whichever
    /// was placed last wins, so a card that gets re-raised while its menu is open lands on top of the
    /// menu and hides it until the menu closes.
    /// </summary>
    protected virtual void OnRaisedAboveDesktop()
    {
    }
}
