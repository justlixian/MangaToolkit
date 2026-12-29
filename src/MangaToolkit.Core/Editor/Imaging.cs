namespace MangaToolkit.Editor;

/// <summary>Decoded pixels: 8-bit B, G, R, A per pixel, rows top to bottom, not premultiplied (WPF's Bgra32).</summary>
public sealed class PixelBuffer
{
    public PixelBuffer(int width, int height, byte[] bgra)
    {
        if (bgra.Length != width * height * 4) throw new ArgumentException("pixel data does not match the size");
        Width = width;
        Height = height;
        Bgra = bgra;
    }

    public int Width { get; }
    public int Height { get; }
    public byte[] Bgra { get; }
}

/// <summary>
/// The pixel maths of the editor (was the Pillow part of editor/imaging.py): grey conversion, Pillow's box
/// resize, the blank/duplicate measurements, Pillow's thumbnail sizing and the white background for transparent
/// pages. Pure functions on byte arrays, so each one is tested against Pillow itself.
/// </summary>
public static class Imaging
{
    /// <summary>Pillow's convert("L"): ITU-R 601 luma in fixed point; alpha is ignored.</summary>
    public static byte[] ToGray(PixelBuffer image)
    {
        var gray = new byte[image.Width * image.Height];
        var src = image.Bgra;
        for (int i = 0, j = 0; i < gray.Length; i++, j += 4)
            gray[i] = (byte)((src[j + 2] * 19595 + src[j + 1] * 38470 + src[j] * 7471 + 0x8000) >> 16);
        return gray;
    }

    private const int PrecisionBits = 32 - 8 - 2;

    /// <summary>Pillow's box-filter coefficients for one axis: for each output pixel, the first source index, the count and the weights.</summary>
    private static (int[] Starts, int[] Counts, int[][] Weights) BoxCoefficients(int inSize, int outSize)
    {
        var scale = (double)inSize / outSize;
        var filterScale = Math.Max(scale, 1.0);
        var support = 0.5 * filterScale;
        var starts = new int[outSize];
        var counts = new int[outSize];
        var weights = new int[outSize][];
        for (var xx = 0; xx < outSize; xx++)
        {
            var center = (xx + 0.5) * scale;
            var ss = 1.0 / filterScale;
            var xmin = Math.Max((int)(center - support + 0.5), 0);
            var xmax = Math.Min((int)(center + support + 0.5), inSize) - xmin;
            var k = new double[Math.Max(xmax, 0)];
            var total = 0.0;
            for (var x = 0; x < xmax; x++)
            {
                var v = (x + xmin - center + 0.5) * ss;
                k[x] = v > -0.5 && v <= 0.5 ? 1.0 : 0.0;
                total += k[x];
            }
            var fixedPoint = new int[k.Length];
            for (var x = 0; x < k.Length; x++)
            {
                if (total != 0.0) k[x] /= total;
                fixedPoint[x] = k[x] < 0 ? (int)(-0.5 + k[x] * (1 << PrecisionBits)) : (int)(0.5 + k[x] * (1 << PrecisionBits));
            }
            (starts[xx], counts[xx], weights[xx]) = (xmin, xmax, fixedPoint);
        }
        return (starts, counts, weights);
    }

    private static byte Clip8(int v)
    {
        var r = v >> PrecisionBits;
        return (byte)(r < 0 ? 0 : r > 255 ? 255 : r);
    }

