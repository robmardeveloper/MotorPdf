using MotorPdf.Codecs.Images.Jbig2;

namespace MotorPdf.Codecs.Tests;

/// <summary>
/// The pages of annex H against figure H.1 of T.88 itself, and the limits on what one stream may keep and do.
/// </summary>
public partial class Jbig2Tests
{
    // ---------------------------------------------------------------- Annex H against the figure

    /// <summary>
    /// Figure H.1 of T.88: the 64 x 56 page that annex H decodes, one row per line, 1 for black. Read from the vector
    /// figure of the standard by sampling the centre of each cell.
    /// </summary>
    private const string FigureH1 = """
        0000000000000000000000000000000000000000000000000000000000000000
        0000011110000111100011110000111100001111000000000000000000000000
        0000100001000000010010001000000010010000100000000000000000000000
        0000100000000111110010001000111110010000000000000000000000000000
        0000100000001000010010001001000010010000000000000000000000000000
        0000100001001000010011110001000010010000100000000000000000000000
        0000011110000111110010000000111110001111000000000000000000000000
        0000000000000000000010000000000000000000000000000000000000000000
        0000000000000000000010000000000000000000000000000000000000000000
        0000000000000000000000000000000000000000000000000000000000000000
        0000000000000000000000000000000000000000000000000000000000000000
        0000111111111111111111111111111111111111111111111111111111000000
        0000111111111111111111111111111111111111111111111111111111000000
        0000110000000000000000000000000000000000000000000000000011000000
        0000110000000000000000000000000000000000000000000000000011000000
        0000110000000000000000000000000000000010001000100000000011000000
        0000110000000000000000100110011001100110111011100000000011000000
        0000110000000000000000000000001001100110011001100000000011000000
        0000110000000000000000000000000000000000000001000000000011000000
        0000110000000000000000000000000000100010001000100000000011000000
        0000110000000000001001100110011001101110111011100000000011000000
        0000110000000000000000000010011001100110011001110000000011000000
        0000110000000000000000000000000000000000010001000000000011000000
        0000110000000000000000000000001000100010001001100000000011000000
        0000110000000000011001100110011011101110111011100000000011000000
        0000110000000000000000100110011001100110011111110000000011000000
        0000110000000000000000000000000000000100010001000000000011000000
        0000110000000000000000000010001000100010011001100000000011000000
        0000110000000000011001100110111011101110111011100000000011000000
        0000110000000000001001100110011001100111111111110000000011000000
        0000110000000000000000000000000001000100010001100000000011000000
        0000110000000000000000100010001000100110011001100000000011000000
        0000110000000000011001101110111011101110111011110000000011000000
        0000110000000000011001100110011001111111111111110000000011000000
        0000110000000000000000000000010001000100011001100000000011000000
        0000110000000000001000100010001001100110011011100000000011000000
        0000110000000000011011101110111011101110111111110000000011000000
        0000110000000000011001100110011111111111111111110000000011000000
        0000110000000000000000000100010001000110011001100000000011000000
        0000110000000000001000100010011001100110111011110000000011000000
        0000110000000000111011101110111011101111111111110000000011000000
        0000110000000000011001100111111111111111111111110000000011000000
        0000110000000000000001000100010001100110011001100000000011000000
        0000110000000000001000100110011001101110111111110000000011000000
        0000110000000000111011101110111011111111111111110000000011000000
        0000110000000000011001111111111111111111111111110000000011000000
        0000110000000000010001000100011001100110011001110000000011000000
        0000110000000000001001100110011011101111111111110000000011000000
        0000110000000000111011101110111111111111111111110000000011000000
        0000110000000000011111111111111111111111111111110000000011000000
        0000110000000000010001000110011001100110011111110000000011000000
        0000110000000000000000000000000000000000000000000000000011000000
        0000110000000000000000000000000000000000000000000000000011000000
        0000111111111111111111111111111111111111111111111111111111000000
        0000111111111111111111111111111111111111111111111111111111000000
        0000000000000000000000000000000000000000000000000000000000000000
        """;

    [Theory]
    [InlineData(1u)] // Huffman text region, MMR generic region and MMR halftone
    [InlineData(2u)] // the same page with arithmetic coding
    public void Pages_1_and_2_of_annex_H_are_figure_H1(uint page)
    {
        var decoder = new Jbig2Decoder(DecodeLimits.Default, page);
        decoder.Process(Jbig2Segment.ReadFile(AnnexHBytes()));
        Assert.Equal(FigureH1.Split('\n').Select(r => r.Trim()), Rows(decoder.Page!));
    }

    private static List<string> Rows(Jbig2Bitmap b) =>
        [.. Enumerable.Range(0, b.Height).Select(y => string.Concat(Enumerable.Range(0, b.Width).Select(x => b.Get(x, y) == 1 ? '1' : '0')))];

    // ---------------------------------------------------------------- GRAYMAX

