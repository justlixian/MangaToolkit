using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MangaToolkit.Editor;

namespace MangaToolkit.Editor;

/// <summary>Size and measurements of a page image (what the editor stores per page).</summary>
public sealed record ImageStats(int Width, int Height, double Std, ulong Hash);

/// <summary>
/// Reads page images for the editor (was the file part of editor/imaging.py). Windows' own decoders (WIC) go first: JPEG,
/// PNG, GIF, BMP, TIFF, WebP, and AVIF when the Microsoft AV1/AVIF extensions are installed. If one of them fails, the
/// ImageMagick fallback is tried (AVIF and JPEG XL work without any Windows extension); it is compiled in unless the app
/// is built with -p:UseMagick=false. All methods are safe to call from worker threads and return frozen images.
/// </summary>
public static class ImageLoader
{
    /// <summary>Whether the ImageMagick fallback is part of this build.</summary>
    public static bool HasFallback =>
#if USE_MAGICK
        true;
#else
        false;
#endif

    private static BitmapSource? DecodeWic(string path, int pixelWidth = 0, int pixelHeight = 0)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;           // Pillow ignores profiles too, and it is faster
            image.StreamSource = stream;
            if (pixelWidth > 0) image.DecodePixelWidth = pixelWidth;
            if (pixelHeight > 0) image.DecodePixelHeight = pixelHeight;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception e) when (e is NotSupportedException or InvalidOperationException or IOException or UnauthorizedAccessException
                                      or FileFormatException or System.Runtime.InteropServices.COMException or ArgumentException)
        {
            return null;
        }
    }

#if USE_MAGICK
    // The size query, the scaling and the pixel work of one page all need the same full decode; keep it while one
    // method runs on this thread (ClearFallbackMemory frees it).
    [ThreadStatic] private static string? _magickPath;
    [ThreadStatic] private static BitmapSource? _magickImage;
#endif

    private static void ClearFallbackMemory()
    {
#if USE_MAGICK
        _magickPath = null;
        _magickImage = null;
#endif
    }

#if USE_MAGICK
    /// <summary>ImageMagick decode of the whole image (it is converted to PNG in memory and read back by WPF).</summary>
    private static BitmapSource? DecodeMagick(string path)
    {
        if (_magickPath == path && _magickImage is not null) return _magickImage;
        try
        {
            using var image = new ImageMagick.MagickImage(path);
            image.AutoOrient();
            var png = image.ToByteArray(ImageMagick.MagickFormat.Png);
            using var memory = new MemoryStream(png);
            var frame = BitmapDecoder.Create(memory, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
            frame.Freeze();
            (_magickPath, _magickImage) = (path, frame);
            return frame;
        }
        catch (Exception)
        {
            return null;                              // not an image ImageMagick understands either
        }
    }
#endif

    /// <summary>The whole image at its own size, from Windows or, failing that, the fallback.</summary>
    private static BitmapSource? DecodeFull(string path)
    {
        var image = DecodeWic(path);
#if USE_MAGICK
        image ??= DecodeMagick(path);
#endif
        return image;
    }

    /// <summary>Pixel size of the image without decoding its pixels when Windows can read it.</summary>
    public static (int Width, int Height)? GetSize(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.IgnoreColorProfile | BitmapCreateOptions.DelayCreation,
                                             BitmapCacheOption.None).Frames[0];
            return (frame.PixelWidth, frame.PixelHeight);
        }
        catch (Exception e) when (e is NotSupportedException or InvalidOperationException or IOException or UnauthorizedAccessException
                                      or FileFormatException or System.Runtime.InteropServices.COMException or ArgumentException)
        {
#if USE_MAGICK
            return DecodeMagick(path) is { } image ? (image.PixelWidth, image.PixelHeight) : null;
#else
            return null;
#endif
        }
    }

    /// <summary>The image scaled to exactly <paramref name="width"/> x <paramref name="height"/> pixels.</summary>
    private static BitmapSource? DecodeScaled(string path, int fullWidth, int fullHeight, int width, int height)
    {
        if (width == fullWidth && height == fullHeight) return DecodeFull(path);
        var scaled = DecodeWic(path, width, height);                               // WIC scales while decoding (fast for JPEG)
        if (scaled is not null && scaled.PixelWidth == width && scaled.PixelHeight == height) return scaled;

        var full = DecodeFull(path);                                               // the fallback decodes at full size, then we scale
        if (full is null) return null;
        var transform = new TransformedBitmap(full, new ScaleTransform((double)width / full.PixelWidth, (double)height / full.PixelHeight));
        transform.Freeze();
        return transform;
    }

    /// <summary>8-bit B, G, R, A pixels of any image source.</summary>
    public static PixelBuffer ToPixelBuffer(BitmapSource source)
    {
        BitmapSource bgra = source.Format == PixelFormats.Bgra32 ? source : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        var stride = bgra.PixelWidth * 4;
        var data = new byte[stride * bgra.PixelHeight];
        bgra.CopyPixels(data, stride, 0);
        return new PixelBuffer(bgra.PixelWidth, bgra.PixelHeight, data);
    }

    /// <summary>Size, blankness and duplicate hash of a page, or null if the image can't be read.</summary>
    public static ImageStats? Analyze(string path)
    {
        try
        {
            if (GetSize(path) is not var (w, h) || w <= 0 || h <= 0) return null;
            var (aw, ah) = Imaging.AnalysisSize(w, h);
            if (DecodeScaled(path, w, h, aw, ah) is not { } small) return null;
            var (std, hash) = Imaging.Analyze(ToPixelBuffer(small));
            return new ImageStats(w, h, std, hash);
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            ClearFallbackMemory();
        }
    }

    /// <summary>A thumbnail that fits <paramref name="width"/> x <paramref name="height"/> device-independent pixels on a
    /// display with scale <paramref name="dpr"/>; transparent pages are shown on white. Null if the image can't be read.</summary>
    public static BitmapSource? MakeThumbnail(string path, int width, int height, double dpr)
    {
        try
        {
            if (GetSize(path) is not var (w, h) || w <= 0 || h <= 0) return null;
            var (tw, th) = Imaging.ThumbnailSize(w, h, Math.Max(1, (int)(width * dpr)), Math.Max(1, (int)(height * dpr)));
            if (DecodeScaled(path, w, h, tw, th) is not { } image) return null;

            var flat = Imaging.OnWhite(ToPixelBuffer(image));
            var thumbnail = BitmapSource.Create(flat.Width, flat.Height, 96 * dpr, 96 * dpr, PixelFormats.Bgr32, null, flat.Bgra, flat.Width * 4);
            thumbnail.Freeze();
            return thumbnail;
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            ClearFallbackMemory();
        }
    }

    /// <summary>The page fitted into <paramref name="maxWidth"/> x <paramref name="maxHeight"/> pixels, for the preview.</summary>
    public static BitmapSource? LoadFitted(string path, int maxWidth, int maxHeight)
    {
        try
        {
            if (GetSize(path) is not var (w, h) || w <= 0 || h <= 0) return null;
            var (tw, th) = Imaging.ThumbnailSize(w, h, maxWidth, maxHeight);
            if (DecodeScaled(path, w, h, tw, th) is not { } image) return null;

            var flat = Imaging.OnWhite(ToPixelBuffer(image));
            var result = BitmapSource.Create(flat.Width, flat.Height, 96, 96, PixelFormats.Bgr32, null, flat.Bgra, flat.Width * 4);
            result.Freeze();
            return result;
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            ClearFallbackMemory();
        }
    }
}
