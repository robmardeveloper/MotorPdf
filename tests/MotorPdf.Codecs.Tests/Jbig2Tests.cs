using System.Buffers.Binary;
using System.Reflection;
using MotorPdf.Codecs.Images.Arithmetic;
using MotorPdf.Codecs.Images.Ccitt;
using MotorPdf.Codecs.Images.Jbig2;

namespace MotorPdf.Codecs.Tests;

/// <summary>
/// The JBIG2Decode filter: the example of ITU T.88 annex H.1, and streams made here with a plain MQ encoder
/// (T.88 annex E.2) and contexts written pixel by pixel from the figures of clause 6, apart from the decoder.
/// </summary>
public partial class Jbig2Tests
{
    // ---------------------------------------------------------------- Annex H.1

    // The datastream of T.88 annex H.1: a sequential file of three pages. Page 1 has a generic region coded with
    // MMR (segment 4) and page 2 the same region coded with the arithmetic coder, template 0 and TPGDON (segment 11).
    private const string AnnexH =
        "974A42320D0A1A0A010000000300000000000100000000180001000000010000" +
        "0001E9CBF40026AF04BFF0782FE0004000000001300001000000130000004000" +
        "0000380000000000000000010000000000020001010000001C00010000000200" +
        "000002E5CDF80079E0841081F08210861079F000800000000307420002010000" +
        "003100000025000000080000000400000001000C090010000000050110000000" +
        "0000000000000000000000000C4007087041D0000000042700010000002C0000" +
        "00360000002C000000040000000B000126A071CEA7FFFFFFFFFFFFFFFFFFFFFF" +
        "FFFFFFFFFFFFFFFFF8F0000000051001010000002D0104040000000F20D18461" +
        "1845F2F97C8F11C39E45F2F97D42850AAA84622FEEEC446222352A0A83B9DCEE" +
        "77800000000617200501000000570000002000000024000000100000000F0001" +
        "0000000800000009000000000000000004000000AAAAAAAA8008008036D5556B" +
        "5AD40040042EE952D2D2D28AA54A00200223E09524B4928A4A925492D24A292A" +
        "4940040040000000073100010000000000000008300002000000130000004000" +
        "0000380000000000000000010000000000090001020000001B080002FF000000" +
        "02000000024FE78C200E1DC7CF0111C4B26FFFAC0000000A0740000902000000" +
        "1F00000025000000080000000400000001000C08000000058D6E5A124085FFAC" +
        "0000000B27000200000023000000360000002C000000040000000B000803FFFD" +
        "FF02FEFEFE04EEED87FBCB2BFFAC0000000C1001020000001C0604040000000F" +
        "90716B6D99A7AA497DF2E5481FDC68BC6E40BBFFAC0000000D17200C02000000" +
        "3E0000002000000024000000100000000F000200000008000000090000000000" +
        "0000000400000087CB821E66A414EB3C4A15FACCD6F3B16F4CEDBFA7BFFFAC00" +
        "00000E310002000000000000000F300003000000130000002500000008000000" +
        "00000000000100000000001000010000000016080002FF00000001000000014F" +
        "E78D681B142F3FFFAC000000110021100300000020080202FFFFFFFFFF000000" +
        "03000000024FE9D7D590C3B526A7FB6D14983FFFAC0000001207201103000000" +
        "2500000025000000080000000000000000008C1200000004A95C8BF4C37D966A" +
        "28E5768FFFAC00000013310003000000000000001433000000000000";

    private static byte[] AnnexHBytes() => Convert.FromHexString(AnnexH);

    [Fact]
    public void Reads_every_segment_header_of_the_annex_H_file()
    {
        var segments = Jbig2Segment.ReadFile(AnnexHBytes());
        Assert.Equal(21, segments.Count);
        Assert.Equal(Enumerable.Range(0, 21).Select(i => (uint)i), segments.Select(s => s.Number));
        Assert.Equal([0, 48, 0, 7, 39, 16, 23, 49, 48, 0, 7, 39, 16, 23, 49, 48, 0, 0, 7, 49, 51], segments.Select(s => s.Type));
        Assert.Equal([0u, 2u], segments[3].Referred);
        Assert.Equal([5u], segments[6].Referred);
        Assert.Equal(44, segments[4].Length);
        Assert.Equal(35, segments[11].Length);
        Assert.Equal(3u, segments[18].Page);
    }

