using MotorPdf.Codecs.Images.Ccitt;
using MotorPdf.Codecs.Images.Dct;
using MotorPdf.Codecs.Images.Jpx;

namespace MotorPdf.Codecs.Tests;

/// <summary>
/// The image codecs count against MaxDecodedStreamBytes everything they hold at once, as the byte filters do: the
/// input the caller keeps, their copies of it, the intermediate buffers and the samples. Each limit below lets the
/// samples (and each buffer alone) through, which was all the old check looked at, and fails only with the copies.
/// </summary>
public class ImageMemoryTests
{
    private static DecodedImage Jpeg(byte[] data, long limit) =>
        new DctCodec().Decode(data, null, PdfDictionary.Empty, Small(limit));

    [Fact]
    public void Jpeg_counts_its_copy_the_coefficients_and_the_plane_up_to_the_byte()
    {
        var data = Fixture("jpeg_gray.jpg");
        var image = Jpeg(data, DecodeLimits.Default.MaxDecodedStreamBytes);
        Assert.Equal(1, image.Components);
        // One gray component, 8 x 8 blocks: the plane covers whole blocks and keeps 2 bytes of coefficient per sample.
        long padded = (long)((image.Width + 7) / 8 * 8) * ((image.Height + 7) / 8 * 8);
        long samples = (long)image.Width * image.Height;
        long peak = 2L * data.Length + 2 * padded + padded + samples;

        Assert.Equal(image.Samples, Jpeg(data, peak).Samples);
        Assert.Throws<PdfLimitException>(() => Jpeg(data, peak - 1));
        // The coefficients alone fit this limit, and the samples too.
        Assert.Throws<PdfLimitException>(() => Jpeg(data, 2 * padded));
    }

    [Fact]
    public void Ccitt_counts_the_rows_and_the_line_buffers()
    {
        var data = Fixture("ccitt_g4.bin");
        var parms = TestResolver.Dict(("K", TestResolver.Int(-1)), ("Columns", TestResolver.Int(203)), ("Rows", TestResolver.Int(41)));
        const int rowBytes = (203 + 7) / 8;
        long samples = 41L * rowBytes;
        DecodedImage Decode(long limit) => new CcittFaxCodec().Decode(data, parms, PdfDictionary.Empty, Small(limit));

        // The input, two lines of changing elements, 41 rows with their array header and the samples.
        long peak = data.Length + 2L * (203 + 4) * sizeof(int) + 41L * (rowBytes + 32) + samples;
        var full = Decode(DecodeLimits.Default.MaxDecodedStreamBytes);
        Assert.Equal(full.Samples, Decode(peak).Samples);
        Assert.Throws<PdfLimitException>(() => Decode(data.Length + samples));
    }

    [Fact]
    public void Jpeg_2000_counts_the_copies_the_planes_and_the_tile()
    {
        var data = Fixture("jpx_gray.j2k");
        DecodedImage Decode(long limit) => new JpxCodec().Decode(data, null, PdfDictionary.Empty, Small(limit));
        var image = Decode(DecodeLimits.Default.MaxDecodedStreamBytes);
        long pixels = (long)image.Width * image.Height;

        // Input and copy, the plane (4 bytes a sample), the tile (its data and 4 bytes a sample) and the samples.
        Assert.Equal(image.Samples, Decode(3L * data.Length + 9 * pixels).Samples);
        // The plane fits alone, the tile too, and the samples. Together they do not.
        Assert.Throws<PdfLimitException>(() => Decode(4 * pixels));
    }

    [Fact]
    public void Large_valid_images_still_open_with_the_default_limit()
    {
        foreach (var name in new[] { "jpeg_420.jpg", "jpeg_progressive.jpg", "jpeg_cmyk.jpg" })
            Assert.True(Jpeg(Fixture(name), DecodeLimits.Default.MaxDecodedStreamBytes).Samples.Length > 0);
        foreach (var name in new[] { "jpx_gray.j2k", "jpx_16bits.j2k", "jpx_gray_alpha.jp2", "jpx_layers.jp2" })
            Assert.True(new JpxCodec().Decode(Fixture(name), null, PdfDictionary.Empty, new TestResolver()).Samples.Length > 0);
    }

    private static TestResolver Small(long limit) => new(DecodeLimits.Default with { MaxDecodedStreamBytes = limit });

    private static byte[] Fixture(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));
}
