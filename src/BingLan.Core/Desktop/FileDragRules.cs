namespace BingLan.Core.Desktop;

/// <summary>
/// Recognises the mouse press that can turn into a shell file drag: the press has to land on
/// file/folder items (Explorer's file view or the desktop icon layer), not on the window
/// chrome, the address bar, or an application's own controls. The z-order rule for dropping
/// depends on it, so a press on a title bar must never look like a file drag.
/// </summary>
public static class FileDragRules
{
    private const string ShellViewClass = "SHELLDLL_DefView";
    private const string ShellItemsClass = "DirectUIHWND";
    private const string LegacyItemsClass = "SysListView32";

    /// <summary>
    /// Whether a leaf-to-root Win32 window class chain from <c>WindowFromPoint</c> sits on file
    /// or folder items. Explorer item area: <c>DirectUIHWND</c> under <c>SHELLDLL_DefView</c>.
    /// Desktop: the icon host (<c>SHELLDLL_DefView</c>/<c>SysListView32</c>/<c>DirectUIHWND</c>)
    /// inside <c>Progman</c> or <c>WorkerW</c>. Address bar, command bar and window frames are
    /// rejected because they are neither under the shell view nor inside the desktop hosts.
    /// </summary>
    public static bool IsFileItemPressChain(IReadOnlyList<string> leafToRootClassNames)
    {
        if (leafToRootClassNames is null || leafToRootClassNames.Count < 2)
        {
            return false;
        }

        var leaf = leafToRootClassNames[0];
        var underShellView = false;
        var insideDesktopHost = false;
        for (var index = 1; index < leafToRootClassNames.Count; index++)
        {
            var className = leafToRootClassNames[index];
            if (string.Equals(className, ShellViewClass, StringComparison.Ordinal))
            {
                underShellView = true;
            }
            else if (DesktopDoubleClickRules.IsDesktopHostClass(className))
            {
                insideDesktopHost = true;
            }
        }

        if (insideDesktopHost)
        {
            // 桌面图标在部分 Win11 版本里直接由 SHELLDLL_DefView 承载，没有独立的列表窗口，
            // 这里只能按“命中桌面视图”放行；空白处框选时顶栏/收纳盒本来就可见，置顶不会打扰。
            return leaf is ShellViewClass or LegacyItemsClass or ShellItemsClass;
        }

        return underShellView && leaf is ShellItemsClass or LegacyItemsClass;
    }

    /// <summary>Whether the pointer has travelled far enough to count as a drag, not a click.</summary>
    public static bool IsDragDistanceReached(int deltaX, int deltaY, int thresholdPixels)
    {
        var threshold = Math.Max(1, thresholdPixels);
        return ((long)deltaX * deltaX) + ((long)deltaY * deltaY) >= (long)threshold * threshold;
    }
}
