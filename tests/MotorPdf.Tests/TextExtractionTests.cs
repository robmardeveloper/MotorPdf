using System.Text;

namespace MotorPdf.Tests;

/// <summary>
/// Text extraction on small pages written by hand: where the Unicode text comes from, how the glyphs become lines and
/// words, and where each character sits. Every page is checked for the basic promise of the API: the characters spell
/// the text, each one at its index.
/// </summary>
public sealed class TextExtractionTests
{
    // Helvetica not embedded, with every glyph 500 units wide, so gaps are easy to work out: a glyph at 10 pt is 5 pt.
    private static readonly string Widths = string.Join(" ", Enumerable.Repeat("500", 95));
    private static readonly string Helvetica =
        $"<< /Type /Font /Subtype /Type1 /BaseFont /ABCDEF+Helvetica /FirstChar 32 /LastChar 126 /Widths [{Widths}] >>";

    // ---------------------------------------------------------------- where the text comes from

    [Fact]
    public void The_encoding_gives_the_text()
    {
        var page = Extract("BT /F1 10 Tf 72 700 Td (Hello) Tj ET");
        Assert.Equal("Hello", page.Text);
        Assert.True(page.IsComplete);
        Assert.All(page.Chars, c => Assert.Equal("Helvetica", c.FontName));
        Assert.All(page.Chars, c => Assert.Equal(10, c.FontSize, 6));
        Assert.All(page.Chars, c => Assert.False(c.Added));
    }

    [Fact]
    public void Glyph_names_in_Differences_give_the_text()
    {
        var font = $"<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /FirstChar 32 /LastChar 126 /Widths [{Widths}] "
            + "/Encoding << /Differences [65 /alpha /uni0416 /eacute] >> >>";
        Assert.Equal("αЖé", Extract("BT /F1 10 Tf 72 700 Td (ABC) Tj ET", font).Text);
    }

    [Fact]
    public void ToUnicode_wins_over_the_glyph_names_and_can_give_more_than_one_letter()
    {
        var font = $"<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /FirstChar 32 /LastChar 126 /Widths [{Widths}] "
            + "/Encoding << /Differences [65 /A /B] >> /ToUnicode 6 0 R >>";
        var cmap = "/CIDInit /ProcSet findresource begin 12 dict begin begincmap\n"
            + "1 begincodespacerange <00> <FF> endcodespacerange\n"
            + "2 beginbfchar <41> <005A> <42> <00660069> endbfchar\n"
            + "endcmap CMapName currentdict /CMap defineresource pop end end";
        var page = Extract("BT /F1 10 Tf 72 700 Td (AB) Tj ET", font, extra: Stream(cmap));
        Assert.Equal("Zfi", page.Text);
        // The ligature is one glyph: one character with two letters.
        Assert.Equal(2, page.Chars.Count);
        Assert.Equal("fi", page.Chars[1].Text);
        Assert.Equal(1, page.Chars[1].Index);
    }

    [Fact]
    public void A_glyph_with_no_known_text_is_the_replacement_character()
    {
        var font = $"<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /FirstChar 32 /LastChar 126 /Widths [{Widths}] "
            + "/Encoding << /Differences [65 /g123] >> >>";
        Assert.Equal("�B", Extract("BT /F1 10 Tf 72 700 Td (AB) Tj ET", font).Text);
    }

    // ---------------------------------------------------------------- words and lines

    [Fact]
    public void A_space_in_the_string_is_kept_once()
    {
        var page = Extract("BT /F1 10 Tf 72 700 Td (Hello World) Tj ET");
        Assert.Equal("Hello World", page.Text);
        Assert.DoesNotContain(page.Chars, c => c.Added);
    }

    [Fact]
    public void A_wide_gap_from_TJ_is_a_space_and_a_narrow_one_is_not()
    {
        // -300 thousandths of an em is a gap of 0.3 em: a word break. -100 is kerning.
        Assert.Equal("Hello World", Extract("BT /F1 10 Tf 72 700 Td [(Hello) -300 (World)] TJ ET").Text);
        Assert.Equal("HelloWorld", Extract("BT /F1 10 Tf 72 700 Td [(Hello) -100 (World)] TJ ET").Text);
    }

