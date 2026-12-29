using MangaToolkit.Editor;

namespace MangaToolkit.Tests;

/// <summary>Expected values were produced by Pillow 13 (and checked on thousands of random images).</summary>
public sealed class ImagingTests
{
    private static byte[] Bytes(params int[] v) => v.Select(x => (byte)x).ToArray();

    [Fact]
    public void Grey_conversion_matches_pillow_and_ignores_alpha()
    {
        // red (opaque), green (half transparent), blue (fully transparent), in B, G, R, A order
        var image = new PixelBuffer(3, 1, Bytes(0, 0, 255, 255, 0, 255, 0, 128, 255, 0, 0, 0));
        Assert.Equal(Bytes(76, 150, 29), Imaging.ToGray(image));
    }

    [Fact]
    public void A_pixel_buffer_must_match_its_size()
    {
        Assert.Throws<ArgumentException>(() => new PixelBuffer(2, 2, new byte[15]));
    }

    [Fact]
    public void Box_resize_averages_the_covered_pixels()
    {
        var g4 = Bytes(0, 10, 20, 30, 40, 50, 60, 70, 80, 90, 100, 110, 120, 130, 140, 150);
        Assert.Equal(Bytes(25, 45, 105, 125), Imaging.ResizeBox(g4, 4, 4, 2, 2));

        var g5 = Bytes(0, 50, 100, 150, 200, 10, 60, 110, 160, 210, 20, 70, 120, 170, 220);       // 5x3: uneven boxes
        Assert.Equal(Bytes(55, 180, 70, 195), Imaging.ResizeBox(g5, 5, 3, 2, 2));
        Assert.Equal(Bytes(0, 0, 50, 50, 100, 100, 150, 150, 200, 200, 0, 0), Imaging.ResizeBox(g5, 5, 3, 10, 6).Take(12).ToArray());   // enlarging repeats pixels
        Assert.Equal(g4, Imaging.ResizeBox(g4, 4, 4, 4, 4));                                      // same size: nothing changes
    }

    [Fact]
    public void A_tall_narrow_image_is_reduced_vertically_first_like_pillow()
    {
        var tall = Enumerable.Range(0, 120).Select(i => (byte)((i / 3 * 6 + i % 3 * 20) % 256)).ToArray();    // 3 x 40
        Assert.Equal(Bytes(37, 67, 97, 127, 157, 187, 217, 145), Imaging.ResizeBox(tall, 3, 40, 2, 4));
    }

    [Fact]
    public void A_flat_page_has_no_variation_and_a_gradient_has_a_direction()
    {
        var flat = Enumerable.Repeat((byte)128, 2500).ToArray();
        Assert.Equal((0.0, 0UL), Imaging.Analyze(flat, 50, 50));

        var rising = Enumerable.Range(0, 64 * 48).Select(i => (byte)(i % 64 * 4 % 256)).ToArray();
        var (std, hash) = Imaging.Analyze(rising, 64, 48);
        Assert.Equal(73.86474125047755, std, 9);
        Assert.Equal(0UL, hash);                                                      // never brighter than the right neighbour

        var falling = rising.Select(v => (byte)(255 - v)).ToArray();
        var (std2, hash2) = Imaging.Analyze(falling, 64, 48);
        Assert.Equal(73.86474125047755, std2, 9);
        Assert.Equal(ulong.MaxValue, hash2);
    }

    [Fact]
    public void A_checkerboard_has_the_expected_hash()
    {
        var board = Enumerable.Range(0, 64 * 64).Select(i => (byte)((i % 64 / 8 + i / 64 / 8) % 2 == 1 ? 255 : 0)).ToArray();
        var (std, hash) = Imaging.Analyze(board, 64, 64);
        Assert.Equal(127.5, std, 9);
        Assert.Equal(6531726500807662245UL, hash);
    }

    [Fact]
    public void Analysing_a_buffer_converts_it_to_grey_first()
    {
        var bgra = new byte[10 * 10 * 4];
        for (var i = 0; i < bgra.Length; i += 4) (bgra[i], bgra[i + 1], bgra[i + 2], bgra[i + 3]) = (200, 200, 200, 255);
        Assert.Equal((0.0, 0UL), Imaging.Analyze(new PixelBuffer(10, 10, bgra)));
    }

    [Theory]                                          // sizes from Image.thumbnail
    [InlineData(1000, 1500, 200, 284, 189, 284)]
    [InlineData(1000, 1500, 2000, 3000, 1000, 1500)]   // never enlarged
    [InlineData(1500, 1000, 200, 284, 200, 133)]
    [InlineData(100, 100, 50, 70, 50, 50)]
    [InlineData(3, 1000, 100, 142, 1, 142)]
    [InlineData(1, 1, 5, 5, 1, 1)]
    [InlineData(4000, 10, 100, 142, 100, 1)]
    [InlineData(640, 480, 200, 284, 200, 150)]
    [InlineData(1, 5000, 50, 50, 1, 50)]
    public void Thumbnail_sizes(int w, int h, int maxW, int maxH, int expectedW, int expectedH)
    {
        Assert.Equal((expectedW, expectedH), Imaging.ThumbnailSize(w, h, maxW, maxH));
    }

    [Fact]
    public void Transparent_pixels_are_flattened_onto_white()
    {
        var image = new PixelBuffer(3, 1, Bytes(0, 0, 0, 255, 0, 0, 0, 0, 100, 100, 100, 128));   // opaque black, clear, half-transparent grey
        var flat = Imaging.OnWhite(image).Bgra;
        Assert.Equal(Bytes(0, 0, 0, 255, 255, 255, 255, 255, 177, 177, 177, 255), flat);
    }

    [Theory]
    [InlineData(100, 150, 100, 150)]              // small page: decoded at full size
    [InlineData(320, 480, 160, 240)]              // can be halved and keep both sides >= 160
    [InlineData(1000, 1400, 250, 350)]            // reduced by 4: by 8 the width would drop below 160
    [InlineData(4000, 6000, 500, 750)]
    [InlineData(2000, 3000, 250, 375)]
    [InlineData(161, 243, 161, 243)]
    public void Large_pages_are_analysed_from_a_reduced_decode(int w, int h, int expectedW, int expectedH)
    {
        Assert.Equal((expectedW, expectedH), Imaging.AnalysisSize(w, h));
    }
}
