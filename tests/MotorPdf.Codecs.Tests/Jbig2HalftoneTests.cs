using MotorPdf.Codecs.Images.Jbig2;

namespace MotorPdf.Codecs.Tests;

/// <summary>
/// Pattern dictionaries and halftone regions (T.88 6.6, 6.7, 7.4.4, 7.4.5 and annex C): the halftone of annex H,
/// coded once with MMR and once with arithmetic coding, whose gray-scale values the annex lists, and streams made
/// here with the test encoder, whose expected images are drawn pattern by pattern.
/// </summary>
public partial class Jbig2Tests
{
    // ---------------------------------------------------------------- Annex H.1

    [Fact]
    public void The_MMR_and_the_arithmetic_pattern_dictionaries_of_annex_H_give_the_same_16_patterns()
    {
        var segments = Jbig2Segment.ReadFile(AnnexHBytes());
        var limits = DecodeLimits.Default;
        var mmr = PatternDictionary.Decode(segments[5], new Jbig2Budget(limits), limits);
        var arithmetic = PatternDictionary.Decode(segments[12], new Jbig2Budget(limits), limits);

        Assert.Equal(16, mmr.Length);
        Assert.Equal(16, arithmetic.Length);
        for (int g = 0; g < 16; g++)
        {
            Assert.Equal((4, 4), (mmr[g].Width, mmr[g].Height));
            Assert.Equal(mmr[g].Data, arithmetic[g].Data);
        }
        // Each gray level has its own pattern.
        Assert.Equal(16, mmr.Select(p => Convert.ToHexString(p.Data)).Distinct().Count());
    }

    [Theory]
    [InlineData(6, true, 0)]
    [InlineData(13, false, 1)]
    public void The_gray_scale_values_of_annex_H_are_the_row_plus_the_column(int segment, bool mmr, int template)
    {
        // H.1, step 15 n): the value at column ng and row mg is ng + mg.
        var s = Jbig2Segment.ReadFile(AnnexHBytes())[segment];
        var planes = HalftoneRegion.GrayScale(s, 17 + HalftoneRegion.HeaderLength, mmr, template, 8, 9, 4, null, DecodeLimits.Default);

        Assert.Equal(4, planes.Length);
        for (int mg = 0; mg < 9; mg++)
            for (int ng = 0; ng < 8; ng++)
            {
                int value = 0;
                for (int j = 0; j < 4; j++) value |= planes[j].Get(ng, mg) << j;
                Assert.Equal(ng + mg, value);
            }
    }

    [Theory]
    [InlineData(5, 6)]
    [InlineData(12, 13)]
    public void The_halftone_region_of_annex_H_draws_each_pattern_on_a_4_pixel_grid(int dictionary, int region)
    {
        var segments = Jbig2Segment.ReadFile(AnnexHBytes());
        var limits = DecodeLimits.Default;
        var patterns = PatternDictionary.Decode(segments[dictionary], new Jbig2Budget(limits), limits);
        var bitmap = HalftoneRegion.Decode(segments[region], 17, 32, 36, patterns, limits);

        var expected = new Jbig2Bitmap(32, 36);
        for (int mg = 0; mg < 9; mg++)
            for (int ng = 0; ng < 8; ng++)
                expected.Compose(patterns[ng + mg], 4 * ng, 4 * mg, CombinationOperator.Or);
        Assert.Equal(expected.Data, bitmap.Data);
    }

    [Fact]
    public void Page_1_of_annex_H_has_the_halftone_drawn_where_the_generic_region_leaves_room()
    {
        var segments = Jbig2Segment.ReadFile(AnnexHBytes());
        var full = new Jbig2Decoder(DecodeLimits.Default, 1);
        full.Process(segments);
        var withoutHalftone = new Jbig2Decoder(DecodeLimits.Default, 1);
        withoutHalftone.Process(segments.Where(s => s.Number is not 6));

        Assert.NotNull(full.Page);
        Assert.NotNull(withoutHalftone.Page);
        Assert.NotEqual(full.Page.Data, withoutHalftone.Page.Data);
        // Step 17: the halftone is drawn with OR, so it only adds black pixels, all inside its 32 x 36 box at (16, 15).
        for (int y = 0; y < 56; y++)
            for (int x = 0; x < 64; x++)
            {
                int before = withoutHalftone.Page.Get(x, y), after = full.Page.Get(x, y);
                Assert.True(after >= before, $"pixel ({x}, {y})");
                if (x < 16 || x >= 48 || y < 15 || y >= 51) Assert.Equal(before, after);
            }
    }

    // ---------------------------------------------------------------- Streams made by the test encoder

