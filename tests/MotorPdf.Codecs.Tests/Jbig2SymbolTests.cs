using MotorPdf.Codecs.Images.Arithmetic;
using MotorPdf.Codecs.Images.Jbig2;

namespace MotorPdf.Codecs.Tests;

/// <summary>
/// Symbol dictionaries, text regions and Huffman tables (T.88 6.4, 6.5, 7.4.2, 7.4.3, 7.4.13 and annexes A and B):
/// the pages of annex H that use them, the codes of the standard tables written out by hand from annex B, and
/// streams made here with the test encoder, whose expected images are drawn symbol by symbol.
/// </summary>
public partial class Jbig2Tests
{
    // ---------------------------------------------------------------- Annex H.1

    [Fact]
    public void Page_1_with_Huffman_coding_and_page_2_with_arithmetic_coding_are_the_same()
    {
        var segments = Jbig2Segment.ReadFile(AnnexHBytes());
        var huffman = new Jbig2Decoder(DecodeLimits.Default, 1);
        huffman.Process(segments);
        var arithmetic = new Jbig2Decoder(DecodeLimits.Default, 2);
        arithmetic.Process(segments);

        Assert.NotNull(huffman.Page);
        Assert.NotNull(arithmetic.Page);
        Assert.Equal(huffman.Page.Data, arithmetic.Page.Data);
        // The text region "capac" is 37 x 8 at (4, 1), above the generic region: something is drawn there.
        int black = 0;
        for (int y = 1; y < 9; y++)
            for (int x = 4; x < 41; x++)
                black += huffman.Page.Get(x, y);
        Assert.InRange(black, 30, 37 * 8 - 30);
    }

    [Fact]
    public void Page_3_builds_the_same_word_from_refined_and_aggregated_symbols()
    {
        var segments = Jbig2Segment.ReadFile(AnnexHBytes());
        var page1 = new Jbig2Decoder(DecodeLimits.Default, 1);
        page1.Process(segments);
        var page3 = new Jbig2Decoder(DecodeLimits.Default, 3);
        page3.Process(segments);

        Assert.NotNull(page1.Page);
        Assert.NotNull(page3.Page);
        Assert.Equal((37, 8), (page3.Page.Width, page3.Page.Height));
        Assert.Equal(page1.Page.Crop(4, 1, 37, 8).Data, page3.Page.Data);
    }

    // ---------------------------------------------------------------- Standard Huffman tables (annex B)

    [Theory]
    // B.1
    [InlineData(1, "0 0101", 5)]
    [InlineData(1, "10 00000001", 17)]
    [InlineData(1, "110 0000000000000011", 275)]
    [InlineData(1, "111 00000000000000000000000000000011", 65811)]
    // B.2
    [InlineData(2, "0", 0)]
    [InlineData(2, "10", 1)]
    [InlineData(2, "110", 2)]
    [InlineData(2, "1110 101", 8)]
    [InlineData(2, "11110 000001", 12)]
    [InlineData(2, "111110 00000000000000000000000000000000", 75)]
    // B.3
    [InlineData(3, "11111110 00000000", -256)]
    [InlineData(3, "11111111 00000000000000000000000000000001", -258)]
    [InlineData(3, "1111110 00000000000000000000000000000000", 75)]
    [InlineData(3, "1110 111", 10)]
    // B.4
    [InlineData(4, "0", 1)]
    [InlineData(4, "1110 100", 8)]
    [InlineData(4, "11110 000000", 12)]
    [InlineData(4, "11111 00000000000000000000000000000000", 76)]
    // B.5
    [InlineData(5, "1111110 00000000", -255)]
    [InlineData(5, "1111111 00000000000000000000000000000000", -256)]
    [InlineData(5, "111110 00000000000000000000000000000000", 76)]
    // B.6
    [InlineData(6, "00 0000011", 3)]
    [InlineData(6, "010 0000001", 129)]
    [InlineData(6, "1000 000000001", -1023)]
    [InlineData(6, "11100 0000000000", -2048)]
    [InlineData(6, "111110 00000000000000000000000000000000", -2049)]
    [InlineData(6, "111111 00000000000000000000000000000000", 2048)]
    // B.7
    [InlineData(7, "1011 00011", 3)]
    [InlineData(7, "000 00000001", -511)]
    [InlineData(7, "11110 00000000000000000000000000000000", -1025)]
    [InlineData(7, "11111 00000000000000000000000000000001", 2049)]
    // B.8
    [InlineData(8, "111111100 1", -6)]
    [InlineData(8, "111111101", -3)]
    [InlineData(8, "1111100", -2)]
    [InlineData(8, "11010", 2)]
    [InlineData(8, "111010", 3)]
    [InlineData(8, "1111101 00000000", 390)]
    [InlineData(8, "111111110 00000000000000000000000000000000", -16)]
    [InlineData(8, "111111111 00000000000000000000000000000000", 1670)]
    // B.9
    [InlineData(9, "11111100 0000", -31)]
    [InlineData(9, "1111100 1", -4)]
    // B.10
    [InlineData(10, "11111100", -5)]
    [InlineData(10, "11001", 2)]
    [InlineData(10, "110110", 3)]
    [InlineData(10, "1111100", 4)]
    [InlineData(10, "11111101", 5)]
    [InlineData(10, "1111101 00000000000", 2118)]
    [InlineData(10, "11111110 00000000000000000000000000000000", -22)]
    // B.11
    [InlineData(11, "0", 1)]
    [InlineData(11, "10 1", 3)]
    [InlineData(11, "1111100 0000", 29)]
    [InlineData(11, "1111111 00000000000000000000000000000000", 141)]
    // B.12
    [InlineData(12, "1111010", 10)]
    [InlineData(12, "11111110 00000", 41)]
    [InlineData(12, "11111111 00000000000000000000000000000000", 73)]
    // B.13
    [InlineData(13, "100", 2)]
    // B.14
    [InlineData(14, "0", 0)]
    [InlineData(14, "100", -2)]
    [InlineData(14, "101", -1)]
    [InlineData(14, "110", 1)]
    [InlineData(14, "111", 2)]
    // B.15
    [InlineData(15, "0", 0)]
    [InlineData(15, "100", -1)]
    [InlineData(15, "101", 1)]
    [InlineData(15, "1100", -2)]
    [InlineData(15, "1101", 2)]
    [InlineData(15, "11100 1", -3)]
    [InlineData(15, "11101 1", 4)]
    [InlineData(15, "111100 11", -5)]
    [InlineData(15, "111101 11", 8)]
    [InlineData(15, "1111100 1111", -9)]
    [InlineData(15, "1111101 1111", 24)]
    [InlineData(15, "1111110 00000000000000000000000000000000", -25)]
    [InlineData(15, "1111111 00000000000000000000000000000000", 25)]
    public void Standard_table_codes(int table, string bits, int expected)
    {
        var reader = Reader(bits);
        Assert.True(HuffmanTable.Standard(table).TryDecode(reader, out int value));
        Assert.Equal(expected, value);
    }

