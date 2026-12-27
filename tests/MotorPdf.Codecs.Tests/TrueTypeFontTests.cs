using MotorPdf.Codecs.Fonts;
using static MotorPdf.Codecs.Tests.TrueTypeBuilder;

namespace MotorPdf.Codecs.Tests;

public class TrueTypeFontTests
{
    // Glyph 1: a square, all points on the curve. Units per em 2000, so the outline comes out halved.
    private static readonly byte[] Square = SimpleGlyph([(0, 0, true), (1000, 0, true), (1000, 1400, true), (0, 1400, true)]);

    // Glyph 2: four off-curve points only (a rounded shape). Every on-curve point is implied.
    private static readonly byte[] Round = SimpleGlyph([(0, 500, false), (500, 1000, false), (1000, 500, false), (500, 0, false)]);

    // Glyph 3: the square moved by (200, 100), plus the square at half size.
    private static readonly byte[] Composite = CompositeGlyph((1, 200, 100, null), (1, 0, 0, 0.5));

    // Glyph 4: a composite that contains itself.
    private static readonly byte[] SelfLoop = CompositeGlyph((4, 0, 0, null));

    private static TrueTypeFont Font(DecodeLimits? limits = null) => TrueTypeFont.Parse(
        Build([[], Square, Round, Composite, SelfLoop], [1000, 1200, 1100, 1300, 0], Cmap('A', 'D', 0x1F600, 2)),
        limits ?? DecodeLimits.Default);

    [Fact]
    public void Header()
    {
        var f = Font();
        Assert.Equal(UnitsPerEm, f.UnitsPerEm);
        Assert.Equal(5, f.NumGlyphs);
    }

    [Fact]
    public void CmapFormats()
    {
        var f = Font();
        Assert.Equal(1, f.MapCharacter(3, 1, 'A'));
        Assert.Equal(4, f.MapCharacter(3, 1, 'D'));
        Assert.Equal(0, f.MapCharacter(3, 1, 'E'));
        Assert.Equal(1, f.MapCharacter(1, 0, 'A'));
        Assert.Equal(0, f.MapCharacter(1, 0, 'B'));
        Assert.Equal(2, f.MapCharacter(3, 10, 0x1F600));
        Assert.Equal(0, f.MapCharacter(3, 0, 'A')); // no such subtable
        Assert.True(f.HasCmap(3, 1));
    }

    [Fact]
    public void Advances_InThousandths() =>
        Assert.Equal(600, Font().GetAdvance(1));

    [Fact]
    public void SimpleGlyph_LinesScaledToThousand()
    {
        var path = new PdfPath();
        Assert.True(Font().WriteOutline(1, path));
        Assert.Equal([PathVerb.MoveTo, PathVerb.LineTo, PathVerb.LineTo, PathVerb.LineTo, PathVerb.Close], path.Verbs);
        Assert.Equal([0.0, 0, 500, 0, 500, 700, 0, 700], path.Points);
    }

    [Fact]
    public void AllOffCurve_ImpliedPointsGiveFourCurves()
    {
        var path = new PdfPath();
        Assert.True(Font().WriteOutline(2, path));
        Assert.Equal([PathVerb.MoveTo, PathVerb.CubicTo, PathVerb.CubicTo, PathVerb.CubicTo, PathVerb.CubicTo, PathVerb.Close], path.Verbs);
        // Starts half way between the last and the first point: (500,0) and (0,500) give (250,250), halved.
        Assert.Equal(125, path.Points[0], 9);
        Assert.Equal(125, path.Points[1], 9);
        // The last curve ends where it started.
        Assert.Equal(125, path.Points[^2], 9);
        Assert.Equal(125, path.Points[^1], 9);
    }

    [Fact]
    public void Composite_OffsetsAndScale()
    {
        var path = new PdfPath();
        Assert.True(Font().WriteOutline(3, path));
        Assert.Equal(10, path.Verbs.Count);
        // First part moved by (200,100) font units, that is (100,50) in thousandths.
        Assert.Equal(100, path.Points[0], 9);
        Assert.Equal(50, path.Points[1], 9);
        // Second part at half size: the square's far corner (1000,1400) gives (250,350).
        Assert.Equal(250, path.Points[12], 9);
        Assert.Equal(350, path.Points[13], 9);
    }

