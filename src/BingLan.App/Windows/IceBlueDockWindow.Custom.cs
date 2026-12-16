using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using BingLan.App.Dock;
using BingLan.App.Interop;
using BingLan.App.Services;
using BingLan.Core.Dock;
using BingLan.Core.Models;
using BingLan.Core.Services;
using Button = System.Windows.Controls.Button;

namespace BingLan.App.Windows;

public partial class IceBlueDockWindow
{
    private bool _desktopWidgetsHidden;
    private nint _flightHandle;
    private nint _lastFlightHandle;
    private long _lastFlightTicks;

    // 自研最小化飞行开关。关掉之后最小化完全交回 Windows：系统自己把窗口缩向任务栏按钮，
// Dock 这边只保留「图标被接住时弹一下」的反馈，不做任何自绘动画。
    private const bool CustomMinimizeAnimationEnabled = false;

    // 同一次最小化会走两条路径：Dock 自己先让窗口飞走，窗口随后真正最小化，窗口监视器再报一次
    // 「最小化」。两条路之间隔着一整个动画时长，_flightHandle 那时早就清掉了，于是同一个窗口
    // 会在 0.7 秒后再飞一遍——日志里能清楚看到同一个窗口连飞两三次。这里按 handle 记一个冷却窗，
    // 冷却期内的重复触发只让图标弹一下。
    private const long FlightCooldownMilliseconds = 1500;

    /// <summary>桌面组件整体被收起（用户收组件或双击临时看图标）时，Dock 不能自己再冒出来。</summary>
    internal void SetDesktopWidgetsHidden(bool hidden)
    {
        if (_desktopWidgetsHidden == hidden)
        {
            return;
        }
        _desktopWidgetsHidden = hidden;
        if (hidden)
        {
            HideFromApp();
        }
        else if (IsLoaded)
        {
            // 恢复时直接走 Dock 自己的显示流程（含动画与把手同步），不能只清标记。
            ShowDock();
        }
    }

    /// <summary>
    /// Turns a dock-initiated minimize into a visible flight from the window to its icon.
    /// Runs just before the window minimizes, while it still reports its normal rectangle.
    /// </summary>
    private void BeginMinimizeFlight(nint handle, DockButtonParts? parts)
    {
        if (!CustomMinimizeAnimationEnabled || parts is null)
        {
            return;
        }

        TryFlyToIcon(handle, parts, suppressSystemAnimation: true);
    }

    /// <summary>
    /// 窗口从原位置等比缩小、平移进 Dock 图标，最后由图标「吞」下去。Dock 发起的收起和窗口
    /// 自己点最小化都走这一套，观察上等同于 Windows 缩向任务栏按钮，只是终点在 Dock 上。
    /// </summary>
    private bool TryFlyToIcon(nint handle, DockButtonParts parts, bool suppressSystemAnimation)
    {
        if (!CustomMinimizeAnimationEnabled)
        {
            return false;
        }

        if (handle == 0 || _closing || Motion == MotionLevel.Off)
        {
            return false;
        }

        if (!DockNativeMethods.GetWindowRect(handle, out var rect) || rect.Right <= rect.Left)
        {
            return false;
        }

        // 窗口已经最小化时，GetWindowRect 会返回 -32000 那套「挪到屏幕外」的坐标
        // （标题栏最小化、Win+D 都是先最小化再发通知），这时源矩形是垃圾值，
        // 硬飞会算出一个四五万像素大的飞行窗口，画面跑到屏幕中间乱缩。
        // 这种情况不飞，交给调用方的图标接收动画。
        if (rect.Left <= -20000 || rect.Top <= -20000
            || rect.Right - rect.Left < 40 || rect.Bottom - rect.Top < 40)
        {
            return false;
        }

        // The flight is drawn in the dock monitor's scale; a window on another monitor
        // only gets the icon's receive nudge.
        if (!IsOnDockMonitor(handle))
        {
            return false;
        }

        var source = new PixelRect(rect.Left, rect.Top, rect.Right, rect.Bottom);
        var dpi = VisualTreeHelper.GetDpi(this).DpiScaleX * 96d;
        var center = parts.Button.PointToScreen(
            new Point(parts.Button.ActualWidth / 2d, parts.Button.ActualHeight / 2d));
        var half = _effectiveIconSize * (dpi / 96d) / 2d;
        var target = new PixelRect(
            (int)Math.Round(center.X - half),
            (int)Math.Round(center.Y - half),
            (int)Math.Round(center.X + half),
            (int)Math.Round(center.Y + half));

        var now = Environment.TickCount64;
        if (handle == _lastFlightHandle && now - _lastFlightTicks < FlightCooldownMilliseconds)
        {
            return false;
        }

        _flightHandle = handle;
        _lastFlightHandle = handle;
        _lastFlightTicks = now;
        if (suppressSystemAnimation)
        {
            // Windows 自带的最小化动画是全局关着的（MinimizeAnimationPolicy），这里再兜一层，
            // 防止它因为别的原因被重新打开时和自绘动画叠影。
            SystemAnimationGate.Suppress();
        }

        // 再加上窗口级的一道保险：系统那个全局开关在「让 Windows 选择视觉效果」的机器上
        // 关不住，DWM 仍会把窗口缩向底部任务栏按钮，和这里的飞行叠成两个残影。
        // DWMWA_TRANSITIONS_FORCEDISABLED 只作用于这一个窗口，比较安全。
        var disableTransitions = 1;
        _ = DockNativeMethods.DwmSetWindowAttribute(
            handle,
            DockNativeMethods.DwmwaTransitionsForceDisabled,
            ref disableTransitions,
            sizeof(int));

        // 起点用窗口自己的画面，整窗缩向 Dock 图标——和 Windows 缩向任务栏按钮同一个观感。
        // 抓不到（受保护内容、GPU 独占的窗口）才退回应用图标卡片。
        var captureWatch = System.Diagnostics.Stopwatch.StartNew();
        var shot = DockWindowCapture.TryCapture(handle);
        var captureMilliseconds = captureWatch.ElapsedMilliseconds;
        captureWatch.Restart();
        DockMinimizeFlight.Fly(
            parts.Icon.Source,
            source,
            target,
            dpi,
            () =>
            {
                if (_flightHandle == handle)
                {
                    _flightHandle = 0;
                }
                StartReceive(parts);
            },
            shot);
        StartupLog.Write(
            $"飞行启动 抓图={captureMilliseconds}ms 起飞={captureWatch.ElapsedMilliseconds}ms "
            + $"画面={(shot is null ? "无（图标卡片）" : $"{shot.PixelWidth}x{shot.PixelHeight}")}");
        return true;
    }

