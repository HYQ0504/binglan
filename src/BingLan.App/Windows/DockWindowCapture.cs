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
                // 先降采样再裁边：4K 全屏窗口的原图有三十多兆，逐行扫描加裁剪都在这个尺寸上做
                // 会明显顿一下（点下去要等一下才开始飞）。降到 900 再处理，像素量少一个数量级。
                shot = TrimBlackBorder(Downscale(full, maxSide), out var hasContent) is { } trimmed && hasContent
                    ? trimmed
                    : null;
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

    /// <summary>
    /// 裁掉 PrintWindow 留下的纯黑边。Qt 系的无边框窗口（微信 4.x、QQ NT 一类）外面有一圈
    /// 不可见的拉伸手柄，PrintWindow 只画客户区，这圈手柄就留成位图初始的黑色——整窗缩小的
    /// 时候看着就是「外面套了个黑框」。四边连续全黑的几行几列直接切掉即可，判定阈值压得很低，
    /// 正常的深色界面不会被误裁。
    /// </summary>
    /// <param name="hasContent">
    /// 抓到的画面是不是真的有内容。播放器、游戏、受保护内容这些走硬件叠加的窗口，
    /// PrintWindow 会老老实实返回成功，但给回来的是一整张黑图——这时候飞一块黑卡片
    /// 比不飞还难看，直接退回应用图标。
    /// </param>
    private static BitmapSource TrimBlackBorder(BitmapSource source, out bool hasContent, int limit = 48)
    {
        hasContent = true;
        var width = source.PixelWidth;
        var height = source.PixelHeight;
        if (width < 64 || height < 64)
        {
            return source;
        }

        var stride = width * 4;
        var buffer = new byte[stride * height];
        try
        {
            source.CopyPixels(buffer, stride, 0);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return source;
        }

        // 整幅图暗到几乎全黑，说明根本没抓到内容。
        long total = 0;
        var totalSamples = 0;
        for (var y = 0; y < height; y += 8)
        {
            var offset = y * stride;
            for (var x = 0; x < width; x += 8)
            {
                var i = offset + (x * 4);
                total += buffer[i] + buffer[i + 1] + buffer[i + 2];
                totalSamples += 3;
            }
        }

        if (totalSamples == 0 || total / (double)totalSamples < 10d)
        {
            hasContent = false;
            return source;
        }

        var top = 0;
        while (top < limit && IsDarkRow(buffer, stride, width, top))
        {
            top++;
        }

        var bottom = 0;
        while (bottom < limit && IsDarkRow(buffer, stride, width, height - 1 - bottom))
        {
            bottom++;
        }

        var left = 0;
        while (left < limit && IsDarkColumn(buffer, stride, height, left))
        {
            left++;
        }

        var right = 0;
        while (right < limit && IsDarkColumn(buffer, stride, height, width - 1 - right))
        {
            right++;
        }

        // 三个条件都满足才动手：确实有黑边、四边都还在上限内、裁完还剩得下一块像样的画面。
        if ((top | bottom | left | right) == 0
            || top >= limit || bottom >= limit || left >= limit || right >= limit)
        {
            return source;
        }

        var cropped = new CroppedBitmap(
            source,
            new Int32Rect(left, top, width - left - right, height - top - bottom));
        cropped.Freeze();
        return cropped;
    }

    private static bool IsDarkRow(byte[] buffer, int stride, int width, int y)
    {
        long sum = 0;
        var samples = 0;
        var offset = y * stride;
        for (var x = 0; x < width; x += 4)
        {
            var i = offset + (x * 4);
            sum += buffer[i] + buffer[i + 1] + buffer[i + 2];
            samples += 3;
        }

        return samples > 0 && sum / (double)samples < 6d;
    }

    private static bool IsDarkColumn(byte[] buffer, int stride, int height, int x)
    {
        long sum = 0;
        var samples = 0;
        var columnOffset = x * 4;
        for (var y = 0; y < height; y += 4)
        {
            var i = (y * stride) + columnOffset;
            sum += buffer[i] + buffer[i + 1] + buffer[i + 2];
            samples += 3;
        }

        return samples > 0 && sum / (double)samples < 6d;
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