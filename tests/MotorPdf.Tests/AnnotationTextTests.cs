using System.Text;

namespace MotorPdf.Tests;

/// <summary>
/// The text of annotations and form fields: the appearance that rendering draws, read after the page content, each
/// annotation on a line of its own. What is not drawn gives no text.
/// </summary>
public sealed class AnnotationTextTests
{
    private const string Helvetica = "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>";
    private const string PageText = "BT /F1 10 Tf 72 700 Td (Page) Tj ET";

    [Fact]
    public void The_appearance_of_an_annotation_comes_after_the_page_content()
    {
        var page = Extract("/Annots [6 0 R]", [Annotation("FreeText", "Note"), Appearance("Note")]);
        Assert.Equal("Page\nNote", page.Text);
        Assert.All(page.Chars.Skip("Page\n".Length), c => Assert.Equal(10, c.FontSize, 6));
    }

    [Fact]
    public void Annotations_are_read_in_the_order_of_annots()
    {
        var page = Extract("/Annots [8 0 R 6 0 R]",
            [Annotation("FreeText", "First"), Appearance("First"), Annotation("FreeText", "Second", 9), Appearance("Second")]);
        Assert.Equal("Page\nSecond\nFirst", page.Text);
    }

    [Fact]
    public void An_annotation_starts_a_line_of_its_own_even_beside_the_content()
    {
        // The note sits on the page text's baseline, just after it.
        var page = Extract("/Annots [6 0 R]", [Annotation("FreeText", "Note", rect: "[100 698 200 718]"), Appearance("Note")]);
        Assert.Equal("Page\nNote", page.Text);
    }

    [Fact]
    public void Turning_annotations_off_gives_the_page_content_alone()
    {
        var page = Extract("/Annots [6 0 R]", [Annotation("FreeText", "Note"), Appearance("Note")],
            new TextExtractionOptions { Annotations = false });
        Assert.Equal("Page", page.Text);
    }

    [Theory]
    [InlineData("/F 2")] // Hidden
    [InlineData("/F 32")] // NoView
    [InlineData("/OC 9 0 R")] // a layer that is off
    public void What_is_not_shown_gives_no_text(string entry)
    {
        var page = Extract("/Annots [6 0 R]", [Annotation("FreeText", "Note", extra: entry), Appearance("Note"), "null", "<< /Type /OCG /Name (Off) >>"],
            catalog: "/OCProperties << /OCGs [9 0 R] /D << /OFF [9 0 R] >> >>");
        Assert.Equal("Page", page.Text);
    }

    [Fact]
    public void A_pop_up_gives_no_text()
    {
        var page = Extract("/Annots [6 0 R]", [Annotation("Popup", "Note"), Appearance("Note")]);
        Assert.Equal("Page", page.Text);
    }

    [Fact]
    public void A_text_field_without_an_appearance_gives_its_value()
    {
        var page = Extract("/Annots [6 0 R]", [Field("(Hello)")], catalog: Form());
        Assert.Equal("Page\nHello", page.Text);
    }

    [Fact]
    public void An_empty_text_field_gives_no_text_not_even_its_name()
    {
        var page = Extract("/Annots [6 0 R]", [Field("()")], catalog: Form());
        Assert.Equal("Page", page.Text);
    }

    [Fact]
    public void With_need_appearances_a_field_gives_its_value_and_not_the_old_appearance()
    {
        var page = Extract("/Annots [6 0 R]", [Field("(New)", "/AP << /N 7 0 R >>"), Appearance("Old")],
            catalog: Form("/NeedAppearances true"));
        Assert.Equal("Page\nNew", page.Text);
    }

    [Fact]
    public void A_field_with_an_appearance_gives_what_the_appearance_shows()
    {
        var page = Extract("/Annots [6 0 R]", [Field("(Value)", "/AP << /N 7 0 R >>"), Appearance("Shown")], catalog: Form());
        Assert.Equal("Page\nShown", page.Text);
    }

    [Theory]
    [InlineData("/Yes", "Page\nX")]
    [InlineData("/Off", "Page")]
    public void A_check_box_gives_what_its_state_draws(string state, string expected)
    {
        // The checked state draws an X with Helvetica, the other one draws nothing.
        var page = Extract("/Annots [6 0 R]",
            [$"<< /Type /Annot /Subtype /Widget /FT /Btn /T (c) /Rect [72 600 92 620] /V {state} /AS {state} /AP << /N << /Yes 7 0 R /Off 8 0 R >> >> >>",
             Appearance("X"), Stream("", "/Type /XObject /Subtype /Form /BBox [0 0 20 20]")],
            catalog: Form());
        Assert.Equal(expected, page.Text);
    }