    private static DockButtonParts? FindPartsForItem(IEnumerable<DockButtonParts> buttons, DockItem item)
    {
        foreach (var parts in buttons)
        {
            if (parts.Button.Item is { } current && current.Key == item.Key)
            {
                return parts;
            }
        }
        return null;
    }

    /// <summary>
    /// A window minimizing on its own (its title bar button, Win+D) still flies into its icon:
    /// Windows' own animation is off, so the dock draws the whole motion here.
    /// </summary>
    private void PlayMinimizeReceived(nint handle)
    {
        if (handle == 0 || handle == _flightHandle || _closing || Motion == MotionLevel.Off)
        {
            return;
        }

        if (FindPartsForWindow(handle) is not { } parts)
        {
            return;
        }

        // 系统动画已经停了，这里自己飞；抓不到画面（受保护内容）时只让图标吞一下。
        if (!TryFlyToIcon(handle, parts, suppressSystemAnimation: false))
        {
            StartReceive(parts);
        }
    }

    private DockButtonParts? FindPartsForWindow(nint handle)
    {
        foreach (var parts in _itemButtons)
        {
            if (parts.Button.Item is { Group: { } group }
                && group.Windows.Any(window => window.Handle == handle))
            {
                return parts;
            }
        }

        // A helper process's hidden window still belongs to the app on the dock.
        NativeMethods.GetWindowThreadProcessId(handle, out var processId);
        if (processId != 0)
        {
            foreach (var parts in _itemButtons)
            {
                if (parts.Button.Item is { Group: { } group }
                    && group.Windows.Any(window => window.ProcessId == processId))
                {
                    return parts;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// The icon absorbs the window: a short push toward the dock's screen edge and a spring
    /// back, so the movement ends where the app lives instead of at the hidden taskbar.
    /// </summary>
    private void StartReceive(DockButtonParts parts)
    {
        if (parts.IconHost.RenderTransform is not TranslateTransform translate)
        {
            return;
        }

        var amplitude = Math.Max(4d, DockBounceRules.AmplitudeDip(_effectiveIconSize, Motion) * 0.45d);
        var (property, peak) = CurrentEdge switch
        {
            DockEdge.Left => (TranslateTransform.XProperty, -amplitude),
            DockEdge.Right => (TranslateTransform.XProperty, amplitude),
            DockEdge.Top => (TranslateTransform.YProperty, -amplitude),
            _ => (TranslateTransform.YProperty, amplitude)
        };

        var absorb = new DoubleAnimationUsingKeyFrames();
        absorb.KeyFrames.Add(new EasingDoubleKeyFrame(
            peak, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(70)))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
        });
        absorb.KeyFrames.Add(new EasingDoubleKeyFrame(
            0d, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(230)))
        {
            EasingFunction = new BounceEase { Bounces = 1, Bounciness = 4, EasingMode = EasingMode.EaseOut }
        });
        absorb.Duration = new Duration(TimeSpan.FromMilliseconds(230));
        absorb.FillBehavior = FillBehavior.Stop;
        translate.BeginAnimation(property, absorb);
    }

    private async Task RevealOrLaunchWithAttentionAsync(
        string itemKey,
        DockPinnedApp targetPin,
        AttentionEntry latest,
        IReadOnlySet<uint> instanceProcessIds,
        UIElement? anchor,
        int generation,
        CancellationToken cancellationToken)
    {
        if (_revealPending && _revealPendingGeneration == generation)
        {
            return;
        }

        _revealPending = true;
        _revealPendingGeneration = generation;
        _revealPendingItemKey = itemKey;
        _revealPendingKey = targetPin.ExecutablePath;
        NoteDockLaunch(targetPin);
        try
        {
            var result = await WindowCommandService.RevealOrLaunchAsync(
                targetPin,
                preferredProcessId: latest.ProcessId != 0 ? latest.ProcessId : null,
                launchCooldown: _launchCooldown,
                cancellationToken: cancellationToken);
            if (result.NoLiveWindows && _attention.Discard(latest))
            {
                RefreshAttentionBadges();
            }
            if (!IsInvocationCurrent(generation))
            {
                return;
            }
            if (!result.Succeeded && result.OpenTrayRecommended)
            {
                var targetExe = System.IO.Path.GetFileName(targetPin.ExecutablePath) ?? "app";
                var attentionPids = new HashSet<uint>(instanceProcessIds);
                if (latest.ProcessId != 0) attentionPids.Add(latest.ProcessId);
if (attentionPids.Count > 0
                    && await Services.HiddenWindowWaker.TryWakeAsync(attentionPids, cancellationToken))
                {
                    Services.RuntimeDiagnostics.Record(
                        "Dock.Wake",
                        $"target={targetExe} path=ShowHiddenWindow pids={attentionPids.Count}");
                    return;
                }
                // Clicking a tray icon or opening the notification area makes Explorer slide the
                // auto-hide taskbar into view, so a dock click leaves the native taskbar alone
                // whenever it is fully hidden and offers the tray as an explicit next step.
                var taskbarHidden = Services.NativeTaskbarProbe.IsCollapsed();
                if (!IsInvocationCurrent(generation))
                {
                    return;
                }
                var monitorHandle = _appBar?.Monitor?.MonitorHandle ?? 0;
                if (!taskbarHidden
                    && (TryOpenTrayWithAttention?.Invoke(monitorHandle, attentionPids)
                        ?? TryOpenTrayForApplication?.Invoke(monitorHandle)) == true)
                {
                    Services.RuntimeDiagnostics.Record(
                        "Dock.Wake",
                        $"target={targetExe} path=OpenTrayPanel pids={attentionPids.Count}");
                    return;
                }
                // 官方面板没打开时再退回自研的“直接点托盘图标”：不依赖任务栏是否露出。
                if (!taskbarHidden && attentionPids.Count > 0)
                {
                    var woke = await TryInvokeTrayByAttentionPidsAsync(targetExe, attentionPids, cancellationToken);
                    Services.RuntimeDiagnostics.Record(
                        "Dock.Wake",
                        $"target={targetExe} path=AttentionDirectTray pids={attentionPids.Count} result={(woke ? "ok" : "fallback")}");
                    if (woke)
                    {
                        return;
                    }
                }
                Services.RuntimeDiagnostics.Record(
                    "Dock.Wake",
                    $"target={targetExe} path=AttentionFallback result=failed");
            }
            ReportCommandResultWithAnchor(result, anchor);
        }
        finally
        {
            if (_revealPendingGeneration == generation)
            {
                _revealPending = false;
                _revealPendingItemKey = null;
                _revealPendingKey = null;
            }
        }
    }

    private void OpenTrayForWake(UIElement? anchor)
    {
        if (TryOpenTrayForApplication?.Invoke(_appBar?.Monitor?.MonitorHandle ?? 0) == true)
        {
            return;
        }
        ReportWithAnchor(new WindowCommandResult(false, "未能打开托盘面板。"), anchor);
    }

/// <summary>
    /// 官方 1.5.1 把“直接点托盘图标”统一收进 TrayAppRequest，这里按提醒进程号复用该路径：
    /// 只在进程号唯一命中一个托盘图标时直接点它，否则返回 false 让上层走托盘面板。
    /// </summary>
    private static async Task<bool> TryInvokeTrayByAttentionPidsAsync(
        string? executablePath,
        IReadOnlySet<uint> targetProcessIds,
        CancellationToken token)
    {
        if (targetProcessIds.Count == 0
            || string.IsNullOrEmpty(executablePath)
            || token.IsCancellationRequested)
        {
            return false;
        }

        try
        {
            if (TrayAppProfile.ForExecutable(executablePath) is not { } profile)
            {
                return false;
            }

            var hierarchy = await Task.Run(() => Dock.WindowCommandService.RunningProcessHierarchy(executablePath));
            var request = new Tray.TrayAppRequest(profile, executablePath, hierarchy, targetProcessIds.First());
            await request.FindButtonsAsync(targetProcessIds, token);
            if (token.IsCancellationRequested || request.UniqueButton(targetProcessIds) is not { } button)
            {
                return false;
            }

            return await Tray.TrayReader.TryInvokeAppAsync(request, button, targetProcessIds, token);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception) when (!token.IsCancellationRequested)
        {
            return false;
        }
    }
}
