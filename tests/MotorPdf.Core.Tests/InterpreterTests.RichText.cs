namespace MotorPdf.Core.Tests;

// Rich text in free text annotations without /AP (ISO 32000-1, 12.7.3.4 and 12.5.6.6). Same page and box as the free
// text tests: Rect [10 10 110 60], text from x = 13, the top of the text at 57, and device y = 100 - page y. FakeFont
// glyphs are boxes 0.5 em wide and 1 em high, so a glyph's size shows in its height.
public partial class InterpreterTests
{
    /// <summary>The page with one free text annotation, and DR with the fonts given.</summary>
    private static RecordingDevice RenderRich(string annotation, string drFonts = "")
    {
        var pdf = new TestPdf();
        pdf.Object(1, $"<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [] /DR << /Font << {drFonts} >> >> >> >>");
        pdf.Object(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        pdf.Object(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 100] /Annots [4 0 R] >>");
        pdf.Object(4, $"<< /Type /Annot /Subtype /FreeText {annotation} >>");
        pdf.ClassicXref("<< /Size 100 /Root 1 0 R >>");
        var doc = ParsedDocument.Open(pdf.ToArray(), Parts(null), cancellation: TestContext.Current.CancellationToken);
        var device = new RecordingDevice(200, 100);
        PageRenderer.Render(doc, doc.Pages[0], device);
        return device;
    }

    private static readonly AppearanceBuilder.RichStyle Plain = new("Helvetica", false, false, 10, "0 g", 0, false, false, null);

    private static string TextOf(List<AppearanceBuilder.RichParagraph> paragraphs) =>
        string.Join("|", paragraphs.Select(p => string.Concat(p.Runs.Select(r => r.Text))));

    [Fact]
    public void Rich_text_is_shown_instead_of_contents_in_the_style_of_da()
    {
        var device = RenderAnnotation($"{FreeText} /DA (/Helv 10 Tf 0 0 1 rg) /Contents (Zzz) /RC (<body><p>Ab</p></body>)");
        Assert.Equal(new[] { (13.0, 51.0), (18.0, 51.0) }, Origins(device));
        Assert.All(device.Fills, f => Assert.Equal(new double[] { 0, 0, 1 }, Components(f.Paint)));
    }

    [Fact]
    public void Style_goes_from_ds_to_body_to_p_to_span_and_sizes_share_a_baseline()
    {
        // DS says 10 and red, body 20, p blue, the span 10 again. The line is as high as its 20 point A: its
        // baseline is 57 - 16 = 41, and the small b sits on it.
        var device = RenderAnnotation($"{FreeText} /DA (/Helv 30 Tf 0 1 0 rg) /DS (font-size:10pt; color:#ff0000) /Contents (Zzz) "
            + "/RC (<body style=\"font-size:20pt\"><p style=\"color:#0000ff\">A<span style=\"font-size:10pt\">b</span></p></body>)");
        Assert.Equal(new[] { (13.0, 59.0), (23.0, 59.0) }, Origins(device));
        Assert.Equal((13.0, 39.0, 23.0, 59.0), Bounds(device.Fills[0].Path));
        Assert.Equal((23.0, 49.0, 28.0, 59.0), Bounds(device.Fills[1].Path));
        Assert.All(device.Fills, f => Assert.Equal(new double[] { 0, 0, 1 }, Components(f.Paint)));
    }

    [Fact]
    public void Ds_goes_on_top_of_da_and_what_ds_does_not_say_comes_from_da()
    {
        // DS gives the colour, DA the size: 30 points, so the baseline is 57 - 24.
        var device = RenderAnnotation($"{FreeText} /DA (/Helv 30 Tf 0 1 0 rg) /DS (color:#ff0000) /Contents (Z) /RC (<p>Ab</p>)");
        Assert.Equal(new[] { (13.0, 67.0), (28.0, 67.0) }, Origins(device));
        Assert.All(device.Fills, f => Assert.Equal(new double[] { 1, 0, 0 }, Components(f.Paint)));
    }

    [Fact]
    public void Ds_with_only_an_alignment_keeps_the_font_size_and_colour_of_da()
    {
        // DA asks for /TiRo, Times at 9 in red. In DR it is vertical, so its glyphs go one under the other.
        var device = RenderRich("/Rect [10 10 110 60] /DA (/TiRo 9 Tf 1 0 0 rg) /DS (text-align:center) /Contents (Z) /RC (<p>Ab</p>)",
            "/TiRo << /Type /Font /Subtype /Type1 /BaseFont /Times-Roman /V true >>");
        var origins = Origins(device);
        Assert.Equal(2, origins.Count);
        Assert.Equal(origins[0].X, origins[1].X);
        Assert.All(device.Fills, f => Assert.Equal(new double[] { 1, 0, 0 }, Components(f.Paint)));
        // Both glyphs in one fill, one under the other, each 9 high.
        var (_, y0, _, y1) = Bounds(Assert.Single(device.Fills).Path);
        Assert.Equal(18.0, y1 - y0, 6);
    }

    [Fact]
    public void Ds_without_size_or_colour_and_da_without_them_give_twelve_points_in_black()
    {
        var device = RenderAnnotation($"{FreeText} /DA (/Helv 0 Tf) /DS (text-align:left) /Contents (Z) /RC (<p>Ab</p>)");
        // Twelve points: 57 - 9.6.
        Assert.Equal(new[] { (13.0, 52.6), (19.0, 52.6) }, Origins(device));
        Assert.All(device.Fills, f => Assert.Equal(new double[] { 0 }, Components(f.Paint)));
    }

    [Fact]
    public void Lines_break_at_spaces_across_runs_and_a_word_split_in_runs_stays_whole()
    {
        // 25 wide inside. "aa bb" is 25 wide (a space is 5, as any glyph of FakeFont) and fits, " cc" does not.
        // "c<b>c</b>" is one word.
        var device = RenderAnnotation("/Subtype /FreeText /Rect [10 10 41 90] /DA (/Helv 10 Tf) /Contents (Z) "
            + "/RC (<p>aa <b>bb</b> c<b>c</b></p>)");
        var origins = Origins(device);
        Assert.Contains((28.0, 21.0), origins);    // bb after aa and a space
        Assert.Equal((13.0, 32.5), origins[^2]);   // cc on the second line
        Assert.Equal((18.0, 32.5), origins[^1]);
    }

    [Fact]
    public void A_non_breaking_space_does_not_break_the_line()
    {
        // "aa bb" with &nbsp; is one word of 25: it goes alone on its line even if wider than 24.
        var device = RenderAnnotation("/Subtype /FreeText /Rect [10 10 40 90] /DA (/Helv 10 Tf) /Contents (Z) "
            + "/RC (<p>aa&nbsp;bb cc</p>)");
        var origins = Origins(device);
        Assert.Equal(5, origins.Count(o => o.Y == 21.0));
        Assert.Equal(new[] { (13.0, 32.5), (18.0, 32.5) }, origins.Where(o => o.Y == 32.5));
    }

    [Fact]
    public void Paragraphs_and_breaks_start_new_lines()
    {
        // An empty paragraph is an empty line. A break at the end of a paragraph makes no line of its own.
        var device = RenderAnnotation($"{FreeText} /DA (/Helv 10 Tf) /Contents (Z) /RC (<p>A<br/></p><p/><p>B<br/>C</p>)");
        Assert.Equal(new[] { (13.0, 51.0), (13.0, 74.0), (13.0, 85.5) }, Origins(device));
    }

    [Theory]
    [InlineData("<p style=\"text-align:center\">Ab</p>", "", 55.0)]
    [InlineData("<p>Ab</p>", "/Q 2", 97.0)]                                       // no text-align: Q
    [InlineData("<p style=\"text-align:left\">Ab</p>", "/Q 2", 13.0)]             // the paragraph wins over Q
    [InlineData("<body style=\"text-align:right\"><p>Ab</p></body>", "", 97.0)]   // inherited from body
    [InlineData("<p>A<span style=\"text-align:right\">b</span></p>", "", 13.0)]   // a span does not align
    public void Paragraphs_are_aligned_by_text_align_or_else_by_q(string rc, string q, double x)
    {
        var device = RenderAnnotation($"{FreeText} /DA (/Helv 10 Tf) {q} /Contents (Z) /RC ({rc})");
        Assert.Equal(x, Origins(device)[0].X, 4);
    }

    [Fact]
    public void Underline_and_line_through_are_rules_in_the_text_colour()
    {
        var device = RenderAnnotation($"{FreeText} /DA (/Helv 10 Tf 1 0 0 rg) /Contents (Z) "
            + "/RC (<p><span style=\"text-decoration:underline\">Ab</span> <span style=\"text-decoration:line-through\">c</span></p>)");
        // Glyphs first, then the rules: half a point thick, 1.5 under the baseline (49) and 2.5 over it. The space
        // between is not underlined: it is outside the span.
        Assert.Equal(5, device.Fills.Count);
        Assert.Equal((13.0, 52.0, 23.0, 52.5), Bounds(device.Fills[3].Path));
        Assert.Equal((28.0, 48.0, 33.0, 48.5), Bounds(device.Fills[4].Path));
        Assert.All(device.Fills, f => Assert.Equal(new double[] { 1, 0, 0 }, Components(f.Paint)));
    }

    [Fact]
    public void Vertical_align_raises_the_text()
    {
        var device = RenderAnnotation($"{FreeText} /DA (/Helv 10 Tf) /Contents (Z) /RC (<p>A<span style=\"vertical-align:3pt\">b</span>c</p>)");
        Assert.Equal(new[] { (13.0, 51.0), (18.0, 48.0), (23.0, 51.0) }, Origins(device));
    }

    [Theory]
    // In DR, /AB is Arial bold and vertical, so its glyphs go one under the other at the same x.
    [InlineData("font-family:Arial; font-weight:bold", true)]
    [InlineData("font-family:Arial", false)]                          // not bold: the standard Helvetica
    [InlineData("font-family:'Nothing', Arial; font-weight:700", true)]  // the first family found wins
    [InlineData("font-family:Courier, Arial; font-weight:bold", false)]  // Courier is found first, as a standard font
    public void A_font_of_dr_is_used_when_it_has_the_family_weight_and_style(string css, bool fromDr)
    {
        var device = RenderRich($"/Rect [10 10 110 60] /DA (/Helv 10 Tf) /Contents (Z) /RC (<p style=\"{css}\">Ab</p>)",
            "/Helv << /Type /Font /Subtype /Type1 /BaseFont /Helvetica >> /AB << /Type /Font /Subtype /Type1 /BaseFont /ABCDEF+Arial-BoldMT /V true >>");
        var origins = Origins(device);
        Assert.Equal(2, origins.Count);
        Assert.Equal(fromDr, origins[0].X == origins[1].X);
    }

    [Theory]
    [InlineData("ABCDEF+Arial-BoldMT", "Arial", true, false, true)]
    [InlineData("Arial-BoldMT", "arial", false, false, false)]
    [InlineData("TimesNewRomanPSMT", "Times New Roman", false, false, true)]
    [InlineData("TimesNewRomanPS-BoldItalicMT", "Times New Roman", true, true, true)]
    [InlineData("Helvetica-Oblique", "Helvetica", false, true, true)]
    [InlineData("Arial,Bold", "Arial", true, false, true)]
    [InlineData("Courier", "Arial", false, false, false)]
    public void Fonts_of_dr_are_matched_by_basefont(string baseFont, string family, bool bold, bool italic, bool same)
    {
        Assert.Equal(same, AppearanceBuilder.RichText.SameFont(baseFont, family, bold, italic));
    }

    [Theory]
    [InlineData("<p>Ab")]                  // a tag left open
    [InlineData("<p><b>Ab</p></b>")]       // tags closed in the wrong order
    [InlineData("<p>Ab</p></p>")]          // a closing tag with nothing open
    [InlineData("<p Ab</p>")]              // a tag that cannot be read
    [InlineData("<p style=x>Ab</p>")]      // a value without quotes
    [InlineData("<p>Ab</p><!-- open")]     // a comment never closed
    [InlineData("< p>Ab</p>")]
    [InlineData("   ")]                    // nothing
    [InlineData("<p> </p>")]               // nothing to show
    public void Rich_text_that_cannot_be_read_falls_back_to_contents(string rc)
    {
        var device = RenderAnnotation($"{FreeText} /DA (/Helv 10 Tf) /Contents (Zzz) /RC ({rc})");
        Assert.Equal(3, Origins(device).Count);
    }

    [Fact]
    public void Entities_are_read_and_unknown_ones_stay_as_text()
    {
        var paragraphs = AppearanceBuilder.RichText.Parse("<p>a&amp;b&lt;&gt;&quot;&apos;&#65;&#x42;&nbsp;c&eacute; &amp</p>", Plain, 100);
        Assert.NotNull(paragraphs);
        Assert.Equal("a&b<>\"'AB c&eacute; &amp", TextOf(paragraphs));
    }

    [Fact]
    public void White_space_collapses_as_in_html()
    {
        var paragraphs = AppearanceBuilder.RichText.Parse("<body>\n  <p>  a \r\n b  </p>\n<p>c<![CDATA[ <d> ]]></p></body>", Plain, 100);
        Assert.NotNull(paragraphs);
        Assert.Equal("a b |c <d> ", TextOf(paragraphs));
    }

    [Fact]
    public void The_xml_declaration_comments_and_namespaces_are_read()
    {
        var paragraphs = AppearanceBuilder.RichText.Parse(
            "<?xml version=\"1.0\"?><!DOCTYPE body [ <!ENTITY x \"y\"> ]><body xmlns=\"http://www.w3.org/1999/xhtml\" "
            + "xmlns:xfa=\"http://www.xfa.org/schema/xfa-data/1.0/\" xfa:APIVersion=\"Acrobat:11.0.0\"><!-- note --><xfa:p>a</xfa:p></body>",
            Plain, 100);
        Assert.NotNull(paragraphs);
        Assert.Equal("a", TextOf(paragraphs));
    }

    [Fact]
    public void Styles_inherit_and_b_and_i_go_on_top()
    {
        var paragraphs = AppearanceBuilder.RichText.Parse(
            "<body style=\"font: italic 14pt Times\"><p style=\"color:#00f\"><b>a</b><span style=\"font-weight:bold; font-style:normal\">b</span>"
            + "<i style=\"font-family:Courier\">c</i></p></body>", Plain, 100);
        Assert.NotNull(paragraphs);
        var runs = Assert.Single(paragraphs).Runs;
        Assert.Equal(new AppearanceBuilder.RichStyle("Times", true, true, 14, "0 0 1 rg", 0, false, false, null), runs[0].Style);
        Assert.Equal(new AppearanceBuilder.RichStyle("Times", true, false, 14, "0 0 1 rg", 0, false, false, null), runs[1].Style);
        Assert.Equal(new AppearanceBuilder.RichStyle("Courier", false, true, 14, "0 0 1 rg", 0, false, false, null), runs[2].Style);
    }

    [Fact]
    public void Lengths_in_other_units_are_not_read()
    {
        var paragraphs = AppearanceBuilder.RichText.Parse("<p style=\"font-size:2em\">a<span style=\"font-size:16px\">b</span><span style=\"font-size:16\">c</span></p>", Plain, 100);
        Assert.NotNull(paragraphs);
        Assert.Equal(new double[] { 10, 10, 16 }, paragraphs[0].Runs.Select(r => r.Style.Size));
    }

    [Fact]
    public void Depth_elements_and_text_have_limits()
    {
        string Nested(int n) => string.Concat(Enumerable.Repeat("<span>", n)) + "x" + string.Concat(Enumerable.Repeat("</span>", n));
        Assert.NotNull(AppearanceBuilder.RichText.Parse(Nested(AppearanceBuilder.RichText.MaxDepth), Plain, 100));
        Assert.Null(AppearanceBuilder.RichText.Parse(Nested(AppearanceBuilder.RichText.MaxDepth + 1), Plain, 100));

        string Many(int n) => "<body>" + string.Concat(Enumerable.Repeat("<b/>", n - 1)) + "x</body>";
        Assert.NotNull(AppearanceBuilder.RichText.Parse(Many(AppearanceBuilder.RichText.MaxElements), Plain, 100));
        Assert.Null(AppearanceBuilder.RichText.Parse(Many(AppearanceBuilder.RichText.MaxElements + 1), Plain, 100));

        var paragraphs = AppearanceBuilder.RichText.Parse("<p>" + new string('a', 30) + "</p><p>bbb</p>", Plain, 10);
        Assert.NotNull(paragraphs);
        Assert.Equal(new string('a', 10), TextOf(paragraphs).TrimEnd('|'));
    }

    [Fact]
    public void Rich_text_with_its_own_appearance_keeps_it()
    {
        var pdf = TestPdf.Simple("/MediaBox [0 0 200 100] /Annots [4 0 R]");
        pdf.Object(4, $"<< /Type /Annot {FreeText} /DA (/Helv 10 Tf) /RC (<p>Ab</p>) /AP << /N 5 0 R >> >>");
        var data = TestPdf.Latin1("0 0 1 rg 0 0 10 10 re f");
        pdf.Stream(5, $"<< /Type /XObject /Subtype /Form /BBox [0 0 100 50] /Length {data.Length} >>", data);
        pdf.ClassicXref("<< /Size 100 /Root 1 0 R >>");
        var doc = ParsedDocument.Open(pdf.ToArray(), Parts(null), cancellation: TestContext.Current.CancellationToken);
        var device = new RecordingDevice(200, 100);
        PageRenderer.Render(doc, doc.Pages[0], device);
        Assert.Equal(new double[] { 0, 0, 1 }, Components(Assert.Single(device.Fills).Paint));
    }

    [Fact]
    public void Rich_text_is_the_same_drawn_in_parallel()
    {
        var pdf = new TestPdf();
        pdf.Object(1, "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [] /DR << /Font << /AB << /Type /Font /Subtype /Type1 /BaseFont /Arial-Bold >> >> >> >> >>");
        pdf.Object(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        pdf.Object(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 100] /Annots [4 0 R 5 0 R] >>");
        pdf.Object(4, "<< /Type /Annot /Subtype /FreeText /Rect [10 10 90 90] /DS (font: 9pt Times) "
            + "/RC (<p>one <b>two</b> <span style=\"font-size:14pt; text-decoration:underline\">three</span></p><p style=\"text-align:right\">four</p>) >>");
        pdf.Object(5, "<< /Type /Annot /Subtype /FreeText /Rect [100 10 190 90] /DA (/Helv 8 Tf 1 0 0 rg) "
            + "/RC (<p style=\"font-family:Arial; font-weight:bold\">five <i>six</i> seven eight nine</p>) >>");
        pdf.ClassicXref("<< /Size 100 /Root 1 0 R >>");
        var doc = ParsedDocument.Open(pdf.ToArray(), Parts(null), cancellation: TestContext.Current.CancellationToken);
        string Draw()
        {
            var device = new RecordingDevice(200, 100);
            PageRenderer.Render(doc, doc.Pages[0], device);
            return string.Join(";", device.Fills.Select(f => string.Join(",", f.Path.Points)));
        }
        string serial = Draw();
        Assert.Contains(",", serial);
        var parallel = new string[32];
        Parallel.For(0, parallel.Length, i => parallel[i] = Draw());
        Assert.All(parallel, p => Assert.Equal(serial, p));
    }
}
