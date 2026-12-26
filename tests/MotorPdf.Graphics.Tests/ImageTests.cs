using MotorPdf.Graphics.Color;
using static MotorPdf.Graphics.Tests.Pdf;
using static MotorPdf.Graphics.Tests.TestKit;

namespace MotorPdf.Graphics.Tests;

public class ImageTests
{
    private static DecodedImage Img(int w, int h, int comps, int bpc, params byte[] samples) =>
        new() { Width = w, Height = h, Components = comps, BitsPerComponent = bpc, Samples = samples };

    private static ImageToDraw Draw(DecodedImage img, IColorSpace? space, double[]? decode = null, bool interpolate = false,
        SolidPaint? stencilPaint = null, DecodedImage? softMask = null, DecodedImage? stencilMask = null, int[]? colorKey = null,
        double[]? softMaskDecode = null, double[]? stencilMaskDecode = null, double[]? matte = null) =>
        new(img, space, decode, interpolate, stencilPaint, softMask, stencilMask, colorKey, softMaskDecode, stencilMaskDecode, matte);

    /// <summary>The unit square onto the rectangle (x, y, w, h) of the page, image top row at the top.</summary>
    private static Matrix Box(double x, double y, double w, double h) => new(w, 0, 0, -h, x, y + h);

    private static PageDevice Paint(int w, int h, ImageToDraw image, Matrix? m = null, double alpha = 1, bool transparent = true)
    {
        var d = new PageDevice(w, h, transparent);
        d.DrawImage(image, m ?? Box(0, 0, w, h), new Compositing(alpha, BlendMode.Normal), null);
        return d;
    }

    private static byte[] Px(PageDevice d, int x, int y)
    {
        var rgba = d.GetRgba();
        int o = (y * d.Width + x) * 4;
        return rgba[o..(o + 4)];
    }

    private static void Close(byte[] expected, byte[] actual, int tolerance = 1)
    {
        Assert.Equal(expected.Length, actual.Length);
        for (int i = 0; i < expected.Length; i++)
            Assert.True(Math.Abs(expected[i] - actual[i]) <= tolerance, $"[{string.Join(",", expected)}] vs [{string.Join(",", actual)}]");
    }

    private static IColorSpace Space(PdfObject o) => new GraphicsFactory().CreateColorSpace(o, new FakeResolver());

    [Fact]
    public void Rgb_pixels_land_where_they_belong()
    {
        var img = Img(2, 2, 3, 8, 255, 0, 0, 0, 255, 0, 0, 0, 255, 255, 255, 255);
        var d = Paint(2, 2, Draw(img, DeviceRgb.Instance));
        Assert.Equal([255, 0, 0, 255], Px(d, 0, 0));
        Assert.Equal([0, 255, 0, 255], Px(d, 1, 0));
        Assert.Equal([0, 0, 255, 255], Px(d, 0, 1));
        Assert.Equal([255, 255, 255, 255], Px(d, 1, 1));
    }

    [Fact]
    public void A_flipped_matrix_flips_the_image()
    {
        var img = Img(2, 1, 1, 8, 0, 255);
        // u goes right to left.
        var d = Paint(2, 1, Draw(img, DeviceGray.Instance), new Matrix(-2, 0, 0, -1, 2, 1));
        Assert.Equal([255, 255, 255, 255], Px(d, 0, 0));
        Assert.Equal([0, 0, 0, 255], Px(d, 1, 0));
    }

    [Fact]
    public void One_bit_gray_with_an_inverted_decode()
    {
        var img = Img(8, 1, 1, 1, 0b1010_0000);
        var plain = Paint(8, 1, Draw(img, DeviceGray.Instance));
        var inverted = Paint(8, 1, Draw(img, DeviceGray.Instance, decode: [1, 0]));
        Assert.Equal(255, Px(plain, 0, 0)[0]);
        Assert.Equal(0, Px(plain, 1, 0)[0]);
        Assert.Equal(0, Px(inverted, 0, 0)[0]);
        Assert.Equal(255, Px(inverted, 1, 0)[0]);
        Assert.Equal(255, Px(inverted, 7, 0)[0]);
    }