    private static byte[] HorizontalPass(byte[] data, int width, int height, int newWidth)
    {
        var (starts, counts, weights) = BoxCoefficients(width, newWidth);
        var result = new byte[newWidth * height];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < newWidth; x++)
            {
                var acc = 1 << (PrecisionBits - 1);
                for (var i = 0; i < counts[x]; i++) acc += data[y * width + starts[x] + i] * weights[x][i];
                result[y * newWidth + x] = Clip8(acc);
            }
        return result;
    }

    private static byte[] VerticalPass(byte[] data, int width, int height, int newHeight)
    {
        var (starts, counts, weights) = BoxCoefficients(height, newHeight);
        var result = new byte[width * newHeight];
        for (var y = 0; y < newHeight; y++)
            for (var x = 0; x < width; x++)
            {
                var acc = 1 << (PrecisionBits - 1);
                for (var i = 0; i < counts[y]; i++) acc += data[(starts[y] + i) * width + x] * weights[y][i];
                result[y * width + x] = Clip8(acc);
            }
        return result;
    }

    /// <summary>
    /// Pillow's resize(size, Image.BOX) on a grey image: two passes with 8-bit rounding in between. Like Pillow, the
    /// vertical pass goes first when the height shrinks by more than twice as many pixels as the width does.
    /// </summary>
    public static byte[] ResizeBox(byte[] src, int width, int height, int newWidth, int newHeight)
    {
        var horizontalFirst = !(height - newHeight > 0 && height - newHeight > (width - newWidth) * 2);
        var data = src;
        if (horizontalFirst)
        {
            if (newWidth != width) data = HorizontalPass(data, width, height, newWidth);
            if (newHeight != height) data = VerticalPass(data, newWidth, height, newHeight);
        }
        else
        {
            if (newHeight != height) data = VerticalPass(data, width, height, newHeight);
            if (newWidth != width) data = HorizontalPass(data, width, newHeight, newWidth);
        }
        return data;
    }

    /// <summary>
    /// Grey-level standard deviation of a 32x32 reduction (low = blank page) and the 64-bit difference hash of a 9x8
    /// reduction (bit set where a pixel is brighter than its right neighbour, first pixel in the top bit).
    /// </summary>
    public static (double Std, ulong Hash) Analyze(byte[] gray, int width, int height)
    {
        var small = ResizeBox(gray, width, height, 32, 32);
        double sum = 0, sum2 = 0;
        foreach (var v in small)
        {
            sum += v;
            sum2 += (double)v * v;
        }
        var count = (double)small.Length;
        var mean = sum / count;
        var std = Math.Sqrt(sum2 / count - mean * mean);

        var px = ResizeBox(gray, width, height, 9, 8);
        ulong bits = 0;
        for (var r = 0; r < 8; r++)
            for (var c = 0; c < 8; c++)
                bits = (bits << 1) | (px[r * 9 + c] > px[r * 9 + c + 1] ? 1UL : 0UL);
        return (std, bits);
    }

    public static (double Std, ulong Hash) Analyze(PixelBuffer image) => Analyze(ToGray(image), image.Width, image.Height);

    /// <summary>The size Pillow's Image.thumbnail((maxW, maxH)) gives: the same aspect ratio, never enlarged.</summary>
    public static (int Width, int Height) ThumbnailSize(int width, int height, int maxWidth, int maxHeight)
    {
        int x = maxWidth, y = maxHeight;
        if (x >= width && y >= height) return (width, height);

        int RoundAspect(double number, Func<int, double> key)
        {
            int floor = (int)Math.Floor(number), ceil = (int)Math.Ceiling(number);
            return Math.Max(key(ceil) < key(floor) ? ceil : floor, 1);        // min() keeps the first of equal keys
        }

        var aspect = (double)width / height;
        if ((double)x / y >= aspect) x = RoundAspect(y * aspect, n => Math.Abs(aspect - (double)n / y));
        else y = RoundAspect(x / aspect, n => n == 0 ? 0 : Math.Abs(aspect - (double)x / n));
        return (x, y);
    }

    /// <summary>The pixels with transparency flattened onto white (what the thumbnails show). Result alpha is opaque.</summary>
    public static PixelBuffer OnWhite(PixelBuffer image)
    {
        var src = image.Bgra;
        var dst = new byte[src.Length];
        for (var i = 0; i < src.Length; i += 4)
        {
            int a = src[i + 3];
            for (var c = 0; c < 3; c++)
                dst[i + c] = a == 255 ? src[i + c] : (byte)((src[i + c] * a + 255 * (255 - a) + 127) / 255);
            dst[i + 3] = 255;
        }
        return new PixelBuffer(image.Width, image.Height, dst);
    }

    /// <summary>
    /// The reduced size to decode a large page at for analysis: the biggest power-of-two reduction (up to 8) that
    /// keeps both sides at least 160 pixels, like Pillow's JPEG draft mode. Small pages are not reduced.
    /// </summary>
    public static (int Width, int Height) AnalysisSize(int width, int height)
    {
        var scale = 1;
        while (scale < 8 && width / (scale * 2) >= 160 && height / (scale * 2) >= 160) scale *= 2;
        return ((width + scale - 1) / scale, (height + scale - 1) / scale);
    }
}
