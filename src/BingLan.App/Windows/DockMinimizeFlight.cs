using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using BingLan.App.Interop;
using BingLan.Core.Dock;

namespace BingLan.App.Windows;

/// <summary>
/// 最小化时的飞行动画。Windows 自己的最小化是「整个窗口缩向任务栏按钮」，Dock 顶掉了任务栏，
/// 所以这里把这次系统动画关掉、自己画一遍，终点换成 Dock 上的图标。
/// 起点优先用窗口本身的画面（<see cref="DockWindowCapture"/>），抓不到才退回应用图标卡片。
///
/// 形状照 BitSkin 那套 Genie 效果做：窗口不是整块平移缩小，而是靠 Dock 的一侧先被「吸」成尖，
/// 另一侧还张着，整体像一块布被抽进图标里。WPF 没有网格变形，这里用一条上下两边都是贝塞尔的
/// 漏斗几何去承载同一张画面——只做一次填充，成本和一个普通矩形缩放差不多。
/// </summary>
internal sealed class DockMinimizeFlight : Window
{
    // 时长照着 BitSkin 来：它默认 500ms，并明确写了「设得太短必然丢帧，因为时间被压缩了」。
    private const double MinTravelMilliseconds = 320;
    private const double MaxTravelMilliseconds = 480;
    private const double MillisecondsPerPixel = 0.09;
    private const double StartSidePixels = 104;

    // 起始那一帧的窗口尺寸上限。窗口多大，这一帧要光栅化并上传的画面就有多大，
    // 4K 全屏窗口一上来就是八百多万像素，光这一帧就要几十毫秒。
    private const double CapStartPixels = 1400;

    // 动画刚开始就先走掉这么多进度，避免第一帧按整窗尺寸渲染——那是整段里最贵的一帧。
    private const double StartupProgress = 0.08;

    // 中段最窄时收掉多少：1 就是完全收成一点。留一点余量，收尾才不会变成一条线。
    private const double MaxPinch = 0.9;

    /// <summary>动画风格。Genie 是漏斗变形，ScaleFade 是等比缩放加淡出。</summary>
    private enum FlightStyle
    {
        Genie,
        ScaleFade
    }

    private const FlightStyle Style = FlightStyle.ScaleFade;

    private readonly Canvas _canvas = new();
    private readonly Path _shape = new();
    private readonly ImageBrush _brush = new() { Stretch = Stretch.Fill };
    private bool _arrived;

    // 同一时刻只留一块飞行窗，避免快速连点时几块分层窗口各自每帧上传。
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

        _brush.ImageSource = image;
        _shape.Fill = _brush;
        _shape.IsHitTestVisible = false;
        if (!plain)
        {
            // 一道极淡的描边，主要用来压住贝塞尔边缘的锯齿。
            _shape.Stroke = new SolidColorBrush(Color.FromArgb(90, 186, 218, 236));
            _shape.StrokeThickness = 1;
        }

        _canvas.Children.Add(_shape);
        Content = _canvas;

        // 整段画面都在快速变形，没必要每帧高质量重采样；LowQuality 把每帧的插值成本降一档，
        // 缩到图标那么大时肉眼分不出差别。
        RenderOptions.SetBitmapScalingMode(_shape, BitmapScalingMode.LowQuality);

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
        var sourceCenterX = (source.Left + source.Right) / 2d;
        var sourceCenterY = (source.Top + source.Bottom) / 2d;
        var targetCenterX = (target.Left + target.Right) / 2d;
        var targetCenterY = (target.Top + target.Bottom) / 2d;
        var moveX = targetCenterX - sourceCenterX;
        var moveY = targetCenterY - sourceCenterY;

        // 防御：万一拿到的是「最小化后挪到屏幕外」的坐标，宁可不飞也不要开一个几万像素的窗口。
        if (Math.Abs(sourceCenterX) > 20000 || Math.Abs(targetCenterX) > 20000)
        {
            arrived?.Invoke();
            return;
        }

        // 起点矩形：有窗口画面就用窗口本身（过大时按上限收一点），没有就退回一张居中的图标卡片。
        var fromShot = windowShot is not null;
        var startFit = fromShot ? Math.Min(1d, CapStartPixels / Math.Max(sourceWidth, sourceHeight)) : 1d;
        var startWidth = fromShot
            ? sourceWidth * startFit
            : Math.Clamp(Math.Min(sourceWidth, sourceHeight) * 0.55d, 72d, StartSidePixels);
        var startHeight = fromShot ? sourceHeight * startFit : startWidth;