    [Theory]
    [InlineData("(abcdefgh)", "abcdefgh")]
    [InlineData("(ab cd)", "ab cd")]
    public void A_comb_field_gives_its_characters_without_the_gaps_between_cells(string value, string expected)
    {
        // Eight cells of 25 points across the 200 point field, one character in the middle of each.
        var page = Extract("/Annots [6 0 R]", [Field(value, "/Ff 16777216 /MaxLen 8")], catalog: Form());
        Assert.Equal("Page\n" + expected, page.Text);
    }

    [Theory]
    [InlineData("/Ff 16777216 /MaxLen 2", "ab")] // comb
    [InlineData("", "a b")] // a plain field keeps the space the gap gives
    [InlineData("/Ff 16781312 /MaxLen 2", "a b")] // comb and multiline: the comb flag does not count
    public void Only_a_comb_field_drops_the_spaces_of_the_gaps(string flags, string expected)
    {
        var page = Extract("/Annots [6 0 R]", [Field("(ab)", flags + " /AP << /N 7 0 R >>"),
            Stream("BT /F1 10 Tf 2 6 Td (a) Tj 40 0 Td (b) Tj ET", "/Type /XObject /Subtype /Form /BBox [0 0 200 20] /Resources << /Font << /F1 5 0 R >> >>")],
            catalog: Form());
        Assert.Equal("Page\n" + expected, page.Text);
    }

    [Fact]
    public void A_comb_field_draws_the_same_with_or_without_reading_text()
    {
        var pdf = Build("/Annots [6 0 R]", [Field("(abcdefgh)", "/Ff 16777216 /MaxLen 8")], Form());
        var document = PdfDocument.Open(pdf.AsMemory());
        var before = document.RenderPage(0, new RenderOptions { Scale = 1 }).Rgba;
        document.ExtractText(0);
        Assert.Equal(before, document.RenderPage(0, new RenderOptions { Scale = 1 }).Rgba);
    }

    [Fact]
    public void The_character_limit_covers_the_annotations_too()
    {
        var pdf = Build("/Annots [6 0 R]", [Annotation("FreeText", "Note"), Appearance("Note")], "");
        var limits = new DecodeLimits { MaxTextCharactersPerPage = 6 };
        var page = PdfDocument.Open(pdf.AsMemory(), new PdfOpenOptions { Limits = limits }).ExtractText(0);
        Assert.False(page.IsComplete);
        Assert.Equal("Page\nNo", page.Text);
    }

    [Fact]
    public void Rendering_draws_the_same_with_or_without_reading_text()
    {
        var pdf = Build("/Annots [6 0 R]", [Annotation("FreeText", "Note"), Appearance("Note")], "");
        var document = PdfDocument.Open(pdf.AsMemory());
        var before = document.RenderPage(0, new RenderOptions { Scale = 1 }).Rgba;
        document.ExtractText(0);
        Assert.Equal(before, document.RenderPage(0, new RenderOptions { Scale = 1 }).Rgba);
    }

    [Theory]
    [InlineData(TextOrder.Structure, "Second\nNote\nFirst")]
    [InlineData(TextOrder.Content, "First Second\nNote")]
    public void In_structure_order_an_annotation_goes_where_its_object_reference_is(TextOrder order, string expected)
    {
        // The tree reads MCID 1, then the annotation, then MCID 0. The second annotation is not in the tree: it goes last.
        const string content = "/P <</MCID 0>> BDC BT /F1 10 Tf 72 700 Td (First) Tj ET EMC "
            + "/P <</MCID 1>> BDC BT /F1 10 Tf 110 700 Td (Second) Tj ET EMC";
        var pdf = Pdf.PagesWithCatalog("/MarkInfo << /Marked true >> /StructTreeRoot 8 0 R",
            ["/MediaBox [0 0 400 800] /Resources << /Font << /F1 5 0 R >> >> /StructParents 0 /Annots [6 0 R 11 0 R]"], [content],
            Helvetica, Annotation("FreeText", "Note", rect: "[72 600 172 620]"), Appearance("Note"),
            "<< /Type /StructTreeRoot /K [9 0 R] >>",
            "<< /Type /StructElem /S /Document /P 8 0 R /Pg 3 0 R /K [10 0 R << /Type /OBJR /Obj 6 0 R >> 0] >>",
            "<< /Type /StructElem /S /P /P 9 0 R /Pg 3 0 R /K 1 >>",
            Annotation("FreeText", "Other", appearance: 12), Appearance("Other"));
        var text = PdfDocument.Open(pdf.AsMemory()).ExtractText(0, new TextExtractionOptions { Order = order });
        Assert.Equal(expected + "\nOther", text.Text);
    }

