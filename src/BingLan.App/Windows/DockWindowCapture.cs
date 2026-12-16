using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BingLan.App.Interop;

namespace BingLan.App.Windows;

/// <summary>
/// 最小化飞行的起点画面：把窗口当前的样子抓成一张位图。
/// Windows 自己的最小化动画是「整个窗口缩向任务栏按钮」，这里要的是同一个观感，
/// 只是终点换成 Dock 图标，所以得先有窗口本体，而不是只有一张应用图标。
/// PrintWindow + PW_RENDERFULLCONTENT 走 DWM 合成后的内容，抓不到就返回 null，
/// 调用方退回原来的图标卡片，动画不会因此消失。
/// </summary>
internal static class DockWindowCapture
{
    /// <summary>抓窗口（物理像素）。必须在窗口仍然可见、没最小化之前调用。</summary>
    /// <param name="maxSide">
    /// 抓下来的画面最长边最多这么多像素。整段飞行只有两百来毫秒、终点是 60 多像素的图标，
    /// 原分辨率留着没用，反而让分层窗口每帧合成几百万像素，掉帧非常明显。
    /// </param>
    internal static BitmapSource? TryCapture(nint window, int maxSide = 900)
    {
        if (window == 0
            || !NativeMethods.IsWindowVisible(window)
            || NativeMethods.IsIconic(window)
            || !NativeMethods.GetWindowRect(window, out var rect))
        {
            return null;
        }

        var width = rect.Right - rect.Left;
        var height = rect.Bottom - rect.Top;
        if (width <= 16 || height <= 16)
        {
            return null;
        }

        var screen = NativeMethods.GetDC(0);
        if (screen == 0)
        {
            return null;
        }

        var memory = NativeMethods.CreateCompatibleDC(screen);
        var bitmap = memory == 0 ? 0 : NativeMethods.CreateCompatibleBitmap(screen, width, height);
        if (memory == 0 || bitmap == 0)
        {
            if (bitmap != 0)
            {
                NativeMethods.DeleteObject(bitmap);
            }
            if (memory != 0)
            {
                NativeMethods.DeleteDC(memory);
            }
            NativeMethods.ReleaseDC(0, screen);
            return null;
        }

        var previous = NativeMethods.SelectObject(memory, bitmap);
        BitmapSource? shot = null;
        try
        {
            if (NativeMethods.PrintWindow(window, memory, NativeMethods.PwRenderFullContent))
            {
                var full = Imaging.CreateBitmapSourceFromHBitmap(
                    bitmap,
                    nint.Zero,
                    Int32Rect.Empty,
                    BitmapSizeOptions.FromEmptyOptions());
                full.Freeze();
                shot = Downscale(full, maxSide);
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // 有些窗口（受保护内容、GPU 独占）不响应 PrintWindow，退回图标卡片即可。
            shot = null;
        }
        finally
        {
            NativeMethods.SelectObject(memory, previous);
            NativeMethods.DeleteObject(bitmap);
            NativeMethods.DeleteDC(memory);
            NativeMethods.ReleaseDC(0, screen);
        }

        return shot;
    }

    private static BitmapSource Downscale(BitmapSource source, int maxSide)
    {
        var longest = Math.Max(source.PixelWidth, source.PixelHeight);
        if (maxSide <= 0 || longest <= maxSide)
        {
            return source;
        }

        var ratio = maxSide / (double)longest;
        var scaled = new TransformedBitmap(source, new ScaleTransform(ratio, ratio));
        scaled.Freeze();
        return scaled;
    }
}