    [Fact]
    public void The_MMR_and_the_arithmetic_generic_regions_of_annex_H_give_the_same_bitmap()
    {
        var segments = Jbig2Segment.ReadFile(AnnexHBytes());
        var mmr = new Jbig2Decoder(DecodeLimits.Default);
        mmr.Process(segments.Where(s => s.Number is 1 or 4));
        var arithmetic = new Jbig2Decoder(DecodeLimits.Default);
        arithmetic.Process(segments.Where(s => s.Number is 8 or 11));

        Assert.NotNull(mmr.Page);
        Assert.NotNull(arithmetic.Page);
        Assert.Equal((64, 56), (mmr.Page.Width, mmr.Page.Height));
        Assert.Equal(mmr.Page.Data, arithmetic.Page.Data);
        // The region is 54 x 44 at (4, 11): something is drawn there and nothing outside it.
        int black = 0;
        for (int y = 0; y < 56; y++)
            for (int x = 0; x < 64; x++)
            {
                int v = mmr.Page.Get(x, y);
                black += v;
                if (x < 4 || x >= 58 || y < 11 || y >= 55) Assert.Equal(0, v);
            }
        Assert.InRange(black, 100, 54 * 44 - 100);
    }

    [Fact]
    public void Decodes_the_three_pages_of_annex_H_without_failing()
    {
        var segments = Jbig2Segment.ReadFile(AnnexHBytes());
        for (uint page = 1; page <= 3; page++)
        {
            var decoder = new Jbig2Decoder(DecodeLimits.Default, page);
            decoder.Process(segments);
            Assert.NotNull(decoder.Page);
        }
    }

    // ---------------------------------------------------------------- Generic regions

    [Theory]
    [InlineData(0, false)]
    [InlineData(0, true)]
    [InlineData(1, false)]
    [InlineData(1, true)]
    [InlineData(2, false)]
    [InlineData(2, true)]
    [InlineData(3, false)]
    [InlineData(3, true)]
    public void Generic_region_with_each_template(int template, bool tpgdon)
    {
        var bitmap = Pattern(70, 37, seed: template * 2 + (tpgdon ? 1 : 0));
        var at = GenericRegion.NominalAt(template).ToArray();
        var data = Concat(
            Segment(0, 48, 1, PageInfo(70, 37)),
            Segment(1, 39, 1, GenericSegment(bitmap, 0, 0, template, tpgdon, at)));
        AssertImage(bitmap, Decode(data, 70, 37));
    }

    [Fact]
    public void Generic_region_with_moved_adaptive_pixels()
    {
        var bitmap = Pattern(45, 30, seed: 9);
        sbyte[] at0 = [-1, -2, 4, -1, -5, 0, 1, -3];
        AssertImage(bitmap, Decode(Concat(
            Segment(0, 48, 1, PageInfo(45, 30)),
            Segment(1, 38, 1, GenericSegment(bitmap, 0, 0, 0, false, at0))), 45, 30));
        sbyte[] at1 = [-2, 0];
        AssertImage(bitmap, Decode(Concat(
            Segment(0, 48, 1, PageInfo(45, 30)),
            Segment(1, 38, 1, GenericSegment(bitmap, 0, 0, 2, true, at1))), 45, 30));
    }

