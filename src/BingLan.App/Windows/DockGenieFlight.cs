using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BingLan.App.Interop;
using BingLan.Core.Dock;

namespace BingLan.App.Windows;

/// <summary>
/// The window's own picture, cut into horizontal strips, bending and sliding into its dock
/// icon: the genie effect. The geometry follows crafter-station/Muelle's genie.rs (bend over
/// the first half of the flight, slide accelerating from 15%), ported to WPF strips.
/// The window is not minimized here. Its DWM transitions are switched off for the flight,
/// the dock draws this instead, and the caller moves the real window off screen once it lands,
/// so Windows never aims a minimize animation at the hidden taskbar button.
/// </summary>
internal sealed class DockGenieFlight : Window
{
    /// <summary>DWMWA_TRANSITIONS_FORCEDISABLED: DWM begins/ends transitions are not played.</summary>
    private const int DwmwaTransitionsForcedDisabled = 3;
    private const double TravelMilliseconds = 340d;
    private const int OuterMarginPixels = 24;
    private const double StripHeightPixels = 8d;
    private const int MinStripCount = 24;
    private const int MaxStripCount = 72;
    private const double BendEnd = 0.55d;
    private const double SlideStart = 0.12d;
    /// <summary>The picture keeps its full strength this far into the flight, then fades.</summary>
    private const double FadeStart = 0.72d;

    private readonly Canvas _canvas = new();
    private readonly List<StripView> _strips = new();
    private readonly Action? _arrived;
    private readonly nint _targetWindow;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly double _scale;
    // The window's own size in physical pixels: the strips must cover it even when the picture
    // they show was cached at a smaller size.
    private readonly double _windowWidth;
    private readonly double _windowHeight;
    private readonly Edges _from;
    private readonly Edges _to;
    private bool _finished;
    private int _frames;

    private struct Edges
    {
        public double Left;
        public double Top;
        public double Right;
        public double Bottom;
    }

    private sealed class StripView
    {
        public Image Image = null!;
        public ScaleTransform Scale = null!;
        public TranslateTransform Offset = null!;
        public double SourceTop;
        public double SourceBottom;
    }

    private DockGenieFlight(
        nint targetWindow,
        BitmapSource picture,
        Edges from,
        Edges to,
        double scale,
        double windowWidth,
        double windowHeight,
        Action? arrived)
    {
        _targetWindow = targetWindow;
        _from = from;
        _to = to;
        _scale = scale;
        _arrived = arrived;
        _windowWidth = windowWidth;
        _windowHeight = windowHeight;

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
        Content = _canvas;

        SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            var style = (long)NativeMethods.GetWindowLongPtr(handle, NativeMethods.GwlExStyle);
            NativeMethods.SetWindowLongPtr(
                handle,
                NativeMethods.GwlExStyle,
                (nint)(style
                    | NativeMethods.WsExToolWindow
                    | NativeMethods.WsExLayered
                    | DockNativeMethods.WsExNoActivate));
        };