    [Fact]
    public void Indexed_images_read_their_palette()
    {
        var space = Space(A(N("Indexed"), N("DeviceRGB"), I(2), S(255, 0, 0, 0, 255, 0, 0, 0, 255)));
        var img = Img(4, 1, 1, 4, 0x01, 0x25); // 0, 1, 2, then 5 beyond hival
        var d = Paint(4, 1, Draw(img, space));
        Assert.Equal([255, 0, 0, 255], Px(d, 0, 0));
        Assert.Equal([0, 255, 0, 255], Px(d, 1, 0));
        Assert.Equal([0, 0, 255, 255], Px(d, 2, 0));
        Assert.Equal([0, 0, 255, 255], Px(d, 3, 0)); // clamped to hival
    }

    [Fact]
    public void Sixteen_bit_samples()
    {
        var img = Img(2, 1, 1, 16, 0xFF, 0xFF, 0x80, 0x00);
        var d = Paint(2, 1, Draw(img, DeviceGray.Instance));
        Assert.Equal(255, Px(d, 0, 0)[0]);
        Assert.Equal(128, Px(d, 1, 0)[0]);
    }

    [Fact]
    public void Cmyk_images_use_the_cmyk_conversion()
    {
        var img = Img(1, 1, 4, 8, 255, 0, 0, 0);
        Close([0, 185, 242, 255], Px(Paint(1, 1, Draw(img, DeviceCmyk.Instance)), 0, 0));
    }

    [Fact]
    public void Separation_images_go_through_the_tint_transform()
    {
        // Tint t gives RGB (1, 1 - t, 1 - t): a red ink.
        var tint = D(("FunctionType", I(2)), ("Domain", A(I(0), I(1))), ("C0", A(I(1), I(1), I(1))), ("C1", A(I(1), I(0), I(0))), ("N", I(1)));
        var space = Space(A(N("Separation"), N("Red"), N("DeviceRGB"), tint));
        var img = Img(2, 1, 1, 8, 0, 255);
        var d = Paint(2, 1, Draw(img, space));
        Assert.Equal([255, 255, 255, 255], Px(d, 0, 0));
        Assert.Equal([255, 0, 0, 255], Px(d, 1, 0));
    }

    [Fact]
    public void Images_in_none_colorants_paint_nothing()
    {
        var space = Space(A(N("Separation"), N("None"), N("DeviceGray"), PdfNull.Instance));
        var d = Paint(2, 1, Draw(Img(2, 1, 1, 8, 0, 255), space));
        Assert.Equal(0, Area(d));
    }

    [Fact]
    public void Samples_that_do_not_match_the_space_use_the_device_space_of_their_count()
    {
        var img = Img(1, 1, 1, 8, 128);
        Assert.Equal([128, 128, 128, 255], Px(Paint(1, 1, Draw(img, DeviceRgb.Instance)), 0, 0));
    }

    [Fact]
    public void The_codec_colour_hint_wins()
    {
        var img = new DecodedImage { Width = 1, Height = 1, Components = 4, BitsPerComponent = 8, Samples = [255, 0, 0, 0], ColorHint = ImageColorHint.Cmyk };
        Close([0, 185, 242, 255], Px(Paint(1, 1, Draw(img, DeviceRgb.Instance)), 0, 0));
    }

    [Fact]
    public void A_lab_hint_uses_the_codec_white_point_and_range()
    {
        double[] white = [0.9505, 1, 1.089], range = [-60, 90, -40, 140];
        byte[] samples = [200, 30, 220];
        var hinted = new DecodedImage
        {
            Width = 1, Height = 1, Components = 3, BitsPerComponent = 8, Samples = samples,
            ColorHint = ImageColorHint.Lab, LabWhitePoint = white, LabRange = range,
        };
        var expected = Px(Paint(1, 1, Draw(Img(1, 1, 3, 8, samples), new LabSpace(white, range))), 0, 0);
        Assert.Equal(expected, Px(Paint(1, 1, Draw(hinted, DeviceRgb.Instance)), 0, 0));
        Assert.NotEqual(expected, Px(Paint(1, 1, Draw(Img(1, 1, 3, 8, samples), new LabSpace(white, [-128, 127, -128, 127]))), 0, 0));
    }

    [Fact]
    public void Short_data_reads_as_zero_and_does_not_throw()
    {
        var img = Img(2, 2, 1, 8, 255);
        var d = Paint(2, 2, Draw(img, DeviceGray.Instance));
        Assert.Equal(255, Px(d, 0, 0)[0]);
        Assert.Equal(0, Px(d, 1, 1)[0]);
        Assert.Equal(4, Area(d), 3);
    }