        var startLeft = sourceCenterX - (startWidth / 2d);
        var startTop = sourceCenterY - (startHeight / 2d);
        var startRight = startLeft + startWidth;
        var startBottom = startTop + startHeight;

        var travelPixels = Math.Sqrt((moveX * moveX) + (moveY * moveY));
        var duration = Math.Clamp(
            MinTravelMilliseconds + (travelPixels * MillisecondsPerPixel),
            MinTravelMilliseconds,
            MaxTravelMilliseconds);

        var horizontal = Math.Abs(moveX) >= Math.Abs(moveY);
        // 「尖」朝着 Dock 那一侧：横向飞行看左右，纵向飞行看上下。
        var tipAtFarSide = horizontal ? moveX >= 0 : moveY >= 0;

        var flight = new DockMinimizeFlight(windowShot ?? icon, fromShot)
        {
            Width = startWidth / scale,
            Height = startHeight / scale
        };
        _current?.Abort();
        _current = flight;

        flight.Show();
        var handle = new WindowInteropHelper(flight).Handle;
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
            $"位移=({moveX:F0},{moveY:F0})px 时长={duration:F0}ms 轴={(horizontal ? "横" : "纵")} " +
            $"起点={startWidth:F0}x{startHeight:F0} 画面={(windowShot is null ? "图标卡片" : $"{windowShot.Width:F0}x{windowShot.Height:F0}")}");

        // 逐帧推进：窗口位置跟随漏斗的外接矩形，漏斗本身用几何描述，画面作为填充贴上去。
        // 尖端那一侧先收、另一侧后收（两个进度用不同幂次），看起来才是被「吸」过去；
        // pinch 走一条正弦，中段最窄、两头回到矩形，所以起手和落地都能和真实矩形对上。
        var ease = new CubicEase { EasingMode = EasingMode.EaseInOut };
        var clock = Stopwatch.StartNew();
        var lastFrame = -100d;
        var frames = 0;
        EventHandler? tick = null;
        tick = (_, _) =>
        {
            var elapsed = clock.Elapsed.TotalMilliseconds;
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

            Rect bounds;
            Geometry shape;
            if (Style == FlightStyle.Genie)
            {
                var fast = eased;
                var slow = Math.Pow(eased, 1.25);
                var pinch = Math.Sin(eased * Math.PI) * MaxPinch;

                if (horizontal)
                {
                    var left = Lerp(startLeft, target.Left, tipAtFarSide ? slow : fast);
                    var right = Lerp(startRight, target.Right, tipAtFarSide ? fast : slow);
                    var top = Lerp(startTop, target.Top, eased);
                    var bottom = Lerp(startBottom, target.Bottom, eased);

                    bounds = MakeBounds(left, right, top, bottom);
                    var midY = Lerp((top + bottom) / 2d, targetCenterY, pinch);
                    shape = BuildHorizontalFunnel(bounds, left, right, top, bottom, midY, pinch, tipAtFarSide);
                }
                else
                {
                    var top = Lerp(startTop, target.Top, tipAtFarSide ? fast : slow);
                    var bottom = Lerp(startBottom, target.Bottom, tipAtFarSide ? slow : fast);
                    var left = Lerp(startLeft, target.Left, eased);
                    var right = Lerp(startRight, target.Right, eased);

                    bounds = MakeBounds(left, right, top, bottom);
                    var midX = Lerp((left + right) / 2d, targetCenterX, pinch);
                    shape = BuildVerticalFunnel(bounds, left, right, top, bottom, midX, pinch, tipAtFarSide);
                }
            }
            else
            {
                // 等比缩放加淡出：四条边同一个进度，形状始终是圆角矩形，只是越来越小、越来越淡。
                // 没有任何几何变形，所以每一帧的绘制成本都一样低，也最容易做得干净。
                var left = Lerp(startLeft, target.Left, eased);
                var right = Lerp(startRight, target.Right, eased);
                var top = Lerp(startTop, target.Top, eased);
                var bottom = Lerp(startBottom, target.Bottom, eased);

                bounds = MakeBounds(left, right, top, bottom);
                var radius = Math.Min(12d, Math.Min(bounds.Width, bounds.Height) / 4d);
                shape = BuildRoundedRect(bounds, radius);
                flight._shape.Opacity = 1d - (0.55d * eased);
            }

            NativeMethods.SetWindowPos(
                handle,
                0,
                (int)Math.Round(bounds.Left),
                (int)Math.Round(bounds.Top),
                (int)Math.Round(Math.Max(8d, bounds.Width)),
                (int)Math.Round(Math.Max(8d, bounds.Height)),
                NativeMethods.SwpNoActivate | NativeMethods.SwpNoZOrder);

            flight._shape.Data = shape;
        };

        CompositionTarget.Rendering += tick;

        // 兜底：动画回调被打断（窗口被提前关掉、渲染线程停摆）时也保证只回调一次。
        var watchdog = new DispatcherTimer(
            TimeSpan.FromMilliseconds(duration + 140),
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

    private static double Lerp(double from, double to, double t) => from + ((to - from) * t);

    private static Rect MakeBounds(double left, double right, double top, double bottom) => new(
        Math.Min(left, right),
        Math.Min(top, bottom),
        Math.Max(1d, Math.Abs(right - left)),
        Math.Max(1d, Math.Abs(bottom - top)));

    private static Geometry BuildRoundedRect(Rect bounds, double radius)
    {
        var geometry = new RectangleGeometry(
            new Rect(0, 0, Math.Max(1d, bounds.Width), Math.Max(1d, bounds.Height)),
            radius,
            radius);
        geometry.Freeze();
        return geometry;
    }

    /// <summary>
    /// 横向飞行的漏斗：靠 Dock 的那条边收成一点，另一条边保持整高，上下两条边用贝塞尔连起来，
    /// 于是画面看起来是一块布被横向抽走。坐标都用窗口内的相对值，窗口只负责外接矩形。
    /// </summary>
    private static Geometry BuildHorizontalFunnel(
        Rect bounds,
        double left,
        double right,
        double top,
        double bottom,
        double midY,
        double pinch,
        bool tipAtRight)
    {
        var x0 = left - bounds.Left;
        var x1 = right - bounds.Left;
        var yTop = top - bounds.Top;
        var yBottom = bottom - bounds.Top;
        var yMid = midY - bounds.Top;

        // pinch 为 0 时必须还原成矩形，所以尖端那侧的高度是从整边往中点收，而不是直接取中点。
        var tipTop = Lerp(yTop, yMid, pinch);
        var tipBottom = Lerp(yBottom, yMid, pinch);
        var cx = (x0 + x1) / 2d;

        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            if (tipAtRight)
            {
                context.BeginFigure(new Point(x0, yTop), true, true);
                context.QuadraticBezierTo(new Point(cx, yTop), new Point(x1, tipTop), true, true);
                context.QuadraticBezierTo(new Point(cx, yMid), new Point(x1, tipBottom), true, true);
                context.QuadraticBezierTo(new Point(cx, yBottom), new Point(x0, yBottom), true, true);
            }
            else
            {
                context.BeginFigure(new Point(x1, yTop), true, true);
                context.QuadraticBezierTo(new Point(cx, yTop), new Point(x0, tipTop), true, true);
                context.QuadraticBezierTo(new Point(cx, yMid), new Point(x0, tipBottom), true, true);
                context.QuadraticBezierTo(new Point(cx, yBottom), new Point(x1, yBottom), true, true);
            }
        }

        geometry.Freeze();
        return geometry;
    }

    /// <summary>纵向飞行的漏斗：靠 Dock 的那条边收成一点，左右两条边用贝塞尔连起来。</summary>
    private static Geometry BuildVerticalFunnel(
        Rect bounds,
        double left,
        double right,
        double top,
        double bottom,
        double midX,
        double pinch,
        bool tipAtBottom)
    {
        var xLeft = left - bounds.Left;
        var xRight = right - bounds.Left;
        var yTop = top - bounds.Top;
        var yBottom = bottom - bounds.Top;
        var xMid = midX - bounds.Left;

        var tipLeft = Lerp(xLeft, xMid, pinch);
        var tipRight = Lerp(xRight, xMid, pinch);
        var cy = (yTop + yBottom) / 2d;

        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            if (tipAtBottom)
            {
                context.BeginFigure(new Point(xLeft, yTop), true, true);
                context.QuadraticBezierTo(new Point(xLeft, cy), new Point(tipLeft, yBottom), true, true);
                context.QuadraticBezierTo(new Point(xMid, yBottom), new Point(tipRight, yBottom), true, true);
                context.QuadraticBezierTo(new Point(xRight, cy), new Point(xRight, yTop), true, true);
            }
            else
            {
                context.BeginFigure(new Point(xLeft, yBottom), true, true);
                context.QuadraticBezierTo(new Point(xLeft, cy), new Point(tipLeft, yTop), true, true);
                context.QuadraticBezierTo(new Point(xMid, yTop), new Point(tipRight, yTop), true, true);
                context.QuadraticBezierTo(new Point(xRight, cy), new Point(xRight, yBottom), true, true);
            }
        }

        geometry.Freeze();
        return geometry;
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