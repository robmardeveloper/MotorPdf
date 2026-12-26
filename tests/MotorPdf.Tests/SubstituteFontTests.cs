using System.Text;

namespace MotorPdf.Tests;

/// <summary>
/// The standard fonts left out of the file are drawn with the substitute outlines and the Adobe widths.
/// Each test draws the same text twice: once with the font not embedded, and once with the substitute
/// embedded by hand and the widths of the Adobe AFM written in /Widths. Both pages must come out the same.
/// </summary>
public sealed class SubstituteFontTests
{
    private static readonly RenderOptions Options = new() { Scale = 2 };

    // Widths from the Adobe AFM files, one per code from FirstChar, 0 for the codes the text does not use.
    private const string HelveticaText = "Hamburg 0123";
    private const string HelveticaWidths = "278 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 556 556 556 556 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 722 "
        + "0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 556 556 0 0 0 0 556 0 0 0 0 0 833 0 0 0 0 333 0 0 556";
    private const string SymbolText = "abgdp";   // alpha beta gamma delta pi
    private const string SymbolWidths = "631 549 0 494 0 0 411 0 0 0 0 0 0 0 0 549";
    private const string DingbatsText = "!\"#4l";  // a1 a2 a202 a20 a71
    private const string DingbatsWidths = "974 961 974 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 846 "
        + "0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 791";

    [Fact]
    public void Helvetica_is_drawn_with_Heros_and_the_Adobe_widths() =>
        AssertSameAsEmbedded("Helvetica", 32, 32, HelveticaText, HelveticaWidths, "texgyreheros-regular.otf", "OpenType");

    [Fact]
    public void Symbol_is_drawn_with_the_Foxit_Symbol_font_and_the_Adobe_widths() =>
        AssertSameAsEmbedded("Symbol", 4, 97, SymbolText, SymbolWidths, "FoxitSymbol.cff", "Type1C",
            "97 /alpha /beta 100 /delta 103 /gamma 112 /pi");

    [Fact]
    public void ZapfDingbats_is_drawn_with_the_Foxit_Dingbats_font_and_the_Adobe_widths() =>
        AssertSameAsEmbedded("ZapfDingbats", 4, 33, DingbatsText, DingbatsWidths, "FoxitDingbats.cff", "Type1C",
            "33 /a1 /a2 /a202 52 /a20 108 /a71");

    [Theory]
    [InlineData("Helvetica-Bold", "texgyreheros-bold.otf")]
    [InlineData("Helvetica-BoldOblique", "texgyreheros-bolditalic.otf")]
    [InlineData("Times-Roman", "texgyretermes-regular.otf")]
    [InlineData("Times-Italic", "texgyretermes-italic.otf")]
    [InlineData("Courier", "texgyrecursor-regular.otf")]
    [InlineData("Courier-Oblique", "texgyrecursor-italic.otf")]
    public void Each_face_has_its_own_substitute(string baseFont, string file)
    {
        // One glyph at the start of the line, so the widths play no part and only the outlines count.
        var notEmbedded = Render(Font(baseFont, null), "(g) Tj");
        var embedded = Render(Font(baseFont, Descriptor(baseFont, 32, file, "OpenType")), "(g) Tj");
        var helvetica = Render(Font("Helvetica", null), "(g) Tj");
        Assert.True(Ink(notEmbedded) > 100);
        Assert.Equal(embedded, notEmbedded);
        if (baseFont != "Helvetica") Assert.NotEqual(helvetica, notEmbedded);
    }

    [Fact]
    public void A_font_that_is_not_standard_and_not_embedded_is_still_drawn()
    {
        // A sans serif font with no program falls back to Helvetica: the text is drawn, with the widths of the file.
        var page = Render(
            "<< /Type /Font /Subtype /TrueType /BaseFont /SomeSans /FirstChar 72 /LastChar 72 /Widths [700] >>",
            "(H) Tj");
        Assert.True(Ink(page) > 0);
    }

