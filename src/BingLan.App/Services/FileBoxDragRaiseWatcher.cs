using System.Windows.Threading;
using BingLan.App.Interop;
using BingLan.App.Windows;
using BingLan.Core.Desktop;

namespace BingLan.App.Services;

/// <summary>
/// Keeps a visible file box lifted above ordinary windows while the pointer is on it, while a
/// file or folder is being dragged, and — importantly — for the whole time a box is expanded.
/// An expanded box is being interacted with, so an ordinary window must not hide its contents;
/// folding it back to a title bar ends the boost immediately and returns it to the desktop layer.
/// Hover and drag boosts likewise end as soon as their condition goes away. Outside these states
/// the boxes keep their normal z-order and never float over other applications.
/// </summary>
internal sealed class FileBoxDragRaiseWatcher : IDisposable
{
    // 轮询按键与光标；40 ms 让快速甩动的拖动也能在起步阶段被看到。
    private const int PollIntervalMs = 40;
    // 物理像素：按下后移动不到这个距离按“点击”处理，避免点图标时收纳盒闪一下。
    private const int DragThresholdPixels = 8;
    private const int MaxAncestorDepth = 12;
    // 按下瞬间命中的窗口可能是拖动残影等临时窗口，前几次判定失败时按同一坐标重试。
    private const int PressRetryLimit = 5;
    // 空闲时采样上一次落点，用于“按下后立刻甩开”时补上真正的按下位置。
    private const long IdleSampleWindowMs = 400;
    private const int IdleSampleMaxDistance = 160;
    private const int IdleSampleMovePixels = 3;
    // 浮层下面往下探几层窗口，够穿过工具提示/拖影就够了。
    private const int OverlayProbeDepth = 4;
    // 检查是否还有别的置顶窗口压在盒子上时，最多往上看这么多层。
    private const int TopmostProbeDepth = 64;

    private readonly Func<IReadOnlyList<FileBoxWindow>> _candidates;
    private readonly Action<FileBoxWindow> _raise;
    private readonly Action<FileBoxWindow> _restore;
    private readonly Func<bool> _suppressed;
    private readonly DispatcherTimer _timer;
    private readonly Dictionary<nint, FileBoxWindow> _boosted = [];
    private bool _buttonWasDown;
    private bool _pressCanDrag;
    private int _pressX;
    private int _pressY;
    private int _pressRetries;
    private bool _hasIdleSample;
    private bool _idleCanDrag;
    private int _idleX;
    private int _idleY;
    private long _idleTick;
    private bool _started;
    private bool _disposed;

    internal FileBoxDragRaiseWatcher(
        Func<IReadOnlyList<FileBoxWindow>> candidates,
        Action<FileBoxWindow> raise,
        Action<FileBoxWindow> restore,
        Func<bool>? suppressed = null)
    {
        _candidates = candidates;
        _raise = raise;
        _restore = restore;
        _suppressed = suppressed ?? (() => false);
        _timer = new DispatcherTimer(
            TimeSpan.FromMilliseconds(PollIntervalMs),
            DispatcherPriority.Background,
            OnPollTick,
            Dispatcher.CurrentDispatcher);
        _timer.Stop();
    }

    internal bool IsRaising => _boosted.Count > 0;

    internal void Start()
    {
        if (_disposed || _started)
        {
            return;
        }

        _started = true;
        _timer.Start();
    }

    internal void Stop()
    {
        _started = false;
        _timer.Stop();
        Lower();
        _buttonWasDown = false;
        _pressCanDrag = false;
        _hasIdleSample = false;
    }

    /// <summary>
    /// Drops the temporary boost immediately, e.g. when the boxes are rebuilt or the desktop
    /// layer is re-stacked underneath us.
    /// </summary>
    internal void Lower()
    {
        if (_boosted.Count == 0)
        {
            return;
        }

        var boosted = _boosted.Values.ToArray();
        _boosted.Clear();
        if (_suppressed())
        {
            // 临时浮起（托盘“浮起文件收纳盒”）或游戏模式接手了层叠关系，这里不能再把它们压回去。
            return;
        }

        foreach (var box in boosted)
        {
            if (box.WindowHandle == 0)
            {
                continue;
            }

            _restore(box);
        }
    }

    private void OnPollTick(object? sender, EventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        if (!DockNativeMethods.GetCursorPos(out var point))
        {
            return;
        }

        var dragging = false;
        // 资源管理器左右键都能拖文件，两个键按住期间都算拖动。
        if (ShellSurfaceNativeMethods.IsDragButtonPressed())
        {
            if (!_buttonWasDown)
            {
                BeginPress(point);
            }
            else if (_pressCanDrag || RetryPress())
            {
                if (FileDragRules.IsDragDistanceReached(point.X - _pressX, point.Y - _pressY, DragThresholdPixels))
                {
                    dragging = true;
                }
            }
        }
        else
        {
            _buttonWasDown = false;
            _pressCanDrag = false;
            _pressRetries = 0;
            SampleIdle(point);
        }

        Sync(dragging, point);
    }

