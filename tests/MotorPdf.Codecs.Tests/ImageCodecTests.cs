using MotorPdf.Codecs.Images.Ccitt;
using MotorPdf.Codecs.Images.Dct;

namespace MotorPdf.Codecs.Tests;

/// <summary>
/// The JPEG and CCITT decoders against files written and decoded by Pillow (libjpeg and libtiff),
/// made by tools/fixtures/codecs.py.
/// </summary>
public class ImageCodecTests
{
    private static readonly PdfDictionary NoImage = PdfDictionary.Empty;

    // ---------------------------------------------------------------- JPEG

    [Theory]
    [InlineData("jpeg_gray", 1)]
    [InlineData("jpeg_444", 3)]
    [InlineData("jpeg_progressive_444", 3)]
    public void Jpeg_without_subsampling_matches_libjpeg(string name, int components)
    {
        var image = DecodeJpeg(name);
        Assert.Equal((37, 23, components, 8), (image.Width, image.Height, image.Components, image.BitsPerComponent));
        var (mean, max) = Difference(image.Samples, Fixture(name + ".raw"));
        // libjpeg uses an integer transform and this decoder a float one: a step or two apart at most.
        Assert.True(max <= 3, $"largest difference {max}, mean {mean:F2}");
    }

    [Theory]
    [InlineData("jpeg_420")]
    [InlineData("jpeg_422")]
    [InlineData("jpeg_progressive")]
    [InlineData("jpeg_restart")]
    public void Subsampled_jpeg_matches_libjpeg(string name)
    {
        var image = DecodeJpeg(name);
        Assert.Equal((37, 23, 3), (image.Width, image.Height, image.Components));
        var (mean, max) = Difference(image.Samples, Fixture(name + ".raw"));
        Assert.True(mean <= 1 && max <= 4, $"largest difference {max}, mean {mean:F2}");
    }

    [Fact]
    public void Adobe_cmyk_jpeg_keeps_the_stored_values()
    {
        // The Adobe segment says transform 0 (plain CMYK). Adobe stores CMYK inverted and libjpeg gives the stored
        // values. Pillow inverts them back, so the stored values are 255 minus what Pillow gives.
        var image = DecodeJpeg("jpeg_cmyk");
        Assert.Equal(4, image.Components);
        var pillow = Fixture("jpeg_cmyk.raw");
        var stored = pillow.Select(b => (byte)(255 - b)).ToArray();
        var (mean, max) = Difference(image.Samples, stored);
        Assert.True(max <= 3, $"largest difference {max}, mean {mean:F2}");
    }

    [Fact]
    public void ColorTransform_0_leaves_YCbCr_when_there_is_no_Adobe_segment()
    {
        var parms = TestResolver.Dict(("ColorTransform", TestResolver.Int(0)));
        var plain = new DctCodec().Decode(Fixture("jpeg_444.jpg"), parms, NoImage, new TestResolver());
        var rgb = DecodeJpeg("jpeg_444");
        Assert.NotEqual(rgb.Samples, plain.Samples);
        // Converting the untransformed samples by hand gives the RGB ones back.
        int y = plain.Samples[0], cb = plain.Samples[1] - 128, cr = plain.Samples[2] - 128;
        Assert.InRange(y + 1.402 * cr - rgb.Samples[0], -1.5, 1.5);
        Assert.InRange(y + 1.772 * cb - rgb.Samples[2], -1.5, 1.5);
    }

    [Fact]
    public void Truncated_jpeg_still_gives_an_image_of_the_right_size()
    {
        var data = Fixture("jpeg_progressive.jpg");
        var image = new DctCodec().Decode(data.AsSpan(0, data.Length * 2 / 3), null, NoImage, new TestResolver());
        Assert.Equal((37, 23), (image.Width, image.Height));
        Assert.Equal(37 * 23 * 3, image.Samples.Length);
    }

    [Fact]
    public void Jpeg_over_the_pixel_limit_is_refused_before_decoding()
    {
        var data = Fixture("jpeg_gray.jpg");
        var limits = DecodeLimits.Default with { MaxImagePixels = 100 };
        Assert.Throws<PdfLimitException>(() => new DctCodec().Decode(data, null, NoImage, new TestResolver(limits)));
    }

    [Fact]
    public void Broken_jpeg_bytes_give_a_format_error_or_an_image_and_nothing_else()
    {
        var original = Fixture("jpeg_420.jpg");
        var random = new Random(166);
        for (int round = 0; round < 300; round++)
        {
            var data = (byte[])original.Clone();
            for (int i = 0; i < 1 + round % 8; i++) data[random.Next(data.Length)] = (byte)random.Next(256);
            try { new DctCodec().Decode(data, null, NoImage, new TestResolver()); }
            catch (PdfFormatException) { }
            catch (PdfLimitException) { }
        }
    }

    private static DecodedImage DecodeJpeg(string name) =>
        new DctCodec().Decode(Fixture(name + ".jpg"), null, NoImage, new TestResolver());

    // ---------------------------------------------------------------- CCITT