    [Fact]
    public void The_widths_place_each_glyph_where_the_Adobe_metrics_say()
    {
        // With other widths in /Widths the page changes, so the widths do count in the comparison.
        string text = PdfString(HelveticaText);
        var adobe = Render(Font("Helvetica", null), $"{text} Tj");
        var other = Render(Font("Helvetica", null, 32, 117, string.Join(" ", Enumerable.Repeat("600", 86))), $"{text} Tj");
        Assert.NotEqual(adobe, other);
    }

    // ---------------------------------------------------------------- helpers

    private static void AssertSameAsEmbedded(string baseFont, int flags, int firstChar, string text, string widths,
        string file, string subtype, string? differences = null)
    {
        // The Foxit files have StandardEncoding as their own encoding, so the embedded copy names its glyphs
        // in /Differences, as the built-in encoding of the standard font would.
        int lastChar = firstChar + widths.Split(' ').Length - 1;
        string show = $"{PdfString(text)} Tj";
        var notEmbedded = Render(Font(baseFont, null), show);
        var embedded = Render(Font(baseFont, Descriptor(baseFont, flags, file, subtype), firstChar, lastChar, widths, differences), show);
        Assert.True(Ink(notEmbedded) > 200);
        Assert.Equal(embedded, notEmbedded);
    }

    private static string Font(string baseFont, string? descriptor, int firstChar = 0, int lastChar = 0, string? widths = null,
        string? differences = null) =>
        $"<< /Type /Font /Subtype /Type1 /BaseFont /{baseFont}"
        + (differences is null ? "" : $" /Encoding << /Differences [{differences}] >>")
        + (widths is null ? "" : $" /FirstChar {firstChar} /LastChar {lastChar} /Widths [{widths}]")
        + (descriptor is null ? "" : $" /FontDescriptor {descriptor}")
        + " >>";

    private const string FontFileMarker = "FONTFILE";

    private static string Descriptor(string baseFont, int flags, string file, string subtype) =>
        $"<< /Type /FontDescriptor /FontName /{baseFont} /Flags {flags} /FontBBox [0 0 1000 1000] /ItalicAngle 0 "
        + $"/Ascent 800 /Descent -200 /CapHeight 700 /StemV 80 /FontFile3 {FontFileMarker}:{subtype}:{file} >>";

    private static string PdfString(string text) =>
        "(" + text.Replace("\\", "\\\\").Replace("(", "\\(").Replace(")", "\\)") + ")";

    private static byte[] Render(string font, string show)
    {
        var pdf = Build(font, $"BT /F1 36 Tf 10 20 Td {show} ET");
        return PdfDocument.Open(pdf.AsMemory()).RenderPage(0, Options).Rgba;
    }

    private static int Ink(byte[] rgba)
    {
        int count = 0;
        for (int i = 0; i < rgba.Length; i += 4)
            if (rgba[i] < 128) count++;
        return count;
    }

    /// <summary>A one-page file with the font as /F1. The font program, if any, goes in its own stream object.</summary>
    private static byte[] Build(string font, string content)
    {
        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Count 1 /Kids [3 0 R] >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 70] /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R >>",
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
        };
        int marker = font.IndexOf(FontFileMarker, StringComparison.Ordinal);
        if (marker >= 0)
        {
            int end = font.IndexOf(' ', marker);
            var parts = font[marker..end].Split(':');
            font = font[..marker] + "6 0 R" + font[end..];
            string hex = Convert.ToHexString(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", parts[2]))) + ">";
            objects.Add(font);
            objects.Add($"<< /Subtype /{parts[1]} /Filter /ASCIIHexDecode /Length {hex.Length} >>\nstream\n{hex}\nendstream");
        }
        else
        {
            objects.Add(font);
        }

        var output = new StringBuilder("%PDF-1.7\n");
        var offsets = new List<int>();
        for (int i = 0; i < objects.Count; i++)
        {
            offsets.Add(output.Length);
            output.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        int xref = output.Length;
        output.Append($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (int offset in offsets) output.Append($"{offset:D10} 00000 n \n");
        output.Append($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(output.ToString());
    }
}