    [Fact]
    public void Composite_ThatContainsItselfHitsTheLimit() =>
        Assert.Throws<PdfLimitException>(() => Font().WriteOutline(4, new PdfPath()));

    [Fact]
    public void MissingGlyphs_WriteNothing()
    {
        var f = Font();
        var path = new PdfPath();
        Assert.False(f.WriteOutline(0, path));   // empty .notdef
        Assert.False(f.WriteOutline(99, path));  // out of range
        Assert.False(f.WriteOutline(-1, path));
        Assert.True(path.IsEmpty);
    }

    [Fact]
    public void TruncatedGlyph_WritesNothing()
    {
        var cut = Square[..^4]; // the y coordinates run past the end of the glyph
        var font = TrueTypeFont.Parse(Build([[], cut], [0, 0], Cmap('A', 'A', 1, 1)), DecodeLimits.Default);
        var path = new PdfPath();
        Assert.False(font.WriteOutline(1, path));
        Assert.True(path.IsEmpty);
    }

    [Fact]
    public void TruncatedFont_StillOpensWhatIsThere()
    {
        var full = Build([[], Square, Round], [0, 0, 0], Cmap('A', 'B', 1, 1));
        // Cut inside the last table: tables before it keep working.
        var f = TrueTypeFont.Parse(full.AsMemory()[..^10], DecodeLimits.Default);
        Assert.Equal(1, f.MapCharacter(3, 1, 'A'));
    }

    [Fact]
    public void Garbage_ThrowsFormatErrorOrOpens()
    {
        var rng = new Random(3);
        var good = Build([[], Square, Round, Composite], [0, 0, 0, 0], Cmap('A', 'D', 1, 1));
        for (int i = 0; i < 300; i++)
        {
            var bad = (byte[])good.Clone();
            for (int k = 0; k < 10; k++) bad[rng.Next(bad.Length)] = (byte)rng.Next(256);
            try
            {
                var f = TrueTypeFont.Parse(bad, DecodeLimits.Default);
                for (int g = 0; g < 5; g++) { f.WriteOutline(g, new PdfPath()); f.GetAdvance(g); f.MapCharacter(3, 1, 'A' + g); }
            }
            catch (PdfFormatException) { }
            catch (PdfLimitException) { }
        }
    }

    [Fact]
    public void A_cmap_subtable_whose_offset_is_outside_its_place_is_dropped()
    {
        // (3,1) points far past the end of cmap, (0,3) points at the cmap header itself (which reads as a format 0
        // full of record bytes), and (1,0) is a good format 0 that gives 'A' glyph 1.
        var f0 = new Bytes().U16(0).U16(262).U16(0);
        for (int i = 0; i < 256; i++) f0.U8(i == 'A' ? 1 : 0);
        var cmap = new Bytes().U16(0).U16(3).U16(3).U16(1).U32(0x7FFFFFF0).U16(0).U16(3).U32(0).U16(1).U16(0).U32(28)
            .Raw(f0.ToArray()).ToArray();
        var f = TrueTypeFont.Parse(Build([[], Square], [1000, 1200], cmap), DecodeLimits.Default);
        Assert.False(f.HasCmap(3, 1));
        Assert.False(f.HasCmap(0, 3));
        Assert.False(f.CmapDamaged);   // one good subtable is left
        Assert.Equal(0, f.MapCharacter(3, 1, 'A'));
        Assert.Equal(1, f.MapCharacter(1, 0, 'A'));
    }