    [Fact]
    public void Stencil_masks_paint_the_fill_colour_where_the_sample_is_0()
    {
        var red = new SolidPaint(DeviceRgb.Instance, [1, 0, 0]);
        var img = Img(2, 1, 1, 1, 0b0100_0000);
        var d = Paint(2, 1, Draw(img, null, stencilPaint: red));
        Assert.Equal([255, 0, 0, 255], Px(d, 0, 0));
        Assert.Equal(0, Px(d, 1, 0)[3]);

        var swapped = Paint(2, 1, Draw(img, null, decode: [1, 0], stencilPaint: red));
        Assert.Equal(0, Px(swapped, 0, 0)[3]);
        Assert.Equal([255, 0, 0, 255], Px(swapped, 1, 0));
    }

    [Fact]
    public void Colour_key_masks_hide_pixels_inside_every_range()
    {
        var img = Img(3, 1, 3, 8, 250, 250, 250, 250, 0, 250, 10, 10, 10);
        var d = Paint(3, 1, Draw(img, DeviceRgb.Instance, colorKey: [240, 255, 240, 255, 240, 255]));
        Assert.Equal(0, Px(d, 0, 0)[3]);
        Assert.Equal([250, 0, 250, 255], Px(d, 1, 0));
        Assert.Equal(255, Px(d, 2, 0)[3]);
    }

    [Fact]
    public void A_mask_image_hides_where_its_sample_is_1()
    {
        var img = Img(2, 1, 1, 8, 0, 0);
        var mask = Img(2, 1, 1, 1, 0b0100_0000);
        var d = Paint(2, 1, Draw(img, DeviceGray.Instance, stencilMask: mask));
        Assert.Equal(255, Px(d, 0, 0)[3]);
        Assert.Equal(0, Px(d, 1, 0)[3]);
    }

    [Fact]
    public void A_finer_mask_is_averaged_over_each_image_pixel()
    {
        var img = Img(1, 1, 1, 8, 0);
        var mask = Img(2, 2, 1, 1, 0b0100_0000, 0b1000_0000); // half the samples are 1
        var d = Paint(1, 1, Draw(img, DeviceGray.Instance, stencilMask: mask));
        Assert.InRange(Px(d, 0, 0)[3], 126, 129);
    }

    [Fact]
    public void A_finer_mask_keeps_its_sharp_edges_when_the_image_is_drawn_large()
    {
        // One black image pixel under a 4 x 4 mask whose left half is 1 (hidden): drawn on 4 x 4 pixels, the left
        // half stays clear and the right half fully black, instead of a half-transparent gray everywhere.
        var img = Img(1, 1, 1, 8, 0);
        byte row = 0b1100_0000;
        var mask = Img(4, 4, 1, 1, row, row, row, row);
        var d = Paint(4, 4, Draw(img, DeviceGray.Instance, stencilMask: mask));
        for (int y = 0; y < 4; y++)
        {
            Assert.Equal(0, Px(d, 1, y)[3]);
            Assert.Equal([0, 0, 0, 255], Px(d, 2, y));
        }
    }

    [Fact]
    public void A_stencil_filled_with_a_shading_paints_the_shading_where_the_mask_paints()
    {
        // A gray ramp from x = 0 (black) to x = 10 (white), through a mask that paints its left half only.
        static PdfArray Nums(params double[] v) => A([.. v.Select(x => (PdfObject)R(x))]);
        var ramp = D(("FunctionType", I(2)), ("Domain", Nums(0, 1)), ("C0", Nums(0)), ("C1", Nums(1)), ("N", I(1)));
        var shading = new GraphicsFactory().CreateShading(D(("ShadingType", I(2)), ("ColorSpace", N("DeviceGray")),
            ("Coords", Nums(0, 0, 10, 0)), ("Function", ramp)), new FakeResolver());
        var mask = Img(10, 1, 1, 1, 0b0000_0111, 0b1100_0000); // samples 0 for the first five pixels
        var draw = Draw(mask, null) with { StencilPattern = new ShadingPaint(shading, Matrix.Identity) };
        var d = Paint(10, 1, draw);
        for (int x = 0; x < 5; x++)
        {
            var px = Px(d, x, 0);
            Assert.Equal(255, px[3]);
            Assert.InRange(px[0], (x + 0.5) * 25.5 - 3, (x + 0.5) * 25.5 + 3);
        }

        for (int x = 5; x < 10; x++) Assert.Equal(0, Px(d, x, 0)[3]);
    }

