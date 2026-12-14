using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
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
    // 参数照着 Windows 自己的最小化动画来：整段约 200ms，先加速后减速（ease-in-out），
    // 画面基本不透明地一路缩到按钮里被「吞掉」，而不是半路淡成一张半透明图。
    private const double TravelMilliseconds = 200;
    private const int OuterMarginPixels = 24;
    private const double StartSidePixels = 104;
    private static readonly TimeSpan Lifetime = TimeSpan.FromMilliseconds(240);

    private readonly Canvas _canvas = new();
    private readonly Border _chip;
    private readonly ScaleTransform _scale = new(1, 1);
    private bool _arrived;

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
            // 窗口画面本身就是完整的一块，不需要再套一层卡片：圆角小一点、去掉边框和投影，
            // 否则看起来像「一张带白边的图片在飞」，不像窗口在收。
            CornerRadius = new CornerRadius(plain ? 6 : 16),
            BorderThickness = new Thickness(plain ? 0 : 1),
            Background = plain ? Brushes.Transparent : new SolidColorBrush(Color.FromArgb(235, 250, 253, 255)),
            BorderBrush = plain
                ? Brushes.Transparent
                : new SolidColorBrush(Color.FromArgb(110, 186, 218, 236)),
            RenderTransform = _scale,
            RenderTransformOrigin = new Point(0.5, 0.5),
            Effect = plain
                ? new DropShadowEffect
                {
                    BlurRadius = 22,
                    ShadowDepth = 4,
                    Direction = 270,
                    Opacity = 0.28,
                    Color = Colors.Black
                }
                : new DropShadowEffect
                {
                    BlurRadius = 18,
                    ShadowDepth = 3,
                    Direction = 270,
                    Opacity = 0.22,
                    Color = Colors.Black
                },
            Child = new Image { Source = image, Stretch = Stretch.Fill },
            ClipToBounds = true
        };
        _canvas.Children.Add(_chip);
        Content = _canvas;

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
        var chipWidthPixels = fromShot
            ? sourceWidth
            : Math.Clamp(Math.Min(sourceWidth, sourceHeight) * 0.55d, 72d, StartSidePixels);
        var chipHeightPixels = fromShot ? sourceHeight : chipWidthPixels;
        var endScale = endSide / Math.Max(chipWidthPixels, chipHeightPixels);

        var left = Math.Min(source.Left, target.Left) - OuterMarginPixels;
        var top = Math.Min(source.Top, target.Top) - OuterMarginPixels;
        var right = Math.Max(source.Right, target.Right) + OuterMarginPixels;
        var bottom = Math.Max(source.Bottom, target.Bottom) + OuterMarginPixels;

        var sourceCenterX = (source.Left + source.Right) / 2d;
        var sourceCenterY = (source.Top + source.Bottom) / 2d;
        var targetCenterX = (target.Left + target.Right) / 2d;
        var targetCenterY = (target.Top + target.Bottom) / 2d;

        var flight = new DockMinimizeFlight(windowShot ?? icon, fromShot);
        var chipWidthDip = chipWidthPixels / scale;
        var chipHeightDip = chipHeightPixels / scale;
        flight._chip.Width = chipWidthDip;
        flight._chip.Height = chipHeightDip;

        var originX = left / scale;
        var originY = top / scale;
        var fromLeft = sourceCenterX / scale - chipWidthDip / 2d - originX;
        var fromTop = sourceCenterY / scale - chipHeightDip / 2d - originY;
        var toLeft = targetCenterX / scale - chipWidthDip / 2d - originX;
        var toTop = targetCenterY / scale - chipHeightDip / 2d - originY;

        Canvas.SetLeft(flight._chip, fromLeft);
        Canvas.SetTop(flight._chip, fromTop);
        flight.Show();
        NativeMethods.SetWindowPos(
            new WindowInteropHelper(flight).Handle,
            DockNativeMethods.HwndTopmost,
            left,
            top,
            right - left,
            bottom - top,
            NativeMethods.SwpNoActivate);

        var duration = TimeSpan.FromMilliseconds(TravelMilliseconds);
        var ease = new CubicEase { EasingMode = EasingMode.EaseInOut };
        var hold = FillBehavior.HoldEnd;
        flight._chip.BeginAnimation(
            Canvas.LeftProperty,
            new DoubleAnimation(fromLeft, toLeft, duration) { EasingFunction = ease, FillBehavior = hold });
        flight._chip.BeginAnimation(
            Canvas.TopProperty,
            new DoubleAnimation(fromTop, toTop, duration) { EasingFunction = ease, FillBehavior = hold });
        flight._scale.BeginAnimation(
            ScaleTransform.ScaleXProperty,
            new DoubleAnimation(1d, endScale, duration) { EasingFunction = ease, FillBehavior = hold });
        flight._scale.BeginAnimation(
            ScaleTransform.ScaleYProperty,
            new DoubleAnimation(1d, endScale, duration) { EasingFunction = ease, FillBehavior = hold });
        flight._chip.BeginAnimation(
            OpacityProperty,
            new DoubleAnimation(1d, fromShot ? 0.92d : 0.45d, duration) { EasingFunction = ease, FillBehavior = hold });

        var timer = new DispatcherTimer(Lifetime, DispatcherPriority.Normal, (_, _) =>
        {
            flight.Arrive(arrived);
        }, flight.Dispatcher);
        flight.Closed += (_, _) =>
        {
            timer.Stop();
            flight.Arrive(arrived);
        };
        timer.Start();
    }

    private void Arrive(Action? arrived)
    {
        if (_arrived)
        {
            return;
        }

        _arrived = true;
        arrived?.Invoke();
        Close();
    }
}