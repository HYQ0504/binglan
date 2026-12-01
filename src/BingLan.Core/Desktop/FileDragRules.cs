namespace BingLan.Core.Desktop;

/// <summary>
/// Recognises the mouse press that can turn into a shell file drag. The z-order rule for
/// dropping depends on it, so window chrome must never look like a file drag while the file
/// area of a folder window — including the navigation pane and empty space — must.
/// </summary>
public static class FileDragRules
{
    private const string ShellViewClass = "SHELLDLL_DefView";
    private const string ShellItemsClass = "DirectUIHWND";
    private const string LegacyItemsClass = "SysListView32";
    private const string FolderWindowClass = "CabinetWClass";

    // Explorer's own chrome: title bar, tabs, address bar, command bar, scroll bars. Pressing
    // these never starts a file drag, and treating them as a drag would pop the boxes up while
    // the user is only moving the window or selecting text in the address bar.
    private static readonly string[] ExplorerChromeClasses =
    [
        FolderWindowClass,
        "Microsoft.UI.Content.DesktopChildSiteBridge",
        "Microsoft.UI.Content.DesktopSiteBridge",
        "ToolbarWindow32",
        "msctls_progress32",
        "msctls_statusbar32",
        "Edit",
        "ComboBox",
        "ScrollBar"
    ];

    /// <summary>
    /// Whether a leaf-to-root Win32 window class chain from <c>WindowFromPoint</c> sits on file
    /// or folder content: Explorer's file view, its navigation pane, or the desktop icon layer.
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
        var insideFolderWindow = false;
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
            else if (string.Equals(className, FolderWindowClass, StringComparison.Ordinal))
            {
                insideFolderWindow = true;
            }
        }

        if (insideDesktopHost)
        {
            // 桌面图标在部分 Win11 版本里直接由 SHELLDLL_DefView 承载，没有独立的列表窗口，
            // 这里只能按“命中桌面视图”放行；空白处框选时收纳盒本来就可见，置顶不会打扰。
            return leaf is ShellViewClass or LegacyItemsClass or ShellItemsClass;
        }

        if (underShellView && leaf is ShellItemsClass or LegacyItemsClass)
        {
            return true;
        }

        // 资源管理器窗口内除窗口边框、标签栏、地址栏、命令栏之外都算文件区：导航树、项目区、
        // 空白区、详细信息区都能作为拖动起点。
        return insideFolderWindow && !IsExplorerChromeClass(leaf);
    }

    /// <summary>
    /// Whether the topmost window under the pointer is a floating overlay — a hover tooltip, a
    /// shell drag image or an XAML island — that hides the window the user is really pressing.
    /// These come and go while the pointer rests on a file, so a press that lands on one must be
    /// re-checked against the window underneath instead of being written off as "not a file".
    /// </summary>
    public static bool IsTransientOverlayChain(IReadOnlyList<string> leafToRootClassNames)
    {
        if (leafToRootClassNames is null || leafToRootClassNames.Count == 0)
        {
            return false;
        }

        var leaf = leafToRootClassNames[0];
        if (leaf is "tooltips_class32" or "SysDragImage" or "#32774")
        {
            return true;
        }

        if (leaf.StartsWith("Microsoft.UI.Content.", StringComparison.Ordinal))
        {
            if (leaf.Contains("Popup", StringComparison.Ordinal))
            {
                return true;
            }

            // 不挂在资源管理器窗口里的 XAML 岛同样是浮层；挂在里面的是地址栏/命令栏本身。
            var insideFolderWindow = false;
            for (var index = 1; index < leafToRootClassNames.Count; index++)
            {
                if (string.Equals(leafToRootClassNames[index], FolderWindowClass, StringComparison.Ordinal))
                {
                    insideFolderWindow = true;
                    break;
                }
            }

            return !insideFolderWindow;
        }

        return false;
    }

    /// <summary>Whether a window class belongs to a folder window's chrome rather than its content.</summary>
    public static bool IsExplorerChromeClass(string? className)
    {
        if (string.IsNullOrEmpty(className))
        {
            return false;
        }

        foreach (var chrome in ExplorerChromeClasses)
        {
            if (string.Equals(className, chrome, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether the pointer has travelled far enough to count as a drag, not a click.</summary>
    public static bool IsDragDistanceReached(int deltaX, int deltaY, int thresholdPixels)
    {
        var threshold = Math.Max(1, thresholdPixels);
        return ((long)deltaX * deltaX) + ((long)deltaY * deltaY) >= (long)threshold * threshold;
    }
}