    [Fact]
    public void Loca_out_of_order_still_finds_each_glyph()
    {
        // Glyph 1 is stored after glyph 2, so the next loca entry is lower than its own. The glyph then runs at most
        // to the end of glyf, since its own data says where it stops.
        var font = Build([[], Square, Round], [0, 0, 0], Cmap('A', 'B', 1, 1));
        int square = (Square.Length + 3) & ~3, round = (Round.Length + 3) & ~3;
        var loca = Table(font, "loca");
        foreach (var (entry, value) in new[] { (0, square + round), (1, square), (2, 0), (3, square + round) })
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(font.AsSpan(loca + entry * 4), (uint)value);
        // Glyph 1 now points at the round data and glyph 2 at the square.
        var f = TrueTypeFont.Parse(font, DecodeLimits.Default);
        var first = new PdfPath();
        var second = new PdfPath();
        Assert.True(f.WriteOutline(1, first));
        Assert.True(f.WriteOutline(2, second));
        Assert.Contains(PathVerb.CubicTo, first.Verbs);
        Assert.Equal([0.0, 0, 500, 0, 500, 700, 0, 700], second.Points);
        Assert.False(f.WriteOutline(0, new PdfPath()));
    }

    [Fact]
    public void An_invalid_loca_format_is_read_from_the_size_of_loca()
    {
        // indexToLocFormat 256 is neither 0 nor 1. loca has a 32-bit offset per glyph, so it is the long form.
        var font = Build([[], Square, Round], [0, 0, 0], Cmap('A', 'B', 1, 1));
        System.Buffers.Binary.BinaryPrimitives.WriteInt16BigEndian(font.AsSpan(Table(font, "head") + 50), 256);
        var path = new PdfPath();
        Assert.True(TrueTypeFont.Parse(font, DecodeLimits.Default).WriteOutline(1, path));
        Assert.Equal([0.0, 0, 500, 0, 500, 700, 0, 700], path.Points);
    }

    // Glyph 1 of the bearing tests: a square that starts at x = 400 font units (200 in thousandths).
    private static readonly byte[] Shifted = SimpleGlyph([(400, 0, true), (1000, 0, true), (1000, 1400, true), (400, 1400, true)]);

    private static double[] Outline(byte[] font, int glyph)
    {
        var path = new PdfPath();
        Assert.True(TrueTypeFont.Parse(font, DecodeLimits.Default).WriteOutline(glyph, path));
        return [.. path.Points];
    }

    [Fact]
    public void BearingDifferentFromXMin_MovesTheGlyphToXMinMinusTheBearing()
    {
        // Bearing 0 against xMin 400: the origin is at x = 400, so the square starts at 0. Poppler and MuPDF agree.
        var font = Build([[], Shifted], [1000, 1200], [0, 0], 2, Cmap('A', 'A', 1, 1));
        Assert.Equal([0.0, 0, 300, 0, 300, 700, 0, 700], Outline(font, 1));
        // Bearing 100: the square starts 100 units (50 thousandths) right of the origin.
        font = Build([[], Shifted], [1000, 1200], [0, 100], 2, Cmap('A', 'A', 1, 1));
        Assert.Equal([50.0, 0, 350, 0, 350, 700, 50, 700], Outline(font, 1));
    }

    [Fact]
    public void BearingEqualToXMin_LeavesTheGlyphWhereItIs()
    {
        var font = Build([[], Shifted], [1000, 1200], [0, 400], 2, Cmap('A', 'A', 1, 1));
        Assert.Equal([200.0, 0, 500, 0, 500, 700, 200, 700], Outline(font, 1));
    }

    [Fact]
    public void BearingAtXZeroFlag_IsNotLookedAt()
    {
        // Bit 1 of head.flags says the bearing is at x = 0. FreeType places the glyph by hmtx anyway.
        var font = Build([[], Shifted], [1000, 1200], [0, 0], 2, Cmap('A', 'A', 1, 1));
        int flags = Table(font, "head") + 16;
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(font.AsSpan(flags), 2);
        Assert.Equal([0.0, 0, 300, 0, 300, 700, 0, 700], Outline(font, 1));
    }