    [Fact]
    public void Soft_masks_give_the_alpha()
    {
        var img = Img(2, 1, 3, 8, 255, 0, 0, 255, 0, 0);
        var soft = Img(2, 1, 1, 8, 255, 64);
        var d = Paint(2, 1, Draw(img, DeviceRgb.Instance, softMask: soft));
        Assert.Equal([255, 0, 0, 255], Px(d, 0, 0));
        Close([255, 0, 0, 64], Px(d, 1, 0));
    }

    [Fact]
    public void A_soft_mask_wins_over_the_codec_alpha()
    {
        var own = new DecodedImage { Width = 1, Height = 1, Components = 1, BitsPerComponent = 8, Samples = [0], Alpha = [0] };
        Assert.Equal(0, Px(Paint(1, 1, Draw(own, DeviceGray.Instance)), 0, 0)[3]);
        var d = Paint(1, 1, Draw(own, DeviceGray.Instance, softMask: Img(1, 1, 1, 8, 200)));
        Assert.Equal(200, Px(d, 0, 0)[3]);
    }

    [Fact]
    public void Constant_alpha_and_page_background()
    {
        var img = Img(1, 1, 1, 8, 0);
        var d = Paint(1, 1, Draw(img, DeviceGray.Instance), alpha: 0.5, transparent: false);
        Close([128, 128, 128, 255], Px(d, 0, 0));
    }

    [Fact]
    public void Enlarged_images_keep_sharp_pixels_unless_they_ask_to_interpolate()
    {
        var img = Img(2, 1, 1, 8, 0, 255);
        var sharp = Paint(8, 1, Draw(img, DeviceGray.Instance));
        for (int x = 0; x < 8; x++) Assert.Equal(x < 4 ? 0 : 255, Px(sharp, x, 0)[0]);

        var smooth = Paint(8, 1, Draw(img, DeviceGray.Instance, interpolate: true));
        Assert.Equal(0, Px(smooth, 0, 0)[0]);
        Assert.Equal(255, Px(smooth, 7, 0)[0]);
        Assert.InRange(Px(smooth, 3, 0)[0], 60, 128);
        Assert.InRange(Px(smooth, 4, 0)[0], 128, 195);
        for (int x = 1; x < 8; x++) Assert.True(Px(smooth, x, 0)[0] >= Px(smooth, x - 1, 0)[0]);
    }

    [Fact]
    public void Reduced_images_average_their_pixels()
    {
        // A 16 x 16 checkerboard drawn on 2 x 2 pixels: gray, not a random black or white.
        var samples = new byte[16 * 16];
        for (int y = 0; y < 16; y++)
        for (int x = 0; x < 16; x++)
            samples[y * 16 + x] = (byte)((x + y) % 2 == 0 ? 0 : 255);
        var d = Paint(2, 2, Draw(Img(16, 16, 1, 8, samples), DeviceGray.Instance));
        for (int y = 0; y < 2; y++)
        for (int x = 0; x < 2; x++)
            Assert.InRange(Px(d, x, y)[0], 120, 135);
    }

    [Fact]
    public void Images_drawn_between_half_and_full_size_average_their_pixels()
    {
        // A 20 x 20 checkerboard drawn on 14 x 14 pixels (0.7): every pixel is near gray. Bilinear sampling alone
        // would read close to one black or one white sample in some of them.
        var samples = new byte[20 * 20];
        for (int y = 0; y < 20; y++)
        for (int x = 0; x < 20; x++)
            samples[y * 20 + x] = (byte)((x + y) % 2 == 0 ? 0 : 255);
        var d = Paint(14, 14, Draw(Img(20, 20, 1, 8, samples), DeviceGray.Instance));
        for (int y = 0; y < 14; y++)
        for (int x = 0; x < 14; x++)
            Assert.InRange(Px(d, x, y)[0], 98, 158);
    }