    [Theory]
    [InlineData(2, "111111")]
    [InlineData(3, "111110")]
    [InlineData(8, "01")]
    [InlineData(9, "00")]
    [InlineData(10, "10")]
    public void Standard_table_out_of_band_codes(int table, string bits) =>
        Assert.False(HuffmanTable.Standard(table).TryDecode(Reader(bits), out _));

    [Fact]
    public void A_user_table_segment_is_read_as_its_lines_say()
    {
        // The example of 7.4.13 (annex B.2): HTPS 2, HTRS 5, the range 0 to 65808 in three lines, no lower line.
        // It describes table B.1.
        byte[] segment = [0x42, 0, 0, 0, 0, 0, 1, 1, 0x10, 0x49, 0x23, 0x81, 0x80];
        var table = HuffmanTable.Parse(segment, 0, segment.Length);
        foreach (var (bits, expected) in new[] { ("0 0101", 5), ("10 00000001", 17), ("110 0000000000000011", 275),
                     ("111 00000000000000000000000000000011", 65811) })
            Assert.Equal(expected, table.Decode(Reader(bits)));
    }

    [Fact]
    public void Symbol_ID_code_lengths_of_the_example_of_7_4_3_1_7()
    {
        byte[] data = Concat([0x50, 0x03, 0x35, 0x32, 0x53], new byte[11],
            [0x35, 0x0F, 0x8B, 0x30, 0x9E, 0xB8, 0x5F, 0x1D, 0xD2, 0x83, 0x00]);
        var lengths = Jbig2Decoder.SymbolIdCodeLengths(new Jbig2BitReader(data, 0, data.Length), 32);
        Assert.Equal([0, 0, 0, 9, 6, 6, 6, 6, 3, 4, 4, 4, 4, 4, 4, 0, 7, 9, 8, 7, 5, 5, 5, 5, 5, 5, 3, 6, 7, 4, 7, 7], lengths);
    }

    [Fact]
    public void Broken_Huffman_codes_are_data_errors()
    {
        // B.11 has no out-of-band value, and a reader that ends in the middle of a code cannot go on.
        Assert.Throws<Jbig2DataException>(() => HuffmanTable.Standard(1).Decode(Reader("1")));
        Assert.Throws<Jbig2DataException>(() => HuffmanTable.Standard(2).Decode(Reader("111111")));
        // Only the code "0" exists: "1" matches nothing.
        var single = HuffmanTable.FromLengths([0, 1]);
        Assert.Throws<Jbig2DataException>(() => single.Decode(Reader("11111111")));
    }

    // ---------------------------------------------------------------- Arithmetic integers (annex A)

