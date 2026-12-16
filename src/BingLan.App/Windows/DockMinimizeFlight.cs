using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using BingLan.App.Interop;
using BingLan.Core.Dock;

namespace BingLan.App.Windows;

/// <summary>
/// 最小化时的飞行动画。Windows 自己的最小化是「整个窗口缩向任务栏按钮」，Dock 顶掉了任务栏，
/// 所以这里把这次系统动画关掉、自己画一遍，终点换成 Dock 上的图标。
/// 起点优先用窗口本身的画面（<see cref="DockWindowCapture"/>），抓不到才退回应用图标卡片——
/// 这样观感是「窗口收回去了」，而不是「一张图标飞过去」。
/// 每次飞行复用同一个窗口，落地即关。
/// </summary>
internal sealed class DockMinimizeFlight : Window
{
    // 时长照着 BitSkin / BitDock 那套来：人家默认就是 500ms，并明确写了「设得太短必然丢帧，
// 因为时间被压缩了」。之前压到 200ms，两百毫秒里只挤得下十二帧，再好的曲线也显得急。
private const double MinTravelMilliseconds = 320;
    private const double MaxTravelMilliseconds = 480;
    private const double MillisecondsPerPixel = 0.09;
    private const double StartSidePixels = 104;

    // 起始那一帧的窗口尺寸上限。窗口有多大，这一帧要光栅化并上传的画面就有多大：
    // 4K 全屏窗口一上来就是八百多万像素，光这一帧就要几十毫秒，反倒把人卡在那里。
    // 压到 1400 之后，绝大多数窗口的第一帧就是原尺寸，只有 4K 全屏会略微缩一点。
    private const double CapStartPixels = 1400;

    // 动画刚开始就先走掉这么多进度。完全从 0 起步的话，第一帧要按整窗尺寸渲染，
    // 是整段里最贵的一帧；先吃掉 8%，画面只小一点点，看不出来，成本却显著下降。
    private const double StartupProgress = 0.08;

    private readonly Grid _canvas = new();
    private readonly Border _chip;
    private bool _arrived;

    // 同一时刻只留一块飞行窗。快速连点几个图标时，前一块还没落地就再开一块，两个分层窗口
    // 各自每帧上传，卡顿会翻倍；新的一次直接接管，旧的立刻收场。
    private static DockMinimizeFlight? _current;

    private DockMinimizeFlight(ImageSource? image, bool plain)
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Focusable = false;
        IsHitTestVisible = false;
        WindowStartupLocation = WindowStartupLocation.Manual;

        _chip = new Border
        {
            CornerRadius = new CornerRadius(plain ? 6 : 14),
            BorderThickness = new Thickness(plain ? 0 : 1),
            Background = plain ? Brushes.Transparent : new SolidColorBrush(Color.FromArgb(235, 250, 253, 255)),
            BorderBrush = plain
                ? Brushes.Transparent
                : new SolidColorBrush(Color.FromArgb(110, 186, 218, 236)),
            // 这里刻意不加 CacheMode，也不加 DropShadowEffect：
            // 飞行窗口是 AllowsTransparency 的分层窗口，走的是 UpdateLayeredWindow 那条软件合成路径，
            // 每帧要重新合成整张画面。加位图缓存反而每帧重建缓存，加阴影更是每帧重算一次
            // 窗口大小的模糊图——两样都是掉帧大户。
            Child = new Image { Source = image, Stretch = Stretch.Fill },
            ClipToBounds = true
        };

        // Border 的 CornerRadius 只管自己的底和边，不会裁子元素；窗口边角上抓出来的黑色
        // 得靠几何裁剪挡掉，而尺寸每帧都在变，所以跟着 SizeChanged 重建。
        _chip.SizeChanged += (_, _) =>
        {
            var width = _chip.ActualWidth;
            var height = _chip.ActualHeight;
            if (width <= 0 || height <= 0)
            {
                return;
            }

            var radius = Math.Min(plain ? 6d : 14d, Math.Min(width, height) / 2d);
            _chip.Clip = new RectangleGeometry(new Rect(0, 0, width, height), radius, radius);
        };