    [Theory]
    // Template, HENABLESKIP, HGX, HGY, HRX, HRY, HCOMBOP, HDEFPIXEL and the template of the dictionary.
    [InlineData(0, false, 0, 0, 1024, 0, 0, 0, 0)]
    [InlineData(1, true, -300, 128, 1000, 0, 2, 1, 1)]
    [InlineData(2, true, 768, -512, 1357, 542, 3, 0, 2)]
    [InlineData(3, false, 0, 5120, 1024, 768, 4, 1, 3)]
    [InlineData(0, true, -1000, -1000, 900, 600, 1, 1, 0)]
    public void Halftone_region_on_any_grid(int template, bool skip, int gx, int gy, int rx, int ry, int op, int defaultPixel,
        int dictionaryTemplate)
    {
        int[][,] patterns = [.. Enumerable.Range(0, 5).Select(i => Pattern(4, 3, 90 + i))];
        var values = GrayValues(9, 7, patterns.Length, seed: 95);
        var (dictionary, halftone, expected) = HalftoneStreams(patterns, values, 30, 24, gx, gy, rx, ry, template, skip, op,
            defaultPixel, dictionaryTemplate);
        var data = Concat(
            Segment(0, 48, 1, PageInfo(30, 24)),
            Segment(1, 16, 1, dictionary),
            Segment(2, 23, 1, halftone, [1]));
        AssertImage(expected, Decode(data, 30, 24));
    }

    [Fact]
    public void Patterns_wider_than_a_byte_of_adaptive_pixel_reach()
    {
        // The first adaptive pixel of a pattern dictionary is HDPW to the left, here 140 pixels.
        int[][,] patterns = [Pattern(140, 3, 100), Pattern(140, 3, 101), Pattern(140, 3, 102)];
        var values = new int[2, 1] { { 2 }, { 1 } };
        var (dictionary, halftone, expected) = HalftoneStreams(patterns, values, 280, 3, 0, 0, 140 * 256, 0, 0, false, 0, 0, 0);
        var data = Concat(
            Segment(0, 48, 1, PageInfo(280, 3)),
            Segment(1, 16, 1, dictionary),
            Segment(2, 23, 1, halftone, [1]));
        AssertImage(expected, Decode(data, 280, 3));
    }

    [Fact]
    public void One_pattern_needs_no_bitplanes()
    {
        int[][,] patterns = [Pattern(3, 3, 110)];
        var values = new int[4, 3];
        var (dictionary, halftone, expected) = HalftoneStreams(patterns, values, 12, 9, 0, 0, 768, 0, 0, false, 0, 0, 0);
        var data = Concat(
            Segment(0, 48, 1, PageInfo(12, 9)),
            Segment(1, 16, 1, dictionary),
            Segment(2, 23, 1, halftone, [1]));
        AssertImage(expected, Decode(data, 12, 9));
    }

    [Fact]
    public void Refinement_of_an_intermediate_halftone_region()
    {
        int[][,] patterns = [.. Enumerable.Range(0, 4).Select(i => Pattern(4, 4, 120 + i))];
        var values = GrayValues(6, 5, patterns.Length, seed: 125);
        var (dictionary, halftone, region) = HalftoneStreams(patterns, values, 24, 20, 0, 0, 1024, 0, 0, false, 0, 0, 0,
            regionX: 3, regionY: 2);
        var fine = Changed(region, seed: 126);
        var data = Concat(
            Segment(0, 48, 1, PageInfo(30, 24)),
            Segment(1, 16, 1, dictionary),
            Segment(2, 20, 1, halftone, [1]),
            Segment(3, 42, 1, RefinementSegment(fine, region, 3, 2, 1, false, []), [2]));
        var expected = new int[30, 24];
        Draw(expected, fine, 3, 2, 0);
        AssertImage(expected, Decode(data, 30, 24));
    }

    [Fact]
    public void Halftone_region_without_its_pattern_dictionary_keeps_the_page()
    {
        int[][,] patterns = [Pattern(4, 4, 130), Pattern(4, 4, 131)];
        var (_, halftone, _) = HalftoneStreams(patterns, GrayValues(4, 4, 2, seed: 132), 16, 16, 0, 0, 1024, 0, 0, false, 0, 0, 0);
        var data = Concat(
            Segment(0, 48, 1, PageInfo(16, 16)),
            Segment(1, 23, 1, halftone));
        AssertImage(new int[16, 16], Decode(data, 16, 16));
    }