    [Fact]
    public void Words_placed_one_by_one_get_their_spaces_back()
    {
        var page = Extract("BT /F1 10 Tf 1 0 0 1 72 700 Tm (one) Tj 1 0 0 1 90 700 Tm (two) Tj ET");
        Assert.Equal("one two", page.Text);
        var space = page.Chars[3];
        Assert.True(space.Added);
        // The added space covers the gap: from the end of «one» (72 + 15) to the start of «two» (90).
        Assert.Equal(87, space.Bounds.Left, 6);
        Assert.Equal(90, space.Bounds.Right, 6);
    }

    [Fact]
    public void A_new_baseline_is_a_new_line()
    {
        var page = Extract("BT /F1 10 Tf 72 700 Td (Up) Tj 0 -20 Td (Down) Tj ET");
        Assert.Equal("Up\nDown", page.Text);
        Assert.True(page.Chars[2].Added);
    }

    [Fact]
    public void A_superscript_stays_on_its_line()
    {
        Assert.Equal("x2", Extract("BT /F1 10 Tf 72 700 Td (x) Tj 3 Ts (2) Tj ET").Text);
    }

    [Fact]
    public void Several_small_subscripts_in_a_row_stay_on_the_line()
    {
        // Each digit alone is 3.5 pt below the line, more than half its own 6.5 pt size, but less than half the line's 10.
        Assert.Equal("Ccap15 in", Extract("BT /F1 10 Tf 72 700 Td (Ccap) Tj /F1 6.5 Tf -3.5 Ts (1) Tj (5) Tj /F1 10 Tf 0 Ts ( in) Tj ET").Text);
    }

    [Fact]
    public void Going_back_along_the_same_baseline_is_a_new_line()
    {
        var page = Extract("BT /F1 10 Tf 1 0 0 1 72 700 Tm (Left column) Tj 1 0 0 1 72 700 Tm (Again) Tj ET");
        Assert.Equal("Left column\nAgain", page.Text);
    }

    [Fact]
    public void Text_painted_twice_for_fake_bold_counts_once()
    {
        var page = Extract("BT /F1 10 Tf 1 0 0 1 72 700 Tm (Bold) Tj ET BT /F1 10 Tf 1 0 0 1 72.4 700 Tm (Bold) Tj ET");
        Assert.Equal("Bold", page.Text);
    }

    [Fact]
    public void The_same_letter_twice_in_a_word_is_not_fake_bold()
    {
        Assert.Equal("aa", Extract("BT /F1 10 Tf 72 700 Td (aa) Tj ET").Text);
    }

    [Fact]
    public void Invisible_text_is_extracted_and_marked()
    {
        var page = Extract("BT /F1 10 Tf 72 700 Td (seen) Tj 3 Tr ( hidden) Tj ET");
        Assert.Equal("seen hidden", page.Text);
        Assert.All(page.Chars.Take(4), c => Assert.False(c.Invisible));
        Assert.All(page.Chars.Skip(5), c => Assert.True(c.Invisible));
    }

    [Fact]
    public void Text_inside_a_form_is_extracted_with_the_form_matrix()
    {
        var form = "<< /Type /XObject /Subtype /Form /BBox [0 0 400 800] /Matrix [2 0 0 2 0 0] "
            + $"/Resources << /Font << /F1 5 0 R >> >> /Length {FormContent.Length} >>\nstream\n{FormContent}\nendstream";
        var page = Extract("/Fm1 Do", Helvetica, "/MediaBox [0 0 400 800] /Resources << /Font << /F1 5 0 R >> /XObject << /Fm1 6 0 R >> >>",
            extra: form);
        Assert.Equal("Form", page.Text);
        Assert.Equal(20, page.Chars[0].FontSize, 6);
        Assert.Equal(20, page.Chars[0].Bounds.Left, 6);
    }

    // ---------------------------------------------------------------- where the characters sit

    [Fact]
    public void The_box_goes_from_the_descent_to_the_ascent_with_the_origin_at_the_top_left()
    {
        // No font descriptor: the ascent and descent are taken as 0.8 and -0.2 em.
        var c = Extract("BT /F1 10 Tf 72 700 Td (H) Tj ET").Chars[0];
        Assert.Equal(new TextBounds(72, 800 - 708, 77, 800 - 698), Round(c.Bounds));
    }

