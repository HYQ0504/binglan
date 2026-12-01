using System.Windows.Threading;
using BingLan.App.Interop;
using BingLan.App.Windows;
using BingLan.Core.Desktop;

namespace BingLan.App.Services;

/// <summary>
/// Lifts the visible file boxes above ordinary windows only while the user is dragging a file
/// or folder out of Explorer or off the desktop, so a maximised Explorer window can no longer
/// hide the drop target. The boost ends the moment the mouse button comes up, which puts the
/// boxes straight back into the desktop layer; outside a drag the boxes keep their normal
/// z-order and never float over other applications.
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
    // 拖动期间每 200 ms 复核一次置顶是否还成立。
    private const long VerifyIntervalMs = 200;
    // 浮层下面往下探几层窗口，够穿过工具提示/拖影就够了。
    private const int OverlayProbeDepth = 4;

    private readonly Func<IReadOnlyList<FileBoxWindow>> _candidates;
    private readonly Action<FileBoxWindow> _raise;
    private readonly Action<FileBoxWindow> _restore;
    private readonly Func<bool> _suppressed;
    private readonly DispatcherTimer _timer;
    private readonly List<FileBoxWindow> _raised = [];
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
    private long _lastVerifyTick;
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

    internal bool IsRaising => _raised.Count > 0;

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
        if (_raised.Count == 0)
        {
            return;
        }

        var raised = _raised.ToArray();
        _raised.Clear();
        Diag($"lower {raised.Length} boxes suppressed={_suppressed()}");
        if (_suppressed())
        {
            // 临时浮起（托盘“浮起文件收纳盒”）或游戏模式接手了层叠关系，这里不能再把它们压回去。
            return;
        }

        foreach (var box in raised)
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

        // 资源管理器左右键都能拖文件，两个键按住期间都算拖动。
        if (!ShellSurfaceNativeMethods.IsDragButtonPressed())
        {
            _buttonWasDown = false;
            _pressCanDrag = false;
            _pressRetries = 0;
            Lower();
            SampleIdle(point);
            return;
        }

        if (!_buttonWasDown)
        {
            BeginPress(point);
            return;
        }

        if (!_pressCanDrag)
        {
            // 按下那一刻命中的可能是临时窗口（拖动残影、输入法气泡等），同一坐标重试几次。
            var retryChain = string.Empty;
            if (_pressRetries < PressRetryLimit && IsFileItemPress(_pressX, _pressY, out retryChain))
            {
                _pressCanDrag = true;
                Diag($"press retry ok at {_pressX},{_pressY} chain={retryChain}");
            }
            else
            {
                _pressRetries++;
                return;
            }
        }

        if (_raised.Count > 0)
        {
            // 拖动期间持续确认置顶没被别的东西顶下去（资源管理器自身重排、新窗口插入等）。
            var tick = Environment.TickCount64;
            if (tick - _lastVerifyTick < VerifyIntervalMs)
            {
                return;
            }

            _lastVerifyTick = tick;
            foreach (var box in _raised)
            {
                if (box.WindowHandle == 0 || !NativeMethods.IsTopmostWindow(box.WindowHandle))
                {
                    _raise(box);
                }
            }

            return;
        }

        if (!FileDragRules.IsDragDistanceReached(point.X - _pressX, point.Y - _pressY, DragThresholdPixels))
        {
            return;
        }

        Raise();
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
                Diag($"press at {point.X},{point.Y} chain={chain}");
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
            Diag($"press fallback at {_pressX},{_pressY} canDrag={_pressCanDrag} chain={retryChain}");
        }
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

    private void Raise()
    {
        var candidates = _candidates();
        var visible = new List<FileBoxWindow>();
        foreach (var box in candidates)
        {
            // 按真实窗口可见性判断：收纳盒刷新时 WPF 层的 IsVisible 可能短暂为 false，
            // 用 IsWindowVisible 才不会漏掉屏幕上看得见的盒子。
            if (box.WindowHandle != 0 && DockNativeMethods.IsWindowVisible(box.WindowHandle))
            {
                visible.Add(box);
            }
        }

        foreach (var box in visible)
        {
            _raise(box);
            _raised.Add(box);
        }

        Diag($"raise {_raised.Count} boxes of {candidates.Count} candidates topmost=[{string.Join(",", _raised.Select(box => NativeMethods.IsTopmostWindow(box.WindowHandle)))}]");
    }

    // TEMP-DIAG: 记录判定过程，定位“第二次拖动不生效”的问题，验证后删除。
    private static void Diag(string message)
    {
        try
        {
            var dir = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BingLanWidgets");
            System.IO.Directory.CreateDirectory(dir);
            System.IO.File.AppendAllText(
                System.IO.Path.Combine(dir, "drag-raise.log"),
                $"{DateTime.Now:HH:mm:ss.fff} {message}\n");
        }
        catch
        {
        }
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