    private void BeginPress(DockNativeMethods.NativePoint point)
    {
        _buttonWasDown = true;
        _pressRetries = 0;

        // 空闲采样就在几十毫秒前，更接近真正的按下位置；快速甩动的拖动只能靠它。
        var now = Environment.TickCount64;
        var idleFresh = _hasIdleSample
            && now - _idleTick <= IdleSampleWindowMs
            && Math.Abs(point.X - _idleX) <= IdleSampleMaxDistance
            && Math.Abs(point.Y - _idleY) <= IdleSampleMaxDistance;

        if (idleFresh)
        {
            _pressX = _idleX;
            _pressY = _idleY;
            _pressCanDrag = !_suppressed() && _idleCanDrag;
        }
        else
        {
            _pressX = point.X;
            _pressY = point.Y;
            var chain = string.Empty;
            _pressCanDrag = !_suppressed() && IsFileItemPress(point.X, point.Y, out chain);
            if (_pressCanDrag)
            {
            }
            else
            {
                _pressRetries = 1;
            }
        }

        if (!_pressCanDrag)
        {
            // 采样命中直接放下也不行时，再按当前坐标判定一次。
            var retryChain = string.Empty;
            _pressCanDrag = !_suppressed() && IsFileItemPress(_pressX, _pressY, out retryChain);
        }
    }

    /// <summary>
    /// Press hit a transient window the first time (drag ghost, IME bubble). Keep asking at the
    /// same coordinate for a few ticks before giving up.
    /// </summary>
    private bool RetryPress()
    {
        if (_pressRetries >= PressRetryLimit)
        {
            return false;
        }

        var retryChain = string.Empty;
        if (IsFileItemPress(_pressX, _pressY, out retryChain))
        {
            _pressCanDrag = true;
            return true;
        }

        _pressRetries++;
        return false;
    }

    private void SampleIdle(DockNativeMethods.NativePoint point)
    {
        if (_hasIdleSample
            && Math.Abs(point.X - _idleX) < IdleSampleMovePixels
            && Math.Abs(point.Y - _idleY) < IdleSampleMovePixels)
        {
            return;
        }

        _idleX = point.X;
        _idleY = point.Y;
        _idleTick = Environment.TickCount64;
        _idleCanDrag = IsFileItemPress(point.X, point.Y, out _);
        _hasIdleSample = true;
    }

    /// <summary>
    /// Applies the boost set for this tick: every visible box while a file drag is running, the box
    /// the pointer is actually on, and every box that is currently expanded. Boxes that no longer
    /// qualify (folded, hidden, or covered) drop straight back on the next tick.
    /// </summary>
    private void Sync(bool dragging, DockNativeMethods.NativePoint point)
    {
        var desired = new Dictionary<nint, FileBoxWindow>();
        if (!_suppressed())
        {
            var candidates = _candidates();
            var hovered = HoveredBox(candidates, point);
            var needAll = dragging;
            foreach (var box in candidates)
            {
                var handle = box.WindowHandle;
                // 按真实窗口可见性判断：收纳盒刷新时 WPF 层的 IsVisible 可能短暂为 false，
                // 用 IsWindowVisible 才不会漏掉屏幕上看得见的盒子。
                if (handle == 0 || !DockNativeMethods.IsWindowVisible(handle))
                {
                    continue;
                }

                if (needAll || handle == hovered || box.ShouldRaiseWhileExpanded)
                {
                    desired[handle] = box;
                }
            }
        }

        // 先收回落空的，再抬起需要的：避免中间出现两个盒子叠在一起闪一下。
        foreach (var (handle, box) in _boosted.ToArray())
        {
            if (desired.ContainsKey(handle))
            {
                continue;
            }

            _boosted.Remove(handle);
            if (!_suppressed() && handle != 0)
            {
                _restore(box);
            }
        }

        var added = new List<FileBoxWindow>();
        foreach (var (handle, box) in desired)
        {
            if (_boosted.ContainsKey(handle))
            {
                continue;
            }

            _raise(box);
            _boosted[handle] = box;
            added.Add(box);
        }

        // 拖动、悬停、展开期间都守住：每拍确认盒子还在置顶带最前。资源管理器重排、
        // 别的置顶窗口顶上来、盒子被挤回普通带，都在这里立刻重新抬起来。
        if (added.Count == 0 && _boosted.Count > 0)
        {
            foreach (var box in _boosted.Values.ToArray())
            {
                if (!IsBoostedIntoView(box))
                {
                    _raise(box);
                }
            }
        }
    }