    [Fact]
    public void The_box_uses_the_ascent_and_descent_of_the_font_descriptor()
    {
        var font = $"<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /FirstChar 32 /LastChar 126 /Widths [{Widths}] "
            + "/FontDescriptor << /Type /FontDescriptor /FontName /Helvetica /Flags 32 /FontBBox [0 -300 1000 1000] "
            + "/ItalicAngle 0 /Ascent 700 /Descent -300 /CapHeight 700 /StemV 80 >> >>";
        var c = Extract("BT /F1 10 Tf 72 700 Td (H) Tj ET", font).Chars[0];
        Assert.Equal(new TextBounds(72, 800 - 707, 77, 800 - 697), Round(c.Bounds));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    public void The_box_holds_the_ink_of_the_glyph_on_the_rendered_page(int rotate)
    {
        // Helvetica with its own widths, large, so the outline fills most of the box: the ink of the rendered page must
        // fall inside the box the extraction gives, on the page as it is shown.
        var font = "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>";
        var pdf = Build("BT /F1 60 Tf 40 50 Td (H) Tj ET", font, $"/MediaBox [0 0 200 150] /Rotate {rotate} /Resources << /Font << /F1 5 0 R >> >>");
        var document = PdfDocument.Open(pdf.AsMemory());
        var box = document.ExtractText(0).Chars[0].Bounds;
        var image = document.RenderPage(0, new RenderOptions { Scale = 1 });

        int inkLeft = int.MaxValue, inkTop = int.MaxValue, inkRight = -1, inkBottom = -1;
        for (int y = 0; y < image.Height; y++)
        for (int x = 0; x < image.Width; x++)
        {
            if (image.Rgba[(y * image.Width + x) * 4] > 128) continue;
            inkLeft = Math.Min(inkLeft, x);
            inkTop = Math.Min(inkTop, y);
            inkRight = Math.Max(inkRight, x + 1);
            inkBottom = Math.Max(inkBottom, y + 1);
        }

        Assert.True(inkRight > inkLeft, "nothing was drawn");
        Assert.InRange(inkLeft, box.Left - 1, box.Right);
        Assert.InRange(inkRight, box.Left, box.Right + 1);
        Assert.InRange(inkTop, box.Top - 1, box.Bottom);
        Assert.InRange(inkBottom, box.Top, box.Bottom + 1);
        // And the box is not much bigger than the ink: the H fills most of it.
        Assert.True(box.Width * box.Height < 2 * (inkRight - inkLeft) * (inkBottom - inkTop));
    }

    // ---------------------------------------------------------------- limits and the API

    [Fact]
    public void The_character_limit_cuts_the_text_and_says_so()
    {
        var limits = new DecodeLimits { MaxTextCharactersPerPage = 3 };
        var page = Extract("BT /F1 10 Tf 72 700 Td (Hello) Tj ET", limits: limits);
        Assert.Equal("Hel", page.Text);
        Assert.False(page.IsComplete);
    }

    [Fact]
    public void The_operator_limit_cuts_the_text_and_says_so()
    {
        var limits = new DecodeLimits { MaxOperatorsPerPage = 5 };
        var page = Extract("BT /F1 10 Tf 72 700 Td (one) Tj (two) Tj (three) Tj ET", limits: limits);
        Assert.False(page.IsComplete);
        Assert.StartsWith("one", page.Text);
    }

    [Fact]
    public void A_page_that_is_not_there_throws()
    {
        var document = PdfDocument.Open(Build("", Helvetica).AsMemory());
        Assert.Throws<ArgumentOutOfRangeException>(() => document.ExtractText(1));
        Assert.Throws<ArgumentOutOfRangeException>(() => document.ExtractText(-1));
    }

    [Fact]
    public void A_cancelled_token_stops_the_extraction()
    {
        var document = PdfDocument.Open(Build("BT /F1 10 Tf 72 700 Td (Hello) Tj ET", Helvetica).AsMemory());
        Assert.Throws<OperationCanceledException>(() => document.ExtractText(0, new CancellationToken(canceled: true)));
    }

    [Fact]
    public void Images_and_shadings_are_skipped_and_the_text_is_still_read()
    {
        var content = "q 100 0 0 100 0 0 cm BI /W 2 /H 2 /CS /G /BPC 8 /F /AHx ID 00FFFF00> EI Q "
            + "BT /F1 10 Tf 72 700 Td (After) Tj ET";
        Assert.Equal("After", Extract(content).Text);
    }

    [Fact]
    public void Arrays_nested_too_deep_end_the_text_and_keep_what_was_read()
    {
        var content = "BT /F1 10 Tf 72 700 Td (Before) Tj ET " + new string('[', 65) + " BT /F1 10 Tf 72 600 Td (After) Tj ET";
        Assert.Equal("Before", Extract(content).Text);
    }

    [Fact]
    public void An_empty_page_has_no_text()
    {
        var page = Extract("");
        Assert.Equal("", page.Text);
        Assert.Empty(page.Chars);
        Assert.True(page.IsComplete);
    }

    [Fact]
    public void Pages_read_in_parallel_give_the_same_text_as_one_by_one()
    {
        var contents = Enumerable.Range(0, 16)
            .Select(i => $"BT /F1 10 Tf 72 700 Td (Page {i}) Tj 0 -14 Td [(second) -400 (line)] TJ ET").ToArray();
        var entries = contents.Select(_ => "/MediaBox [0 0 400 800] /Resources << /Font << /F1 35 0 R >> >>").ToArray();
        var pdf = Pdf.Pages(entries, contents, Helvetica);
        var document = PdfDocument.Open(pdf.AsMemory());
        var serial = Enumerable.Range(0, 16).Select(i => document.ExtractText(i)).ToArray();
        var parallel = new PageText[16];
        Parallel.For(0, 16, new ParallelOptions { MaxDegreeOfParallelism = 4 }, i => parallel[i] = document.ExtractText(i));
        for (int i = 0; i < 16; i++)
        {
            Assert.Equal($"Page {i}\nsecond line", serial[i].Text);
            Assert.Equal(serial[i].Text, parallel[i].Text);
            Assert.Equal(serial[i].Chars, parallel[i].Chars);
        }
    }

    [Fact]
    public void Extracting_text_does_not_change_the_rendered_page()
    {
        var document = PdfDocument.Open(Build("BT /F1 30 Tf 10 700 Td (Ink) Tj ET 0 0 1 rg 10 10 50 50 re f", Helvetica).AsMemory());
        var before = document.RenderPage(0).Rgba;
        document.ExtractText(0);
        Assert.Equal(before, document.RenderPage(0).Rgba);
    }

    // ---------------------------------------------------------------- turned and vertical text

    [Fact]
    public void Turned_text_keeps_its_line_and_its_spaces()
    {
        // Turned by the 3-4-5 angle (about 53 degrees): the line goes up and to the right on the page.
        var page = Extract("BT /F1 10 Tf 0.6 0.8 -0.8 0.6 100 100 Tm [(ab) -300 (cd)] TJ ET");
        Assert.Equal("ab cd", page.Text);
        Assert.True(page.Chars[1].Bounds.Left > page.Chars[0].Bounds.Left);
        Assert.True(page.Chars[1].Bounds.Top < page.Chars[0].Bounds.Top);
    }

    [Fact]
    public void Text_going_up_the_page_breaks_lines_across_its_own_direction()
    {
        // A quarter turn: Td 0 -12 moves the next line 12 points to the right on the page.
        Assert.Equal("One\nTwo", Extract("BT /F1 10 Tf 0 1 -1 0 100 100 Tm (One) Tj 0 -12 Td (Two) Tj ET").Text);
    }

    [Fact]
    public void A_change_of_direction_starts_a_new_line()
    {
        Assert.Equal("Hi\nUp", Extract("BT /F1 10 Tf 72 700 Td (Hi) Tj ET BT /F1 10 Tf 0 1 -1 0 82 700 Tm (Up) Tj ET").Text);
    }

    [Fact]
    public void Vertical_text_reads_down_its_columns()
    {
        var font = "<< /Type /Font /Subtype /Type0 /BaseFont /Vert /Encoding /Identity-V /DescendantFonts [6 0 R] /ToUnicode 7 0 R >>";
        var cid = "<< /Type /Font /Subtype /CIDFontType2 /BaseFont /Vert "
            + "/CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> /DW 1000 >>";
        var cmap = "/CIDInit /ProcSet findresource begin 12 dict begin begincmap\n"
            + "1 begincodespacerange <0000> <FFFF> endcodespacerange\n"
            + "2 beginbfchar <0001> <65E5> <0002> <672C> endbfchar\n"
            + "endcmap CMapName currentdict /CMap defineresource pop end end";
        // Two characters down one column, then a second column to its left.
        var page = Extract("BT /F1 10 Tf 200 700 Td <00010002> Tj -20 0 Td <0001> Tj ET", font, extra: [cid, Stream(cmap)]);
        Assert.Equal("日本\n日", page.Text);
        Assert.Equal(10, page.Chars[1].Bounds.Top - page.Chars[0].Bounds.Top, 6);
        Assert.Equal(page.Chars[0].Bounds.Left, page.Chars[1].Bounds.Left, 6);
        Assert.Equal(20, page.Chars[0].Bounds.Left - page.Chars[3].Bounds.Left, 6);
    }

    // ---------------------------------------------------------------- ActualText

    [Fact]
    public void ActualText_replaces_what_its_sequence_shows_and_takes_its_place()
    {
        var page = Extract("BT /F1 10 Tf 72 700 Td (Hello) Tj /Span << /ActualText (abc) >> BDC (xyz) Tj EMC ( there) Tj ET");
        Assert.Equal("Helloabc there", page.Text);
        var replaced = page.Chars[5];
        Assert.Equal("abc", replaced.Text);
        Assert.False(replaced.Added);
        // Where xyz was: from 97 to 112, and from the ascent to the descent (800 - 708 and 800 - 698).
        Assert.Equal(new TextBounds(97, 92, 112, 102), Round(replaced.Bounds));
    }

    [Fact]
    public void An_ActualText_that_ends_the_line_is_not_followed_by_another_line_break()
    {
        var page = Extract("BT /F1 10 Tf 72 700 Td (Hello) Tj /Span << /ActualText (\\n) >> BDC ( ) Tj EMC ET\n"
            + "BT /F1 10 Tf 72 680 Td (World) Tj ET");
        Assert.Equal("Hello\nWorld", page.Text);
        Assert.DoesNotContain(page.Chars, c => c.Added && c.Text == "\n");
    }

    [Fact]
    public void The_outermost_ActualText_wins()
    {
        var content = "/Span << /ActualText (outer) >> BDC BT /F1 10 Tf 72 700 Td (a) Tj "
            + "/Span << /ActualText (inner) >> BDC (b) Tj EMC (c) Tj ET EMC";
        Assert.Equal("outer", Extract(content).Text);
    }

    // ---------------------------------------------------------------- expansion of abbreviations (/E)

    private const string Abbreviation = "BT /F1 10 Tf 72 700 Td (See ) Tj /Span << /E (Doctor) >> BDC (Dr.) Tj EMC ( Who) Tj ET";

    [Fact]
    public void An_abbreviation_is_expanded_only_when_asked()
    {
        Assert.Equal("See Dr. Who", Extract(Abbreviation).Text);
        Assert.Equal("See Dr. Who", ExtractExpanded(Abbreviation, false).Text);

        var page = ExtractExpanded(Abbreviation, true);
        Assert.Equal("See Doctor Who", page.Text);
        // Where «Dr.» was: three glyphs of 5 after the four of «See ».
        var expansion = page.Chars.Single(c => c.Text == "Doctor");
        Assert.Equal(92, expansion.Bounds.Left, 6);
        Assert.Equal(107, expansion.Bounds.Right, 6);
    }

    [Fact]
    public void ActualText_wins_over_E_in_the_same_properties()
    {
        var content = "BT /F1 10 Tf 72 700 Td /Span << /E (Doctor) /ActualText (abc) >> BDC (Dr.) Tj EMC ET";
        Assert.Equal("abc", ExtractExpanded(content, true).Text);
    }

    [Fact]
    public void Only_the_outermost_of_E_and_ActualText_counts()
    {
        var eInside = "/Span << /ActualText (outer) >> BDC BT /F1 10 Tf 72 700 Td (a) Tj "
            + "/Span << /E (inner) >> BDC (b) Tj EMC ET EMC";
        Assert.Equal("outer", ExtractExpanded(eInside, true).Text);

        var eOutside = "/Span << /E (outer) >> BDC BT /F1 10 Tf 72 700 Td (a) Tj "
            + "/Span << /ActualText (inner) >> BDC (b) Tj EMC ET EMC";
        Assert.Equal("outer", ExtractExpanded(eOutside, true).Text);
        // Without the option the /E is not there, and the ActualText inside counts.
        Assert.Equal("ainner", ExtractExpanded(eOutside, false).Text);
    }

    [Fact]
    public void An_empty_E_keeps_the_letters()
    {
        var content = "BT /F1 10 Tf 72 700 Td /Span << /E () >> BDC (Dr.) Tj EMC ET";
        Assert.Equal("Dr.", ExtractExpanded(content, true).Text);
    }

    [Fact]
    public void ActualText_can_be_UTF16_and_come_from_the_Properties_resources()
    {
        var page = Extract("BT /F1 10 Tf 72 700 Td /Span /P1 BDC (e) Tj EMC ET", Helvetica,
            "/MediaBox [0 0 400 800] /Resources << /Font << /F1 5 0 R >> /Properties << /P1 6 0 R >> >>",
            extra: "<< /ActualText <FEFF00E9> >>");
        Assert.Equal("é", page.Text);
    }

    [Fact]
    public void An_empty_ActualText_takes_the_content_out_of_the_text()
    {
        // The usual case: a hyphen at the end of a line that is not part of the word.
        var page = Extract("BT /F1 10 Tf 72 700 Td (exam) Tj /Span << /ActualText () >> BDC (-) Tj EMC 0 -12 Td (ple) Tj ET");
        Assert.Equal("exam\nple", page.Text);
    }

    [Fact]
    public void ActualText_over_an_image_goes_where_the_image_is()
    {
        var image = "<< /Type /XObject /Subtype /Image /Width 1 /Height 1 /ColorSpace /DeviceGray /BitsPerComponent 8 /Length 1 >>\n"
            + "stream\n\0\nendstream";
        var page = Extract("/Figure << /ActualText (E=mc2) >> BDC q 50 0 0 20 100 600 cm /Im1 Do Q EMC", Helvetica,
            "/MediaBox [0 0 400 800] /Resources << /Font << /F1 5 0 R >> /XObject << /Im1 6 0 R >> >>", extra: image);
        Assert.Equal("E=mc2", page.Text);
        Assert.Equal(new TextBounds(100, 180, 150, 200), Round(page.Chars[0].Bounds));
    }

    [Fact]
    public void ActualText_with_nothing_shown_still_gives_its_text()
    {
        Assert.Equal("x", Extract("/Span << /ActualText (x) >> BDC EMC").Text);
    }

    [Fact]
    public void An_EMC_in_a_form_does_not_close_a_sequence_opened_outside_it()
    {
        var formContent = "EMC " + FormContent;
        var form = "<< /Type /XObject /Subtype /Form /BBox [0 0 400 800] "
            + $"/Resources << /Font << /F1 5 0 R >> >> /Length {formContent.Length} >>\nstream\n{formContent}\nendstream";
        var page = Extract("/Span << /ActualText (X) >> BDC BT /F1 10 Tf 72 700 Td (a) Tj ET /Fm1 Do BT /F1 10 Tf 72 680 Td (b) Tj ET EMC",
            Helvetica, "/MediaBox [0 0 400 800] /Resources << /Font << /F1 5 0 R >> /XObject << /Fm1 6 0 R >> >>", extra: form);
        Assert.Equal("X", page.Text);
    }

    [Fact]
    public void A_sequence_left_open_in_a_form_ends_with_the_form()
    {
        var formContent = "/Span << /ActualText (F) >> BDC " + FormContent;
        var form = "<< /Type /XObject /Subtype /Form /BBox [0 0 400 800] "
            + $"/Resources << /Font << /F1 5 0 R >> >> /Length {formContent.Length} >>\nstream\n{formContent}\nendstream";
        var page = Extract("/Fm1 Do BT /F1 10 Tf 72 700 Td (after) Tj ET", Helvetica,
            "/MediaBox [0 0 400 800] /Resources << /Font << /F1 5 0 R >> /XObject << /Fm1 6 0 R >> >>", extra: form);
        Assert.Equal("F\nafter", page.Text);
    }

    // ---------------------------------------------------------------- optional content

    [Fact]
    public void Text_in_optional_content_that_is_off_is_left_out()
    {
        var form = "<< /Type /XObject /Subtype /Form /BBox [0 0 400 800] /OC 6 0 R "
            + $"/Resources << /Font << /F1 5 0 R >> >> /Length {FormContent.Length} >>\nstream\n{FormContent}\nendstream";
        var pdf = Pdf.PagesWithCatalog("/OCProperties << /OCGs [6 0 R] /D << /OFF [6 0 R] >> >> ",
            ["/MediaBox [0 0 400 800] /Resources << /Font << /F1 5 0 R >> /Properties << /oc1 6 0 R >> /XObject << /Fm1 7 0 R >> >>"],
            ["BT /F1 10 Tf 72 700 Td (seen) Tj /OC /oc1 BDC ( hidden) Tj EMC ( too) Tj ET /Fm1 Do"],
            Helvetica, "<< /Type /OCG /Name (Off) >>", form);
        var page = PdfDocument.Open(pdf.AsMemory()).ExtractText(0);
        AssertSpellsText(page);
        Assert.Equal("seen too", page.Text);
    }

    [Fact]
    public void Text_in_optional_content_that_is_on_is_kept()
    {
        var pdf = Pdf.PagesWithCatalog("/OCProperties << /OCGs [6 0 R] /D << /ON [6 0 R] >> >> ",
            ["/MediaBox [0 0 400 800] /Resources << /Font << /F1 5 0 R >> /Properties << /oc1 6 0 R >> >>"],
            ["BT /F1 10 Tf 72 700 Td (seen) Tj /OC /oc1 BDC ( shown) Tj EMC ET"],
            Helvetica, "<< /Type /OCG /Name (On) >>");
        Assert.Equal("seen shown", PdfDocument.Open(pdf.AsMemory()).ExtractText(0).Text);
    }

    // ---------------------------------------------------------------- helpers

    private const string FormContent = "BT /F1 10 Tf 10 300 Td (Form) Tj ET";
    private const string DefaultPage = "/MediaBox [0 0 400 800] /Resources << /Font << /F1 5 0 R >> >>";

    private static PageText Extract(string content, string? font = null, string page = DefaultPage, DecodeLimits? limits = null,
        params string[] extra)
    {
        var pdf = Build(content, font ?? Helvetica, page, extra);
        var text = PdfDocument.Open(pdf.AsMemory(), new PdfOpenOptions { Limits = limits }).ExtractText(0);
        AssertSpellsText(text);
        return text;
    }

    private static PageText ExtractExpanded(string content, bool expand)
    {
        var pdf = Build(content, Helvetica, DefaultPage, []);
        var text = PdfDocument.Open(pdf.AsMemory()).ExtractText(0, new TextExtractionOptions { ExpandAbbreviations = expand });
        AssertSpellsText(text);
        return text;
    }

    /// <summary>The characters, in order and at their index, make up the text.</summary>
    private static void AssertSpellsText(PageText page)
    {
        var spelled = new StringBuilder();
        foreach (var c in page.Chars)
        {
            Assert.Equal(spelled.Length, c.Index);
            spelled.Append(c.Text);
        }

        Assert.Equal(page.Text, spelled.ToString());
    }

    private static byte[] Build(string content, string font, string page = DefaultPage, params string[] extra) =>
        Pdf.Pages([page], [content], [font, .. extra]);

    private static string Stream(string data) => $"<< /Length {Encoding.ASCII.GetByteCount(data)} >>\nstream\n{data}\nendstream";

    private static TextBounds Round(TextBounds b) =>
        new(Math.Round(b.Left, 6), Math.Round(b.Top, 6), Math.Round(b.Right, 6), Math.Round(b.Bottom, 6));
}