    [Fact]
    public void Broken_halftone_data_never_throws()
    {
        int[][,] patterns = [.. Enumerable.Range(0, 6).Select(i => Pattern(3, 3, 140 + i))];
        var (dictionary, halftone, _) = HalftoneStreams(patterns, GrayValues(6, 6, patterns.Length, seed: 146), 18, 18,
            -200, 100, 800, 300, 0, true, 0, 0, 0);
        var small = new DecodeLimits { MaxImagePixels = 100_000 };
        var random = new Random(147);
        for (int i = 0; i < 300; i++)
        {
            var d = (byte[])dictionary.Clone();
            var h = (byte[])halftone.Clone();
            var target = random.Next(2) == 0 ? d : h;
            for (int k = 0; k < 3; k++) target[random.Next(target.Length)] = (byte)random.Next(256);
            var data = Concat(Segment(0, 48, 1, PageInfo(18, 18)), Segment(1, 16, 1, d), Segment(2, 23, 1, h, [1]));
            try
            {
                var image = new Jbig2Codec().Decode(data, null, SizeDict(18, 18), new TestResolver(small));
                Assert.Equal((18, 18), (image.Width, image.Height));
            }
            catch (PdfLimitException)
            {
                // A changed size or count may ask for more than the limits allow, which is refused on purpose.
            }
        }
    }

    // ---------------------------------------------------------------- Helpers

    private static int[,] GrayValues(int width, int height, int count, int seed)
    {
        var random = new Random(seed);
        var values = new int[width, height];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                values[x, y] = random.Next(count);
        return values;
    }

    /// <summary>
    /// A pattern dictionary segment and a halftone region segment (arithmetic coding) that draw
    /// <paramref name="values"/> with <paramref name="patterns"/>, and the region the decoder must give.
    /// </summary>
    private static (byte[] Dictionary, byte[] Halftone, int[,] Region) HalftoneStreams(int[][,] patterns, int[,] values,
        int width, int height, int gx, int gy, int rx, int ry, int template, bool skip, int op, int defaultPixel,
        int dictionaryTemplate, int regionX = 0, int regionY = 0)
    {
        int pw = W(patterns[0]), ph = H(patterns[0]), count = patterns.Length;

        // 6.7.5: the patterns side by side, coded as one generic region with the first adaptive pixel HDPW to the left.
        var collective = new int[pw * count, ph];
        for (int g = 0; g < count; g++) Draw(collective, patterns[g], g * pw, 0, 4);
        var dictionaryCoder = new MqEncoder(GenericRegion.ContextCount);
        EncodeGeneric(dictionaryCoder, 0, collective, dictionaryTemplate, false, [-pw, 0, -3, -1, 2, -2, -2, -2], null);
        var dictionary = Concat([(byte)(dictionaryTemplate << 1), (byte)pw, (byte)ph], U32((uint)(count - 1)),
            dictionaryCoder.Finish());

        // 6.6.5: where each pattern goes, and the cells HSKIP leaves out.
        int gw = values.GetLength(0), gh = values.GetLength(1);
        (long X, long Y) Position(int ng, int mg) =>
            (((long)gx + (long)mg * ry + (long)ng * rx) >> 8, ((long)gy + (long)mg * rx - (long)ng * ry) >> 8);
        bool Outside(int ng, int mg)
        {
            var (x, y) = Position(ng, mg);
            return x + pw <= 0 || x >= width || y + ph <= 0 || y >= height;
        }
        var skipMap = new int[gw, gh];
        for (int mg = 0; mg < gh; mg++)
            for (int ng = 0; ng < gw; ng++)
                if (skip && Outside(ng, mg)) skipMap[ng, mg] = 1;

        // Annex C: Gray-coded bitplanes, the most significant first, through one arithmetic coder.
        int bpp = 0;
        while ((1 << bpp) < count) bpp++;
        int Bit(int ng, int mg, int j) => j >= bpp || skipMap[ng, mg] == 1 ? 0 : (values[ng, mg] >> j) & 1;
        var coder = new MqEncoder(GenericRegion.ContextCount);
        var at = GenericRegion.NominalAt(template).ToArray().Select(a => (int)a).ToArray();
        for (int j = bpp - 1; j >= 0; j--)
        {
            var plane = new int[gw, gh];
            for (int mg = 0; mg < gh; mg++)
                for (int ng = 0; ng < gw; ng++)
                    plane[ng, mg] = Bit(ng, mg, j) ^ Bit(ng, mg, j + 1);
            EncodeGeneric(coder, 0, plane, template, false, at, skip ? skipMap : null);
        }
        int flags = (template << 1) | (skip ? 8 : 0) | (op << 4) | (defaultPixel << 7);
        var vector = new byte[] { (byte)(rx >> 8), (byte)rx, (byte)(ry >> 8), (byte)ry };
        var halftone = Concat(RegionInfo(width, height, regionX, regionY, 0), [(byte)flags], U32((uint)gw), U32((uint)gh),
            U32((uint)gx), U32((uint)gy), vector, coder.Finish());

        // 6.6.5.2: the expected region, pattern by pattern.
        var region = new int[width, height];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                region[x, y] = defaultPixel;
        for (int mg = 0; mg < gh; mg++)
            for (int ng = 0; ng < gw; ng++)
            {
                if (Outside(ng, mg)) continue;
                var (x, y) = Position(ng, mg);
                Draw(region, patterns[values[ng, mg]], (int)x, (int)y, op);
            }
        return (dictionary, halftone, region);
    }
}