    [Theory]
    [InlineData("g4", -1, false, false)]
    [InlineData("g3_1d", 0, true, false)]
    [InlineData("g3_2d", 4, true, false)]
    [InlineData("g3_aligned", 0, true, true)]
    [InlineData("mh", 0, false, true)]
    public void Ccitt_matches_libtiff(string mode, int k, bool endOfLine, bool byteAlign)
    {
        foreach (var (suffix, width, height) in new[] { ("", 203, 41), ("_wide", 5300, 4) })
        {
            var parms = TestResolver.Dict(
                ("K", TestResolver.Int(k)), ("Columns", TestResolver.Int(width)), ("Rows", TestResolver.Int(height)),
                ("EndOfLine", new PdfBoolean(endOfLine)), ("EncodedByteAlign", new PdfBoolean(byteAlign)),
                ("BlackIs1", new PdfBoolean(true)));
            var image = new CcittFaxCodec().Decode(Fixture($"ccitt{suffix}_{mode}.bin"), parms, NoImage, new TestResolver());
            Assert.Equal((width, height, 1, 1), (image.Width, image.Height, image.Components, image.BitsPerComponent));
            AssertSameBits(Fixture($"ccitt{suffix}.raw"), image.Samples, width, height, invert: false, $"ccitt{suffix}_{mode}");
        }
    }

    [Fact]
    public void Without_BlackIs1_black_pixels_are_0()
    {
        var parms = TestResolver.Dict(("K", TestResolver.Int(-1)), ("Columns", TestResolver.Int(203)), ("Rows", TestResolver.Int(41)));
        var image = new CcittFaxCodec().Decode(Fixture("ccitt_g4.bin"), parms, NoImage, new TestResolver());
        AssertSameBits(Fixture("ccitt.raw"), image.Samples, 203, 41, invert: true, "ccitt_g4");
    }

    [Fact]
    public void Height_comes_from_the_image_when_Rows_is_missing_and_missing_rows_are_white()
    {
        var parms = TestResolver.Dict(("K", TestResolver.Int(-1)), ("Columns", TestResolver.Int(203)), ("BlackIs1", new PdfBoolean(true)));
        var image = TestResolver.Dict(("Height", TestResolver.Int(50)));
        var data = Fixture("ccitt_g4.bin");
        var decoded = new CcittFaxCodec().Decode(data.AsSpan(0, data.Length / 2), parms, image, new TestResolver());
        Assert.Equal(50, decoded.Height);
        int rowBytes = (203 + 7) / 8;
        Assert.All(decoded.Samples.AsSpan(45 * rowBytes).ToArray(), b => Assert.Equal(0, b));
    }

    [Fact]
    public void Broken_ccitt_bytes_never_throw_anything_but_limit_errors()
    {
        var original = Fixture("ccitt_g3_2d.bin");
        var random = new Random(166);
        foreach (int k in new[] { -1, 0, 4 })
        {
            var parms = TestResolver.Dict(("K", TestResolver.Int(k)), ("Columns", TestResolver.Int(203)), ("Rows", TestResolver.Int(41)));
            for (int round = 0; round < 200; round++)
            {
                var data = (byte[])original.Clone();
                for (int i = 0; i < 1 + round % 8; i++) data[random.Next(data.Length)] = (byte)random.Next(256);
                var image = new CcittFaxCodec().Decode(data, parms, NoImage, new TestResolver());
                Assert.Equal(41, image.Height);
            }
        }
    }

    [Fact]
    public void Ccitt_code_tables_are_complete_prefix_codes()
    {
        // Every code table of T.4 is prefix-free. Checking that no code is a prefix of another catches a mistyped code.
        foreach (var codes in new[]
        {
            CcittTables.WhiteCodes().Concat(CcittTables.CommonMakeup()).Select(c => c.Code).ToList(),
            CcittTables.BlackCodes().Concat(CcittTables.CommonMakeup()).Select(c => c.Code).ToList(),
            CcittTables.ModeCodes().Select(c => c.Code).ToList(),
        })
        {
            Assert.Equal(codes.Count, codes.Distinct().Count());
            foreach (var a in codes)
                foreach (var b in codes)
                    if (a != b) Assert.False(b.StartsWith(a, StringComparison.Ordinal), $"{a} is a prefix of {b}");
        }
        Assert.Equal(64 + 27 + 13, CcittTables.WhiteCodes().Count() + CcittTables.CommonMakeup().Count());
    }

    // ---------------------------------------------------------------- helpers

    private static byte[] Fixture(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    private static (double Mean, int Max) Difference(byte[] a, byte[] b)
    {
        Assert.Equal(b.Length, a.Length);
        long sum = 0;
        int max = 0;
        for (int i = 0; i < a.Length; i++)
        {
            int d = Math.Abs(a[i] - b[i]);
            sum += d;
            max = Math.Max(max, d);
        }
        return ((double)sum / a.Length, max);
    }

    private static void AssertSameBits(byte[] expected, byte[] actual, int width, int height, bool invert, string what)
    {
        int rowBytes = (width + 7) / 8;
        int wrong = 0, firstX = -1, firstY = -1;
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int e = (expected[y * rowBytes + (x >> 3)] >> (7 - (x & 7))) & 1;
                int a = (actual[y * rowBytes + (x >> 3)] >> (7 - (x & 7))) & 1;
                if (invert) a ^= 1;
                if (e != a && wrong++ == 0) (firstX, firstY) = (x, y);
            }
        Assert.True(wrong == 0, $"{what}: {wrong} pixels differ, the first at ({firstX}, {firstY})");
    }
}