    /// <summary>
    /// Whether the boost still shows: the box must be in the topmost band, which is what
    /// lifts it over a maximised Explorer. A card in the ordinary band is only repainted when
    /// the desktop surface is exposed, so it stayed blank in front of a maximised window.
    /// The flag alone is not enough — another topmost window (a pinned player, a pinned chat
    /// window, a system overlay) can sit above the box while the flag stays set, so walk the
    /// Z order upwards and treat any visible topmost window that overlaps the box as "covered".
    /// </summary>
    private static bool IsBoostedIntoView(FileBoxWindow box)
    {
        var handle = box.WindowHandle;
        if (handle == 0 || !NativeMethods.IsTopmostWindow(handle))
        {
            return false;
        }

        if (!DockNativeMethods.GetWindowRect(handle, out var bounds))
        {
            return true;
        }

        var cursor = NativeMethods.GetWindow(handle, NativeMethods.GwHwndPrev);
        for (var depth = 0; cursor != 0 && depth < TopmostProbeDepth; depth++)
        {
            var aboveHandle = cursor;
            cursor = NativeMethods.GetWindow(aboveHandle, NativeMethods.GwHwndPrev);
            if (!NativeMethods.IsTopmostWindow(aboveHandle)
                || !DockNativeMethods.IsWindowVisible(aboveHandle)
                || NativeMethods.IsWindowCloaked(aboveHandle)
                || !DockNativeMethods.GetWindowRect(aboveHandle, out var above)
                || above.Right <= above.Left
                || above.Bottom <= above.Top)
            {
                continue;
            }

            // 自家的 Dock、顶栏和另一个收纳盒也在置顶层。它们互相抬只会来回闪，
            // 而且任何一个被抬起来都还在自家这一层里，所以不算被压住。
            DockNativeMethods.GetWindowThreadProcessId(aboveHandle, out var processId);
            if (processId == (uint)Environment.ProcessId)
            {
                continue;
            }

            if (above.Right > bounds.Left && above.Left < bounds.Right
                && above.Bottom > bounds.Top && above.Top < bounds.Bottom)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Handle of the box the pointer is literally over — decided by hit testing, so a box hidden
    /// behind another window is not treated as hovered and can never steal its clicks.
    /// </summary>
    private static nint HoveredBox(IReadOnlyList<FileBoxWindow> candidates, DockNativeMethods.NativePoint point)
    {
        if (candidates.Count == 0)
        {
            return 0;
        }

        var hit = DesktopDoubleClickNativeMethods.WindowFromPoint(point);
        if (hit == 0)
        {
            return 0;
        }

        var root = DockNativeMethods.GetAncestor(hit, DockNativeMethods.GaRoot);
        foreach (var box in candidates)
        {
            if (box.WindowHandle != 0 && box.WindowHandle == root)
            {
                return root;
            }
        }

        return 0;
    }

    private static bool IsFileItemPress(int x, int y, out string chain)
    {
        chain = string.Empty;
        var point = new DockNativeMethods.NativePoint { X = x, Y = y };
        var window = DesktopDoubleClickNativeMethods.WindowFromPoint(point);
        if (window == 0)
        {
            return false;
        }

        var classes = CollectChain(window);
        chain = string.Join("<", classes);
        if (FileDragRules.IsFileItemPressChain(classes))
        {
            return true;
        }

        // 悬停文件时弹出的工具提示、shell 浮层会盖在文件区上，此时 WindowFromPoint 看不到
        // 底下的资源管理器。改问浮层下面那一层窗口的命中内容，避免“按在文件上却判成不是”。
        if (!FileDragRules.IsTransientOverlayChain(classes))
        {
            return false;
        }

        var root = DockNativeMethods.GetAncestor(window, DockNativeMethods.GaRoot);
        var below = NativeMethods.GetWindow(root, NativeMethods.GwHwndNext);
        for (var depth = 0; below != 0 && depth < OverlayProbeDepth; depth++)
        {
            if (!DockNativeMethods.IsWindowVisible(below) || NativeMethods.IsWindowCloaked(below))
            {
                below = NativeMethods.GetWindow(below, NativeMethods.GwHwndNext);
                continue;
            }

            var hit = ShellSurfaceNativeMethods.ChildAtPoint(below, point);
            if (hit == 0)
            {
                below = NativeMethods.GetWindow(below, NativeMethods.GwHwndNext);
                continue;
            }

            var underClasses = CollectChain(hit);
            chain += " | below:" + string.Join("<", underClasses);
            return FileDragRules.IsFileItemPressChain(underClasses);
        }

        return false;
    }

    private static List<string> CollectChain(nint window)
    {
        var classes = new List<string>(MaxAncestorDepth);
        for (var depth = 0; depth < MaxAncestorDepth && window != 0; depth++)
        {
            classes.Add(ShellSurfaceNativeMethods.ClassNameOf(window));
            window = DockNativeMethods.GetAncestor(window, DesktopDoubleClickNativeMethods.GaParent);
        }

        return classes;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _timer.Stop();
        Lower();
    }
}
