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
    // 参数照着 Windows 自己的最小化动画来：先加速后减速（ease-in-out），画面基本不透明地
    // 一路缩到按钮里被「吞掉」，而不是半路淡成一张半透明图。时长按实际飞行距离插值，
    // 近距离不拖沓、跨半屏也不会忽快忽慢。
    private const double MinTravelMilliseconds = 140;
    private const double MaxTravelMilliseconds = 220;
    private const double MillisecondsPerPixel = 0.045;
    private const double StartSidePixels = 104;

    // 飞行窗口最长边的像素上限。分层窗口（AllowsTransparency）每帧都要把整张窗口画面重新
    // 光栅化并上传，成本几乎只和窗口面积有关：一千多像素的原窗口画面上来就是每帧两百多万
    // 像素，必然掉帧；压到 640 之后每帧只有二十多万像素，帧率才稳得住。
    private const double CapPixels = 640;

    private readonly Canvas _canvas = new();
    private readonly Border _chip;
    private readonly ScaleTransform _scale = new(1, 1);
    private readonly TranslateTransform _nudge = new();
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

        // 先缩放、再补亚像素位移：窗口位置只能落在整数像素上，慢速段一帧不到一个像素，
        // 只按整数走会一顿一顿的；把小数部分交给这一点平移补回去，整段才是连续移动。
        var transform = new TransformGroup();
        transform.Children.Add(_scale);
        transform.Children.Add(_nudge);

        _chip = new Border
        {
            // 窗口画面本身就是完整的一块，不需要再套一层卡片：圆角小一点、去掉边框和投影，
            // 否则看起来像「一张带白边的图片在飞」，不像窗口在收。
            CornerRadius = new CornerRadius(plain ? 6 : 14),
            BorderThickness = new Thickness(plain ? 0 : 1),
            Background = plain ? Brushes.Transparent : new SolidColorBrush(Color.FromArgb(235, 250, 253, 255)),
            BorderBrush = plain
                ? Brushes.Transparent
                : new SolidColorBrush(Color.FromArgb(110, 186, 218, 236)),
            RenderTransform = transform,
            RenderTransformOrigin = new Point(0.5, 0.5),
            // 这里刻意不加 CacheMode，也不加 DropShadowEffect：
            // 飞行窗口是 AllowsTransparency 的分层窗口，走的是 UpdateLayeredWindow 那条软件合成路径，
            // 每帧要重新合成整张画面。加位图缓存反而每帧重建缓存，加阴影更是每帧重算一次
            // 窗口大小的模糊图——两样都是掉帧大户。飞行只两百毫秒，圆角收住边缘就够了。
            Child = new Image { Source = image, Stretch = Stretch.Fill },
            ClipToBounds = true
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

        // 有窗口画面就从整窗开始；没有就退回一张居中的图标卡片。
        var fromShot = windowShot is not null;
        var fit = fromShot ? Math.Min(1d, CapPixels / Math.Max(sourceWidth, sourceHeight)) : 1d;
        var chipWidthPixels = fromShot
            ? sourceWidth * fit
            : Math.Clamp(Math.Min(sourceWidth, sourceHeight) * 0.55d, 72d, StartSidePixels);
        var chipHeightPixels = fromShot ? sourceHeight * fit : chipWidthPixels;

        // 窗口尺寸就是卡片尺寸：不铺一整块「起点到终点的外包框」，否则窗口面积随屏幕距离
        // 膨胀，分层窗口每帧都要重传那么大一块，怎么优化都卡。代价是起飞那一帧画面从
        // 整窗缩到上限尺寸——两百毫秒的动画里几乎看不出来，换来的是全程不卡。
        var chipWidthDip = chipWidthPixels / scale;
        var chipHeightDip = chipHeightPixels / scale;

        var sourceCenterX = (source.Left + source.Right) / 2d;
        var sourceCenterY = (source.Top + source.Bottom) / 2d;
        var targetCenterX = (target.Left + target.Right) / 2d;
        var targetCenterY = (target.Top + target.Bottom) / 2d;

        var startLeft = sourceCenterX - (chipWidthPixels / 2d);
        var startTop = sourceCenterY - (chipHeightPixels / 2d);
        var endLeft = targetCenterX - (chipWidthPixels / 2d);
        var endTop = targetCenterY - (chipHeightPixels / 2d);

        // 防御：万一拿到的是「最小化后挪到屏幕外」的坐标，宁可不飞也不要开一个几万像素的窗口。
        if (Math.Abs(startLeft) > 20000 || Math.Abs(endLeft) > 20000)
        {
            arrived?.Invoke();
            return;
        }

        var endScale = Math.Clamp(endSide / Math.Max(chipWidthPixels, chipHeightPixels), 0.02d, 1d);
        var endOpacity = fromShot ? 0.92d : 0.45d;

        var flight = new DockMinimizeFlight(windowShot ?? icon, fromShot)
        {
            Width = chipWidthDip,
            Height = chipHeightDip
        };
        _current?.Abort();
        _current = flight;
        flight._chip.Width = chipWidthDip;
        flight._chip.Height = chipHeightDip;
        // Border 的 CornerRadius 只管自己的底和边，不会裁子元素（Image 还是贴成方角），
        // 有些窗口圆角外抓出来是黑的，缩小看就是个黑角，所以这里用几何裁剪硬裁一遍。
        flight._chip.Clip = new RectangleGeometry(
            new Rect(0, 0, chipWidthDip, chipHeightDip),
            fromShot ? 10d : 6d,
            fromShot ? 10d : 6d);
        Canvas.SetLeft(flight._chip, 0);
        Canvas.SetTop(flight._chip, 0);

        var moveX = endLeft - startLeft;
        var moveY = endTop - startTop;
        var travelPixels = Math.Sqrt((moveX * moveX) + (moveY * moveY));
        var duration = Math.Clamp(
            MinTravelMilliseconds + (travelPixels * MillisecondsPerPixel),
            MinTravelMilliseconds,
            MaxTravelMilliseconds);

        flight.Show();
        var handle = new WindowInteropHelper(flight).Handle;
        NativeMethods.SetWindowPos(
            handle,
            DockNativeMethods.HwndTopmost,
            (int)Math.Round(startLeft),
            (int)Math.Round(startTop),
            (int)Math.Round(chipWidthPixels),
            (int)Math.Round(chipHeightPixels),
            NativeMethods.SwpNoActivate | NativeMethods.SwpNoZOrder);

        Services.StartupLog.Write(
            $"最小化飞行 源=({source.Left},{source.Top})-({source.Right},{source.Bottom}) " +
            $"目标=({target.Left},{target.Top})-({target.Right},{target.Bottom}) " +
            $"位移=({moveX:F0},{moveY:F0})px 时长={duration:F0}ms dpi={dpi:F0} " +
            $"飞行窗={chipWidthPixels:F0}x{chipHeightPixels:F0}@({startLeft:F0},{startTop:F0})");

        // 自己按帧推进：只做一次 SetWindowPos 移动（窗口尺寸不变，Z 序也不动）加一次矩阵缩放。
        // 不用 Storyboard，是因为对 Window.Left/Top 做动画每帧还要走一遍属性系统与布局，
        // 这两百毫秒里省下来的时间正好够把帧率顶住。
        // 缓动改成「起手就走、全程递减」：QuarticEase 的尾巴收得比 Cubic 干脆，
        // 不会在最后十几毫秒里还慢悠悠挪几个像素，观感上更像被图标一口吞掉。
        var ease = new QuarticEase { EasingMode = EasingMode.EaseOut };
        var clock = Stopwatch.StartNew();
        var lastFrame = -100d;
        var frames = 0;
        EventHandler? tick = null;
        tick = (_, _) =>
        {
            var elapsed = clock.Elapsed.TotalMilliseconds;
            // 高刷屏（144/165Hz）会把渲染回调打到每秒一百多次，而这里的成本主要是每帧
            // 重新光栅化并上传那块画面；按 8ms 节流，动作不会变糊，但帧成本砍掉一半以上。
            if (elapsed - lastFrame < 8d && elapsed < duration)
            {
                return;
            }

            lastFrame = elapsed;
            var progress = duration <= 0 ? 1d : Math.Min(1d, elapsed / duration);
            var eased = ease.Ease(progress);
            if (progress >= 1d)
            {
                CompositionTarget.Rendering -= tick;
                Services.StartupLog.Write(
                    $"飞行结束 帧数={frames} 实际={elapsed:F0}ms 目标={duration:F0}ms");
                flight.Arrive(arrived);
                return;
            }

            frames++;
            var x = startLeft + (moveX * eased);
            var y = startTop + (moveY * eased);
            var roundedX = Math.Round(x);
            var roundedY = Math.Round(y);
            NativeMethods.SetWindowPos(
                handle,
                0,
                (int)roundedX,
                (int)roundedY,
                0,
                0,
                NativeMethods.SwpNoActivate | NativeMethods.SwpNoZOrder | NativeMethods.SwpNoSize);

            // 窗口落不到半像素上，剩下的零头交给 chip 自己平移，慢速段才不会一格一格跳。
            flight._nudge.X = (x - roundedX) / scale;
            flight._nudge.Y = (y - roundedY) / scale;

            var scaled = 1d + ((endScale - 1d) * eased);
            flight._scale.ScaleX = scaled;
            flight._scale.ScaleY = scaled;
            flight._chip.Opacity = 1d + ((endOpacity - 1d) * eased);
        };

        // SwpNoMove/SwpNoSize 只在「不改」的场合用，这里两者都要改，所以单独走一次移动。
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