using System.Windows.Media;
using System.Windows.Media.Imaging;
using BingLan.App.Interop;
using BingLan.App.Windows;
using BingLan.Core.Dock;

namespace BingLan.App.Services;

/// <summary>
/// Keeps the last picture of a window while it is in front. When a window minimizes itself the
/// dock hears about it only after Windows has taken it off screen, and PrintWindow then returns
/// nothing; the cached picture lets the Genie flight still start from the window's own rectangle
/// and land in its dock icon.
/// </summary>
internal static class WindowFrameCache
{
    private const int MaxEntries = 6;
    private const int MaxWidth = 960;
    private const int MaxHeight = 640;
    private static readonly TimeSpan MaxAge = TimeSpan.FromSeconds(7);
    private static readonly object Gate = new();
    private static readonly Dictionary<nint, Entry> Entries = [];
    private static readonly HashSet<nint> InFlight = [];

    private sealed class Entry
    {
        public BitmapSource Picture = null!;
        public PixelRect Rect = default!;
        public long Tick;
    }

    /// <summary>
    /// Copies <paramref name="window"/>'s picture in the background, if it is not already
    /// cached. Called when a window comes to the front, which is also when it is fully drawn.
    /// </summary>
    internal static void Capture(nint window)
    {
        if (window == 0)
        {
            return;
        }

        lock (Gate)
        {
            if (Entries.ContainsKey(window) || !InFlight.Add(window))
            {
                return;
            }
        }

        _ = Task.Run(() =>
        {
            try
            {
                // A window that has just come to the front may still be painting; give it a
                // moment so the flight does not start from a half-drawn picture.
                System.Threading.Thread.Sleep(60);
                if (!DockNativeMethods.GetWindowRect(window, out var rectangle))
                {
                    return;
                }

                var width = rectangle.Right - rectangle.Left;
                var height = rectangle.Bottom - rectangle.Top;
                if (width < 240 || height < 180)
                {
                    return;
                }

                var picture = DockGenieFlight.Capture(window, width, height);
                if (picture is null)
                {
                    return;
                }

                picture = Shrink(picture);
                var rect = new PixelRect(rectangle.Left, rectangle.Top, rectangle.Right, rectangle.Bottom);
                lock (Gate)
                {
                    if (Entries.Count >= MaxEntries)
                    {
                        nint oldest = 0;
                        long oldestTick = long.MaxValue;
                        foreach (var pair in Entries)
                        {
                            if (pair.Value.Tick < oldestTick)
                            {
                                oldestTick = pair.Value.Tick;
                                oldest = pair.Key;
                            }
                        }
                        Entries.Remove(oldest);
                    }
                    Entries[window] = new Entry { Picture = picture, Rect = rect, Tick = Environment.TickCount64 };
                }
            }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException
                or System.Runtime.InteropServices.COMException)
            {
            }
            finally
            {
                lock (Gate)
                {
                    InFlight.Remove(window);
                }
            }
        });
    }

    /// <summary>Takes the cached picture for <paramref name="window"/>, if it is fresh enough.</summary>
    internal static bool TryTake(nint window, out BitmapSource? picture, out PixelRect rect)
    {
        lock (Gate)
        {
            if (Entries.Remove(window, out var entry)
                && Environment.TickCount64 - entry.Tick <= (long)MaxAge.TotalMilliseconds)
            {
                picture = entry.Picture;
                rect = entry.Rect;
                return true;
            }
        }

        picture = null;
        rect = new PixelRect(0, 0, 0, 0);
        return false;
    }

    private static BitmapSource Shrink(BitmapSource picture)
    {
        var width = picture.PixelWidth;
        var height = picture.PixelHeight;
        if (width <= MaxWidth && height <= MaxHeight)
        {
            return picture;
        }

        var scale = Math.Min(MaxWidth / (double)width, MaxHeight / (double)height);
        var shrunk = new TransformedBitmap(picture, new ScaleTransform(scale, scale));
        shrunk.Freeze();
        return shrunk;
    }
}
