using System.Text;
using MotorPdf.Core.Parsing;

namespace MotorPdf.Core.Tests;

public class LexerAndParserTests
{
    private static PdfObject? Parse(string text, int maxDepth = 64) =>
        new ObjectParser(new Lexer(Encoding.Latin1.GetBytes(text)), maxDepth).ReadObject();

    [Theory]
    [InlineData("42", 42L)]
    [InlineData("-17", -17L)]
    [InlineData("+5", 5L)]
    [InlineData("--5", -5L)]
    [InlineData("5-", 5L)]
    [InlineData("-", 0L)]
    public void Integers_are_read_tolerantly(string text, long expected) =>
        Assert.Equal(expected, Assert.IsType<PdfInteger>(Parse(text)).Value);

    [Theory]
    [InlineData("3.5", 3.5)]
    [InlineData("-.25", -0.25)]
    [InlineData("4.", 4.0)]
    [InlineData("1.2.3", 1.2)]
    [InlineData(".", 0.0)]
    [InlineData("99999999999999999999", 1e20)]
    public void Reals_are_read_tolerantly(string text, double expected) =>
        Assert.Equal(expected, Assert.IsType<PdfReal>(Parse(text)).Value, 9);

    [Theory]
    [InlineData("/Name", "Name")]
    [InlineData("/A#42C", "ABC")]
    [InlineData("/Im#2331", "Im#31")]
    [InlineData("/Bad#4", "Bad#4")]
    [InlineData("/#zz", "#zz")]
    [InlineData("/", "")]
    public void Names_decode_hex_escapes_once(string text, string expected) =>
        Assert.Equal(expected, Assert.IsType<PdfName>(Parse(text)).Value);

    [Fact]
    public void Long_name_with_many_escapes_is_read()
    {
        var text = "/" + string.Concat(Enumerable.Repeat("#41", 600));
        Assert.Equal(new string('A', 600), Assert.IsType<PdfName>(Parse(text)).Value);
    }

    [Theory]
    [InlineData("(abc)", "abc")]
    [InlineData("(a(b)c)", "a(b)c")]
    [InlineData(@"(a\)b)", "a)b")]
    [InlineData(@"(\n\t\\)", "\n\t\\")]
    [InlineData(@"(\101\60\0063)", "A0\u00063")]
    [InlineData("(line\\\nnext)", "linenext")]
    [InlineData("(cr\r\nlf)", "cr\nlf")]
    [InlineData(@"(\q)", "q")]
    [InlineData("(unclosed", "unclosed")]
    [InlineData("<414243>", "ABC")]
    [InlineData("<41 4 >", "A@")]
    [InlineData("<4>", "@")]
    public void Strings_are_unescaped(string text, string expected) =>
        Assert.Equal(expected, Encoding.Latin1.GetString(Assert.IsType<PdfString>(Parse(text)).Bytes.Span));

    [Fact]
    public void Dictionaries_arrays_and_references()
    {
        var d = Assert.IsType<PdfDictionary>(Parse("<< /A 1 /B [2 0 R 3 (x) /N] /C << /D true >> /E null >>"));
        Assert.Equal(1, Assert.IsType<PdfInteger>(d.GetRaw("A")).Value);
        var b = Assert.IsType<PdfArray>(d.GetRaw("B"));
        Assert.Equal(4, b.Count);
        var r = Assert.IsType<PdfReference>(b[0]);
        Assert.Equal((2, 0), (r.Number, r.Generation));
        Assert.IsType<PdfInteger>(b[1]);
        Assert.Same(PdfBoolean.True, Assert.IsType<PdfDictionary>(d.GetRaw("C")).GetRaw("D"));
        Assert.Null(d.GetRaw("E")); // a null value means the key is absent
    }

    [Fact]
    public void Integers_followed_by_integers_are_not_references()
    {
        var a = Assert.IsType<PdfArray>(Parse("[1 2 3]"));
        Assert.All(a.Items, i => Assert.IsType<PdfInteger>(i));
        Assert.Equal(3, a.Count);
    }

    [Fact]
    public void Unclosed_dictionary_stops_at_endobj()
    {
        var lexer = new Lexer(Encoding.Latin1.GetBytes("<< /A 1 /B [2 endobj"));
        var d = Assert.IsType<PdfDictionary>(new ObjectParser(lexer, 64).ReadObject());
        Assert.Equal(1, Assert.IsType<PdfInteger>(d.GetRaw("A")).Value);
        Assert.True(lexer.Next().IsKeyword("endobj"));
    }

    [Fact]
    public void Junk_inside_objects_is_skipped()
    {
        var a = Assert.IsType<PdfArray>(Parse("[1 junk 2 ) > 3]"));
        Assert.Equal(new long[] { 1, 2, 3 }, a.Items.Select(i => ((PdfInteger)i).Value));
    }

    [Theory]
    [InlineData("<< /BaseFont /Arial,Unicode MS /DescendantFonts [1 0 R] /Encoding /Identity-H >>")]
    [InlineData("<< /BaseFont /Arial,Unicode MS 7 /DescendantFonts [1 0 R] ) /Encoding /Identity-H >>")]
    public void Junk_in_a_key_place_skips_only_itself(string text)
    {
        // A name with a space in it leaves a stray word: the key after it must survive.
        var d = Assert.IsType<PdfDictionary>(Parse(text));
        Assert.Equal("Arial,Unicode", Assert.IsType<PdfName>(d.GetRaw("BaseFont")).Value);
        Assert.IsType<PdfArray>(d.GetRaw("DescendantFonts"));
        Assert.Equal("Identity-H", Assert.IsType<PdfName>(d.GetRaw("Encoding")).Value);
        Assert.Equal(3, d.Entries.Count);
    }

    [Fact]
    public void Lots_of_junk_in_a_dictionary_does_not_overflow_the_stack()
    {
        var text = "<<" + string.Concat(Enumerable.Repeat("x ", 200_000)) + "/A 1>>";
        Assert.Single(Assert.IsType<PdfDictionary>(Parse(text)).Entries);
    }

    [Fact]
    public void Lots_of_junk_does_not_overflow_the_stack()
    {
        var text = "[" + string.Concat(Enumerable.Repeat("x ", 200_000)) + "1]";
        Assert.Single(Assert.IsType<PdfArray>(Parse(text)).Items);
    }

    [Fact]
    public void Nesting_deeper_than_the_limit_throws_a_format_error()
    {
        var text = new string('[', 100_000) + new string(']', 100_000);
        Assert.Throws<PdfFormatException>(() => Parse(text));
        Assert.IsType<PdfArray>(Parse(new string('[', 10) + new string(']', 10)));
    }

    [Fact]
    public void Comments_are_skipped()
    {
        var a = Assert.IsType<PdfArray>(Parse("[1 % comment ]\n 2]"));
        Assert.Equal(2, a.Count);
    }
}