        _canvas.Children.Add(_chip);
        Content = _canvas;

        // 整段飞行画面都在快速缩小，没必要每帧做高质量重采样；LowQuality 让每帧的插值成本
        // 降一个档次，缩到图标那么大时肉眼也分不出差别。
        RenderOptions.SetBitmapScalingMode(_chip, BitmapScalingMode.LowQuality);

        SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            var style = (long)NativeMethods.GetWindowLongPtr(handle, NativeMethods.GwlExStyle);
            NativeMethods.SetWindowLongPtr(
                handle,
                NativeMethods.GwlExStyle,
                (nint)(style
                    | NativeMethods.WsExTransparent
                    | NativeMethods.WsExToolWindow
                    | NativeMethods.WsExLayered
                    | DockNativeMethods.WsExNoActivate));
        };
    }

    /// <summary>
    /// Flies one card from <paramref name="source"/> to <paramref name="target"/> (both in
    /// physical pixels) and reports arrival once. <paramref name="dpi"/> is the scale of the
    /// monitor both rectangles live on. When <paramref name="windowShot"/> is given, the card
    /// starts as the whole window and shrinks into the icon.
    /// </summary>
    internal static void Fly(
        ImageSource? icon,
        PixelRect source,
        PixelRect target,
        double dpi,
        Action? arrived,
        ImageSource? windowShot = null)
    {
        var sourceWidth = source.Right - source.Left;
        var sourceHeight = source.Bottom - source.Top;
        if (sourceWidth <= 8 || sourceHeight <= 8)
        {
            arrived?.Invoke();
            return;
        }

        var scale = dpi > 48d ? dpi / 96d : 1d;
        var endSide = Math.Max(24d, Math.Min(target.Right - target.Left, target.Bottom - target.Top));

        var sourceCenterX = (source.Left + source.Right) / 2d;
        var sourceCenterY = (source.Top + source.Bottom) / 2d;
        var targetCenterX = (target.Left + target.Right) / 2d;
        var targetCenterY = (target.Top + target.Bottom) / 2d;

        // 起点矩形：有窗口画面就用窗口本身，没有就退回一张居中的图标卡片。
        var fromShot = windowShot is not null;
        var startFit = fromShot ? Math.Min(1d, CapStartPixels / Math.Max(sourceWidth, sourceHeight)) : 1d;
        var startWidth = fromShot
            ? sourceWidth * startFit
            : Math.Clamp(Math.Min(sourceWidth, sourceHeight) * 0.55d, 72d, StartSidePixels);
        var startHeight = fromShot ? sourceHeight * startFit : startWidth;

        // 防御：万一拿到的是「最小化后挪到屏幕外」的坐标，宁可不飞也不要开一个几万像素的窗口。
        if (Math.Abs(sourceCenterX) > 20000 || Math.Abs(targetCenterX) > 20000)
        {
            arrived?.Invoke();
            return;
        }

        var moveX = targetCenterX - sourceCenterX;
        var moveY = targetCenterY - sourceCenterY;
        var travelPixels = Math.Sqrt((moveX * moveX) + (moveY * moveY));
        var duration = Math.Clamp(
            MinTravelMilliseconds + (travelPixels * MillisecondsPerPixel),
            MinTravelMilliseconds,
            MaxTravelMilliseconds);

        var flight = new DockMinimizeFlight(windowShot ?? icon, fromShot)
        {
            Width = startWidth / scale,
            Height = startHeight / scale
        };
        _current?.Abort();
        _current = flight;

        flight.Show();
        var handle = new WindowInteropHelper(flight).Handle;
        var startLeft = sourceCenterX - (startWidth / 2d);
        var startTop = sourceCenterY - (startHeight / 2d);
        NativeMethods.SetWindowPos(
            handle,
            DockNativeMethods.HwndTopmost,
            (int)Math.Round(startLeft),
            (int)Math.Round(startTop),
            (int)Math.Round(startWidth),
            (int)Math.Round(startHeight),
            NativeMethods.SwpNoActivate | NativeMethods.SwpNoZOrder);

        Services.StartupLog.Write(
            $"最小化飞行 源=({source.Left},{source.Top})-({source.Right},{source.Bottom}) " +
            $"目标=({target.Left},{target.Top})-({target.Right},{target.Bottom}) " +
            $"位移=({moveX:F0},{moveY:F0})px 时长={duration:F0}ms dpi={dpi:F0} " +
            $"起点={startWidth:F0}x{startHeight:F0} 画面={(windowShot is null ? "图标卡片" : $"{windowShot.Width:F0}x{windowShot.Height:F0}")}");

        // 逐帧推进的是「窗口矩形」本身：位置和尺寸一起插值，第一帧就是窗口原尺寸、原位置，
        // 之后一路缩到图标大小。这和 Windows 自己的最小化是同一个做法——中间不存在
        // 「先跳一下变成小图再飞」的突变，观感才连得上。内容用 Image 的 Stretch.Fill 跟着窗口走，
        // 不需要额外的缩放变换。
        // 时长拉长之后曲线也要换：短动画靠「起手就冲」显得跟手，长动画这样冲会先窜出去再磨蹭。
        // 这里用缓入缓出，起手柔和、中间匀速、末尾收进图标，是 Windows 自己最小化动画的节奏。
        var ease = new CubicEase { EasingMode = EasingMode.EaseInOut };
        var clock = Stopwatch.StartNew();
        var lastFrame = -100d;
        var frames = 0;
        EventHandler? tick = null;
        tick = (_, _) =>
        {
            var elapsed = clock.Elapsed.TotalMilliseconds;
            // 高刷屏会把渲染回调打到每秒一百多次，而每帧的成本主要是重新光栅化并上传整窗口；
            // 这里按 8ms 节流，动作不变糊，帧成本砍掉一半以上。
            if (elapsed - lastFrame < 8d && elapsed < duration)
            {
                return;
            }

            lastFrame = elapsed;
            var progress = duration <= 0 ? 1d : Math.Min(1d, elapsed / duration);
            if (progress >= 1d)
            {
                CompositionTarget.Rendering -= tick;
                Services.StartupLog.Write($"飞行结束 帧数={frames} 实际={elapsed:F0}ms 目标={duration:F0}ms");
                flight.Arrive(arrived);
                return;
            }

            frames++;
            var eased = StartupProgress + ((1d - StartupProgress) * ease.Ease(progress));
            var width = startWidth + ((endSide - startWidth) * eased);
            var height = startHeight + ((endSide - startHeight) * eased);
            var centerX = sourceCenterX + (moveX * eased);
            var centerY = sourceCenterY + (moveY * eased);

            NativeMethods.SetWindowPos(
                handle,
                0,
                (int)Math.Round(centerX - (width / 2d)),
                (int)Math.Round(centerY - (height / 2d)),
                (int)Math.Round(Math.Max(8d, width)),
                (int)Math.Round(Math.Max(8d, height)),
                NativeMethods.SwpNoActivate | NativeMethods.SwpNoZOrder);
        };

        CompositionTarget.Rendering += tick;

        // 兜底：动画回调被打断（窗口被提前关掉、渲染线程停摆）时也保证只回调一次。
        var watchdog = new DispatcherTimer(
            TimeSpan.FromMilliseconds(duration + 120),
            DispatcherPriority.Normal,
            (_, _) => flight.Arrive(arrived),
            flight.Dispatcher);
        watchdog.Start();

        flight.Closed += (_, _) =>
        {
            watchdog.Stop();
            CompositionTarget.Rendering -= tick;
            flight.Arrive(arrived);
        };
    }

    private void Abort()
    {
        if (!_arrived)
        {
            Close();
        }
    }

    private void Arrive(Action? arrived)
    {
        if (_arrived)
        {
            return;
        }

        _arrived = true;
        if (ReferenceEquals(_current, this))
        {
            _current = null;
        }

        arrived?.Invoke();
        Close();
    }
}