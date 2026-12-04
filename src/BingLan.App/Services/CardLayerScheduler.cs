using System.Windows.Threading;
using BingLan.App.Windows;

namespace BingLan.App.Services;

/// <summary>
/// 把“把卡片抬到前面 / 放回桌面层”的请求排到同一拍里再执行。
///
/// 悬停守顶、拖文件守顶、预览桌面返回、桌面层变化后的重新摆放，原本各自在别的定时器
/// 或回调里直接调 SetWindowPos，同一帧里可能一个往上抬、另一个往下放，谁最后执行谁赢。
/// 这里把请求先收集起来，用渲染优先级合并成一拍：同一个盒子在一拍里只会有一个结论，
/// 抬起的优先级高于放回。
/// </summary>
internal sealed class CardLayerScheduler
{
    private readonly Dispatcher _dispatcher;
    private readonly Action<FileBoxWindow> _raise;
    private readonly Action<FileBoxWindow> _restore;
    private readonly HashSet<FileBoxWindow> _pendingRaise = [];
    private readonly HashSet<FileBoxWindow> _pendingRestore = [];
    private bool _flushQueued;

    internal CardLayerScheduler(
        Dispatcher dispatcher,
        Action<FileBoxWindow> raise,
        Action<FileBoxWindow> restore)
    {
        _dispatcher = dispatcher;
        _raise = raise;
        _restore = restore;
    }

    /// <summary>请求把盒子临时抬到最前面（悬停守顶、拖文件进来）。</summary>
    internal void RequestRaise(FileBoxWindow box)
    {
        _pendingRestore.Remove(box);
        _pendingRaise.Add(box);
        ScheduleFlush();
    }

    /// <summary>请求把盒子放回普通桌面层（结束临时抬升）。</summary>
    internal void RequestRestore(FileBoxWindow box)
    {
        _pendingRaise.Remove(box);
        _pendingRestore.Add(box);
        ScheduleFlush();
    }

    /// <summary>盒子已经关掉时丢掉它的未执行请求，避免对 0 句柄动手。</summary>
    internal void Forget(FileBoxWindow box)
    {
        _pendingRaise.Remove(box);
        _pendingRestore.Remove(box);
    }

    private void ScheduleFlush()
    {
        if (_flushQueued)
        {
            return;
        }

        _flushQueued = true;
        _dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(Flush));
    }

    private void Flush()
    {
        _flushQueued = false;
        if (_pendingRaise.Count == 0 && _pendingRestore.Count == 0)
        {
            return;
        }

        var toRaise = _pendingRaise.ToArray();
        var toRestore = _pendingRestore.ToArray();
        _pendingRaise.Clear();
        _pendingRestore.Clear();

        foreach (var box in toRaise)
        {
            if (box.IsClosingOrClosed || !box.IsVisible)
            {
                continue;
            }

            _raise(box);
        }

        foreach (var box in toRestore)
        {
            if (box.IsClosingOrClosed)
            {
                continue;
            }

            _restore(box);
        }

        FileBoxRaiseDiagnostics.Log($"scheduler raise={toRaise.Length} restore={toRestore.Length}");
    }
}
