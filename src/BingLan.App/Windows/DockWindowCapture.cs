using System.Windows;
using System.Windows.Interop;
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
    internal static BitmapSource? TryCapture(nint window)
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
                shot = Imaging.CreateBitmapSourceFromHBitmap(
                    bitmap,
                    nint.Zero,
                    Int32Rect.Empty,
                    BitmapSizeOptions.FromEmptyOptions());
                shot.Freeze();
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
}