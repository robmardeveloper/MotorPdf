using System.Text;

namespace MotorPdf.Tests;

/// <summary>
/// A text field with no appearance whose DA font is composite (Type0, Identity-H) over TeX Gyre Heros, with letters
/// that WinAnsi does not have. The field must come out the same as a page that shows the right glyph codes by hand.
/// </summary>
/// <remarks>
/// The program is not a CID font, so each code is the glyph number. Glyphs of texgyreheros-regular.otf:
/// Ω 0x1EC, μ 0x1A7, γ 0x13C, α 0xAD, € 0x134, ñ 0x1B8 and ? 0x5D. The field's Rect is [10 10 290 60] with the
/// default border of 1 and the text 2 further in, so the text starts at x 13. At size 20 the baseline is 0.3 em
/// under the middle of the inside: y = 11 + 48 / 2 - 6 = 29.
/// </remarks>
public sealed class FieldFontTests
{
    private static readonly RenderOptions Options = new() { Scale = 2 };

    private const string Letters = "Ωμγα€ñ";
    private const string LetterCodes = "01EC01A7013C00AD013401B8";

    [Fact]
    public void Letters_come_from_the_cmap_of_the_font_program()
    {
        var field = Render(Field(Letters), toUnicode: false);
        var byHand = Render(ByHand(LetterCodes), toUnicode: false);
        Assert.True(Ink(byHand) > 500);
        Assert.Equal(byHand, field);
    }

    [Fact]
    public void Letters_come_from_the_ToUnicode_map_of_the_font()
    {
        var field = Render(Field(Letters), toUnicode: true);
        var byHand = Render(ByHand(LetterCodes), toUnicode: true);
        Assert.True(Ink(byHand) > 500);
        Assert.Equal(byHand, field);
    }

    [Fact]
    public void A_letter_the_font_does_not_have_becomes_its_question_mark()
    {
        // TeX Gyre Heros has no Cyrillic: Ж is drawn as "?".
        var field = Render(Field("ΩЖ"), toUnicode: false);
        var byHand = Render(ByHand("01EC005D"), toUnicode: false);
        Assert.Equal(byHand, field);
    }

    // An embedded encoding CMap with codes of up to four bytes. Its codes take the CIDs, here glyph numbers, of
    // Ω, € and ?, and ToUnicode is left out, so the letters come from the font program.

    private const string Utf8Map = "4 begincodespacerange <00> <7F> <C280> <DFBF> <E08080> <EFBFBF> <F0808080> <F4BFBFBF> "
        + "endcodespacerange 3 begincidchar <CEA9> 492 <E282AC> 308 <3F> 93 endcidchar";

    private const string FourByteMap = "1 begincodespacerange <00000000> <FFFFFFFF> endcodespacerange "
        + "3 begincidchar <000003A9> 492 <000020AC> 308 <0000003F> 93 endcidchar";

    [Fact]
    public void Letters_go_out_as_utf8_codes_of_two_and_three_bytes()
    {
        var field = Render(Field("Ω€"), toUnicode: false, Utf8Map);
        var byHand = Render(ByHand("CEA9E282AC"), toUnicode: false, Utf8Map);
        Assert.True(Ink(byHand) > 200);
        Assert.Equal(byHand, field);
    }

    [Fact]
    public void Letters_go_out_as_four_byte_codes()
    {
        // Ж is not in the font, so it becomes the four byte code of "?".
        var field = Render(Field("Ω€Ж"), toUnicode: false, FourByteMap);
        var byHand = Render(ByHand("000003A9000020AC0000003F"), toUnicode: false, FourByteMap);
        Assert.True(Ink(byHand) > 200);
        Assert.Equal(byHand, field);
    }

    // ---------------------------------------------------------------- helpers

    private static string Field(string value) =>
        $"/Annots [6 0 R] FIELD<FEFF{Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(value))}>";

    private static string ByHand(string codes) => $"BT /F1 20 Tf 13 29 Td <{codes}> Tj ET";

    private static byte[] Render(string page, bool toUnicode, string? encoding = null) =>
        PdfDocument.Open(Build(page, toUnicode, encoding).AsMemory()).RenderPage(0, Options).Rgba;

    private static int Ink(byte[] rgba)
    {
        int count = 0;
        for (int i = 0; i < rgba.Length; i += 4)
            if (rgba[i] < 128) count++;
        return count;
    }

    /// <summary>
    /// A 300 by 70 page with the Type0 font as /F1, in the page resources and in the form's DR. <paramref name="page"/>
    /// is either the content to draw or, starting with /Annots, a field whose value follows the FIELD marker. The font
    /// is Identity-H, or the embedded CMap whose ranges and mappings are <paramref name="encoding"/>.
    /// </summary>
    private static byte[] Build(string page, bool toUnicode, string? encoding = null)
    {
        string content = "", annots = "", value = "";
        if (page.StartsWith("/Annots", StringComparison.Ordinal))
        {
            int marker = page.IndexOf("FIELD", StringComparison.Ordinal);
            annots = page[..marker];
            value = page[(marker + 5)..];
        }
        else content = page;

        string program = Convert.ToHexString(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "texgyreheros-regular.otf"))) + ">";
        const string map = "/CIDInit /ProcSet findresource begin 12 dict begin begincmap /CMapName /Field def "
            + "1 begincodespacerange <0000> <FFFF> endcodespacerange 7 beginbfchar "
            + "<01EC> <03A9> <01A7> <03BC> <013C> <03B3> <00AD> <03B1> <0134> <20AC> <01B8> <00F1> <005D> <003F> "
            + "endbfchar endcmap CMapName currentdict /CMap defineresource pop end end";
        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [6 0 R] /DR << /Font << /F1 5 0 R >> >> >> >>",
            "<< /Type /Pages /Count 1 /Kids [3 0 R] >>",
            $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 70] /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R {annots}>>",
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
            $"<< /Type /Font /Subtype /Type0 /BaseFont /TeXGyreHeros-Regular /Encoding {(encoding is null ? "/Identity-H" : "11 0 R")} /DescendantFonts [7 0 R]"
                + (toUnicode ? " /ToUnicode 10 0 R" : "") + " >>",
            $"<< /Type /Annot /Subtype /Widget /FT /Tx /T (a) /Rect [10 10 290 60] /DA (/F1 20 Tf 0 g) /V {(value.Length > 0 ? value : "()")} >>",
            "<< /Type /Font /Subtype /CIDFontType0 /BaseFont /TeXGyreHeros-Regular "
                + "/CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> /FontDescriptor 8 0 R >>",
            "<< /Type /FontDescriptor /FontName /TeXGyreHeros-Regular /Flags 32 /FontBBox [-529 -284 1353 1148] /ItalicAngle 0 "
                + "/Ascent 800 /Descent -200 /CapHeight 700 /StemV 80 /FontFile3 9 0 R >>",
            $"<< /Subtype /OpenType /Filter /ASCIIHexDecode /Length {program.Length} >>\nstream\n{program}\nendstream",
            $"<< /Length {map.Length} >>\nstream\n{map}\nendstream",
        };
        if (encoding is not null)
        {
            string cmap = "/CIDInit /ProcSet findresource begin 12 dict begin begincmap /CMapName /Long def "
                + encoding + " endcmap CMapName currentdict /CMap defineresource pop end end";
            objects.Add($"<< /Type /CMap /CMapName /Long /Length {cmap.Length} >>\nstream\n{cmap}\nendstream");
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
