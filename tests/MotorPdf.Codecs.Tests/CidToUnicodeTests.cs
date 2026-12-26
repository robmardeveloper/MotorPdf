using System.Text;
using MotorPdf.Codecs.Fonts;
using MotorPdf.Codecs.Fonts.CMaps;
using static MotorPdf.Codecs.Tests.TestResolver;

namespace MotorPdf.Codecs.Tests;

/// <summary>Text for Adobe CJK collections without ToUnicode, by turning round the Uni*-UTF16-H CMaps (9.10.2).</summary>
public class CidToUnicodeTests
{
    private static readonly PdfFontFactory Factory = new();
    private static readonly TestResolver R = new();

    [Fact]
    public void Invert_PicksOneCharacterPerCid()
    {
        var cmap = CMap.Parse(Encoding.ASCII.GetBytes(
            "1 begincodespacerange <0000> <FFFF> endcodespacerange " +
            "2 begincidrange <4E00> <4E01> 100 <D840DC00> <D840DC01> 300 endcidrange " +
            "6 begincidchar <2F00> 100 <E000> 102 <00A0> 200 <0020> 200 <D800> 301 <0041> 0 endcidchar"), DecodeLimits.Default);
        var table = CidToUnicode.Invert(cmap);
        Assert.Equal("一", table[100]);          // the ideograph beats the Kangxi radical that looks the same
        Assert.Equal("丁", table[101]);
        Assert.False(table.ContainsKey(102));     // private use never gives text
        Assert.Equal(" ", table[200]);            // space and no-break space: the lowest wins
        Assert.Equal("\U00020000", table[300]);   // a surrogate pair is one character
        Assert.Equal("\U00020001", table[301]);   // a lone surrogate gives nothing, the range still does
        Assert.False(table.ContainsKey(0));       // CID 0 is .notdef
    }

    [Theory]
    [InlineData("Japan1", 1, " ")]
    [InlineData("Japan1", 34, "A")]
    [InlineData("Japan1", 843, "あ")]
    [InlineData("Japan1", 1200, "一")]   // U+2F00 KANGXI RADICAL ONE maps there too
    [InlineData("GB1", 4162, "一")]
    [InlineData("Korea1", 1086, "가")]
    public void AdobeCollections(string ordering, int cid, string text) =>
        Assert.Equal(text, CidToUnicode.For("Adobe", ordering, DecodeLimits.Default)![cid]);

    [Theory]
    [InlineData("Adobe", "Identity")]
    [InlineData("Other", "Japan1")]
    [InlineData(null, null)]
    public void OtherCollections_HaveNoTable(string? registry, string? ordering) =>
        Assert.Null(CidToUnicode.For(registry, ordering, DecodeLimits.Default));

    private static PdfDictionary Type0(string ordering, PdfStream? toUnicode = null)
    {
        var info = Dict(("Registry", new PdfString("Adobe"u8.ToArray())), ("Ordering", new PdfString(Encoding.ASCII.GetBytes(ordering))),
            ("Supplement", Int(6)));
        var cid = Dict(("Type", PdfName.Get("Font")), ("Subtype", PdfName.Get("CIDFontType0")), ("CIDSystemInfo", info));
        var entries = new List<(string, PdfObject)>
        {
            ("Type", PdfName.Get("Font")), ("Subtype", PdfName.Get("Type0")), ("Encoding", PdfName.Get("Identity-H")),
            ("DescendantFonts", new PdfArray([cid])),
        };
        if (toUnicode is not null) entries.Add(("ToUnicode", toUnicode));
        return Dict([.. entries]);
    }

    [Fact]
    public void Type0WithoutToUnicode_TextFromTheCollection()
    {
        var font = Factory.Create(Type0("Japan1"), R);
        Assert.Equal("A", font.ToUnicode(34));
        Assert.Equal("一", font.ToUnicode(1200));
        Assert.Null(font.ToUnicode(0));
        Assert.Null(Factory.Create(Type0("Identity"), R).ToUnicode(34));
    }

    [Fact]
    public void Type0_ToUnicodeStreamComesFirst()
    {
        var toUnicode = new PdfStream(PdfDictionary.Empty, Encoding.ASCII.GetBytes(
            "1 begincodespacerange <0000> <FFFF> endcodespacerange 1 beginbfchar <0022> <0042> endbfchar"));
        var font = Factory.Create(Type0("Japan1", toUnicode), R);
        Assert.Equal("B", font.ToUnicode(34));
        Assert.Equal("一", font.ToUnicode(1200));   // codes the stream leaves out still get the collection's text
    }
}
