using System.Text;

namespace MotorPdf.Tests;

/// <summary>
/// A page per Adobe CJK collection with visible text in a font left out of the file (PdfOpenOptions.CjkFontPath). The
/// text is written in UTF-16 with the collection's Uni*-UTF16-H CMap. Without the option nothing is drawn, as before.
/// With Noto Sans CJK (MOTORPDF_FUENTES_CJK, see DESCARGAS.md) every page is drawn. The tests that need the font are
/// skipped without it. That the glyphs are the right characters is checked in CjkFontTests (Codecs), and in
/// COBERTURA.md against MuPDF and Poppler drawing the same face embedded.
/// </summary>
public sealed class CjkFontPageTests
{
    private static readonly RenderOptions Options = new() { Scale = 1 };

    public static TheoryData<string, string, string> Pages => new()
    {
        { "Japan1", "UniJIS-UTF16-H", "日本語の文字永あア漢" },
        { "GB1", "UniGB-UTF16-H", "简体中文字永汉语门" },
        { "CNS1", "UniCNS-UTF16-H", "繁體中文字永漢語門" },
        { "Korea1", "UniKS-UTF16-H", "한국어글자永가힣" },
        { "KR", "UniAKR-UTF16-H", "한국어글자永가힣" },
    };

    private const string Variable = "MOTORPDF_FUENTES_CJK";

    private static string NotoPath()
    {
        string? path = Environment.GetEnvironmentVariable(Variable);
        if (string.IsNullOrEmpty(path) || !(File.Exists(path) || Directory.Exists(path)))
            Assert.Skip($"Skipped: Noto Sans CJK is not there. Set {Variable} to NotoSansCJK.ttc (see DESCARGAS.md).");
        return path;
    }

    [Theory]
    [MemberData(nameof(Pages))]
    public void Without_the_option_the_text_is_not_drawn_and_still_extracted(string ordering, string cmap, string text)
    {
        var document = PdfDocument.Open(Build(ordering, cmap, text).AsMemory());
        Assert.Equal(0, Ink(document.RenderPage(0, Options).Rgba));
        Assert.Equal(text, document.ExtractText(0).Text.Trim());
    }

    [Theory]
    [MemberData(nameof(Pages))]
    public void With_Noto_every_collection_is_drawn(string ordering, string cmap, string text)
    {
        var document = PdfDocument.Open(Build(ordering, cmap, text).AsMemory(), new PdfOpenOptions { CjkFontPath = NotoPath() });
        Assert.True(Ink(document.RenderPage(0, Options).Rgba) > 1000);
        Assert.Equal(text, document.ExtractText(0).Text.Trim());
    }

    [Fact]
    public void A_bold_font_takes_the_bold_face()
    {
        var options = new PdfOpenOptions { CjkFontPath = NotoPath() };
        int regular = Ink(PdfDocument.Open(Build("Japan1", "UniJIS-UTF16-H", "永", "HeiseiKakuGo-W5").AsMemory(), options).RenderPage(0, Options).Rgba);
        int bold = Ink(PdfDocument.Open(Build("Japan1", "UniJIS-UTF16-H", "永", "HeiseiKakuGo-Bold").AsMemory(), options).RenderPage(0, Options).Rgba);
        Assert.True(regular > 100);
        Assert.True(bold > regular * 1.3, $"regular {regular}, bold {bold}");
    }

    private static int Ink(byte[] rgba)
    {
        int count = 0;
        for (int i = 0; i < rgba.Length; i += 4)
            if (rgba[i] < 128) count++;
        return count;
    }

    /// <summary>One line of 40-point text, each character at its own place so the widths play no part.</summary>
    private static byte[] Build(string ordering, string cmap, string text, string baseFont = "HeiseiKakuGo-W5")
    {
        var show = new StringBuilder("BT /F1 40 Tf");
        for (int i = 0; i < text.Length; i++)
            show.Append($" 1 0 0 1 {20 + 45 * i} 40 Tm <{Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(text[i].ToString()))}> Tj");
        string content = show.Append(" ET").ToString();
        var objects = new[]
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Count 1 /Kids [3 0 R] >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 480 100] /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R >>",
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
            $"<< /Type /Font /Subtype /Type0 /BaseFont /{baseFont} /Encoding /{cmap} /DescendantFonts [6 0 R] >>",
            $"<< /Type /Font /Subtype /CIDFontType0 /BaseFont /{baseFont} /CIDSystemInfo << /Registry (Adobe) /Ordering ({ordering}) "
                + "/Supplement 0 >> /DW 1000 /FontDescriptor 7 0 R >>",
            $"<< /Type /FontDescriptor /FontName /{baseFont} /Flags 4 /FontBBox [0 -120 1000 880] /ItalicAngle 0 /Ascent 880 "
                + "/Descent -120 /CapHeight 700 /StemV 80 >>",
        };
        var output = new StringBuilder("%PDF-1.7\n");
        var offsets = new List<int>();
        for (int i = 0; i < objects.Length; i++)
        {
            offsets.Add(output.Length);
            output.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        int xref = output.Length;
        output.Append($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (int offset in offsets) output.Append($"{offset:D10} 00000 n \n");
        output.Append($"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(output.ToString());
    }
}