    [Theory]
    [InlineData(false, false, true)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    public void Upright_images_land_on_whole_pixels_flipped_or_not(bool flipX, bool flipY, bool opaque)
    {
        // From x 0.3 to 2.4 and y 0.6 to 1.7. Opaque, it grows to every pixel it touches: x 0 to 3, y 0 to 2. Half
        // transparent, its edges round to the nearest border: x 0 to 2, y 1 to 2. Every pixel inside is fully covered.
        var (x0, x1, y0, y1) = (0.3, 2.4, 0.6, 1.7);
        if (flipX) (x0, x1) = (x1, x0);
        if (flipY) (y0, y1) = (y1, y0);
        var d = Paint(4, 3, Draw(Img(1, 1, 1, 8, 0), DeviceGray.Instance), new Matrix(x1 - x0, 0, 0, y0 - y1, x0, y1),
            alpha: opaque ? 1 : 0.5);
        for (int y = 0; y < 3; y++)
        for (int x = 0; x < 4; x++)
        {
            bool inside = opaque ? x < 3 && y < 2 : x < 2 && y == 1;
            Assert.Equal(inside ? opaque ? 255 : 128 : 0, Px(d, x, y)[3]);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Upright_images_keep_their_orientation_on_whole_pixels(bool flipX)
    {
        // A black and white pair from x 0.4 to 2.4, grown to the three pixels it touches: black first unless flipped.
        var img = Img(2, 1, 1, 8, 0, 255);
        var m = flipX ? new Matrix(-2, 0, 0, -1, 2.4, 1) : new Matrix(2, 0, 0, -1, 0.4, 1);
        var d = Paint(4, 1, Draw(img, DeviceGray.Instance), m);
        Assert.Equal(flipX ? 255 : 0, Px(d, 0, 0)[0]);
        Assert.Equal(flipX ? 0 : 255, Px(d, 2, 0)[0]);
        for (int x = 0; x < 3; x++) Assert.Equal(255, Px(d, x, 0)[3]);
        Assert.Equal(0, Px(d, 3, 0)[3]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Images_turned_a_quarter_land_on_whole_pixels_in_their_orientation(bool otherWay)
    {
        // A black and white pair whose width runs down the page from y 0.4 to 2.4, between x 0.3 and 1.3: it grows to
        // columns 0 and 1 and rows 0 to 2, black on top unless turned the other way.
        var img = Img(2, 1, 1, 8, 0, 255);
        var m = otherWay ? new Matrix(0, -2, 1, 0, 0.3, 2.4) : new Matrix(0, 2, 1, 0, 0.3, 0.4);
        var d = Paint(3, 4, Draw(img, DeviceGray.Instance), m);
        Assert.Equal(otherWay ? 255 : 0, Px(d, 0, 0)[0]);
        Assert.Equal(otherWay ? 0 : 255, Px(d, 0, 2)[0]);
        for (int y = 0; y < 4; y++)
        for (int x = 0; x < 3; x++)
            Assert.Equal(x < 2 && y < 3 ? 255 : 0, Px(d, x, y)[3]);
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 1)]
    [InlineData(true, 0.5)]
    [InlineData(false, 0.5)]
    public void Images_thinner_than_a_pixel_still_cover_one(bool antialiasing, double alpha)
    {
        // 0.3 wide and 0.2 high, inside pixel (1, 1) with no border to round to: that pixel, fully covered, and no other.
        var d = new PageDevice(3, 3, true) { Antialiasing = antialiasing };
        d.DrawImage(Draw(Img(1, 1, 1, 8, 0), DeviceGray.Instance), Box(1.1, 1.1, 0.3, 0.2), new Compositing(alpha, BlendMode.Normal), null);
        Assert.Equal(alpha, Area(d), 2);
        Assert.Equal(alpha == 1 ? 255 : 128, Px(d, 1, 1)[3]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Images_that_touch_off_the_grid_leave_no_seam_and_no_overlap(bool antialiasing)
    {
        // Two half transparent images meeting at x 1.6: a seam would leave a pixel lighter and an overlap darker.
        var d = new PageDevice(4, 1, true) { Antialiasing = antialiasing };
        var image = Draw(Img(1, 1, 1, 8, 0), DeviceGray.Instance);
        var half = new Compositing(0.5, BlendMode.Normal);
        d.DrawImage(image, Box(0.6, 0, 1.0, 1), half, null);
        d.DrawImage(image, Box(1.6, 0, 1.5, 1), half, null);
        Assert.Equal(0, Px(d, 0, 0)[3]);
        Assert.InRange(Px(d, 1, 0)[3], 127, 128);
        Assert.InRange(Px(d, 2, 0)[3], 127, 128);
        Assert.Equal(0, Px(d, 3, 0)[3]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Opaque_images_that_touch_off_the_grid_leave_no_seam(bool antialiasing)
    {
        // Black from 0.6 to 1.6, then gray from 1.6 to 3.1: both grow onto pixel 1, and the gray painted last covers it.
        var d = new PageDevice(5, 1, true) { Antialiasing = antialiasing };
        d.DrawImage(Draw(Img(1, 1, 1, 8, 0), DeviceGray.Instance), Box(0.6, 0, 1.0, 1), Compositing.Normal, null);
        d.DrawImage(Draw(Img(1, 1, 1, 8, 128), DeviceGray.Instance), Box(1.6, 0, 1.5, 1), Compositing.Normal, null);
        Assert.Equal([0, 0, 0, 255], Px(d, 0, 0));
        for (int x = 1; x < 4; x++) Assert.Equal([128, 128, 128, 255], Px(d, x, 0));
        Assert.Equal(0, Px(d, 4, 0)[3]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_opaque_image_next_to_a_transparent_one_leaves_no_seam_and_no_overlap(bool opaqueFirst)
    {
        // Meeting at x 1.6, the opaque one grows and the half transparent one rounds. Opaque first, they meet on a border
        // (the half transparent one starts at 2). Half transparent first, the opaque one grows over its only pixel.
        var d = new PageDevice(5, 1, true);
        var image = Draw(Img(1, 1, 1, 8, 0), DeviceGray.Instance);
        var (first, second) = opaqueFirst
            ? (Compositing.Normal, new Compositing(0.5, BlendMode.Normal))
            : (new Compositing(0.5, BlendMode.Normal), Compositing.Normal);
        d.DrawImage(image, Box(0.6, 0, 1.0, 1), first, null);
        d.DrawImage(image, Box(1.6, 0, 1.5, 1), second, null);
        int[] expected = opaqueFirst ? [255, 255, 128, 0, 0] : [0, 255, 255, 255, 0];
        for (int x = 0; x < 5; x++) Assert.InRange(Px(d, x, 0)[3], expected[x] - 1, expected[x]);
    }

    [Fact]
    public void Rotated_edges_off_the_pixel_grid_stay_antialiased()
    {
        // A slight skew is not upright, so its edges keep their partial coverage.
        var d = Paint(4, 1, Draw(Img(1, 1, 1, 8, 0), DeviceGray.Instance), new Matrix(2, 0, 0.001, -1, 0.5, 1));
        Assert.InRange(Px(d, 0, 0)[3], 120, 135);
        Assert.InRange(Px(d, 2, 0)[3], 120, 135);
    }

    [Fact]
    public void An_image_and_its_soft_mask_land_on_the_same_whole_pixels()
    {
        // Three pixels, black, gray and white, from x 0.4 to 2.4 with a mask that hides the white one. Both grow to
        // pixels 0 to 2 with the same box, so each image pixel keeps its own mask value and nothing is shifted.
        var image = Draw(Img(3, 1, 1, 8, 0, 128, 255), DeviceGray.Instance, softMask: Img(3, 1, 1, 8, 255, 255, 0));
        var d = Paint(4, 1, image, Box(0.4, 0, 2.0, 1));
        Assert.Equal([0, 0, 0, 255], Px(d, 0, 0));
        Assert.InRange(Px(d, 1, 0)[0], 126, 130);
        Assert.Equal(255, Px(d, 1, 0)[3]);
        Assert.Equal(0, Px(d, 2, 0)[3]);
        Assert.Equal(0, Px(d, 3, 0)[3]);
    }

    [Fact]
    public void Images_with_an_opaque_soft_mask_that_touch_off_the_grid_leave_no_seam()
    {
        // Meeting at x 1.6, both grow onto pixel 1 like opaque images, and the second covers it.
        var d = new PageDevice(5, 1, true);
        var image = Draw(Img(1, 1, 1, 8, 0), DeviceGray.Instance, softMask: Img(1, 1, 1, 8, 255));
        d.DrawImage(image, Box(0.6, 0, 1.0, 1), Compositing.Normal, null);
        d.DrawImage(image, Box(1.6, 0, 1.5, 1), Compositing.Normal, null);
        for (int x = 0; x < 4; x++) Assert.Equal(255, Px(d, x, 0)[3]);
        Assert.Equal(0, Px(d, 4, 0)[3]);
    }

    [Fact]
    public void An_image_with_a_soft_mask_thinner_than_a_pixel_still_covers_one()
    {
        // 0.3 wide and 0.2 high inside pixel (1, 1), with an opaque mask: that pixel in full, not pale.
        var image = Draw(Img(1, 1, 1, 8, 0), DeviceGray.Instance, softMask: Img(1, 1, 1, 8, 255));
        var d = Paint(3, 3, image, Box(1.1, 1.1, 0.3, 0.2));
        Assert.Equal(255, Px(d, 1, 1)[3]);
        Assert.Equal(1, Area(d), 2);
    }

    [Fact]
    public void Images_with_a_half_transparent_soft_mask_that_touch_off_the_grid_paint_the_shared_pixel_twice()
    {
        // Known limitation: the mask is not known to be partial before painting, so both grow like opaque images (as in
        // MuPDF) and the pixel they share gets 0.5 and then 0.5 of the rest, darker than its neighbours.
        var d = new PageDevice(5, 1, true);
        var image = Draw(Img(1, 1, 1, 8, 0), DeviceGray.Instance, softMask: Img(1, 1, 1, 8, 128));
        d.DrawImage(image, Box(0.6, 0, 1.0, 1), Compositing.Normal, null);
        d.DrawImage(image, Box(1.6, 0, 1.5, 1), Compositing.Normal, null);
        Assert.InRange(Px(d, 0, 0)[3], 126, 130);
        Assert.InRange(Px(d, 1, 0)[3], 189, 195);
        Assert.InRange(Px(d, 2, 0)[3], 126, 130);
        Assert.Equal(0, Px(d, 4, 0)[3]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_images_and_stencils_of_a_glyph_keep_their_edges_off_the_grid(bool stencil)
    {
        // Half a pixel on each side of x 1: whatever a Type3 glyph draws is not moved onto whole pixels.
        var black = new SolidPaint(DeviceGray.Instance, [0]);
        var image = stencil ? Draw(Img(1, 1, 1, 1, 0), null, stencilPaint: black) : Draw(Img(1, 1, 1, 8, 0), DeviceGray.Instance);
        var d = Paint(3, 1, image with { InGlyph = true }, Box(0.5, 0, 1, 1));
        Assert.InRange(Px(d, 0, 0)[3], 120, 135);
        Assert.InRange(Px(d, 1, 0)[3], 120, 135);
        Assert.Equal(0, Px(d, 2, 0)[3]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Stencils_land_on_whole_pixels(bool antialiasing)
    {
        // Half a pixel on each side of x 1: an opaque stencil grows to both pixels it touches.
        var black = new SolidPaint(DeviceGray.Instance, [0]);
        var d = new PageDevice(3, 1, true) { Antialiasing = antialiasing };
        d.DrawImage(Draw(Img(1, 1, 1, 1, 0), null, stencilPaint: black), Box(0.5, 0, 1, 1), Compositing.Normal, null);
        Assert.Equal(255, Px(d, 0, 0)[3]);
        Assert.Equal(255, Px(d, 1, 0)[3]);
        Assert.Equal(0, Px(d, 2, 0)[3]);
    }

    [Fact]
    public void A_stencil_thinner_than_a_pixel_is_painted_in_full()
    {
        // A line 0.48 high across the page, inside row 1: the row is painted solid, not at half strength.
        var black = new SolidPaint(DeviceGray.Instance, [0]);
        var d = Paint(3, 3, Draw(Img(1, 1, 1, 1, 0), null, stencilPaint: black), Box(0, 1.1, 3, 0.48));
        for (int x = 0; x < 3; x++)
        {
            Assert.Equal(0, Px(d, x, 0)[3]);
            Assert.Equal(255, Px(d, x, 1)[3]);
            Assert.Equal(0, Px(d, x, 2)[3]);
        }
    }

    [Fact]
    public void A_reduced_stencil_keeps_the_outline_of_its_whole_pixels()
    {
        // A 4 by 4 stencil whose left half paints, drawn 2.5 wide from x 0.25: it grows to pixels 0 to 2, so its left
        // half covers pixel 0 in full and half of pixel 1, where exact area would leave pixel 0 three quarters covered.
        var black = new SolidPaint(DeviceGray.Instance, [0]);
        byte[] rows = [0b00111111, 0b00111111, 0b00111111, 0b00111111];
        var d = Paint(3, 1, Draw(Img(4, 4, 1, 1, rows), null, stencilPaint: black), Box(0.25, 0, 2.5, 1));
        Assert.Equal(255, Px(d, 0, 0)[3]);
        Assert.InRange(Px(d, 1, 0)[3], 110, 145);
        Assert.Equal(0, Px(d, 2, 0)[3]);
    }

    [Fact]
    public void Rotated_images_follow_the_matrix()
    {
        // A quarter turn: image u runs down the page, v runs right.
        var img = Img(2, 1, 1, 8, 0, 255);
        var d = Paint(1, 2, Draw(img, DeviceGray.Instance), new Matrix(0, 2, 1, 0, 0, 0));
        Assert.Equal(0, Px(d, 0, 0)[0]);
        Assert.Equal(255, Px(d, 0, 1)[0]);
    }

    [Fact]
    public void The_clip_applies()
    {
        var d = new PageDevice(4, 1, true);
        d.Clip(Rect(0, 0, 2, 1), FillRule.NonZero);
        d.DrawImage(Draw(Img(1, 1, 1, 8, 0), DeviceGray.Instance), Box(0, 0, 4, 1), Compositing.Normal, null);
        Assert.Equal(2, Area(d), 3);
    }

    [Fact]
    public void Degenerate_input_draws_nothing()
    {
        var img = Img(1, 1, 1, 8, 0);
        Assert.Equal(0, Area(Paint(2, 2, Draw(img, DeviceGray.Instance), new Matrix(1, 1, 1, 1, 0, 0))));
        Assert.Equal(0, Area(Paint(2, 2, Draw(img, DeviceGray.Instance), new Matrix(double.NaN, 0, 0, 1, 0, 0))));
        Assert.Equal(0, Area(Paint(2, 2, Draw(Img(0, 0, 1, 8), DeviceGray.Instance))));
        Assert.Equal(0, Area(Paint(2, 2, Draw(img, DeviceGray.Instance), Box(10, 10, 1, 1))));
    }

    [Fact]
    public void Mask_images_follow_their_own_decode()
    {
        var img = Img(2, 1, 1, 8, 0, 0);
        var mask = Img(2, 1, 1, 1, 0b0100_0000);
        var d = Paint(2, 1, Draw(img, DeviceGray.Instance, stencilMask: mask, stencilMaskDecode: [1, 0]));
        Assert.Equal(0, Px(d, 0, 0)[3]);
        Assert.Equal(255, Px(d, 1, 0)[3]);

        var soft = Img(2, 1, 1, 8, 255, 64);
        var inverted = Paint(2, 1, Draw(img, DeviceGray.Instance, softMask: soft, softMaskDecode: [1, 0]));
        Assert.Equal(0, Px(inverted, 0, 0)[3]);
        Assert.Equal(191, Px(inverted, 1, 0)[3]);
    }

    [Fact]
    public void A_matte_undoes_the_premultiplication()
    {
        // Pure red at alpha 0.5, premultiplied against a white matte: c' = m + alpha (c - m) = (1, 0.5, 0.5).
        var img = Img(1, 1, 3, 8, 255, 128, 128);
        var soft = Img(1, 1, 1, 8, 128);
        var plain = Paint(1, 1, Draw(img, DeviceRgb.Instance, softMask: soft));
        Close([255, 128, 128, 128], Px(plain, 0, 0));
        var d = Paint(1, 1, Draw(img, DeviceRgb.Instance, softMask: soft, matte: [1, 1, 1]));
        Close([255, 0, 0, 128], Px(d, 0, 0), 2);
    }

    [Fact]
    public void A_matte_in_gray_is_applied_before_the_table()
    {
        // Gray 0 at alpha 0.25 against a black matte stays 0. Gray 0.25 at alpha 0.25 becomes 1.
        var img = Img(2, 1, 1, 8, 0, 64);
        var soft = Img(2, 1, 1, 8, 64, 64);
        var d = Paint(2, 1, Draw(img, DeviceGray.Instance, softMask: soft, matte: [0]));
        Close([0, 0, 0, 64], Px(d, 0, 0));
        Close([255, 255, 255, 64], Px(d, 1, 0), 2);
    }

    [Fact]
    public void A_matte_without_a_soft_mask_or_with_too_few_values_is_ignored()
    {
        var img = Img(1, 1, 3, 8, 255, 128, 128);
        Close([255, 128, 128, 255], Px(Paint(1, 1, Draw(img, DeviceRgb.Instance, matte: [1, 1, 1])), 0, 0));
        var soft = Img(1, 1, 1, 8, 128);
        Close([255, 128, 128, 128], Px(Paint(1, 1, Draw(img, DeviceRgb.Instance, softMask: soft, matte: [1])), 0, 0));
    }
}
