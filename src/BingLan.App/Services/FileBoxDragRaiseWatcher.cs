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
    // 一次轮询里同时看按键状态和光标位置；60 ms 足够跟上拖动起步，代价只是两次 P/Invoke。
    private const int PollIntervalMs = 60;
    // 物理像素：按下后移动不到这个距离按“点击”处理，避免点图标时收纳盒闪一下。
    private const int DragThresholdPixels = 8;
    private const int MaxAncestorDepth = 12;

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

        if (!ShellSurfaceNativeMethods.IsLeftMouseButtonPressed())
        {
            _buttonWasDown = false;
            _pressCanDrag = false;
            Lower();
            return;
        }

        if (!DockNativeMethods.GetCursorPos(out var point))
        {
            return;
        }

        if (!_buttonWasDown)
        {
            _buttonWasDown = true;
            _pressX = point.X;
            _pressY = point.Y;
            _pressCanDrag = !_suppressed() && IsFileItemPress(point);
            return;
        }

        if (!_pressCanDrag || IsRaising || _raised.Count > 0)
        {
            return;
        }

        if (!FileDragRules.IsDragDistanceReached(point.X - _pressX, point.Y - _pressY, DragThresholdPixels))
        {
            return;
        }

        Raise();
    }

    private static bool IsFileItemPress(DockNativeMethods.NativePoint point)
    {
        var window = DesktopDoubleClickNativeMethods.WindowFromPoint(point);
        if (window == 0)
        {
            return false;
        }

        var classes = new List<string>(MaxAncestorDepth);
        for (var depth = 0; depth < MaxAncestorDepth && window != 0; depth++)
        {
            classes.Add(ShellSurfaceNativeMethods.ClassNameOf(window));
            window = DockNativeMethods.GetAncestor(window, DesktopDoubleClickNativeMethods.GaParent);
        }

        return FileDragRules.IsFileItemPressChain(classes);
    }

    private void Raise()
    {
        foreach (var box in _candidates())
        {
            if (!box.IsVisible)
            {
                continue;
            }

            _raise(box);
            _raised.Add(box);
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
