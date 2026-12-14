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
/// The app's icon as a small card that travels from where the window was to the dock icon
/// that now owns it. Windows always aims its minimize animation at the taskbar button, and
/// the dock hides the taskbar, so the dock switches that animation off for a moment and
/// draws this instead. Reuses one window per flight and closes it when it lands.
/// </summary>
internal sealed class DockMinimizeFlight : Window
{
    private const double TravelMilliseconds = 280;
    private const int OuterMarginPixels = 24;
    private const double StartSidePixels = 104;
    private static readonly TimeSpan Lifetime = TimeSpan.FromMilliseconds(340);

    private readonly Canvas _canvas = new();
    private readonly Border _chip;
    private readonly ScaleTransform _scale = new(1, 1);
    private bool _arrived;

    private DockMinimizeFlight(ImageSource? icon)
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
            CornerRadius = new CornerRadius(16),
            BorderThickness = new Thickness(1),
            Background = new SolidColorBrush(Color.FromArgb(235, 250, 253, 255)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(110, 186, 218, 236)),
            RenderTransform = _scale,
            RenderTransformOrigin = new Point(0.5, 0.5),
            Effect = new DropShadowEffect
            {
                BlurRadius = 18,
                ShadowDepth = 3,
                Direction = 270,
                Opacity = 0.22,
                Color = Colors.Black
            },
            Child = new Image { Source = icon, Stretch = Stretch.Uniform }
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
    /// monitor both rectangles live on.
    /// </summary>
    internal static void Fly(
        ImageSource? icon,
        PixelRect source,
        PixelRect target,
        double dpi,
        Action? arrived)
    {
        var sourceWidth = source.Right - source.Left;
        var sourceHeight = source.Bottom - source.Top;
        if (sourceWidth <= 8 || sourceHeight <= 8)
        {
            arrived?.Invoke();
            return;
        }

        var scale = dpi > 48d ? dpi / 96d : 1d;
        var startSide = Math.Clamp(Math.Min(sourceWidth, sourceHeight) * 0.55d, 72d, StartSidePixels);
        var endSide = Math.Max(24d, Math.Min(target.Right - target.Left, target.Bottom - target.Top));

        var left = Math.Min(source.Left, target.Left) - OuterMarginPixels;
        var top = Math.Min(source.Top, target.Top) - OuterMarginPixels;
        var right = Math.Max(source.Right, target.Right) + OuterMarginPixels;
        var bottom = Math.Max(source.Bottom, target.Bottom) + OuterMarginPixels;

        var sourceCenterX = (source.Left + source.Right) / 2d;
        var sourceCenterY = (source.Top + source.Bottom) / 2d;
        var targetCenterX = (target.Left + target.Right) / 2d;
        var targetCenterY = (target.Top + target.Bottom) / 2d;

        var flight = new DockMinimizeFlight(icon);
        var chipSide = startSide / scale;
        flight._chip.Width = chipSide;
        flight._chip.Height = chipSide;

        var originX = left / scale;
        var originY = top / scale;
        var fromLeft = (sourceCenterX - startSide / 2d) / scale - originX;
        var fromTop = (sourceCenterY - startSide / 2d) / scale - originY;
        var toLeft = (targetCenterX - startSide / 2d) / scale - originX;
        var toTop = (targetCenterY - startSide / 2d) / scale - originY;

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
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var hold = FillBehavior.HoldEnd;
        flight._chip.BeginAnimation(
            Canvas.LeftProperty,
            new DoubleAnimation(fromLeft, toLeft, duration) { EasingFunction = ease, FillBehavior = hold });
        flight._chip.BeginAnimation(
            Canvas.TopProperty,
            new DoubleAnimation(fromTop, toTop, duration) { EasingFunction = ease, FillBehavior = hold });
        flight._scale.BeginAnimation(
            ScaleTransform.ScaleXProperty,
            new DoubleAnimation(1d, endSide / startSide, duration) { EasingFunction = ease, FillBehavior = hold });
        flight._scale.BeginAnimation(
            ScaleTransform.ScaleYProperty,
            new DoubleAnimation(1d, endSide / startSide, duration) { EasingFunction = ease, FillBehavior = hold });
        flight._chip.BeginAnimation(
            OpacityProperty,
            new DoubleAnimation(1d, 0.45d, duration) { EasingFunction = ease, FillBehavior = hold });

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
