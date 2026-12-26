using System.Security.Cryptography;
using MotorPdf.Codecs.Fonts;
using static MotorPdf.Codecs.Tests.TestResolver;

namespace MotorPdf.Codecs.Tests;

/// <summary>
/// The substitute outlines for fonts with no program: which file stands in for which font, that the files are
/// embedded unchanged, and that a simple font with no program draws with them but keeps the Adobe widths.
/// </summary>
public class SubstituteFontsTests
{
    private static readonly PdfFontFactory Factory = new();
    private static readonly TestResolver R = new();

    private static PdfName N(string s) => PdfName.Get(s);
    private static PdfArray Arr(params PdfObject[] items) => new(items);

    // sha256 of each file as downloaded (TeX Gyre from CTAN) or extracted (Foxit, by tools/codecs/extract_foxit.py).
    public static TheoryData<string, string, string> Files => new()
    {
        { "Helvetica", "texgyreheros-regular.otf", "6ae1a09d5a940367b7aaaa91ee8bd8a2c333bfe193e7096e23f931357d62081f" },
        { "Helvetica-Bold", "texgyreheros-bold.otf", "b170162835f4efc288886dd4231406dc47e19b614cf4416836635599d44a7d60" },
        { "Helvetica-Oblique", "texgyreheros-italic.otf", "6473df7fa107b3fb4be38973710afe22b0640c2ac076d5337cf126bed9aa108c" },
        { "Helvetica-BoldOblique", "texgyreheros-bolditalic.otf", "166fc6d068d9c9974281555cb3d730365537a9b676ab269bb5163f5a75496505" },
        { "Times-Roman", "texgyretermes-regular.otf", "cc3fe7c707b81428d23d54df3eadd9228a2bf6a4d43125d94df56f5f63134659" },
        { "Times-Bold", "texgyretermes-bold.otf", "2fb3e952065fa153c7e4e64e04b98b9d79225739b6025aa3f0f0782d299ff61e" },
        { "Times-Italic", "texgyretermes-italic.otf", "6dd103a1672e50568cd2f8a706ccd48443d44d7d073a59d2286f4e6f746575d6" },
        { "Times-BoldItalic", "texgyretermes-bolditalic.otf", "1bf6af99cb0e26c12951317032d79b96ae009551e59ccf02a5b24f325ecfec87" },
        { "Courier", "texgyrecursor-regular.otf", "0667deb48aa0e88be8f499c4d308e8b9116f290e7f969b0f5a34ee15c9644272" },
        { "Courier-Bold", "texgyrecursor-bold.otf", "95e9755bfa05759e8d1f8fba21a919ba46091e1275aeb5bf831dffd9c93b041e" },
        { "Courier-Oblique", "texgyrecursor-italic.otf", "545f24a2a9e5dd5ace865fe5e80134f55a37794b36e26abae5424aebff600056" },
        { "Courier-BoldOblique", "texgyrecursor-bolditalic.otf", "6aa5c41f489b898aa890c543e7dcd5e732c63894babc65569e01ee7e46533d82" },
        { "Symbol", "FoxitSymbol.cff", "47967d055530e7357088a08403115425643ec2cdfd6201ba8af0fbd7116c1539" },
        { "ZapfDingbats", "FoxitDingbats.cff", "845c752392b6c914fb989c75a08b7792b88f542d2499042ef2889f8c814a16ed" },
    };

    [Theory]
    [MemberData(nameof(Files))]
    public void EachStandardFontHasItsFileEmbeddedUnchanged(string standard, string file, string sha256)
    {
        Assert.Equal(file, SubstituteFonts.FileFor(standard));
        var bytes = SubstituteFonts.Bytes(file);
        Assert.NotNull(bytes);
        Assert.Equal(sha256, Convert.ToHexStringLower(SHA256.HashData(bytes)));

        var program = SubstituteFonts.Open(standard, DecodeLimits.Default);
        Assert.NotNull(program);
        Assert.NotNull(program.Cff);
        // Every glyph of the standard encoding (or the built-in one) that the AFM has is in the substitute.
        var metrics = StandardFonts.Find(standard)!;
        var font = Factory.Create(Font(standard), R);
        int drawn = 0;
        for (int c = 0; c < 256; c++)
        {
            if (metrics.BuiltInEncoding[c] is null) continue;
            int pos = 0;
            var run = font.ReadGlyph([(byte)c], ref pos);
            Assert.True(run.GlyphId > 0, $"{standard}: code {c} ({metrics.BuiltInEncoding[c]}) has no glyph");
            var path = new PdfPath();
            font.WriteOutline(run.GlyphId, path);
            if (!path.IsEmpty) drawn++;
        }
        Assert.True(drawn > 90, $"{standard}: only {drawn} glyphs with an outline");
    }

