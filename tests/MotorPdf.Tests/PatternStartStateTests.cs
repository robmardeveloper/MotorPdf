namespace MotorPdf.Tests;

/// <summary>
/// A tiling pattern's cell used in a form starts from the graphics state at the start of that form (8.7.3.1). Only
/// what does not composite comes from there: colours, line style and text state. Alpha, blend mode, soft mask and
/// transfer stay at their defaults, because the tile is composited with those of the object painted with it. Inside a
/// Type3 glyph the cell starts from the default state.
/// </summary>
public sealed class PatternStartStateTests
{
    private const string Page = "/MediaBox [0 0 10 10] /Resources << /XObject << /F 5 0 R >> /Pattern << /P 6 0 R >> /ExtGState << /H << /ca 0.5 >> >> >>";

    /// <summary>A form that fills the page with pattern P, which it has in its own resources.</summary>
    private const string Form =
        "<< /Type /XObject /Subtype /Form /BBox [0 0 10 10] /Resources << /Pattern << /P 6 0 R >> >> /Length 33 >>\n" +
        "stream\n/Pattern cs /P scn 0 0 10 10 re f\nendstream";

    private static string Pattern(string cell) =>
        "<< /Type /Pattern /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 10 10] /XStep 10 /YStep 10 " +
        $"/Resources << >> /Length {cell.Length} >>\nstream\n{cell}\nendstream";

    private static RenderedPage Render(string content, string cell) =>
        PdfDocument.Open(Pdf.Pages([Page], [content], Form, Pattern(cell)).AsMemory()).RenderPage(0);

    private static void Is(string name, bool red, bool green, bool blue, byte[] p) =>
        Assert.True((p[0] > 240) == red && (p[1] > 240) == green && (p[2] > 240) == blue,
            $"expected {name}, got {string.Join(",", p[..3])}");

    [Fact]
    public void A_cell_used_in_a_form_takes_the_colours_and_line_width_the_form_started_with()
    {
        // The cell strokes a line across the middle and fills a band at the bottom, setting neither colour nor width.
        // The form starts with a red stroke 4 wide and a blue fill. Inside, it picks the pattern as its fill, and the
        // cell does not take that: it starts from the start of the form, not from where the pattern is used.
        var page = Render("4 w 1 0 0 RG 0 0 1 rg /F Do", "0 5 m 10 5 l S 0 0 10 2 re f");
        Is("red", true, false, false, PdfDocumentTests.Pixel(page, 5, 4));
        Is("red", true, false, false, PdfDocumentTests.Pixel(page, 5, 6));
        Is("white", true, true, true, PdfDocumentTests.Pixel(page, 5, 1));
        Is("blue", false, false, true, PdfDocumentTests.Pixel(page, 5, 9));
    }

    [Fact]
    public void A_cell_used_on_the_page_starts_from_the_default_state()
    {
        var page = Render("4 w 1 0 0 RG 0 0 1 rg /Pattern cs /P scn 0 0 10 10 re f", "0 5 m 10 5 l S 0 0 10 2 re f");
        Is("white", true, true, true, PdfDocumentTests.Pixel(page, 5, 3));
        Is("black", false, false, false, PdfDocumentTests.Pixel(page, 5, 9));
    }

    [Fact]
    public void A_cell_used_in_a_Type3_glyph_starts_from_the_default_state()
    {
        // The page shows the glyph with text mode 2 (fill and stroke) and a red stroke. The glyph fills its box with
        // pattern P from the font's resources, and the cell strokes a line without setting its colour. Text state and
        // stroke have no clear meaning for a cell inside a glyph, so it starts from the default: a black line.
        const string font =
            "<< /Type /Font /Subtype /Type3 /FontBBox [0 0 1000 1000] /FontMatrix [0.01 0 0 0.01 0 0] " +
            "/CharProcs << /a 6 0 R >> /Encoding << /Differences [97 /a] >> /FirstChar 97 /LastChar 97 /Widths [1000] " +
            "/Resources << /Pattern << /P 7 0 R >> >> >>";
        const string glyph = "1000 0 d0 /Pattern cs /P scn 0 0 1000 1000 re f";
        const string cell = "200 w 0 500 m 1000 500 l S";
        string pattern =
            "<< /Type /Pattern /PatternType 1 /PaintType 1 /TilingType 1 /BBox [0 0 1000 1000] /XStep 1000 /YStep 1000 " +
            $"/Resources << >> /Length {cell.Length} >>\nstream\n{cell}\nendstream";
        var page = PdfDocument.Open(Pdf.Pages(
            ["/MediaBox [0 0 10 10] /Resources << /Font << /T 5 0 R >> >>"],
            ["BT 2 Tr 20 w 1 0 0 RG 1 0 0 rg /T 1 Tf (a) Tj ET"],
            font, $"<< /Length {glyph.Length} >>\nstream\n{glyph}\nendstream", pattern).AsMemory()).RenderPage(0);
        Is("black", false, false, false, PdfDocumentTests.Pixel(page, 5, 4));
        Is("black", false, false, false, PdfDocumentTests.Pixel(page, 5, 5));
        Is("white", true, true, true, PdfDocumentTests.Pixel(page, 5, 1));
    }

    [Fact]
    public void A_form_with_half_alpha_gives_the_cell_half_alpha_once()
    {
        // Black at 0.5 over white is 128. Taking the form's alpha into the cell as well would give 0.25, 191.
        var page = Render("/H gs /F Do", "0 0 0 rg 0 0 10 10 re f");
        var p = PdfDocumentTests.Pixel(page, 5, 5);
        Assert.InRange(p[0], 120, 136);
        Assert.InRange(p[1], 120, 136);
        Assert.InRange(p[2], 120, 136);
    }
}
