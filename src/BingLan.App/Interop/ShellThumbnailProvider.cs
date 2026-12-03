using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BingLan.Core.Services;

namespace BingLan.App.Interop;

/// <summary>
/// Builds a small preview of an image file so file-box tiles show the picture itself
/// instead of the generic shell "image" icon. Anything that is not a raster image is
/// reported through <see cref="Supports"/> and never reaches a decoder.
/// </summary>
internal static class ShellThumbnailProvider
{
    // Tiles draw the icon at 43 DIP (≈ 54 px at 125 %), so 128 px keeps every displayed
    // size a downscale while holding a quarter of the memory of a 256 px frame.
    internal const int ThumbnailPixelSize = 128;

    private static readonly HashSet<string> DecodedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".jpe", ".jfif", ".bmp", ".gif", ".tif", ".tiff",
    };

    // WPF ships no codec for these; the Windows shell thumbnail handler does (once the
    // matching Store extension is installed) and fails cleanly when it is not.
    private static readonly HashSet<string> ShellDecodedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".webp", ".heic", ".heif", ".avif",
    };

    internal static bool Supports(string path)
    {
        if (string.IsNullOrEmpty(path) || FileMappingService.IsShellEntry(path))
        {
            return false;
        }

        var extension = Path.GetExtension(path);
        return DecodedExtensions.Contains(extension) || ShellDecodedExtensions.Contains(extension);
    }

    internal static ImageSource? GetThumbnail(string path)
    {
        if (!Supports(path) || !File.Exists(path))
        {
            return null;
        }

        if (ShellDecodedExtensions.Contains(Path.GetExtension(path)))
        {
            return ShellThumbnail.Get(path, ThumbnailPixelSize);
        }

        // Decoding in WPF keeps PNG transparency intact (the shell hands back a BGR bitmap),
        // and the shell handler is still there as a fallback for files WPF cannot read.
        return DecodeImage(path) ?? ShellThumbnail.Get(path, ThumbnailPixelSize);
    }

    private readonly record struct ImageProbe(int Orientation, int Width, int Height);

    private static ImageSource? DecodeImage(string path)
    {
        var probe = ProbeImage(path);
        try
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.CreateOptions = BitmapCreateOptions.PreservePixelFormat;
            if (probe.Width > 0 && probe.Height > 0)
            {
                // Cap the longer edge only; capping a fixed edge would shrink a panorama to
                // a sliver and blow a portrait past the budget.
                if (probe.Width >= probe.Height)
                {
                    bitmap.DecodePixelWidth = Math.Min(ThumbnailPixelSize, probe.Width);
                }
                else
                {
                    bitmap.DecodePixelHeight = Math.Min(ThumbnailPixelSize, probe.Height);
                }
            }
            else
            {
                bitmap.DecodePixelWidth = ThumbnailPixelSize;
            }

            using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite,
                8192,
                FileOptions.SequentialScan);
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            bitmap.Freeze();
            return ApplyOrientation(bitmap, probe.Orientation);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FileFormatException
            or NotSupportedException or ArgumentException or COMException)
        {
            return null;
        }
    }

    private static ImageProbe ProbeImage(string path)
    {
        try
        {
            using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite,
                8192,
                FileOptions.SequentialScan);
            var decoder = BitmapDecoder.Create(
                stream,
                BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile,
                BitmapCacheOption.None);
            var orientation = 1;
            if (decoder.Metadata is BitmapMetadata metadata
                && metadata.ContainsQuery("System.Photo.Orientation"))
            {
                orientation = Convert.ToInt32(metadata.GetQuery("System.Photo.Orientation"), CultureInfo.InvariantCulture);
            }

            if (decoder.Frames.Count == 0)
            {
                return new ImageProbe(orientation, 0, 0);
            }

            var frame = decoder.Frames[0];
            return new ImageProbe(orientation, frame.PixelWidth, frame.PixelHeight);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FileFormatException
            or NotSupportedException or ArgumentException or COMException or OverflowException)
        {
            return new ImageProbe(1, 0, 0);
        }
    }

    /// <summary>
    /// Phone photos are stored unrotated with an EXIF orientation flag; WPF's decoders do not
    /// honour it, so the thumbnail would appear sideways without this fix.
    /// </summary>
    private static ImageSource ApplyOrientation(BitmapSource source, int orientation)
    {
        if (orientation is < 2 or > 8)
        {
            return source;
        }

        var transform = new TransformGroup();
        switch (orientation)
        {
            case 2:
                transform.Children.Add(new ScaleTransform(-1, 1));
                break;
            case 3:
                transform.Children.Add(new RotateTransform(180));
                break;
            case 4:
                transform.Children.Add(new ScaleTransform(1, -1));
                break;
            case 5:
                transform.Children.Add(new RotateTransform(90));
                transform.Children.Add(new ScaleTransform(-1, 1));
                break;
            case 6:
                transform.Children.Add(new RotateTransform(90));
                break;
            case 7:
                transform.Children.Add(new RotateTransform(270));
                transform.Children.Add(new ScaleTransform(-1, 1));
                break;
            case 8:
                transform.Children.Add(new RotateTransform(270));
                break;
        }

        var rotated = new TransformedBitmap(source, transform);
        rotated.Freeze();
        return rotated;
    }

    private static class ShellThumbnail
    {
        private const uint BiggerSizeOk = 0x00000001;
        private const uint ThumbnailOnly = 0x00000008;

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeSize
        {
            internal int Width;
            internal int Height;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
        private static extern void SHCreateItemFromParsingName(
            [MarshalAs(UnmanagedType.LPWStr)] string path,
            nint bindContext,
            [MarshalAs(UnmanagedType.LPStruct)] Guid interfaceId,
            [MarshalAs(UnmanagedType.Interface)] out object item);

        [DllImport("gdi32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeleteObject(nint handle);

        [ComImport]
        [Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItemImageFactory
        {
            [PreserveSig]
            int GetImage(NativeSize size, uint flags, out nint bitmapHandle);
        }

        internal static ImageSource? Get(string path, int pixelSize)
        {
            nint bitmapHandle = 0;
            try
            {
                SHCreateItemFromParsingName(path, 0, typeof(IShellItemImageFactory).GUID, out var item);
                if (item is not IShellItemImageFactory factory)
                {
                    return null;
                }

                var size = new NativeSize { Width = pixelSize, Height = pixelSize };
                // ThumbnailOnly keeps the generic file icon out of the result; BiggerSizeOk
                // lets the shell hand back its cached frame, which WPF then shrinks.
                if (factory.GetImage(size, BiggerSizeOk | ThumbnailOnly, out bitmapHandle) != 0
                    || bitmapHandle == 0)
                {
                    return null;
                }

                var source = Imaging.CreateBitmapSourceFromHBitmap(
                    bitmapHandle,
                    nint.Zero,
                    Int32Rect.Empty,
                    BitmapSizeOptions.FromEmptyOptions());
                source.Freeze();
                return source;
            }
            catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException
                or ArgumentException or NotSupportedException)
            {
                return null;
            }
            finally
            {
                if (bitmapHandle != 0)
                {
                    DeleteObject(bitmapHandle);
                }
            }
        }
    }
}