    [Fact]
    public void Arithmetic_integers_round_trip()
    {
        int?[] values = [0, 1, 3, 4, 19, 20, 83, 84, 339, 340, 4435, 4436, 100000, int.MaxValue, -1, -3, -4, -20, -340,
            -4436, -100000, -int.MaxValue, null, 7];
        var w = new Coder();
        foreach (var v in values)
        {
            w.Int(Coder.Iadw, v);
            w.Int(Coder.Iadh, v is null ? 5 : -(long)v.Value);
        }
        int[] ids = [0, 5, 7, 3, 3, 1];
        foreach (int id in ids) w.Id(id, 3);
        var data = w.Mq.Finish();

        var mq = new MqDecoder();
        mq.Start(data, 0, data.Length);
        IntegerDecoder iadw = new(), iadh = new();
        foreach (var v in values)
        {
            Assert.Equal(v is not null, iadw.TryDecode(mq, out int value));
            if (v is { } expected) Assert.Equal(expected, value);
            Assert.Equal(v is { } negated ? -negated : 5, iadh.Decode(mq));
        }
        var iaid = new SymbolIdDecoder(3);
        foreach (int id in ids) Assert.Equal(id, iaid.Decode(mq));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 0)]
    [InlineData(2, 1)]
    [InlineData(3, 2)]
    [InlineData(4, 2)]
    [InlineData(5, 3)]
    [InlineData(1024, 10)]
    [InlineData(1025, 11)]
    public void Symbol_code_length_is_the_bits_to_tell_the_symbols_apart(long count, int expected) =>
        Assert.Equal(expected, SymbolIdDecoder.CodeLength(count));

    // ---------------------------------------------------------------- Arithmetic text regions

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(3, false)]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(2, true)]
    [InlineData(3, true)]
    public void Text_region_with_each_reference_corner(int corner, bool transposed)
    {
        int[][,] symbols = [Pattern(5, 7, 1), Pattern(8, 4, 2), Pattern(3, 3, 3), Pattern(6, 6, 4)];
        // Overlapping instances combined with XOR, one partly outside the region and one refined.
        var refined = Changed(Pattern(7, 5, 5), 6);
        Placed[] placed =
        [
            new(0, 2, 1), new(1, 9, 2), new(2, 20, 0), new(3, 4, 6), new(1, 15, 9), new(0, -2, 12),
            new(2, 30, 14), new(3, 33, 15), new(0, 18, 18), new(1, 1, 19), new(3, 26, 20, refined, 1, -1),
        ];
        TextRegionRoundTrip(symbols, placed, 40, 26, corner, transposed, logStrips: 1, dsOffset: -2, op: 2, defaultPixel: 1,
            refine: true, refinementTemplate: 0, refinementAt: [-2, -1, 1, 1]);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(2, 3)]
    [InlineData(3, 15)]
    public void Text_region_with_strips_and_offsets(int logStrips, int dsOffset)
    {
        int[][,] symbols = [Pattern(4, 6, 7), Pattern(6, 3, 8), Pattern(2, 2, 9)];
        Placed[] placed = [new(0, 0, 0), new(1, 12, 3), new(2, 25, 5), new(0, 3, 9), new(1, 17, 13), new(2, 8, 20), new(0, 28, 21)];
        TextRegionRoundTrip(symbols, placed, 36, 28, 1, false, logStrips, dsOffset, op: 0, defaultPixel: 0, refine: false,
            refinementTemplate: 0, refinementAt: [-1, -1, -1, -1]);
    }

    [Fact]
    public void Text_region_with_refinement_template_1()
    {
        int[][,] symbols = [Pattern(6, 6, 10), Pattern(5, 8, 11)];
        Placed[] placed = [new(0, 1, 1), new(1, 9, 1, Changed(Pattern(4, 9, 12), 13), -1, 2), new(0, 16, 4, Pattern(8, 5, 14), 0, 0)];
        TextRegionRoundTrip(symbols, placed, 26, 12, 1, false, 0, 0, op: 0, defaultPixel: 0, refine: true,
            refinementTemplate: 1, refinementAt: [-1, -1, -1, -1]);
    }

    [Fact]
    public void A_dictionary_may_reuse_the_contexts_of_the_one_before()
    {
        int[][,] first = [Pattern(6, 5, 20), Pattern(7, 5, 21), Pattern(5, 8, 22)];
        int[][,] second = [Pattern(6, 6, 23), Pattern(9, 7, 24)];
        var (firstData, firstCoder) = DictionarySegment(first, retain: true);
        var (secondData, _) = DictionarySegment(second, inputCount: first.Length, reuse: firstCoder);

        // The text region refers to both: the first exports 3 symbols, the second only its own 2.
        int[][,] all = [.. first, .. second];
        Placed[] placed = [new(0, 0, 0), new(1, 7, 0), new(2, 15, 0), new(3, 21, 0), new(4, 28, 0)];
        var (text, expected) = TextSegment(all, placed, 38, 9, 1, false, 0, 0, 0, 0, false, 0, [-1, -1, -1, -1]);
        var data = Concat(
            Segment(0, 48, 1, PageInfo(38, 9)),
            Segment(1, 0, 1, firstData),
            Segment(2, 0, 1, secondData, [1]),
            Segment(3, 6, 1, text, [1, 2]));
        AssertImage(expected, Decode(data, 38, 9));
    }

    [Fact]
    public void Text_region_placed_as_an_intermediate_region_and_refined()
    {
        int[][,] symbols = [Pattern(5, 5, 30)];
        Placed[] placed = [new(0, 1, 1), new(0, 8, 2)];
        var (dict, _) = DictionarySegment(symbols);
        var (text, region) = TextSegment(symbols, placed, 16, 8, 1, false, 0, 0, 0, 0, false, 0, [-1, -1, -1, -1]);
        var final = Changed(region, 31);
        var data = Concat(
            Segment(0, 48, 1, PageInfo(16, 8)),
            Segment(1, 0, 1, dict),
            Segment(2, 4, 1, text, [1]),
            Segment(3, 42, 1, RefinementSegment(final, region, 0, 0, 1, false, [-1, -1, -1, -1]), [2]));
        AssertImage(final, Decode(data, 16, 8));
    }

    // ---------------------------------------------------------------- Huffman symbol dictionaries and text regions

    [Fact]
    public void Huffman_dictionary_with_refined_and_aggregated_symbols()
    {
        var x = Pattern(5, 6, 40);
        var y = Changed(x, 41);
        // Z is X with Y to its right, one pixel apart.
        var z = new int[11, 6];
        Draw(z, x, 0, 0, 0);
        Draw(z, y, 5, 0, 0);

        var (inputs, _) = DictionarySegment([x]);
        var refinement = new MqEncoder(RefinementRegion.ContextCount);
        EncodeRefinement(refinement, 0, y, x, 0, 0, 0, false, [-1, -1, -1, -1]);
        var refinementBytes = refinement.Finish();

        var bits = new BitWriter();
        bits.Add("1110 010");                   // DH, table B.4: 6
        bits.Add("1110 010");                   // DW, table B.2: 5
        bits.Add("0 0001");                     // AGGINST, table B.1: 1, a refinement of one symbol
        bits.Add("00");                         // ID of X, in 2 bits for 3 symbols
        bits.Add("0").Add("0");                 // RDX and RDY, table B.15: 0
        bits.B1(refinementBytes.Length).Align().Bytes(refinementBytes);
        bits.Add("1110 011");                   // DW: 6 more, 11
        bits.Add("0 0010");                     // AGGINST: 2, a text region
        bits.Add("0").Add("0");                 // DT, table B.11: 1 and 1, so the strip is at T = 0
        bits.Add("00 0000000");                 // FS, table B.6: 0
        bits.Add("00").Add("0");                // X, not refined
        bits.Add("00 1");                       // DS, table B.8: 1, so Y starts at 4 + 1 + 0
        bits.Add("01").Add("0");                // Y, not refined
        bits.Add("01");                         // DS out of band: the strip ends
        bits.Add("111111");                     // DW out of band: the height class ends
        bits.B1(0).B1(3);                       // Export flags: none, then the 3 symbols

        byte[] dict = Concat([0x00, 0x03], [0xFF, 0xFF, 0xFF, 0xFF], U32(3), U32(2), bits.ToArray());
        int[][,] exported = [x, y, z];
        Placed[] placed = [new(0, 0, 1), new(1, 7, 1), new(2, 14, 1)];
        var (text, expected) = TextSegment(exported, placed, 30, 8, 1, false, 0, 0, 0, 0, false, 0, [-1, -1, -1, -1]);
        var data = Concat(
            Segment(0, 48, 1, PageInfo(30, 8)),
            Segment(1, 0, 1, inputs),
            Segment(2, 0, 1, dict, [1]),
            Segment(3, 6, 1, text, [2]));
        AssertImage(expected, Decode(data, 30, 8));
    }

    [Fact]
    public void Huffman_dictionary_with_a_collective_bitmap_stored_as_it_is()
    {
        // Two symbols of height 3 and widths 3 and 5, side by side in one uncompressed 8 x 3 bitmap.
        var a = Pattern(3, 3, 50);
        var b = Pattern(5, 3, 51);
        var bits = new BitWriter();
        bits.Add("110");                        // DH, table B.4: 3
        bits.Add("1110 000");                   // DW, table B.2: 3
        bits.Add("110");                        // DW: 2 more, 5
        bits.Add("111111");                     // out of band
        bits.B1(0).Align();                     // BMSIZE 0: stored as it is
        for (int row = 0; row < 3; row++)
        {
            int v = 0;
            for (int col = 0; col < 8; col++) v = (v << 1) | (col < 3 ? a[col, row] : b[col - 3, row]);
            bits.Bytes([(byte)v]);
        }
        bits.B1(0).B1(2);
        byte[] dict = Concat([0x00, 0x01], U32(2), U32(2), bits.ToArray());

        Placed[] placed = [new(0, 1, 1), new(1, 6, 2)];
        var (text, expected) = TextSegment([a, b], placed, 14, 6, 1, false, 0, 0, 0, 0, false, 0, [-1, -1, -1, -1]);
        var data = Concat(Segment(0, 48, 1, PageInfo(14, 6)), Segment(1, 0, 1, dict), Segment(2, 6, 1, text, [1]));
        AssertImage(expected, Decode(data, 14, 6));
    }

    [Fact]
    public void Huffman_text_region_with_a_user_table_and_a_refined_instance()
    {
        int[][,] symbols = [Pattern(5, 4, 60), Pattern(4, 6, 61), Pattern(6, 5, 62)];
        var (dict, _) = DictionarySegment(symbols);
        byte[] table = [0x42, 0, 0, 0, 0, 0, 1, 1, 0x10, 0x49, 0x23, 0x81, 0x80];
        // Symbol 0 refined into 7 x 3 with RDW 2, RDH -1, RDX 1, RDY 0: offsets 2 and -1 (6.4.11).
        var refined = Pattern(7, 3, 63);
        var refinement = new MqEncoder(RefinementRegion.ContextCount);
        EncodeRefinement(refinement, 0, refined, symbols[0], 2, -1, 1, false, [-1, -1, -1, -1]);
        var refinementBytes = refinement.Finish();

        var bits = new BitWriter();
        // The code lengths of the run codes: only RUNCODE2, with length 1. Then three symbols of length 2.
        for (int i = 0; i < 35; i++) bits.Value(i == 2 ? 1 : 0, 4);
        bits.Add("0 0 0").Align();
        bits.Add("0");                          // DT, table B.11: 1, STRIPT = -2
        bits.Add("10 0");                       // DT: 2, the strip at T = 2
        bits.Add("0 0011");                     // FS, user table: 3
        bits.Add("1");                          // CURT: 1, T = 3
        bits.Add("10").Add("0");                // symbol 2, not refined: at (3, 3)
        bits.Add("11010");                      // DS, table B.8: 2, S = 3 + 5 + 2
        bits.Add("0");                          // CURT: 0, T = 2
        bits.Add("00").Add("1");                // symbol 0, refined
        bits.Add("1101").Add("100").Add("101").Add("0"); // RDW 2, RDH -1, RDX 1, RDY 0, table B.15
        bits.B1(refinementBytes.Length).Align().Bytes(refinementBytes); // at (10, 2)
        bits.Add("01");                         // DS out of band
        bits.Add("0");                          // DT: 1, the strip at T = 4
        bits.Add("10 00000100");                // FS: 20, S = 23
        bits.Add("1");                          // CURT: 1, T = 5
        bits.Add("01").Add("0");                // symbol 1 at (23, 5)
        bits.Add("01");                         // DS out of band

        // Huffman, refinement, 2 strips, TOPLEFT, OR, RTEMPLATE 1. FS from the user table, RDW to RDY from B.15.
        byte[] text = Concat(RegionInfo(30, 20, 0, 0, 0), [0x80, 0x17], [0x15, 0x43], U32(3), bits.ToArray());
        var expected = new int[30, 20];
        Draw(expected, symbols[2], 3, 3, 0);
        Draw(expected, refined, 10, 2, 0);
        Draw(expected, symbols[1], 23, 5, 0);
        var data = Concat(
            Segment(0, 48, 1, PageInfo(30, 20)),
            Segment(1, 0, 1, dict),
            Segment(2, 53, 1, table),
            Segment(3, 6, 1, text, [1, 2]));
        AssertImage(expected, Decode(data, 30, 20));
    }

    // ---------------------------------------------------------------- Broken data and limits

    [Fact]
    public void Broken_symbol_data_never_throws()
    {
        int[][,] symbols = [Pattern(5, 5, 70), Pattern(6, 4, 71)];
        var (dict, _) = DictionarySegment(symbols);
        var (text, _) = TextSegment(symbols, [new(0, 1, 1), new(1, 8, 2)], 16, 8, 1, false, 0, 0, 0, 0, false, 0, [-1, -1, -1, -1]);
        // Noise can turn the number of symbols into millions: they stop at the limit of pixels, small here so that the
        // test is quick.
        var small = new DecodeLimits { MaxImagePixels = 100_000 };
        var random = new Random(72);
        for (int i = 0; i < 200; i++)
        {
            var d = (byte[])dict.Clone();
            var t = (byte[])text.Clone();
            var target = random.Next(2) == 0 ? d : t;
            for (int k = 0; k < 3; k++) target[random.Next(target.Length)] = (byte)random.Next(256);
            var data = Concat(Segment(0, 48, 1, PageInfo(16, 8)), Segment(1, 0, 1, d), Segment(2, 6, 1, t, [1]));
            try
            {
                var image = new Jbig2Codec().Decode(data, null, SizeDict(16, 8), new TestResolver(small));
                Assert.Equal((16, 8), (image.Width, image.Height));
            }
            catch (PdfLimitException)
            {
                // A changed size or count may ask for more than the limits allow, which is refused on purpose.
            }
        }
    }

    [Fact]
    public void Text_region_referring_to_a_missing_symbol_keeps_the_page()
    {
        int[][,] symbols = [Pattern(5, 5, 80), Pattern(6, 4, 81)];
        var (text, _) = TextSegment(symbols, [new(1, 1, 1)], 16, 8, 1, false, 0, 0, 0, 0, false, 0, [-1, -1, -1, -1]);
        // No dictionary: every symbol ID is out of range.
        var data = Concat(Segment(0, 48, 1, PageInfo(16, 8)), Segment(1, 6, 1, text));
        var image = Decode(data, 16, 8);
        Assert.Equal((16, 8), (image.Width, image.Height));
    }

    // ---------------------------------------------------------------- Several pages at once

    [Fact]
    public void One_codec_decodes_several_streams_at_once_as_it_does_one_after_another()
    {
        // Pages are drawn in parallel and share the codec: it must keep nothing between calls.
        var streams = new List<(byte[] Data, int Width, int Height)>();
        for (int n = 0; n < 6; n++)
        {
            int[][,] symbols = [Pattern(5, 6, 100 + n), Pattern(7, 4, 110 + n), Pattern(4, 4, 120 + n)];
            var (dict, _) = DictionarySegment(symbols);
            Placed[] placed = [new(0, 1, 1), new(1, 8 + n, 2), new(2, 3, 9), new(0, 15, 10 - n)];
            var (text, _) = TextSegment(symbols, placed, 24, 16, n & 3, n > 2, 1, 0, 2, 0, false, 0, [-1, -1, -1, -1]);
            var generic = Pattern(20, 10, 130 + n);
            var data = Concat(
                Segment(0, 48, 1, PageInfo(24, 30)),
                Segment(1, 0, 1, dict),
                Segment(2, 6, 1, text, [1]),
                Segment(3, 38, 1, GenericSegment(generic, 2, 18, n & 3, n % 2 == 0, GenericRegion.NominalAt(n & 3).ToArray())));
            streams.Add((data, 24, 30));
        }

        var codec = new Jbig2Codec();
        var serial = streams.Select(s => codec.Decode(s.Data, null, SizeDict(s.Width, s.Height), new TestResolver()).Samples).ToList();
        var parallel = new byte[streams.Count * 8][];
        Parallel.For(0, parallel.Length, new ParallelOptions { MaxDegreeOfParallelism = 8 }, i =>
        {
            var s = streams[i % streams.Count];
            parallel[i] = codec.Decode(s.Data, null, SizeDict(s.Width, s.Height), new TestResolver()).Samples;
        });
        for (int i = 0; i < parallel.Length; i++) Assert.Equal(serial[i % streams.Count], parallel[i]);
    }

    // ---------------------------------------------------------------- Helpers

    private static Jbig2BitReader Reader(string bits)
    {
        var data = new BitWriter().Add(bits).ToArray();
        return new Jbig2BitReader(data, 0, data.Length);
    }

    private static int W(int[,] p) => p.GetLength(0);

    private static int H(int[,] p) => p.GetLength(1);

    /// <summary>Combines <paramref name="symbol"/> into <paramref name="target"/> at (x, y), clipped, as 6.4.5 draws it.</summary>
    private static void Draw(int[,] target, int[,] symbol, int x, int y, int op)
    {
        for (int j = 0; j < H(symbol); j++)
            for (int i = 0; i < W(symbol); i++)
            {
                int tx = x + i, ty = y + j;
                if (tx < 0 || ty < 0 || tx >= W(target) || ty >= H(target)) continue;
                int a = target[tx, ty], b = symbol[i, j];
                target[tx, ty] = op switch { 0 => a | b, 1 => a & b, 2 => a ^ b, 3 => 1 - (a ^ b), _ => b };
            }
    }

    /// <summary>A symbol instance: its top left corner, and the bitmap it is refined into, with RDX and RDY.</summary>
    private sealed record Placed(int Id, int X, int Y, int[,]? Refined = null, int Rdx = 0, int Rdy = 0);

    private static void TextRegionRoundTrip(int[][,] symbols, Placed[] placed, int width, int height, int corner, bool transposed,
        int logStrips, int dsOffset, int op, int defaultPixel, bool refine, int refinementTemplate, sbyte[] refinementAt)
    {
        var (dict, _) = DictionarySegment(symbols);
        var (text, expected) = TextSegment(symbols, placed, width, height, corner, transposed, logStrips, dsOffset, op,
            defaultPixel, refine, refinementTemplate, refinementAt);
        var data = Concat(Segment(0, 48, 1, PageInfo(width, height)), Segment(1, 0, 1, dict), Segment(2, 6, 1, text, [1]));
        AssertImage(expected, Decode(data, width, height));
    }

    /// <summary>
    /// An arithmetic symbol dictionary (7.4.2) of new symbols, template 0 with the nominal AT pixels, coded in height
    /// classes of consecutive symbols of the same height. It exports only its new symbols.
    /// </summary>
    private static (byte[] Data, Coder Coder) DictionarySegment(int[][,] symbols, int inputCount = 0, Coder? reuse = null,
        bool retain = false)
    {
        var w = new Coder();
        if (reuse is not null) w.Mq.CopyContextsFrom(reuse.Mq, Coder.Gb, GenericRegion.ContextCount);
        sbyte[] at = [3, -1, -3, -1, 2, -2, -2, -2];
        int lastHeight = 0;
        for (int i = 0; i < symbols.Length;)
        {
            int h = H(symbols[i]);
            w.Int(Coder.Iadh, h - lastHeight);
            lastHeight = h;
            int lastWidth = 0;
            for (; i < symbols.Length && H(symbols[i]) == h; i++)
            {
                w.Int(Coder.Iadw, W(symbols[i]) - lastWidth);
                lastWidth = W(symbols[i]);
                EncodeGeneric(w.Mq, Coder.Gb, symbols[i], 0, false, at);
            }
            w.Int(Coder.Iadw, null);
        }
        w.Int(Coder.Iaex, inputCount);
        w.Int(Coder.Iaex, symbols.Length);
        int flags = (reuse is not null ? 0x100 : 0) | (retain ? 0x200 : 0);
        var data = Concat([(byte)(flags >> 8), (byte)flags], at.Select(a => (byte)a).ToArray(), U32((uint)symbols.Length),
            U32((uint)symbols.Length), w.Mq.Finish());
        return (data, w);
    }

    /// <summary>
    /// An arithmetic text region segment (7.4.3) at (0, 0) that places the instances, grouped in strips by their T.
    /// Returns it with the region it should decode to, drawn here symbol by symbol.
    /// </summary>
    private static (byte[] Data, int[,] Expected) TextSegment(int[][,] symbols, Placed[] placed, int width, int height,
        int corner, bool transposed, int logStrips, int dsOffset, int op, int defaultPixel, bool refine, int refinementTemplate,
        sbyte[] refinementAt)
    {
        var expected = new int[width, height];
        if (defaultPixel != 0)
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                    expected[x, y] = 1;
        foreach (var q in placed) Draw(expected, q.Refined ?? symbols[q.Id], q.X, q.Y, op);

        var w = new Coder();
        EncodeText(w, symbols, placed, logStrips, corner, transposed, dsOffset, refine, refinementTemplate, refinementAt);
        int flags = (refine ? 2 : 0) | (logStrips << 2) | (corner << 4) | (transposed ? 0x40 : 0) | (op << 7) |
            (defaultPixel << 9) | ((dsOffset & 31) << 10) | (refinementTemplate << 15);
        var atBytes = refine && refinementTemplate == 0 ? refinementAt.Select(a => (byte)a).ToArray() : [];
        var data = Concat(RegionInfo(width, height, 0, 0, 0), [(byte)(flags >> 8), (byte)flags], atBytes,
            U32((uint)placed.Length), w.Mq.Finish());
        return (data, expected);
    }

    /// <summary>
    /// Codes the instances as 6.4.5 reads them. The reference corner of each instance gives its S and T (T and S when
    /// transposed), and S is coded as the difference with where the procedure stands after the instance before.
    /// </summary>
    private static void EncodeText(Coder w, int[][,] symbols, Placed[] placed, int logStrips, int corner, bool transposed,
        int dsOffset, bool refine, int refinementTemplate, sbyte[] refinementAt)
    {
        int strips = 1 << logStrips;
        bool right = (corner & 2) != 0, bottom = (corner & 1) == 0;
        int idLength = SymbolIdDecoder.CodeLength(symbols.Length);
        var items = placed.Select(q =>
        {
            var bitmap = q.Refined ?? symbols[q.Id];
            int xr = right ? q.X + W(bitmap) - 1 : q.X;
            int yr = bottom ? q.Y + H(bitmap) - 1 : q.Y;
            int s = transposed ? yr : xr, t = transposed ? xr : yr;
            int strip = (int)Math.Floor(t / (double)strips) * strips;
            return (Q: q, Width: W(bitmap), Height: H(bitmap), S: s, T: t, Strip: strip);
        }).ToList();

        long stripT = -strips;
        w.Int(Coder.Iadt, 1);
        long firstS = 0;
        foreach (var group in items.GroupBy(i => i.Strip).OrderBy(g => g.Key))
        {
            w.Int(Coder.Iadt, (int)((group.Key - stripT) / strips));
            stripT = group.Key;
            long curS = 0;
            bool first = true;
            foreach (var i in group)
            {
                int before = !transposed && right ? i.Width - 1 : transposed && bottom ? i.Height - 1 : 0;
                int after = !transposed && !right ? i.Width - 1 : transposed && !bottom ? i.Height - 1 : 0;
                long s = i.S - before;
                if (first) w.Int(Coder.Iafs, (int)(s - firstS));
                else w.Int(Coder.Iads, (int)(s - curS - dsOffset));
                if (first) firstS = s;
                first = false;
                curS = i.S + after;
                if (strips > 1) w.Int(Coder.Iait, (int)(i.T - stripT));
                w.Id(i.Q.Id, idLength);
                if (!refine) continue;
                w.Int(Coder.Iari, i.Q.Refined is null ? 0 : 1);
                if (i.Q.Refined is not { } r) continue;
                var original = symbols[i.Q.Id];
                int rdw = W(r) - W(original), rdh = H(r) - H(original);
                w.Int(Coder.Iardw, rdw);
                w.Int(Coder.Iardh, rdh);
                w.Int(Coder.Iardx, i.Q.Rdx);
                w.Int(Coder.Iardy, i.Q.Rdy);
                EncodeRefinement(w.Mq, Coder.Gr, r, original, (rdw >> 1) + i.Q.Rdx, (rdh >> 1) + i.Q.Rdy, refinementTemplate,
                    false, refinementAt);
            }
            w.Int(Coder.Iads, null);
        }
    }

    /// <summary>
    /// One MQ encoder with every context a symbol dictionary or a text region uses, each procedure in its own range:
    /// the generic and refinement contexts, the integer procedures of A.2 and the symbol IDs of A.3.
    /// </summary>
    private sealed class Coder
    {
        public const int Gb = 0, Gr = 1 << 16, IaBase = Gr + (1 << 13), Iaid = IaBase + 13 * 512;
        public const int Iaai = 0, Iadh = 1, Iads = 2, Iadt = 3, Iadw = 4, Iaex = 5, Iafs = 6, Iait = 7, Iardh = 8, Iardw = 9,
            Iardx = 10, Iardy = 11, Iari = 12;

        public readonly MqEncoder Mq = new(Iaid + (1 << 12));

        /// <summary>A.2 backwards: sign, prefix and value bits, each in the context of the bits before. Null is OOB.</summary>
        public void Int(int procedure, long? value)
        {
            int cx = IaBase + procedure * 512;
            int prev = 1;
            void Bit(int d)
            {
                Mq.Encode(cx + prev, d);
                prev = prev < 256 ? (prev << 1) | d : (((prev << 1) | d) & 511) | 256;
            }

            if (value is not { } v)
            {
                foreach (int d in new[] { 1, 0, 0, 0 }) Bit(d);
                return;
            }
            Bit(v < 0 ? 1 : 0);
            v = Math.Abs(v);
            var (prefix, bits, offset) = v < 4 ? ("0", 2, 0L) : v < 20 ? ("10", 4, 4L) : v < 84 ? ("110", 6, 20L)
                : v < 340 ? ("1110", 8, 84L) : v < 4436 ? ("11110", 12, 340L) : ("11111", 32, 4436L);
            foreach (char ch in prefix) Bit(ch - '0');
            v -= offset;
            for (int i = bits - 1; i >= 0; i--) Bit((int)((v >> i) & 1));
        }

        /// <summary>A.3 backwards: the bits of the ID from the most significant, each in the context of the ones before.</summary>
        public void Id(int id, int length)
        {
            int prev = 1;
            for (int i = length - 1; i >= 0; i--)
            {
                int d = (id >> i) & 1;
                Mq.Encode(Iaid + prev, d);
                prev = (prev << 1) | d;
            }
        }
    }

    /// <summary>Writes Huffman-coded data bit by bit, most significant first, from strings of 0 and 1.</summary>
    private sealed class BitWriter
    {
        private readonly List<byte> _bytes = [];
        private int _bits;

        public BitWriter Add(string bits)
        {
            foreach (char ch in bits)
                if (ch is '0' or '1') Bit(ch - '0');
            return this;
        }

        public BitWriter Value(long value, int count)
        {
            for (int i = count - 1; i >= 0; i--) Bit((int)((value >> i) & 1));
            return this;
        }

        /// <summary>A value in table B.1.</summary>
        public BitWriter B1(int value) =>
            value < 16 ? Add("0").Value(value, 4) : value < 272 ? Add("10").Value(value - 16, 8) : Add("110").Value(value - 272, 16);

        public BitWriter Align()
        {
            _bits = (_bits + 7) & ~7;
            return this;
        }

        public BitWriter Bytes(byte[] bytes)
        {
            Align();
            foreach (byte b in bytes) Value(b, 8);
            return this;
        }

        private void Bit(int d)
        {
            if ((_bits & 7) == 0 && _bits / 8 == _bytes.Count) _bytes.Add(0);
            if (d != 0) _bytes[_bits >> 3] |= (byte)(0x80 >> (_bits & 7));
            _bits++;
        }

        public byte[] ToArray()
        {
            while (_bytes.Count * 8 < _bits) _bytes.Add(0);
            return [.. _bytes];
        }
    }
}