    [Fact]
    public void A_gray_value_over_GRAYMAX_draws_the_last_pattern()
    {
        // T.88 assumes every gray value has a pattern. Here the annex H halftone, whose values reach 15, gets only
        // the first 10 patterns: values 10 to 15 use pattern 9 (own decision, see COBERTURA).
        var segments = Jbig2Segment.ReadFile(AnnexHBytes());
        var limits = DecodeLimits.Default;
        var patterns = PatternDictionary.Decode(segments[5], new Jbig2Budget(limits), limits)[..10];
        var bitmap = HalftoneRegion.Decode(segments[6], 17, 32, 36, patterns, limits);

        var expected = new Jbig2Bitmap(32, 36);
        for (int mg = 0; mg < 9; mg++)
            for (int ng = 0; ng < 8; ng++)
                expected.Compose(patterns[Math.Min(ng + mg, 9)], 4 * ng, 4 * mg, CombinationOperator.Or);
        Assert.Equal(expected.Data, bitmap.Data);
    }

    // ---------------------------------------------------------------- limits of the whole stream

    private static byte[] IntermediateRegion(uint number, int size) =>
        Segment(number, 36, 1, Concat(RegionInfo(size, size, 0, 0, 0), [0x08], [3, 0xFF, 0xFD, 0xFF, 2, 0xFE, 0xFE, 0xFE], [0xFF, 0xAC]));

    [Fact]
    public void Intermediate_regions_nobody_uses_count_for_the_memory_limit()
    {
        // Each 400 x 400 region (20 KB) passes the 100 KB limit alone, but ten of them kept until the end do not.
        // The fifth one already fails: it is decoded while the other four are kept.
        var limits = new DecodeLimits { MaxImagePixels = 10_000_000, MaxDecodedStreamBytes = 100_000 };
        var parts = new List<byte[]> { Segment(0, 48, 1, PageInfo(8, 8)) };
        for (uint n = 1; n <= 10; n++) parts.Add(IntermediateRegion(n, 400));
        var decoder = new Jbig2Decoder(limits);
        var e = Assert.Throws<PdfLimitException>(() => decoder.Process(Jbig2Segment.ReadEmbedded(Concat([.. parts]))));
        Assert.Contains("more memory", e.Message);
    }

    [Fact]
    public void A_refinement_gives_back_the_memory_of_the_region_it_uses()
    {
        // The same ten regions, each one used at once by a refinement: never more than one is kept.
        var limits = new DecodeLimits { MaxImagePixels = 10_000_000, MaxDecodedStreamBytes = 100_000 };
        var parts = new List<byte[]> { Segment(0, 48, 1, PageInfo(8, 8)) };
        for (uint n = 1; n <= 10; n++)
        {
            parts.Add(IntermediateRegion(2 * n, 400));
            parts.Add(Segment(2 * n + 1, 42, 1, Concat(RegionInfo(400, 400, 0, 0, 0), [0x01], [0xFF, 0xAC]), [2 * n]));
        }
        var decoder = new Jbig2Decoder(limits);
        decoder.Process(Jbig2Segment.ReadEmbedded(Concat([.. parts])));
        Assert.NotNull(decoder.Page);
    }

    [Fact]
    public void A_region_with_the_number_of_another_replaces_it_in_the_count()
    {
        // The old region is alive while the new one is decoded, so two fit at a time (45 KB) but never ten.
        var limits = new DecodeLimits { MaxImagePixels = 10_000_000, MaxDecodedStreamBytes = 45_000 };
        var parts = new List<byte[]> { Segment(0, 48, 1, PageInfo(8, 8)) };
        for (int i = 0; i < 10; i++) parts.Add(IntermediateRegion(1, 400));
        var decoder = new Jbig2Decoder(limits);
        decoder.Process(Jbig2Segment.ReadEmbedded(Concat([.. parts])));
        Assert.NotNull(decoder.Page);
    }

    [Fact]
    public void All_the_regions_of_a_stream_together_have_a_limit()
    {
        // Five immediate regions of 1000 x 1000 with a limit of 1 M pixels: each one is allowed, all five cover more
        // than four times the limit, so a few bytes cannot keep the decoder busy for minutes.
        var limits = new DecodeLimits { MaxImagePixels = 1_000_000 };
        var parts = new List<byte[]> { Segment(0, 48, 1, PageInfo(8, 8)) };
        for (uint n = 1; n <= 5; n++)
            parts.Add(Segment(n, 38, 1, Concat(RegionInfo(1000, 1000, 0, 0, 0), [0x08], [3, 0xFF, 0xFD, 0xFF, 2, 0xFE, 0xFE, 0xFE], [0xFF, 0xAC])));
        var decoder = new Jbig2Decoder(limits);
        var e = Assert.Throws<PdfLimitException>(() => decoder.Process(Jbig2Segment.ReadEmbedded(Concat([.. parts]))));
        Assert.Contains("in total", e.Message);

        var four = new Jbig2Decoder(limits);
        four.Process(Jbig2Segment.ReadEmbedded(Concat([.. parts.Take(5)])));
        Assert.NotNull(four.Page);
    }

    [Theory]
    [InlineData(1L << 38, 1L << 29)] // the product overflows a long and comes out as 0
    [InlineData(1L << 32, 1)]
    [InlineData(1, 1L << 32)]
    public void Huge_width_and_height_in_the_image_dictionary_are_refused(long width, long height)
    {
        var dictionary = TestResolver.Dict(("Width", TestResolver.Int(width)), ("Height", TestResolver.Int(height)));
        var e = Assert.Throws<PdfLimitException>(() => new Jbig2Codec().Decode(Segment(0, 48, 1, PageInfo(8, 8)), null, dictionary, new TestResolver()));
        Assert.Contains("is over the limit", e.Message);
    }
}