    [Fact]
    public void An_artifact_inside_an_appearance_is_left_out_only_when_asked()
    {
        var appearance = Stream("/Artifact BMC BT /F1 10 Tf 2 6 Td (Note) Tj ET EMC",
            "/Type /XObject /Subtype /Form /BBox [0 0 100 20] /Resources << /Font << /F1 5 0 R >> >>");
        string[] objects = [Annotation("FreeText", "Note"), appearance];
        Assert.Equal("Page\nNote", Extract("/Annots [6 0 R]", objects).Text);
        foreach (var order in new[] { TextOrder.Structure, TextOrder.Content })
            Assert.Equal("Page", Extract("/Annots [6 0 R]", objects, new TextExtractionOptions { Order = order, Artifacts = false }).Text);
    }

    [Theory]
    // Rotate 90 shows the user point (x, y) at (y, x). The top-left corner of /Rect [72 600 172 620] is at (620, 72),
    // The appearance writes from (74, 606), 2 right and 6 up from the bottom-left of /Rect.
    [InlineData("FreeText", "", false)]
    [InlineData("FreeText", "/F 16", true)] // NoRotate (12.5.3)
    [InlineData("Text", "", true)]          // Text always behaves as NoRotate (12.5.6.4)
    public void No_rotate_keeps_the_extracted_text_upright_about_the_top_left_corner(string subtype, string flags, bool upright)
    {
        var page = Extract("/Rotate 90 /Annots [6 0 R]", [Annotation(subtype, "Note", extra: flags), Appearance("Note")]);
        Assert.Equal("Page\nNote", page.Text);
        var note = page.Chars.Skip("Page\n".Length).ToArray();
        Assert.Equal(4, note.Length);
        for (int i = 1; i < note.Length; i++)
        {
            if (upright)
            {
                // Left to right on one line, as on a page without /Rotate.
                Assert.True(note[i].Bounds.Left > note[i - 1].Bounds.Left);
                Assert.Equal(note[0].Bounds.Bottom, note[i].Bounds.Bottom, 6);
            }
            else
            {
                // Turned with the page: the letters go down the visible page.
                Assert.True(note[i].Bounds.Top > note[i - 1].Bounds.Top);
                Assert.Equal(note[0].Bounds.Left, note[i].Bounds.Left, 6);
            }
        }

        if (upright)
        {
            // Hanging from (620, 72) as it would from the top-left of /Rect without /Rotate: the pen starts 2 to the
            // right of the corner and the baseline is 14 below it.
            Assert.Equal(622, note[0].Bounds.Left, 6);
            Assert.InRange(note[0].Bounds.Top, 72, 86);
            Assert.InRange(note[0].Bounds.Bottom, 86, 90);
        }
        else
        {
            // The baseline, user y = 606, is now the visible x, and the pen starts at user x = 74, now the visible y.
            Assert.InRange(note[0].Bounds.Left, 600, 606);
            Assert.Equal(74, note[0].Bounds.Top, 6);
        }
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>An annotation at object 6 (or <paramref name="appearance"/> - 1) whose appearance is the next object.</summary>
    private static string Annotation(string subtype, string contents, int appearance = 7, string rect = "[72 600 172 620]", string extra = "") =>
        $"<< /Type /Annot /Subtype /{subtype} /Rect {rect} /Contents ({contents}) /AP << /N {appearance} 0 R >> {extra} >>";

    /// <summary>A 100 by 20 form that writes <paramref name="text"/> in Helvetica 10.</summary>
    private static string Appearance(string text) =>
        Stream($"BT /F1 10 Tf 2 6 Td ({text}) Tj ET", "/Type /XObject /Subtype /Form /BBox [0 0 100 20] /Resources << /Font << /F1 5 0 R >> >>");

    private static string Field(string value, string extra = "") =>
        $"<< /Type /Annot /Subtype /Widget /FT /Tx /T (name) /TU (A description) /Rect [72 600 272 620] /DA (/F1 10 Tf 0 g) /V {value} {extra} >>";

    private static string Form(string extra = "") => $"/AcroForm << /Fields [6 0 R] /DR << /Font << /F1 5 0 R >> >> {extra} >>";

    private static string Stream(string data, string entries = "") =>
        $"<< {entries} /Length {Encoding.ASCII.GetByteCount(data)} >>\nstream\n{data}\nendstream";

    private static byte[] Build(string pageEntries, string[] objects, string catalog) =>
        Pdf.PagesWithCatalog(catalog, [$"/MediaBox [0 0 400 800] /Resources << /Font << /F1 5 0 R >> >> {pageEntries}"], [PageText],
            [Helvetica, .. objects]);

    private static PageText Extract(string pageEntries, string[] objects, TextExtractionOptions? options = null, string catalog = "")
    {
        var text = PdfDocument.Open(Build(pageEntries, objects, catalog).AsMemory()).ExtractText(0, options);
        var spelled = new StringBuilder();
        foreach (var c in text.Chars)
        {
            Assert.Equal(spelled.Length, c.Index);
            spelled.Append(c.Text);
        }

        Assert.Equal(text.Text, spelled.ToString());
        return text;
    }
}