    [Fact]
    public void TheFilesAreReadOnceAndShared()
    {
        Assert.Same(SubstituteFonts.Bytes("texgyreheros-regular.otf"), SubstituteFonts.Bytes("texgyreheros-regular.otf"));
        Assert.Null(SubstituteFonts.Bytes("missing.otf"));
        Assert.Null(SubstituteFonts.FileFor("Arial"));
        Assert.Null(SubstituteFonts.FileFor(null));
        Assert.Null(SubstituteFonts.Open("Arial", DecodeLimits.Default));
    }

    [Theory]
    [InlineData("Arial,Bold", 0, null, "Helvetica-Bold")]                     // an alias of a standard font
    [InlineData("TimesNewRomanPS-ItalicMT", 0, null, "Times-Italic")]
    [InlineData("Calibri", 32, null, "Helvetica")]                            // sans serif
    [InlineData("Calibri-Bold", 32, null, "Helvetica-Bold")]
    [InlineData("ABCDEF+Calibri", 32 | 64, null, "Helvetica-Oblique")]      // Italic flag
    [InlineData("Garamond", 2 | 32, null, "Times-Roman")]                     // Serif flag
    [InlineData("Garamond-BoldItalic", 2 | 32, null, "Times-BoldItalic")]
    [InlineData("Garamond", 2 | 32, 700.0, "Times-Bold")]                     // FontWeight
    [InlineData("Garamond", 2 | 32 | (1 << 18), null, "Times-Bold")]          // ForceBold
    [InlineData("Consolas", 1 | 32, null, "Courier")]                         // FixedPitch, before Serif
    [InlineData("Consolas-BoldItalic", 1 | 2 | 32, null, "Courier-BoldOblique")]
    [InlineData(null, 0, null, "Helvetica")]
    public void AFontThatIsNotStandardGetsTheNearestFace(string? baseFont, int flags, double? weight, string expected) =>
        Assert.Equal(expected, SubstituteFonts.For(baseFont, flags, weight));

    [Fact]
    public void TheWidthsStayTheAdobeOnesAndNotTheSubstitutes()
    {
        // Heros and the AFM differ on the Euro sign: Helvetica keeps 556 from the AFM.
        var font = Factory.Create(Font("Helvetica", N("WinAnsiEncoding")), R);
        int pos = 0;
        var euro = font.ReadGlyph([0x80], ref pos);
        Assert.Equal(0.556, euro.Advance, 6);
        Assert.True(euro.GlyphId > 0);
    }

    [Fact]
    public void ACodeTheSubstituteLacksDrawsNothing()
    {
        var font = Factory.Create(Font("Helvetica", Dict(("Differences", Arr(Int(65), N("notaglyphname"))))), R);
        int pos = 0;
        Assert.Equal(-1, font.ReadGlyph("A"u8, ref pos).GlyphId);
    }

    [Fact]
    public void ADescriptorWithNoProgramStillGetsTheSubstitute()
    {
        var descriptor = Dict(("Type", N("FontDescriptor")), ("Flags", Int(32)));
        var font = Factory.Create(Font("Helvetica", descriptor: descriptor), R);
        int pos = 0;
        Assert.True(font.ReadGlyph("A"u8, ref pos).GlyphId > 0);
    }

    private static PdfDictionary Font(string baseFont, PdfObject? encoding = null, PdfDictionary? descriptor = null)
    {
        var entries = new List<(string, PdfObject)> { ("Type", N("Font")), ("Subtype", N("Type1")), ("BaseFont", N(baseFont)) };
        if (encoding is not null) entries.Add(("Encoding", encoding));
        if (descriptor is not null) entries.Add(("FontDescriptor", descriptor));
        return Dict([.. entries]);
    }
}