    [Fact]
    public void Composite_UsesItsOwnBearingNotThoseOfItsParts()
    {
        // Glyph 2 is the shifted square moved by (100, 0). Its header says xMin 0 and its bearing is 50, so the
        // whole composite moves 50 units right. The bearing of glyph 1 (0, against xMin 400) only counts when
        // glyph 1 is drawn on its own.
        var composite = CompositeGlyph((1, 100, 0, null));
        var font = Build([[], Shifted, composite], [1000, 1200, 1200], [0, 0, 50], 3, Cmap('A', 'B', 1, 1));
        Assert.Equal([275.0, 0, 575, 0, 575, 700, 275, 700], Outline(font, 2));
        Assert.Equal([0.0, 0, 300, 0, 300, 700, 0, 700], Outline(font, 1));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void Composite_WithUseMyMetrics_TakesTheShiftOfThatComponent(int flaggedPart)
    {
        // An accented letter: the shifted square (bearing 0 against xMin 400, so it moves 400 units left) placed
        // 100 units right, and an accent at x = 0. The composite's own bearing (500) is not used, and neither is the
        // component's offset: Poppler and MuPDF move the whole letter by the square's shift alone.
        var accent = SimpleGlyph([(0, 1500, true), (100, 1500, true), (100, 1600, true), (0, 1600, true)]);
        var composite = flaggedPart == 0
            ? CompositeGlyph((1, 100, 0, null), (2, 0, 0, null))
            : CompositeGlyph((2, 0, 0, null), (1, 100, 0, null));
        int flags = 10 + flaggedPart * 8; // header, then 8 bytes per part (flags, glyph, two word offsets)
        composite[flags] |= 0x02; // USE_MY_METRICS is 0x0200
        var font = Build([[], Shifted, accent, composite], [1000, 1200, 1200, 1200], [0, 0, 0, 500], 4, Cmap('A', 'C', 1, 1));
        var points = Outline(font, 3);
        double[] square = [50.0, 0, 350, 0, 350, 700, 50, 700], accentStart = [-200.0, 750];
        Assert.Equal(flaggedPart == 0 ? square : accentStart, points[..(flaggedPart == 0 ? 8 : 2)]);
        Assert.Equal(flaggedPart == 0 ? accentStart : square, flaggedPart == 0 ? points[8..10] : points[8..16]);
    }

    [Fact]
    public void Composite_WithADamagedRecord_IsNotMovedAndDoesNotFail()
    {
        // The record list is cut right after the first part's flags: neither the shift nor the outline can be read,
        // and the glyph is reported missing, without an exception.
        var composite = CompositeGlyph((1, 100, 0, null), (1, 0, 0, null))[..12];
        composite[10] |= 0x02;
        var font = Build([[], Shifted, composite], [1000, 1200, 1200], [0, 0, 0], 3, Cmap('A', 'B', 1, 1));
        Assert.False(TrueTypeFont.Parse(font, DecodeLimits.Default).WriteOutline(2, new PdfPath()));
    }

    [Fact]
    public void GlyphPastTheLongMetrics_TakesItsBearingFromTheShortList()
    {
        // One long metric, then a bearing for glyph 1 alone.
        var font = Build([[], Shifted], [1000], [0, 0], 1, Cmap('A', 'A', 1, 1));
        Assert.Equal([0.0, 0, 300, 0, 300, 700, 0, 700], Outline(font, 1));
    }

    [Fact]
    public void BearingMissingFromAShortHmtx_LeavesTheGlyphWhereItIs()
    {
        // One long metric and no list after it: glyph 1 has no bearing, so its coordinates stand.
        var font = Build([[], Shifted], [1000], [0], 1, Cmap('A', 'A', 1, 1));
        Assert.Equal([200.0, 0, 500, 0, 500, 700, 200, 700], Outline(font, 1));
        // No long metrics at all says nothing either.
        font = Build([[], Shifted], [], [], 0, Cmap('A', 'A', 1, 1));
        Assert.Equal([200.0, 0, 500, 0, 500, 700, 200, 700], Outline(font, 1));
    }

    /// <summary>Offset of a table in a font built by <see cref="TrueTypeBuilder.Build(byte[][], int[], byte[], ValueTuple{string, byte[]}[])"/>.</summary>
    private static int Table(byte[] font, string tag)
    {
        int count = font[4] << 8 | font[5];
        for (int i = 0; i < count; i++)
        {
            int rec = 12 + i * 16;
            if (System.Text.Encoding.ASCII.GetString(font, rec, 4) == tag)
                return (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(font.AsSpan(rec + 8));
        }
        throw new InvalidOperationException(tag);
    }
}