        BuildStrips(picture);
    }

    /// <summary>
    /// Flies the window at <paramref name="window"/> (physical pixels) into
    /// <paramref name="slot"/>, the dock icon's rectangle, and reports landing once.
    /// Returns false when the window's picture cannot be read, leaving the caller free to
    /// fall back to the icon card; nothing is changed in that case.
    /// </summary>
    internal static bool TryFly(
        nint handle,
        PixelRect window,
        PixelRect slot,
        double dpi,
        Action? arrived)
        => TryFly(handle, window, slot, dpi, picture: null, arrived);

    /// <summary>
    /// Same flight, but from an already captured picture: a window that minimized itself is
    /// gone from the screen by the time the dock hears about it, so its last front picture is
    /// used instead of reading the window again.
    /// </summary>
    internal static bool TryFly(
        nint handle,
        PixelRect window,
        PixelRect slot,
        double dpi,
        BitmapSource? picture,
        Action? arrived)
    {
        var width = window.Right - window.Left;
        var height = window.Bottom - window.Top;
        if (handle == 0 || width < 48 || height < 48)
        {
            return false;
        }

        var frame = picture ?? Capture(handle, width, height);
        if (frame is null)
        {
            Trace($"genie fallback {width}x{height} (capture)");
            return false;
        }

        var scale = dpi > 48d ? dpi / 96d : 1d;
        var from = new Edges
        {
            Left = window.Left,
            Top = window.Top,
            Right = window.Right,
            Bottom = window.Bottom
        };
        var to = new Edges
        {
            Left = slot.Left,
            Top = slot.Top,
            Right = slot.Right,
            Bottom = slot.Bottom
        };

        var clock = Stopwatch.StartNew();
        var flight = new DockGenieFlight(handle, frame, from, to, scale, width, height, arrived);
        Trace($"genie build {clock.ElapsedMilliseconds}ms strips={flight._strips.Count}");
        if (!flight.Start(from, to))
        {
            Trace("genie fallback (window)");
            return false;
        }

        Trace($"genie started +{clock.ElapsedMilliseconds}ms");
        return true;
    }

    private bool Start(Edges from, Edges to)
    {
        int left = (int)Math.Round(Math.Min(from.Left, to.Left) - OuterMarginPixels);
        int top = (int)Math.Round(Math.Min(from.Top, to.Top) - OuterMarginPixels);
        int right = (int)Math.Round(Math.Max(from.Right, to.Right) + OuterMarginPixels);
        int bottom = (int)Math.Round(Math.Max(from.Bottom, to.Bottom) + OuterMarginPixels);
        try
        {
            Show();
            var handle = new WindowInteropHelper(this).Handle;
            if (handle == 0)
            {
                Close();
                return false;
            }

            NativeMethods.SetWindowPos(
                handle,
                DockNativeMethods.HwndTopmost,
                left,
                top,
                right - left,
                bottom - top,
                NativeMethods.SwpNoActivate);

            // Per-window: only this window's own minimize/maximize transition is muted,
            // unlike the session-wide SPI_SETANIMATION gate the dock used to flip.
            var muted = 1;
            _ = NativeMethods.DwmSetWindowAttribute(
                _targetWindow, DwmwaTransitionsForcedDisabled, ref muted, sizeof(int));

            ApplyFrame(0d);
            CompositionTarget.Rendering += OnRendering;
            return true;
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
        {
            Finish(notifyArrived: false);
            return false;
        }
    }

    private void BuildStrips(BitmapSource picture)
    {
        var pixelWidth = picture.PixelWidth;
        var pixelHeight = picture.PixelHeight;
        // Laid out over the window's real size, not the picture's: a cached picture may be a
        // downscaled copy, and the strips must still cover the window's own rectangle.
        var stripWidth = _windowWidth / _scale;
        var stripHeight = _windowHeight / _scale;
        var count = Math.Clamp(
            (int)Math.Round(_windowHeight / StripHeightPixels),
            MinStripCount,
            MaxStripCount);
        Trace($"genie {pixelWidth}x{pixelHeight} window={_windowWidth}x{_windowHeight} strips={count} scale={_scale:0.##}");

        for (var index = 0; index < count; index++)
        {
            var y0 = index * pixelHeight / count;
            var y1 = (index + 1) * pixelHeight / count;
            var rows = Math.Max(1, y1 - y0);
            var piece = new CroppedBitmap(
                picture,
                new Int32Rect(0, y0, pixelWidth, Math.Min(rows, pixelHeight - y0)));
            piece.Freeze();

            var scale = new ScaleTransform(1d, 1d);
            var offset = new TranslateTransform(0d, 0d);
            var image = new Image
            {
                Source = piece,
                Stretch = Stretch.Fill,
                Width = stripWidth,
                // A hair taller than its rows so neighbouring strips never show a seam.
                Height = (stripHeight / count) + 0.8d,
                RenderTransformOrigin = new Point(0d, 0d),
                RenderTransform = new TransformGroup { Children = { scale, offset } }
            };
            // Linear is far cheaper than HighQuality for this many strips and looks the same
            // once they are squeezed into the icon.
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.Linear);

            _strips.Add(new StripView
            {
                Image = image,
                Scale = scale,
                Offset = offset,
                SourceTop = index / (double)count,
                SourceBottom = (index + 1) / (double)count
            });
            _canvas.Children.Add(image);
        }
    }

    private void OnRendering(object? sender, EventArgs args)
    {
        if (_finished)
        {
            return;
        }

        var progress = Math.Clamp(_clock.Elapsed.TotalMilliseconds / TravelMilliseconds, 0d, 1d);
        _frames++;
        ApplyFrame(progress);
        if (progress >= 1d)
        {
            Finish();
        }
    }

    /// <summary>
    /// One frame of the genie at <paramref name="t"/> (0 = untouched window, 1 = inside the slot).
    /// </summary>
    private void ApplyFrame(double t)
    {
        var height = _from.Bottom - _from.Top;
        var bend = SmoothStep(t / BendEnd);
        var slideRaw = Math.Clamp((t - SlideStart) / (1d - SlideStart), 0d, 1d);
        var shift = slideRaw * slideRaw * Math.Max(0d, _to.Bottom - _from.Top);
        var span = _to.Top - _from.Top;

        var originLeft = _from.Left;
        var originTop = _from.Top;

        foreach (var strip in _strips)
        {
            var top = _from.Top + strip.SourceTop * height + shift;
            var bottom = Math.Min(_from.Top + strip.SourceBottom * height + shift, _to.Bottom);
            if (top >= _to.Bottom || bottom <= top)
            {
                strip.Image.Visibility = Visibility.Collapsed;
                continue;
            }

            strip.Image.Visibility = Visibility.Visible;
            var along = span > 0d
                ? Math.Clamp((((top + bottom) / 2d) - _from.Top) / span, 0d, 1d)
                : 1d;
            var curve = (1d - Math.Cos(Math.PI * along)) / 2d * bend;
            var left = _from.Left + (_to.Left - _from.Left) * curve;
            var right = _from.Right + (_to.Right - _from.Right) * curve;

            var sourceHeight = Math.Max(1d, (strip.SourceBottom - strip.SourceTop) * height);
            strip.Scale.ScaleX = Math.Max(0.02d, (right - left) / Math.Max(1d, (_from.Right - _from.Left)));
            strip.Scale.ScaleY = Math.Max(0.02d, (bottom - top) / sourceHeight);
            strip.Offset.X = (left - originLeft) / _scale;
            strip.Offset.Y = (top - originTop) / _scale;
        }

        // Hold the picture at full strength until it is mostly inside the slot, then fade it
        // out quickly: fading from the very first frame makes the flight look washed out.
        _canvas.Opacity = t < FadeStart
            ? 1d
            : Math.Max(0d, 1d - (t - FadeStart) / (1d - FadeStart) * 0.9d);
    }

    private static void Trace(string message)
    {
        try
        {
            var directory = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "BingLanWidgets");
            System.IO.Directory.CreateDirectory(directory);
            System.IO.File.AppendAllText(
                System.IO.Path.Combine(directory, "trace-genie.log"),
                $"{DateTime.Now:HH:mm:ss.fff} {message}{Environment.NewLine}");
        }
        catch (Exception exception) when (exception is System.IO.IOException or UnauthorizedAccessException)
        {
        }
    }

    private static double SmoothStep(double value)
    {
        var x = Math.Clamp(value, 0d, 1d);
        return x * x * (3d - 2d * x);
    }

    private void Finish(bool notifyArrived = true)
    {
        if (_finished)
        {
            return;
        }

        _finished = true;
        CompositionTarget.Rendering -= OnRendering;
        Trace($"genie done frames={_frames} at {_clock.ElapsedMilliseconds}ms");

        var restored = 0;
        _ = NativeMethods.DwmSetWindowAttribute(
            _targetWindow, DwmwaTransitionsForcedDisabled, ref restored, sizeof(int));

        try
        {
            Close();
        }
        catch (InvalidOperationException)
        {
        }

        if (notifyArrived)
        {
            _arrived?.Invoke();
        }
    }

    /// <summary>
    /// Renders the window into a 32bpp top-down DIB through PrintWindow. Returns null when the
    /// window cannot be read, or when the frame comes back almost black (hardware-accelerated
    /// surfaces the GDI path cannot see), so the caller can fall back to the icon card.
    /// </summary>
    internal static BitmapSource? Capture(nint window, int width, int height)
    {
        nint screenDc = 0;
        nint memoryDc = 0;
        nint dib = 0;
        try
        {
            screenDc = BackdropSamplingNativeMethods.GetDC(0);
            if (screenDc == 0)
            {
                return null;
            }

            memoryDc = BackdropSamplingNativeMethods.CreateCompatibleDC(screenDc);
            if (memoryDc == 0)
            {
                return null;
            }

            var info = new BackdropSamplingNativeMethods.BitmapInfo
            {
                Header = new BackdropSamplingNativeMethods.BitmapInfoHeader
                {
                    Size = (uint)System.Runtime.InteropServices.Marshal.SizeOf<
                        BackdropSamplingNativeMethods.BitmapInfoHeader>(),
                    Width = width,
                    Height = -height,
                    Planes = 1,
                    BitCount = 32,
                    Compression = 0
                }
            };
            dib = BackdropSamplingNativeMethods.CreateDIBSection(
                memoryDc,
                ref info,
                BackdropSamplingNativeMethods.DibRgbColors,
                out var bits,
                0,
                0);
            if (dib == 0 || bits == 0)
            {
                return null;
            }

            BackdropSamplingNativeMethods.SelectObject(memoryDc, dib);
            if (!BackdropSamplingNativeMethods.PrintWindow(
                    window, memoryDc, BackdropSamplingNativeMethods.PwRenderFullContent))
            {
                return null;
            }

            var frame = BitmapSource.Create(
                width, height, 96d, 96d, PixelFormats.Bgra32, null, bits,
                width * height * 4, width * 4);
            frame.Freeze();
            return IsBlank(frame) ? null : frame;
        }
        catch (Exception exception) when (exception is ArgumentException or COMException)
        {
            return null;
        }
        finally
        {
            if (dib != 0)
            {
                BackdropSamplingNativeMethods.DeleteObject(dib);
            }
            if (memoryDc != 0)
            {
                BackdropSamplingNativeMethods.DeleteDC(memoryDc);
            }
            if (screenDc != 0)
            {
                BackdropSamplingNativeMethods.ReleaseDC(0, screenDc);
            }
        }
    }

    private static bool IsBlank(BitmapSource frame)
    {
        const int side = 24;
        var small = new TransformedBitmap(
            frame,
            new ScaleTransform(
                side / (double)Math.Max(1, frame.PixelWidth),
                side / (double)Math.Max(1, frame.PixelHeight)));
        var pixels = new byte[side * side * 4];
        small.Freeze();
        small.CopyPixels(pixels, side * 4, 0);

        long total = 0;
        for (var index = 0; index < pixels.Length; index += 4)
        {
            total += (pixels[index] + pixels[index + 1] + pixels[index + 2]) / 3;
        }

        return total / (side * side) < 10;
    }
}