    [Fact]
    public void Generic_region_coded_with_MMR_matches_the_CCITT_decoder()
    {
        // The libtiff fixture of the CCITT tests is a T.6 picture of 203 x 41, the coding JBIG2 MMR uses.
        var g4 = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "ccitt_g4.bin"));
        var parms = TestResolver.Dict(("K", TestResolver.Int(-1)), ("Columns", TestResolver.Int(203)), ("Rows", TestResolver.Int(41)));
        var expected = new CcittFaxCodec().Decode(g4, parms, PdfDictionary.Empty, new TestResolver());

        var region = Concat(RegionInfo(203, 41, 0, 0, 0), [0x01], g4);
        var image = Decode(Concat(Segment(0, 48, 1, PageInfo(203, 41)), Segment(1, 39, 1, region)), 203, 41);
        Assert.Equal(expected.Samples, image.Samples);
    }

    [Fact]
    public void Generic_region_of_unknown_length_ends_at_its_marker_and_row_count()
    {
        var bitmap = Pattern(40, 20, seed: 4);
        var coded = GenericSegment(bitmap, 0, 0, 1, false, GenericRegion.NominalAt(1).ToArray());
        // 7.2.7: the data length is 0xFFFFFFFF, and the data ends with FF AC and the number of rows, here 12.
        var segment = Segment(1, 38, 1, coded);
        BinaryPrimitives.WriteUInt32BigEndian(segment.AsSpan(segment.Length - coded.Length - 4), 0xFFFFFFFF);
        var data = Concat(Segment(0, 48, 1, PageInfo(40, 20)), segment, U32(12), Segment(2, 49, 1, []));
        var segments = Jbig2Segment.ReadEmbedded(data);
        Assert.Equal([48, 38, 49], segments.Select(s => s.Type));

        var image = Decode(data, 40, 20);
        var expected = new int[40, 20];
        for (int y = 0; y < 12; y++)
            for (int x = 0; x < 40; x++)
                expected[x, y] = bitmap[x, y];
        AssertImage(expected, image);
    }

    // ---------------------------------------------------------------- Page composition

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void Regions_are_combined_with_their_operator(int op)
    {
        var first = Pattern(30, 20, seed: 1);
        var second = Pattern(20, 15, seed: 2);
        var data = Concat(
            Segment(0, 48, 1, PageInfo(40, 30)),
            Segment(1, 39, 1, GenericSegment(first, 2, 3, 0, false, GenericRegion.NominalAt(0).ToArray())),
            Segment(2, 39, 1, GenericSegment(second, 15, 10, 2, false, GenericRegion.NominalAt(2).ToArray(), op)));
        var expected = new int[40, 30];
        for (int y = 0; y < 20; y++)
            for (int x = 0; x < 30; x++)
                expected[x + 2, y + 3] = first[x, y];
        for (int y = 0; y < 15; y++)
            for (int x = 0; x < 20; x++)
            {
                int a = expected[x + 15, y + 10], b = second[x, y];
                expected[x + 15, y + 10] = op switch { 0 => a | b, 1 => a & b, 2 => a ^ b, 3 => 1 - (a ^ b), _ => b };
            }
        AssertImage(expected, Decode(data, 40, 30));
    }

    [Fact]
    public void The_page_starts_with_its_default_pixel_and_regions_outside_are_clipped()
    {
        var region = Pattern(20, 10, seed: 3);
        var data = Concat(
            Segment(0, 48, 1, PageInfo(16, 12, defaultPixel: 1)),
            Segment(1, 39, 1, GenericSegment(region, 8, 6, 3, false, GenericRegion.NominalAt(3).ToArray(), op: 4)));
        var expected = new int[16, 12];
        for (int y = 0; y < 12; y++)
            for (int x = 0; x < 16; x++)
                expected[x, y] = x >= 8 && y >= 6 ? region[x - 8, y - 6] : 1;
        AssertImage(expected, Decode(data, 16, 12));
    }

    [Fact]
    public void A_striped_page_of_unknown_height_grows_with_its_stripes()
    {
        var top = Pattern(24, 8, seed: 5);
        var bottom = Pattern(24, 8, seed: 6);
        var data = Concat(
            Segment(0, 48, 1, PageInfo(24, -1, striped: 8)),
            Segment(1, 39, 1, GenericSegment(top, 0, 0, 0, true, GenericRegion.NominalAt(0).ToArray())),
            Segment(2, 50, 1, U32(7)),
            Segment(3, 39, 1, GenericSegment(bottom, 0, 8, 0, true, GenericRegion.NominalAt(0).ToArray())),
            Segment(4, 50, 1, U32(15)),
            Segment(5, 49, 1, []));
        var decoder = new Jbig2Decoder(DecodeLimits.Default);
        decoder.Process(Jbig2Segment.ReadEmbedded(data));
        Assert.Equal(16, decoder.Page!.Height);

        // Without /Height in the image dictionary the page gives the size.
        var image = new Jbig2Codec().Decode(data, null, PdfDictionary.Empty, new TestResolver());
        var expected = new int[24, 16];
        for (int y = 0; y < 8; y++)
            for (int x = 0; x < 24; x++)
            {
                expected[x, y] = top[x, y];
                expected[x, y + 8] = bottom[x, y];
            }
        AssertImage(expected, image);
    }

    [Fact]
    public void Segments_of_other_pages_are_skipped()
    {
        var mine = Pattern(16, 8, seed: 7);
        var other = Pattern(16, 8, seed: 8);
        var data = Concat(
            Segment(0, 48, 1, PageInfo(16, 8)),
            Segment(1, 39, 2, GenericSegment(other, 0, 0, 0, false, GenericRegion.NominalAt(0).ToArray())),
            Segment(2, 39, 1, GenericSegment(mine, 0, 0, 0, false, GenericRegion.NominalAt(0).ToArray())));
        AssertImage(mine, Decode(data, 16, 8));
    }

    // ---------------------------------------------------------------- Refinement

    [Theory]
    [InlineData(0, false)]
    [InlineData(0, true)]
    [InlineData(1, false)]
    [InlineData(1, true)]
    public void Refinement_of_an_intermediate_region(int template, bool tpgron)
    {
        var rough = Pattern(33, 21, seed: 10);
        var fine = Changed(rough, seed: 11);
        sbyte[] at = template == 0 ? [-1, -1, -1, -1] : [];
        var data = Concat(
            Segment(0, 48, 1, PageInfo(40, 30)),
            Segment(1, 36, 1, GenericSegment(rough, 3, 4, 0, false, GenericRegion.NominalAt(0).ToArray())),
            Segment(2, 42, 1, RefinementSegment(fine, rough, 3, 4, template, tpgron, at), referred: [1]));
        var expected = new int[40, 30];
        for (int y = 0; y < 21; y++)
            for (int x = 0; x < 33; x++)
                expected[x + 3, y + 4] = fine[x, y];
        AssertImage(expected, Decode(data, 40, 30));
    }

    [Fact]
    public void Refinement_with_moved_adaptive_pixels_and_a_chain_of_intermediate_regions()
    {
        var rough = Pattern(25, 18, seed: 12);
        var middle = Changed(rough, seed: 13);
        var fine = Changed(middle, seed: 14);
        sbyte[] at = [1, -1, -2, 1];
        var data = Concat(
            Segment(0, 48, 1, PageInfo(30, 20)),
            Segment(1, 36, 1, GenericSegment(rough, 1, 1, 1, false, GenericRegion.NominalAt(1).ToArray())),
            Segment(2, 40, 1, RefinementSegment(middle, rough, 1, 1, 0, true, at), referred: [1]),
            Segment(3, 43, 1, RefinementSegment(fine, middle, 1, 1, 0, false, at), referred: [2]));
        var expected = new int[30, 20];
        for (int y = 0; y < 18; y++)
            for (int x = 0; x < 25; x++)
                expected[x + 1, y + 1] = fine[x, y];
        AssertImage(expected, Decode(data, 30, 20));
    }

    [Fact]
    public void Refinement_without_a_referred_region_refines_the_page()
    {
        var page = Pattern(32, 24, seed: 15);
        var part = new int[12, 10];
        for (int y = 0; y < 10; y++)
            for (int x = 0; x < 12; x++)
                part[x, y] = page[x + 5, y + 7];
        var fine = Changed(part, seed: 16);
        var data = Concat(
            Segment(0, 48, 1, PageInfo(32, 24)),
            Segment(1, 39, 1, GenericSegment(page, 0, 0, 0, false, GenericRegion.NominalAt(0).ToArray())),
            Segment(2, 43, 1, RefinementSegment(fine, part, 5, 7, 1, false, [])));
        var expected = (int[,])page.Clone();
        for (int y = 0; y < 10; y++)
            for (int x = 0; x < 12; x++)
                expected[x + 5, y + 7] = fine[x, y];
        AssertImage(expected, Decode(data, 32, 24));
    }

    // ---------------------------------------------------------------- JBIG2Globals, broken data and limits

    [Fact]
    public void Globals_are_decoded_first_and_shared_by_number()
    {
        var rough = Pattern(20, 12, seed: 17);
        var fine = Changed(rough, seed: 18);
        // A region kept in the globals, on page 0, and refined by the image stream.
        var globals = Segment(0, 36, 0, GenericSegment(rough, 2, 2, 0, false, GenericRegion.NominalAt(0).ToArray()));
        var data = Concat(
            Segment(1, 48, 1, PageInfo(24, 16)),
            Segment(2, 42, 1, RefinementSegment(fine, rough, 2, 2, 1, true, []), referred: [0]));
        var parms = TestResolver.Dict(("JBIG2Globals", new PdfStream(PdfDictionary.Empty, globals)));
        var image = new Jbig2Codec().Decode(data, parms, SizeDict(24, 16), new TestResolver());
        var expected = new int[24, 16];
        for (int y = 0; y < 12; y++)
            for (int x = 0; x < 20; x++)
                expected[x + 2, y + 2] = fine[x, y];
        AssertImage(expected, image);
    }

    [Fact]
    public void A_file_header_in_the_stream_or_the_globals_is_skipped()
    {
        // ISO 32000-2, 7.4.7: the file header shall not be in the stream and should be removed if it is.
        // Here both are sequential files: the id, flags 1 (sequential, page count known) and one page.
        byte[] header = [0x97, 0x4A, 0x42, 0x32, 0x0D, 0x0A, 0x1A, 0x0A, 0x01, 0, 0, 0, 1];
        var rough = Pattern(20, 12, seed: 17);
        var fine = Changed(rough, seed: 18);
        var globals = Concat(header, Segment(0, 36, 0, GenericSegment(rough, 2, 2, 0, false, GenericRegion.NominalAt(0).ToArray())));
        var data = Concat(header,
            Segment(1, 48, 1, PageInfo(24, 16)),
            Segment(2, 42, 1, RefinementSegment(fine, rough, 2, 2, 1, true, []), referred: [0]));
        var parms = TestResolver.Dict(("JBIG2Globals", new PdfStream(PdfDictionary.Empty, globals)));
        var image = new Jbig2Codec().Decode(data, parms, SizeDict(24, 16), new TestResolver());
        var expected = new int[24, 16];
        for (int y = 0; y < 12; y++)
            for (int x = 0; x < 20; x++)
                expected[x + 2, y + 2] = fine[x, y];
        AssertImage(expected, image);
    }

    [Fact]
    public void Broken_data_never_throws_and_keeps_the_size_of_the_image()
    {
        var bitmap = Pattern(50, 30, seed: 19);
        var data = Concat(
            Segment(0, 48, 1, PageInfo(50, 30)),
            Segment(1, 36, 1, GenericSegment(bitmap, 0, 0, 0, true, GenericRegion.NominalAt(0).ToArray())),
            Segment(2, 42, 1, RefinementSegment(Changed(bitmap, seed: 20), bitmap, 0, 0, 0, true, [-1, -1, -1, -1]), referred: [1]));
        var random = new Random(21);
        for (int cut = 0; cut <= data.Length; cut += 3)
        {
            var image = Decode(data[..cut], 50, 30);
            Assert.Equal((50, 30, 1, 1), (image.Width, image.Height, image.Components, image.BitsPerComponent));
            Assert.Equal(7 * 30, image.Samples.Length);

            var noisy = (byte[])data.Clone();
            for (int k = 0; k < 4; k++) noisy[random.Next(noisy.Length)] = (byte)random.Next(256);
            // Noise may turn a size into one over the limits: that is the only exception allowed.
            try { Decode(noisy, 50, 30); }
            catch (PdfLimitException) { }
        }
        Assert.All(Decode([], 8, 4).Samples, b => Assert.Equal(0xFF, b));
    }

    [Fact]
    public void Sizes_over_the_limits_are_refused()
    {
        var small = new DecodeLimits { MaxImagePixels = 10_000 };
        var huge = Segment(0, 48, 1, PageInfo(200_000, 200_000));
        Assert.Throws<PdfLimitException>(() =>
            new Jbig2Codec().Decode(huge, null, SizeDict(10, 10), new TestResolver(small)));
        Assert.Throws<PdfLimitException>(() =>
            new Jbig2Codec().Decode([], null, SizeDict(1000, 1000), new TestResolver(small)));
        var region = Concat(Segment(0, 48, 1, PageInfo(10, 10)), Segment(1, 39, 1, Concat(RegionInfo(50_000, 50_000, 0, 0, 0), [0, 0, 0])));
        Assert.Throws<PdfLimitException>(() =>
            new Jbig2Codec().Decode(region, null, SizeDict(10, 10), new TestResolver(small)));
    }

    [Fact]
    public void Decoding_stops_when_cancelled()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var limits = DecodeLimits.Default with { Cancellation = cts.Token };
        var bitmap = Pattern(30, 30, seed: 22);
        var data = Concat(Segment(0, 48, 1, PageInfo(30, 30)),
            Segment(1, 39, 1, GenericSegment(bitmap, 0, 0, 0, false, GenericRegion.NominalAt(0).ToArray())));
        Assert.ThrowsAny<OperationCanceledException>(() =>
            new Jbig2Codec().Decode(data, null, SizeDict(30, 30), new TestResolver(limits)));
    }

    [Fact]
    public void The_test_encoder_gives_the_coded_bytes_of_annex_H2()
    {
        // The encoder these tests use is checked against the standard before it is trusted.
        var decisions = Convert.FromHexString("000200510000 00C0035287 2AAAAAAAAA82C02000FCD79EF6BF7FED904F46A3BF".Replace(" ", ""));
        var encoder = new MqEncoder(1);
        for (int i = 0; i < decisions.Length * 8; i++) encoder.Encode(0, (decisions[i >> 3] >> (7 - (i & 7))) & 1);
        Assert.Equal(Convert.FromHexString("84C73BFCE1A1430402200000410DBB86F4317FFF88FF37471ADB6ADFFFAC"), encoder.Finish());
    }

    // ---------------------------------------------------------------- Helpers

    private static DecodedImage Decode(byte[] data, int width, int height) =>
        new Jbig2Codec().Decode(data, null, SizeDict(width, height), new TestResolver());

    private static PdfDictionary SizeDict(int width, int height) =>
        TestResolver.Dict(("Width", TestResolver.Int(width)), ("Height", TestResolver.Int(height)));

    /// <summary>The image holds 0 for black, JBIG2 1, so a pixel of the bitmap is the inverse of the sample.</summary>
    private static void AssertImage(int[,] expected, DecodedImage image)
    {
        int width = expected.GetLength(0), height = expected.GetLength(1);
        Assert.Equal((width, height), (image.Width, image.Height));
        int stride = (width + 7) / 8;
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int sample = (image.Samples[y * stride + (x >> 3)] >> (7 - (x & 7))) & 1;
                Assert.True(expected[x, y] == 1 - sample, $"pixel ({x}, {y})");
            }
    }

    /// <summary>A picture with runs, repeated rows and noise, so that every context and TPGDON are used.</summary>
    private static int[,] Pattern(int width, int height, int seed)
    {
        var random = new Random(seed);
        var p = new int[width, height];
        for (int y = 0; y < height; y++)
        {
            if (y > 0 && random.Next(4) == 0)
            {
                for (int x = 0; x < width; x++) p[x, y] = p[x, y - 1];
                continue;
            }
            int v = random.Next(2);
            for (int x = 0; x < width; x++)
            {
                if (random.Next(5) == 0) v ^= 1;
                p[x, y] = v;
            }
        }
        return p;
    }

    /// <summary>A copy with a few pixels flipped, as a refinement would correct.</summary>
    private static int[,] Changed(int[,] source, int seed)
    {
        var random = new Random(seed);
        var p = (int[,])source.Clone();
        int count = p.Length / 12;
        for (int i = 0; i < count; i++)
        {
            int x = random.Next(p.GetLength(0)), y = random.Next(p.GetLength(1));
            p[x, y] ^= 1;
        }
        return p;
    }

    private static int Pixel(int[,] p, int x, int y) =>
        x >= 0 && y >= 0 && x < p.GetLength(0) && y < p.GetLength(1) ? p[x, y] : 0;

    // The template pixels of figures 3 to 6, from the most significant bit of the context to the least.
    // "A1" to "A4" stand for the adaptive pixels.
    private static (int X, int Y, int At)[] GenericTemplate(int template) => template switch
    {
        0 => [(0, 0, 4), (-1, -2, 0), (0, -2, 0), (1, -2, 0), (0, 0, 3), (0, 0, 2),
              (-2, -1, 0), (-1, -1, 0), (0, -1, 0), (1, -1, 0), (2, -1, 0), (0, 0, 1),
              (-4, 0, 0), (-3, 0, 0), (-2, 0, 0), (-1, 0, 0)],
        1 => [(-1, -2, 0), (0, -2, 0), (1, -2, 0), (2, -2, 0),
              (-2, -1, 0), (-1, -1, 0), (0, -1, 0), (1, -1, 0), (2, -1, 0), (0, 0, 1),
              (-3, 0, 0), (-2, 0, 0), (-1, 0, 0)],
        2 => [(-1, -2, 0), (0, -2, 0), (1, -2, 0),
              (-2, -1, 0), (-1, -1, 0), (0, -1, 0), (1, -1, 0), (0, 0, 1),
              (-2, 0, 0), (-1, 0, 0)],
        _ => [(-3, -1, 0), (-2, -1, 0), (-1, -1, 0), (0, -1, 0), (1, -1, 0), (0, 0, 1),
              (-4, 0, 0), (-3, 0, 0), (-2, 0, 0), (-1, 0, 0)],
    };

    // Figures 8 to 11: the context that codes whether a row is typical.
    private static int GenericSltp(int template) => template switch { 0 => 0x9B25, 1 => 0x0795, 2 => 0x00E5, _ => 0x0195 };

    /// <summary>Region information (7.4.1), the generic region flags and AT bytes, and the coded data.</summary>
    private static byte[] GenericSegment(int[,] p, int x, int y, int template, bool tpgdon, sbyte[] at, int op = 0)
    {
        var encoder = new MqEncoder(GenericRegion.ContextCount);
        EncodeGeneric(encoder, 0, p, template, tpgdon, at);
        int atBytes = template == 0 ? 8 : 2;
        byte flags = (byte)((template << 1) | (tpgdon ? 8 : 0));
        return Concat(RegionInfo(p.GetLength(0), p.GetLength(1), x, y, op), [flags], at.Take(atBytes).Select(a => (byte)a).ToArray(),
            encoder.Finish());
    }

    /// <summary>Codes the pixels of a generic region (6.2.5) with the contexts that start at <paramref name="cxBase"/>.</summary>
    private static void EncodeGeneric(MqEncoder encoder, int cxBase, int[,] p, int template, bool tpgdon, sbyte[] at) =>
        EncodeGeneric(encoder, cxBase, p, template, tpgdon, at.Select(a => (int)a).ToArray(), null);

    /// <summary>The same with adaptive pixels of any reach, and pixels where <paramref name="skip"/> is 1 left out (USESKIP).</summary>
    private static void EncodeGeneric(MqEncoder encoder, int cxBase, int[,] p, int template, bool tpgdon, int[] at, int[,]? skip)
    {
        int width = p.GetLength(0), height = p.GetLength(1);
        var layout = GenericTemplate(template);
        bool ltp = false;
        for (int row = 0; row < height; row++)
        {
            if (tpgdon)
            {
                bool same = true;
                for (int col = 0; col < width && same; col++) same = p[col, row] == Pixel(p, col, row - 1);
                encoder.Encode(cxBase + GenericSltp(template), same != ltp ? 1 : 0);
                ltp = same;
                if (ltp) continue;
            }
            for (int col = 0; col < width; col++)
            {
                if (skip is not null && skip[col, row] == 1) continue;
                int cx = 0;
                foreach (var t in layout)
                {
                    int dx = t.At == 0 ? t.X : at[2 * (t.At - 1)];
                    int dy = t.At == 0 ? t.Y : at[2 * (t.At - 1) + 1];
                    cx = (cx << 1) | Pixel(p, col + dx, row + dy);
                }
                encoder.Encode(cxBase + cx, p[col, row]);
            }
        }
    }

    /// <summary>A refinement region segment (7.4.7) coding <paramref name="p"/> against <paramref name="reference"/>.</summary>
    private static byte[] RefinementSegment(int[,] p, int[,] reference, int x, int y, int template, bool tpgron, sbyte[] at)
    {
        var encoder = new MqEncoder(RefinementRegion.ContextCount);
        EncodeRefinement(encoder, 0, p, reference, 0, 0, template, tpgron, at);
        byte flags = (byte)(template | (tpgron ? 2 : 0));
        var atBytes = template == 0 ? at.Select(a => (byte)a).ToArray() : [];
        return Concat(RegionInfo(p.GetLength(0), p.GetLength(1), x, y, 4), [flags], atBytes, encoder.Finish());
    }

    /// <summary>
    /// Codes <paramref name="p"/> as a refinement of <paramref name="r0"/> (6.3.5), whose pixel (x - dx, y - dy) lies under
    /// pixel (x, y), with the contexts that start at <paramref name="cxBase"/>.
    /// </summary>
    private static void EncodeRefinement(MqEncoder encoder, int cxBase, int[,] p, int[,] r0, int rdx, int rdy, int template,
        bool tpgron, sbyte[] at)
    {
        int width = p.GetLength(0), height = p.GetLength(1);
        int R(int x, int y) => Pixel(r0, x - rdx, y - rdy);
        int sltp = template == 0 ? 0x100 : 0x080;
        bool ltp = false;
        for (int row = 0; row < height; row++)
        {
            if (tpgron)
            {
                // A row is typical when every pixel with a uniform 3 x 3 neighbourhood in the reference has its value.
                bool typical = true;
                for (int col = 0; col < width && typical; col++)
                    if (Uniform(r0, col - rdx, row - rdy) is { } u) typical = p[col, row] == u;
                encoder.Encode(cxBase + sltp, typical != ltp ? 1 : 0);
                ltp = typical;
            }
            for (int col = 0; col < width; col++)
            {
                if (ltp && Uniform(r0, col - rdx, row - rdy) is not null) continue;
                int cx = 0;
                // Figures 12 and 13: the pixels of the region, then those of the reference, from bit 0 up.
                (int X, int Y)[] own = template == 0
                    ? [(-1, 0), (1, -1), (0, -1), (at[0], at[1])]
                    : [(-1, 0), (1, -1), (0, -1), (-1, -1)];
                (int X, int Y)[] refs = template == 0
                    ? [(1, 1), (0, 1), (-1, 1), (1, 0), (0, 0), (-1, 0), (1, -1), (0, -1), (at[2], at[3])]
                    : [(1, 1), (0, 1), (1, 0), (0, 0), (-1, 0), (0, -1)];
                int bit = 0;
                foreach (var (dx, dy) in own) cx |= Pixel(p, col + dx, row + dy) << bit++;
                foreach (var (dx, dy) in refs) cx |= R(col + dx, row + dy) << bit++;
                encoder.Encode(cxBase + cx, p[col, row]);
            }
        }
    }

    private static int? Uniform(int[,] r, int x, int y)
    {
        int sum = 0;
        for (int j = -1; j <= 1; j++)
            for (int i = -1; i <= 1; i++)
                sum += Pixel(r, x + i, y + j);
        return sum == 0 ? 0 : sum == 9 ? 1 : null;
    }

    /// <summary>A segment header in the embedded form (7.2), with short page and referred numbers.</summary>
    private static byte[] Segment(uint number, int type, int page, byte[] data, uint[]? referred = null)
    {
        referred ??= [];
        var header = new List<byte>();
        header.AddRange(U32(number));
        header.Add((byte)type);
        header.Add((byte)(referred.Length << 5));
        foreach (uint r in referred) header.Add((byte)r);
        header.Add((byte)page);
        header.AddRange(U32((uint)data.Length));
        return Concat(header.ToArray(), data);
    }

    /// <summary>Page information (7.4.8). A height of -1 is unknown and <paramref name="striped"/> the largest stripe.</summary>
    private static byte[] PageInfo(int width, int height, int defaultPixel = 0, int striped = 0)
    {
        var d = Concat(U32((uint)width), U32((uint)height), U32(0), U32(0), [(byte)(defaultPixel << 2)], [0, 0]);
        if (striped > 0) BinaryPrimitives.WriteUInt16BigEndian(d.AsSpan(17), (ushort)(0x8000 | striped));
        return d;
    }

    private static byte[] RegionInfo(int width, int height, int x, int y, int op) =>
        Concat(U32((uint)width), U32((uint)height), U32((uint)x), U32((uint)y), [(byte)op]);

    private static byte[] U32(uint v)
    {
        var b = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(b, v);
        return b;
    }

    private static byte[] Concat(params byte[][] parts) => parts.SelectMany(p => p).ToArray();

    /// <summary>
    /// The MQ encoder of T.88 annex E.2 (INITENC, ENCODE, RENORME, BYTEOUT, FLUSH), only for making test data.
    /// It takes the probability table from the decoder, so both use the same states.
    /// </summary>
    private sealed class MqEncoder(int contexts)
    {
        private static readonly ushort[] Qe = Table<ushort>("Qe");
        private static readonly byte[] NextMps = Table<byte>("NextMps");
        private static readonly byte[] NextLps = Table<byte>("NextLps");
        private static readonly bool[] Switch = Table<bool>("Switch");

        private readonly byte[] _index = new byte[contexts];
        private readonly byte[] _mps = new byte[contexts];
        private readonly List<byte> _out = [];
        private uint _a = 0x8000;
        private uint _c;
        private int _ct = 12;
        // The byte being written. -1 stands for the byte before the first one, which is never output.
        private int _b = -1;

        private static T[] Table<T>(string name) =>
            (T[])typeof(MqDecoder).GetField(name, BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;

        /// <summary>Starts from the context states another encoder ended with, as a dictionary that reuses contexts does.</summary>
        public void CopyContextsFrom(MqEncoder other, int start, int count)
        {
            Array.Copy(other._index, start, _index, start, count);
            Array.Copy(other._mps, start, _mps, start, count);
        }

        public void Encode(int cx, int d)
        {
            int i = _index[cx];
            uint qe = Qe[i];
            _a -= qe;
            if (d == _mps[cx])
            {
                if ((_a & 0x8000) != 0)
                {
                    _c += qe;
                    return;
                }
                if (_a < qe) _a = qe;
                else _c += qe;
                _index[cx] = NextMps[i];
            }
            else
            {
                if (_a < qe) _c += qe;
                else _a = qe;
                if (Switch[i]) _mps[cx] ^= 1;
                _index[cx] = NextLps[i];
            }
            do
            {
                _a <<= 1;
                _c <<= 1;
                if (--_ct == 0) ByteOut();
            }
            while ((_a & 0x8000) == 0);
        }

        private int B
        {
            get => _b < 0 ? 0 : _out[_b];
            set => _out[_b] = (byte)value;
        }

        private void Put(int value)
        {
            _b++;
            _out.Add((byte)value);
        }

        private void ByteOut()
        {
            if (_b >= 0 && B == 0xFF)
            {
                Put((int)(_c >> 20));
                _c &= 0xFFFFF;
                _ct = 7;
            }
            else if (_c < 0x8000000)
            {
                Put((int)(_c >> 19));
                _c &= 0x7FFFF;
                _ct = 8;
            }
            else
            {
                if (_b >= 0) B++;
                if (_b >= 0 && B == 0xFF)
                {
                    _c &= 0x7FFFFFF;
                    Put((int)(_c >> 20));
                    _c &= 0xFFFFF;
                    _ct = 7;
                }
                else
                {
                    Put((int)(_c >> 19));
                    _c &= 0x7FFFF;
                    _ct = 8;
                }
            }
        }

        public byte[] Finish()
        {
            uint temp = _c + _a;
            _c |= 0xFFFF;
            if (_c >= temp) _c -= 0x8000;
            _c <<= _ct;
            ByteOut();
            _c <<= _ct;
            ByteOut();
            if (B != 0xFF) Put(0xFF);
            Put(0xAC);
            return [.. _out];
        }
    }
}
