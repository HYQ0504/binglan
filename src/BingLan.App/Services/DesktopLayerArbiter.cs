using BingLan.App.Interop;

namespace BingLan.App.Services;

/// <summary>What the arbiter decided for one WM_WINDOWPOSCHANGING, and what it did.</summary>
internal readonly record struct ZOrderDecision(
    NativeMethods.WindowPos Position,
    bool Changed,
    string Action);

/// <summary>
/// The single place that decides which Z-order band a desktop card sits in.
///
/// Before this existed, five separate compensators each called SetWindowPos on their own:
/// the WM_WINDOWPOSCHANGING hook (<see cref="Windows.WidgetWindowBase"/>), the drag/hover
/// boost watcher, the desktop peek controller, the "desktop surface watcher" re-raise, and
/// the corner-reveal guard. They fought each other — one would pin the card below every
/// window while another was trying to lift it — which is what made the expanded box keep
/// disappearing under the foreground window.
///
/// Stage one only centralises the calls: every rule below is the old behaviour moved here
/// verbatim, so nothing changes on screen yet. Later stages can then change the policy in
/// one file instead of in five.
///
/// The band model is the Windows one: above the desktop surface, below every ordinary
/// window, and optionally in the topmost band while a card is temporarily floated.
/// </summary>
internal static class DesktopLayerArbiter
{
    /// <summary>The card state the stacking rules read, owned by the card itself.</summary>
    internal readonly record struct LayerState(
        bool RaisedAboveDesktop,
        bool KeepRaisedDesktopOrder,
        bool ForegroundBoost,
        bool IsTopmost);

    /// <summary>
    /// Rewrites one WM_WINDOWPOSCHANGING request according to the card's state. The caller
    /// writes <see cref="ZOrderDecision.Position"/> back into lParam when
    /// <see cref="ZOrderDecision.Changed"/> is set, and logs
    /// <see cref="ZOrderDecision.Action"/> for diagnosis.
    /// </summary>
    internal static ZOrderDecision DecideWindowPosChanging(
        NativeMethods.WindowPos requested,
        in LayerState state)
    {
        var position = requested;
        var changed = false;
        string action;

        // 临时浮起（悬停展开 / 拖文件进来）期间不接受桌面层排序。否则“显示桌面”那次
        // 带 keepDesktopOrder 的摆放会给每个 WM_WINDOWPOSCHANGING 塞 SWP_NOZORDER，
        // 之后 watcher 每拍的 SetWindowPos(HWND_TOPMOST) 全被忽略，盒子就一直留在普通层，
        // 被前台窗口（豆包、资源管理器）压住——表现就是“展开却不置顶”。
        if (state.ForegroundBoost)
        {
            // 浮起期间不允许掉出置顶带。但已经在置顶带里时不能再抢到该带的最上面：
            // 否则自家右键菜单（也是置顶弹窗）会被卡片反复盖住。
            if (!state.IsTopmost)
            {
                position.InsertAfter = DockNativeMethods.HwndTopmost;
                position.Flags &= ~NativeMethods.SwpNoZOrder;
                action = "force-topmost";
                changed = true;
            }
            else if ((long)position.InsertAfter == -1
                     && (position.Flags & NativeMethods.SwpNoZOrder) == 0)
            {
                action = "pass-boost";
            }
            else
            {
                position.Flags |= NativeMethods.SwpNoZOrder;
                action = "hold-topmost";
                changed = true;
            }
        }
        else if (state.RaisedAboveDesktop && !state.KeepRaisedDesktopOrder)
        {
            action = "pass-raised";
        }
        else if ((position.Flags & NativeMethods.SwpNoZOrder) != 0)
        {
            action = "pass-nozorder";
        }
        else if (state.RaisedAboveDesktop)
        {
            position.Flags |= NativeMethods.SwpNoZOrder;
            action = "nozorder-added";
            changed = true;
        }
        else if (position.InsertAfter != DockNativeMethods.HwndBottom)
        {
            position.InsertAfter = DockNativeMethods.HwndBottom;
            action = "to-bottom";
            changed = true;
        }
        else
        {
            action = "pass-bottom";
        }

        return new ZOrderDecision(position, changed, action);
    }

    /// <summary>
    /// Places the card right above the desktop surface, in the band the shell currently
    /// keeps there, promoting it into the topmost band first when asked for.
    /// </summary>
    internal static void RaiseAboveDesktop(nint window, nint insertAfter, bool topmost)
    {
        if (window == 0)
        {
            return;
        }

        const uint flags = NativeMethods.SwpNoMove | NativeMethods.SwpNoSize | NativeMethods.SwpNoActivate;
        var isTopmost = NativeMethods.IsTopmostWindow(window);
        if (topmost && (!isTopmost || insertAfter == DockNativeMethods.HwndTopmost))
        {
            // Inserting after the last topmost window alone might leave this window
            // in the ordinary band. Explicitly promote it before placing it in the band.
            NativeMethods.SetWindowPos(window, DockNativeMethods.HwndTopmost, 0, 0, 0, 0, flags);
        }
        else if (!topmost && isTopmost)
        {
            NativeMethods.SetWindowPos(window, DockNativeMethods.HwndNoTopmost, 0, 0, 0, 0, flags);
        }

        if (insertAfter != window && (!topmost || insertAfter != DockNativeMethods.HwndTopmost))
        {
            NativeMethods.SetWindowPos(window, insertAfter, 0, 0, 0, 0, flags);
        }
    }

    /// <summary>
    /// Drops the card out of the topmost band; needed before sending it to the bottom,
    /// because the bottom of the topmost band is still above every ordinary window.
    /// </summary>
    internal static void DemoteFromTopmost(nint window)
    {
        if (window == 0 || !NativeMethods.IsTopmostWindow(window))
        {
            return;
        }

        const uint flags = NativeMethods.SwpNoMove | NativeMethods.SwpNoSize | NativeMethods.SwpNoActivate;
        NativeMethods.SetWindowPos(window, DockNativeMethods.HwndNoTopmost, 0, 0, 0, 0, flags);
    }

    /// <summary>Puts one card behind every ordinary window without activating it.</summary>
    internal static void SendToBack(nint window)
    {
        if (window == 0)
        {
            return;
        }

        const uint flags = NativeMethods.SwpNoMove | NativeMethods.SwpNoSize | NativeMethods.SwpNoActivate;
        if (NativeMethods.IsTopmostWindow(window))
        {
            NativeMethods.SetWindowPos(window, DockNativeMethods.HwndNoTopmost, 0, 0, 0, 0, flags);
        }

        NativeMethods.SetWindowPos(window, DockNativeMethods.HwndBottom, 0, 0, 0, 0, flags);
    }

    /// <summary>
    /// Sends several cards to the bottom in one deferred batch so they do not flicker
    /// past each other; returns false when the batch was rejected and the caller should
    /// fall back to <see cref="SendToBack"/> per card.
    /// </summary>
    internal static bool SendToBackBatch(IReadOnlyList<nint> windows)
    {
        if (windows.Count == 0)
        {
            return true;
        }

        const uint flags = NativeMethods.SwpNoMove | NativeMethods.SwpNoSize | NativeMethods.SwpNoActivate;
        var batch = NativeMethods.BeginDeferWindowPos(windows.Count);
        foreach (var window in windows)
        {
            if (batch == 0)
            {
                break;
            }

            if (window != 0)
            {
                batch = NativeMethods.DeferWindowPos(batch, window, DockNativeMethods.HwndBottom, 0, 0, 0, 0, flags);
            }
        }

        return batch != 0 && NativeMethods.EndDeferWindowPos(batch);
    }
}
