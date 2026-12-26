using MotorPdf.Codecs.Images.Jpx;

namespace MotorPdf.Codecs.Tests;

/// <summary>
/// The JPEG 2000 decoder against files written and decoded by Pillow (OpenJPEG), made by tools/fixtures/jpx.py.
/// Files that Pillow cannot write (palette, channel definitions, sYCC) are wrapped there and their samples are
/// worked out there.
/// </summary>
public class JpxCodecTests
{
    private const int W = 45, H = 29;

    private static byte[] Fixture(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    private static DecodedImage Decode(string file, PdfDictionary? image = null, DecodeLimits? limits = null) =>
        new JpxCodec().Decode(Fixture(file), null, image ?? PdfDictionary.Empty, new TestResolver(limits));

    private static string Raw(string file) => Path.ChangeExtension(file, ".raw");

    private static int MaxDifference(byte[] a, byte[] b, int bytesPerSample = 1)
    {
        Assert.Equal(b.Length, a.Length);
        int max = 0;
        for (int i = 0; i < a.Length; i += bytesPerSample)
        {
            int x = bytesPerSample == 1 ? a[i] : a[i] << 8 | a[i + 1];
            int y = bytesPerSample == 1 ? b[i] : b[i] << 8 | b[i + 1];
            max = Math.Max(max, Math.Abs(x - y));
        }
        return max;
    }

    [Theory]
    [InlineData("jpx_rgb.jp2")]
    [InlineData("jpx_rgb_sin_mct.jp2")]
    [InlineData("jpx_rlcp.jp2")]
    [InlineData("jpx_rpcl.jp2")]
    [InlineData("jpx_pcrl.jp2")]
    [InlineData("jpx_cprl.jp2")]
    [InlineData("jpx_capas.jp2")]
    [InlineData("jpx_teselas.jp2")]
    [InlineData("jpx_teselas_desplazadas.j2k")]
    [InlineData("jpx_bloques_pequenos.jp2")]
    [InlineData("jpx_sin_ondicula.jp2")]
    public void Reversible_colour_files_match_openjpeg_exactly(string file)
    {
        var image = Decode(file);
        Assert.Equal((W, H, 3, 8), (image.Width, image.Height, image.Components, image.BitsPerComponent));
        Assert.Equal(ImageColorHint.Rgb, image.ColorHint);
        Assert.Equal(Fixture(Raw(file)), image.Samples);
    }

    [Fact]
    public void A_bare_grey_codestream_matches_openjpeg_exactly()
    {
        var image = Decode("jpx_gris.j2k");
        Assert.Equal((W, H, 1, 8), (image.Width, image.Height, image.Components, image.BitsPerComponent));
        Assert.Equal(ImageColorHint.Gray, image.ColorHint);
        Assert.Equal(Fixture("jpx_gris.raw"), image.Samples);
    }

    [Theory]
    [InlineData("jpx_rgb_irreversible.jp2", 3)]
    [InlineData("jpx_gris_irreversible.j2k", 1)]
    [InlineData("jpx_capas_irreversible.jp2", 3)]
    public void Irreversible_files_are_within_a_step_of_openjpeg(string file, int components)
    {
        // The 9-7 wavelet works in floating point: OpenJPEG and this decoder may round a sample differently.
        var image = Decode(file);
        Assert.Equal(components, image.Components);
        Assert.True(MaxDifference(image.Samples, Fixture(Raw(file))) <= 1);
    }

    [Fact]
    public void Sixteen_bit_samples_stay_sixteen_bits()
    {
        var image = Decode("jpx_16bits.j2k");
        Assert.Equal((1, 16), (image.Components, image.BitsPerComponent));
        Assert.Equal(Fixture("jpx_16bits.raw"), image.Samples);

        var lossy = Decode("jpx_16bits_irreversible.j2k");
        int difference = MaxDifference(lossy.Samples, Fixture("jpx_16bits_irreversible.raw"), 2);
        // In 16 bits the floating-point rounding of the 9-7 wavelet shows a little more: a few steps in 65535.
        Assert.True(difference <= 4, $"largest difference {difference}");
    }

    [Theory]
    [InlineData("jpx_rgb.jp2", 0)]
    [InlineData("jpx_teselas.jp2", 0)]
    [InlineData("jpx_rgb_irreversible.jp2", 1)]
    public void A_resolution_reduction_matches_openjpeg(string file, int tolerance)
    {
        // One wavelet level left undone: every component at half size, rounded up (23 x 15 from 45 x 29).
        var expected = Fixture(Path.ChangeExtension(file, null) + "_r1.raw");
        int width = expected[0] << 8 | expected[1], height = expected[2] << 8 | expected[3];
        var components = JpxCodec.DecodeComponents(Fixture(file), DecodeLimits.Default, reduce: 1);

        Assert.Equal((23, 15), (width, height));
        var samples = new byte[width * height * components.Length];
        for (int c = 0; c < components.Length; c++)
        {
            Assert.Equal((width, height), (components[c].Width, components[c].Height));
            for (int i = 0; i < width * height; i++) samples[i * components.Length + c] = (byte)components[c].Samples[i];
        }
        Assert.True(MaxDifference(samples, expected[4..]) <= tolerance);
    }

    [Fact]
    public void A_reduction_over_the_wavelet_levels_is_refused()
    {
        // jpx_sin_ondicula.jp2 has no wavelet level at all.
        Assert.Throws<PdfFormatException>(() => JpxCodec.DecodeComponents(Fixture("jpx_sin_ondicula.jp2"), DecodeLimits.Default, reduce: 1));
    }

    // ---------------------------------------------------------------- opacity

    private static (byte[] Colour, byte[] Alpha) Split(byte[] raw, int colours)
    {
        int n = raw.Length / (colours + 1);
        var colour = new byte[n * colours];
        var alpha = new byte[n];
        for (int i = 0; i < n; i++)
        {
            Array.Copy(raw, i * (colours + 1), colour, i * colours, colours);
            alpha[i] = raw[i * (colours + 1) + colours];
        }
        return (colour, alpha);
    }

    [Theory]
    [InlineData("jpx_rgba.jp2", 3)]
    [InlineData("jpx_gris_alfa.jp2", 1)]
    public void SMaskInData_1_gives_the_opacity_channel_as_alpha(string file, int colours)
    {
        var image = Decode(file, TestResolver.Dict(("SMaskInData", TestResolver.Int(1))));
        var (colour, alpha) = Split(Fixture(Raw(file)), colours);
        Assert.Equal(colours, image.Components);
        Assert.Equal(colour, image.Samples);
        Assert.Equal(alpha, image.Alpha);
    }

    [Fact]
    public void Without_SMaskInData_the_opacity_channel_is_left_out()
    {
        var image = Decode("jpx_rgba.jp2");
        Assert.Equal(3, image.Components);
        Assert.Null(image.Alpha);
        Assert.Equal(Split(Fixture("jpx_rgba.raw"), 3).Colour, image.Samples);
    }

    [Fact]
    public void Premultiplied_colours_are_divided_back()
    {
        var image = Decode("jpx_premultiplicado.jp2", TestResolver.Dict(("SMaskInData", TestResolver.Int(1))));
        var (colour, alpha) = Split(Fixture("jpx_premultiplicado.raw"), 3);
        Assert.Equal(alpha, image.Alpha);
        Assert.Equal(colour, image.Samples);
    }

    // ---------------------------------------------------------------- channels and colour

    [Fact]
    public void The_palette_turns_indexes_into_colours()
    {
        var image = Decode("jpx_paleta.jp2");
        Assert.Equal((3, 8), (image.Components, image.BitsPerComponent));
        Assert.Equal(ImageColorHint.Rgb, image.ColorHint);
        Assert.Equal(Fixture("jpx_paleta.raw"), image.Samples);
    }

    [Fact]
    public void An_Indexed_colour_space_in_the_pdf_keeps_the_indexes()
    {
        var space = new PdfArray([PdfName.Get("Indexed"), PdfName.Get("DeviceRGB"), TestResolver.Int(11), new PdfString(new byte[36])]);
        var image = Decode("jpx_paleta.jp2", TestResolver.Dict(("ColorSpace", space)));
        Assert.Equal((1, 8), (image.Components, image.BitsPerComponent));
        Assert.Null(image.ColorHint);
        Assert.Equal(Fixture("jpx_paleta_indices.raw"), image.Samples);
    }

    [Fact]
    public void Channel_definitions_put_the_colours_in_order()
    {
        Assert.Equal(Fixture("jpx_canales_bgr.raw"), Decode("jpx_canales_bgr.jp2").Samples);
    }

    [Fact]
    public void Sycc_is_turned_into_rgb()
    {
        var image = Decode("jpx_sycc.jp2");
        Assert.Equal(ImageColorHint.Rgb, image.ColorHint);
        Assert.True(MaxDifference(image.Samples, Fixture("jpx_sycc.raw")) <= 1);
    }

    private static void Close(double[] expected, double[]? actual)
    {
        Assert.NotNull(actual);
        Assert.Equal(expected.Length, actual.Length);
        for (int i = 0; i < expected.Length; i++) Assert.Equal(expected[i], actual[i], 9);
    }

    [Fact]
    public void Cielab_without_parameters_keeps_its_samples_and_gives_the_default_range()
    {
        // ISO/IEC 15444-2 defaults at 8 bits: a* = 170 (v - 128) / 255, b* = 200 (v - 96) / 255, illuminant D50.
        var image = Decode("jpx_lab.jp2");
        Assert.Equal(ImageColorHint.Lab, image.ColorHint);
        Assert.Equal(Fixture("jpx_lab.raw"), image.Samples);
        Assert.Equal([0.9642, 1, 0.8249], image.LabWhitePoint!);
        Close([-170 * 128 / 255.0, 170 * 127 / 255.0, -200 * 96 / 255.0, 200 * 159 / 255.0], image.LabRange);
    }

    [Fact]
    public void Cielab_with_its_own_parameters_moves_l_and_gives_its_range_and_white()
    {
        // rl 80, ol 10, ra 150, oa 100, rb 180, ob 60, illuminant D65.
        var image = Decode("jpx_lab_parametros.jp2");
        Assert.Equal(ImageColorHint.Lab, image.ColorHint);
        Assert.Equal(Fixture("jpx_lab_parametros.raw"), image.Samples);
        Assert.Equal([0.9505, 1, 1.089], image.LabWhitePoint!);
        Close([-150 * 100 / 255.0, 150 * 155 / 255.0, -180 * 60 / 255.0, 180 * 195 / 255.0], image.LabRange);
    }

    [Fact]
    public void A_colour_space_in_the_pdf_wins_over_the_file()
    {
        var image = Decode("jpx_rgb.jp2", TestResolver.Dict(("ColorSpace", PdfName.Get("DeviceRGB"))));
        Assert.Null(image.ColorHint);
    }

    // ---------------------------------------------------------------- damaged data and limits

    [Fact]
    public void A_truncated_file_still_gives_an_image()
    {
        var data = Fixture("jpx_capas.jp2");
        var image = new JpxCodec().Decode(data.AsSpan(0, data.Length * 2 / 3), null, PdfDictionary.Empty, new TestResolver());
        Assert.Equal((W, H, 3), (image.Width, image.Height, image.Components));
    }

    [Fact]
    public void Images_over_the_pixel_limit_are_refused()
    {
        var limits = DecodeLimits.Default with { MaxImagePixels = 100 };
        Assert.Throws<PdfLimitException>(() => Decode("jpx_rgb.jp2", limits: limits));
    }

    [Fact]
    public void Damaged_data_never_throws_anything_but_format_or_limit_errors()
    {
        var data = Fixture("jpx_pcrl.jp2");
        var random = new Random(7);
        for (int round = 0; round < 300; round++)
        {
            var copy = (byte[])data.Clone();
            for (int k = 0; k < 4; k++) copy[random.Next(copy.Length)] = (byte)random.Next(256);
            try { new JpxCodec().Decode(copy, null, PdfDictionary.Empty, new TestResolver()); }
            catch (PdfFormatException) { }
            catch (PdfLimitException) { }
        }
    }
}
