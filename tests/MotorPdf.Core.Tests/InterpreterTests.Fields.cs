namespace MotorPdf.Core.Tests;

// Appearances of text and choice fields (ISO 32000-1, 12.7.3.3 and 12.7.4). The widget's Rect is [10 10 110 30] unless
// a test says otherwise, so form space is the page moved by (10, 10) and device y = 100 - page y. FakeFont has no
// Unicode names, so text goes out as Latin-1 codes, each glyph a box 0.5 em wide and 1 em high from its origin.
// Without BS the border is 1 wide and the text starts 2 further in: x = 10 + 1 + 2 = 13 on the page.
public partial class InterpreterTests
{
    private const string FieldDr = "/DR << /Font << /Helv << /Type /Font /Subtype /Type1 /BaseFont /Helvetica >> /T0 << /Type /Font /Subtype /Type0 >> /T1 << /Type /Font /Subtype /Type0 /NoText true >> /T8 << /Type /Font /Subtype /Type0 /Codes /UTF8 >> /T32 << /Type /Font /Subtype /Type0 /Codes /UTF32 >> >> >>";

    /// <summary>A page with one widget (object 4). <paramref name="ap"/> is the content of its /AP /N, if any.</summary>
    private static RecordingDevice RenderField(string widget, string acroForm = "", string? ap = null, string apDict = "",
        string extraObject = "", string rect = "[10 10 110 30]", Action<RenderStats>? stats = null)
    {
        var pdf = new TestPdf();
        pdf.Object(1, $"<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [4 0 R] {FieldDr} {acroForm} >> >>");
        pdf.Object(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        pdf.Object(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 100] /Annots [4 0 R] >>");
        string apEntry = ap is null ? "" : "/AP << /N 5 0 R >>";
        pdf.Object(4, $"<< /Type /Annot /Subtype /Widget /Rect {rect} {apEntry} {widget} >>");
        if (ap is not null)
        {
            var data = TestPdf.Latin1(ap);
            pdf.Stream(5, $"<< /Type /XObject /Subtype /Form /BBox [0 0 100 20] {apDict} /Length {data.Length} >>", data);
        }
        if (extraObject.Length > 0) pdf.Object(6, extraObject);
        pdf.ClassicXref("<< /Size 100 /Root 1 0 R >>");
        var doc = ParsedDocument.Open(pdf.ToArray(), Parts(null), cancellation: TestContext.Current.CancellationToken);
        var device = new RecordingDevice(200, 100);
        var s = PageRenderer.Render(doc, doc.Pages[0], device);
        stats?.Invoke(s);
        return device;
    }

    private const string Text = "/FT /Tx /DA (/Helv 10 Tf 0 g)";
    private const string Need = "/NeedAppearances true";

    [Fact]
    public void Empty_field_with_need_appearances_paints_only_border_and_background()
    {
        var device = RenderField($"{Text} /MK << /BG [1] /BC [0 0 1] >>", Need);
        var background = Assert.Single(device.Fills);
        Assert.Equal(new double[] { 1 }, Components(background.Paint));
        Assert.Equal((10.0, 70.0, 110.0, 90.0), Bounds(background.Path));
        var border = Assert.Single(device.Strokes);
        Assert.Equal(1, border.Style.LineWidth);
    }

    [Fact]
    public void Empty_field_with_need_appearances_drops_the_old_text_and_keeps_the_rest_of_its_appearance()
    {
        var device = RenderField(Text, Need,
            "1 0 0 rg 0 0 100 20 re f /Tx BMC BT /Helv 10 Tf 2 5 Td (Old) Tj ET EMC");
        var background = Assert.Single(device.Fills);
        Assert.Equal(new double[] { 1, 0, 0 }, Components(background.Paint));
    }

    [Fact]
    public void Need_appearances_writes_the_value_in_place_of_the_old_text()
    {
        var device = RenderField($"{Text} /V (New)", Need,
            "1 0 0 rg 0 0 100 20 re f /Tx BMC BT /Helv 10 Tf 2 5 Td (Old Text) Tj ET EMC");
        Assert.Equal(2, device.Fills.Count); // the background and the text
        Assert.Equal(new[] { (13.0, 83.0), (18.0, 83.0), (23.0, 83.0) }, device.Fills.Skip(1).SelectMany(f => Origins(f.Path)));
    }

    [Fact]
    public void Old_text_outside_a_tx_section_is_not_kept_under_the_new_one()
    {
        var device = RenderField($"{Text} /V (Ab)", Need, "BT /Helv 10 Tf 2 5 Td (Old) Tj ET");
        Assert.Equal(new[] { (13.0, 83.0), (18.0, 83.0) }, Origins(device));
    }

    [Fact]
    public void A_valid_appearance_is_left_alone_without_need_appearances()
    {
        var device = RenderField($"{Text} /V (abc)", "", "0 0 1 rg 0 0 10 10 re f");
        var fill = Assert.Single(device.Fills);
        Assert.Equal(new double[] { 0, 0, 1 }, Components(fill.Paint));
    }

    [Fact]
    public void Field_without_appearance_shows_its_value_centred_in_height()
    {
        // Size 10: the baseline is 0.3 em under the middle, 1 + 9 - 3 = 7 in form space.
        var device = RenderField($"{Text} /V (Ab)");
        Assert.Equal(new[] { (13.0, 83.0), (18.0, 83.0) }, Origins(device));
        Assert.All(device.Fills, f => Assert.Equal(new double[] { 0 }, Components(f.Paint)));
    }

    [Theory]
    // The text is laid out in a box 100 wide and 20 high, at (3, 7) and (8, 7), then turned anticlockwise into Rect.
    [InlineData("0", "[10 10 110 30]", 13, 83, 18, 83)]
    [InlineData("90", "[10 0 30 100]", 23, 97, 23, 92)]
    [InlineData("180", "[10 10 110 30]", 107, 77, 102, 77)]
    [InlineData("270", "[10 0 30 100]", 17, 3, 17, 8)]
    [InlineData("-90", "[10 0 30 100]", 17, 3, 17, 8)]
    [InlineData("450", "[10 0 30 100]", 23, 97, 23, 92)]
    public void Turned_field_writes_along_its_turn(string r, string rect, double x0, double y0, double x1, double y1)
    {
        var device = RenderField($"{Text} /V (Ab) /MK << /R {r} >>", rect: rect);
        var origins = Origins(device);
        Assert.Equal(2, origins.Count);
        Assert.Equal(x0, origins[0].X, 6);
        Assert.Equal(y0, origins[0].Y, 6);
        Assert.Equal(x1, origins[1].X, 6);
        Assert.Equal(y1, origins[1].Y, 6);
    }

    [Theory]
    [InlineData("45")]
    [InlineData("90.5")]
    [InlineData("(90)")]
    [InlineData("1e300")]
    public void A_turn_that_is_not_a_quarter_is_ignored(string r)
    {
        int errors = -1;
        var device = RenderField($"{Text} /V (Ab) /MK << /R {r} >>", stats: s => errors = s.Errors);
        Assert.Equal(0, errors);
        Assert.Equal(new[] { (13.0, 83.0), (18.0, 83.0) }, Origins(device));
    }

    [Fact]
    public void Turn_leaves_the_files_own_appearance_alone_with_need_appearances()
    {
        // The file's form already has its BBox and Matrix: only its /Tx section is written again.
        var device = RenderField($"{Text} /V (Ab) /MK << /R 90 >>", Need, "/Tx BMC EMC");
        Assert.Equal(new[] { (13.0, 83.0), (18.0, 83.0) }, Origins(device));
    }

    [Theory]
    [InlineData("/DeviceRGB cs 1 0 0 sc")]
    [InlineData("/DeviceRGB cs 1 0 0 scn")]
    public void Text_colour_in_a_colour_space_is_kept(string colour)
    {
        var device = RenderField($"/FT /Tx /DA (/Helv 10 Tf {colour}) /V (Ab)");
        Assert.Equal(2, Origins(device).Count);
        Assert.All(device.Fills, f => Assert.Equal(new double[] { 1, 0, 0 }, Components(f.Paint)));
    }

    [Theory]
    [InlineData("/Q 1", 55.0)] // centred: 3 + (94 - 10) / 2 in form space
    [InlineData("/Q 2", 97.0)] // right: 3 + 94 - 10
    public void Quadding_moves_the_text_across(string q, double x)
    {
        var device = RenderField($"{Text} /V (Ab) {q}");
        Assert.Equal(x, Origins(device)[0].X, 6);
    }

    [Fact]
    public void Quadding_can_come_from_the_form()
    {
        var device = RenderField($"{Text} /V (Ab)", "/Q 2");
        Assert.Equal(97.0, Origins(device)[0].X, 6);
    }

    [Fact]
    public void Automatic_size_fills_the_height_of_a_single_line()
    {
        // Inside the border and the padding the box is 94 by 14: 14 / 1.15 points.
        var device = RenderField("/FT /Tx /DA (/Helv 0 Tf) /V (Ab)");
        var (_, y0, _, y1) = Bounds(device.Fills[0].Path);
        Assert.Equal(14 / 1.15, y1 - y0, 4);
    }

    [Fact]
    public void Automatic_size_shrinks_a_long_single_line_to_the_width()
    {
        var device = RenderField($"/FT /Tx /DA (/Helv 0 Tf) /V ({new string('x', 47)})");
        // 47 glyphs of half an em in 94 points: 4 points each.
        var (_, y0, _, y1) = Bounds(device.Fills[0].Path);
        Assert.Equal(4, y1 - y0, 4);
    }

    [Fact]
    public void Multiline_text_wraps_at_spaces_and_goes_down_line_by_line()
    {
        // 30 wide: 24 for text, so "aa bb" (25 at size 10) does not fit. Lines are 11.5 apart.
        var device = RenderField("/FT /Tx /Ff 4096 /DA (/Helv 10 Tf) /V (aa bb cc)", rect: "[10 10 40 90]");
        Assert.Equal(new[] { (13.0, 21.0), (18.0, 21.0), (13.0, 32.5), (18.0, 32.5), (13.0, 44.0), (18.0, 44.0) }, Origins(device));
    }

    [Fact]
    public void Single_line_fields_turn_line_breaks_into_spaces()
    {
        var device = RenderField("/FT /Tx /DA (/Helv 10 Tf) /V (a\\nb)");
        Assert.Equal(new[] { (13.0, 83.0), (18.0, 83.0), (23.0, 83.0) }, Origins(device));
    }

    [Fact]
    public void Comb_puts_one_character_in_the_middle_of_each_cell()
    {
        // 98 inside the border in 5 cells of 19.6. Each glyph is 5 wide.
        var device = RenderField($"{Text} /Ff 16777216 /MaxLen 5 /V (abc)");
        var xs = Origins(device).Select(o => o.X).ToArray();
        Assert.Equal(3, xs.Length);
        for (int i = 0; i < 3; i++) Assert.Equal(11 + 19.6 * i + 7.3, xs[i], 6);
    }

    [Fact]
    public void Password_fields_show_nothing()
    {
        var device = RenderField($"{Text} /Ff 8192 /V (secret)");
        Assert.Empty(device.Fills);
    }

    [Fact]
    public void MaxLen_cuts_the_value()
    {
        var device = RenderField($"{Text} /MaxLen 2 /V (abcd)");
        Assert.Equal(2, Origins(device).Count);
    }

    [Fact]
    public void Combo_box_shows_the_display_text_of_its_value()
    {
        var device = RenderField("/FT /Ch /Ff 131072 /DA (/Helv 10 Tf) /Opt [[(e1) (Shown)] (x)] /V (e1)");
        Assert.Equal(5, Origins(device).Count);
    }

    [Fact]
    public void Combo_box_without_a_matching_option_shows_its_value()
    {
        var device = RenderField("/FT /Ch /Ff 131072 /DA (/Helv 10 Tf) /Opt [(x)] /V (abc)");
        Assert.Equal(3, Origins(device).Count);
    }

    [Fact]
    public void List_box_highlights_the_selected_option()
    {
        // 40 high: rows of 11.5 from the top of the inside (y 39), so the second row is 16 to 27.5.
        var device = RenderField("/FT /Ch /DA (/Helv 10 Tf) /Opt [(a) (b) (c)] /I [1]", rect: "[10 10 110 50]");
        Assert.Equal(4, device.Fills.Count); // the band and one text show per option
        Assert.Equal(new[] { 0.6, 0.7569, 0.8549 }, Components(device.Fills[0].Paint));
        Assert.Equal((11.0, 62.5, 109.0, 74.0), Bounds(device.Fills[0].Path));
    }

    [Fact]
    public void List_box_selection_can_come_from_the_value_and_starts_at_the_top_index()
    {
        var device = RenderField("/FT /Ch /DA (/Helv 10 Tf) /Opt [(a) (b) (c)] /V (b) /TI 1", rect: "[10 10 110 50]");
        Assert.Equal(3, device.Fills.Count); // the band, then the text of b and c
        Assert.Equal((11.0, 51.0, 109.0, 62.5), Bounds(device.Fills[0].Path));
    }

    [Fact]
    public void Field_entries_are_inherited_from_the_parent()
    {
        var device = RenderField("/Parent 6 0 R", extraObject: "<< /FT /Tx /DA (/Helv 10 Tf) /V (Ab) /Kids [4 0 R] >>");
        Assert.Equal(new[] { (13.0, 83.0), (18.0, 83.0) }, Origins(device));
    }

    [Fact]
    public void A_font_missing_from_the_resources_is_replaced_by_helvetica()
    {
        var device = RenderField("/FT /Tx /DA (/Missing 10 Tf) /V (Ab)");
        Assert.Equal(2, Origins(device).Count);
    }

    // FakeCompositeFont: two byte codes, each glyph 1 em wide, so 10 apart at size 10.

    [Fact]
    public void Text_in_a_composite_font_goes_out_as_its_two_byte_codes()
    {
        var device = RenderField("/FT /Tx /DA (/T0 10 Tf) /V (Ab)");
        Assert.Equal(new[] { (13.0, 83.0), (23.0, 83.0) }, Origins(device));
    }

    [Fact]
    public void Composite_font_writes_letters_outside_win_ansi()
    {
        // Ω and Ж, in a UTF-16 text string.
        var device = RenderField("/FT /Tx /DA (/T0 10 Tf) /V <FEFF03A90416>");
        Assert.Equal(new[] { (13.0, 83.0), (23.0, 83.0) }, Origins(device));
    }

    [Fact]
    public void Character_missing_from_a_composite_font_becomes_its_question_mark()
    {
        // U+4E00 is past what the fake font maps.
        var device = RenderField("/FT /Tx /DA (/T0 10 Tf) /V <FEFF00414E00>");
        Assert.Equal(2, Origins(device).Count);
    }

    [Fact]
    public void Composite_font_without_text_for_its_codes_draws_no_text()
    {
        var device = RenderField("/FT /Tx /DA (/T1 10 Tf) /V (Ab) /MK << /BG [1] >>");
        Assert.Single(device.Fills); // only the background
    }

    [Fact]
    public void Comb_splits_a_composite_font_by_code()
    {
        // 98 inside the border in 5 cells of 19.6. Each glyph is 10 wide.
        var device = RenderField("/FT /Tx /DA (/T0 10 Tf) /Ff 16777216 /MaxLen 5 /V (ab)");
        var xs = Origins(device).Select(o => o.X).ToArray();
        Assert.Equal(2, xs.Length);
        for (int i = 0; i < 2; i++) Assert.Equal(11 + 19.6 * i + 4.8, xs[i], 6);
    }

    [Theory]
    [InlineData("")]
    [InlineData("/DA ()")]
    [InlineData("/DA (Tf Tf Tf)")]
    [InlineData("/DA (/Helv x Tf (s) rg /F#20 1 Tf)")]
    [InlineData("/DA (/Helv 1e400 Tf)")]
    public void Broken_default_appearance_still_draws_the_value(string da)
    {
        int errors = -1;
        var device = RenderField($"/FT /Tx {da} /V (Ab)", stats: s => errors = s.Errors);
        Assert.Equal(0, errors);
        Assert.Equal(2, Origins(device).Count);
    }

    [Fact]
    public void Broken_field_entries_never_throw()
    {
        string[] values = ["", "null", "/X", "(s)", "-1", "1e400", "[]", "[1]", "[(a) [(b)] [(c) (d)] 5]", "<< >>", "<FEFF0041>",
            "99999999999999999999", "[0 0 0 0]", "(/Helv 0 Tf)", "(1 0 0 rg /Helv 12 Tf)", "4096", "131072", "16777216", "8192"];
        string[] keys = ["DA", "V", "Opt", "I", "TI", "Ff", "MaxLen", "Q", "MK", "BS", "Border", "Parent"];
        string[] aps = ["", "/Tx BMC EMC", "/Tx BMC BT ET", "EMC EMC /Tx BMC", "BT (x) Tj ET", "q Q"];
        var random = new Random(1322);
        for (int i = 0; i < 400; i++)
        {
            var entries = string.Join(' ', Enumerable.Range(0, 5).Select(_ => $"/{keys[random.Next(keys.Length)]} {values[random.Next(values.Length)]}"));
            string ft = random.Next(2) == 0 ? "/FT /Tx" : "/FT /Ch";
            string? ap = random.Next(2) == 0 ? null : aps[random.Next(aps.Length)];
            int errors = -1;
            RenderField($"{ft} {entries}", random.Next(2) == 0 ? Need : "", ap, stats: s => errors = s.Errors);
            Assert.Equal(0, errors);
        }
    }

    [Fact]
    public void Field_appearances_are_the_same_in_parallel()
    {
        var pdf = new TestPdf();
        pdf.Object(1, $"<< /Type /Catalog /Pages 2 0 R /AcroForm << {FieldDr} {Need} >> >>");
        pdf.Object(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        pdf.Object(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 100] /Annots [4 0 R 5 0 R 6 0 R 7 0 R] >>");
        pdf.Object(4, $"<< /Subtype /Widget /Rect [0 0 100 20] {Text} /V (one) /MK << /BG [1] /BC [0] >> >>");
        pdf.Object(5, "<< /Subtype /Widget /Rect [0 20 100 60] /FT /Ch /DA (/Helv 0 Tf) /Opt [(a) (b)] /I [0] >>");
        pdf.Object(6, "<< /Subtype /Widget /Rect [100 0 200 100] /FT /Tx /Ff 4096 /DA (/Helv 0 Tf) /V (a b c d e f g h) >>");
        pdf.Object(7, "<< /Subtype /Widget /Rect [100 60 120 80] /FT /Btn /Ff 32768 /AS /on /MK << /BG [1] /BC [0] >> >>");
        pdf.ClassicXref("<< /Size 100 /Root 1 0 R >>");
        var doc = ParsedDocument.Open(pdf.ToArray(), Parts(null), cancellation: TestContext.Current.CancellationToken);

        static string Summary(RecordingDevice d) => string.Join(';', d.Events) + "|" +
            string.Join(';', d.Fills.Select(f => string.Join(',', f.Path.Points))) + "|" +
            string.Join(';', d.Strokes.Select(s => string.Join(',', s.Path.Points)));

        var serial = new RecordingDevice(200, 100);
        PageRenderer.Render(doc, doc.Pages[0], serial);
        Assert.NotEmpty(serial.Fills);
        var results = new string[16];
        Parallel.For(0, results.Length, i =>
        {
            var device = new RecordingDevice(200, 100);
            PageRenderer.Render(doc, doc.Pages[0], device);
            results[i] = Summary(device);
        });
        Assert.All(results, r => Assert.Equal(Summary(serial), r));
    }
}

/// <summary>
/// A composite font with two byte codes. Code c is glyph c, 1 em wide, and shows character c up to U+2FFF.
/// With /NoText true it knows the text of no code.
/// </summary>
internal sealed class FakeCompositeFont(bool noText) : IPdfFont
{
    public Matrix FontMatrix => new(0.001, 0, 0, 0.001, 0, 0);
    public bool IsVertical => false;
    public GlyphRun ReadGlyph(ReadOnlySpan<byte> text, ref int position)
    {
        int code = text[position++];
        if (position < text.Length) code = code << 8 | text[position++];
        return new GlyphRun(code, code, 1, 0, false);
    }
    public void WriteOutline(int glyphId, IPathSink sink)
    {
        sink.MoveTo(0, 0);
        sink.LineTo(1000, 0);
        sink.LineTo(1000, 1000);
        sink.Close();
    }
    public PdfStream? GetType3Procedure(int code) => null;
    public PdfDictionary? Type3Resources => null;
    public string? ToUnicode(int code) =>
        noText || code < 0x20 || code > 0x2FFF ? null : char.ConvertFromUtf32(code);
}

public partial class InterpreterTests
{
    [Theory]
    // Raised: white above and left, grey 0.5 below and right. Sunk: grey 0.5 and 0.75. As PDFium draws them.
    [InlineData("/B", 1.0, 0.5)]
    [InlineData("/I", 0.5, 0.75)]
    public void Bevelled_and_inset_borders_are_a_ring_and_two_bands(string style, double light, double shade)
    {
        var device = RenderField($"{Text} /V (Ab) /BS << /W 1 /S {style} >> /MK << /BC [0 0 1] >>");
        Assert.Empty(device.Strokes);
        // The ring in the border colour, then the two bands, then the text.
        Assert.Equal(new double[] { 0, 0, 1 }, Components(device.Fills[0].Paint));
        Assert.Equal((10.0, 70.0, 110.0, 90.0), Bounds(device.Fills[0].Path));
        Assert.Equal(FillRule.EvenOdd, device.FillRules[0]);
        Assert.Equal(new[] { light }, Components(device.Fills[1].Paint));
        Assert.Equal((11.0, 71.0, 109.0, 89.0), Bounds(device.Fills[1].Path));
        Assert.Equal(new[] { shade }, Components(device.Fills[2].Paint));
        Assert.Equal((11.0, 71.0, 109.0, 89.0), Bounds(device.Fills[2].Path));
        // The ring has two outlines. The border is 2 deep, so the text starts at 10 + 2 + 2, and is black.
        Assert.Equal(new[] { (14.0, 83.0), (19.0, 83.0) }, Origins(device).Skip(4));
        Assert.Equal(new double[] { 0 }, Components(device.Fills[3].Paint));
    }

    [Fact]
    public void Bevel_without_a_border_colour_still_has_its_bands()
    {
        var device = RenderField($"{Text} /V (Ab) /BS << /S /B >>");
        Assert.Equal(new double[] { 1 }, Components(device.Fills[0].Paint));
        Assert.Equal(new double[] { 0.5 }, Components(device.Fills[1].Paint));
    }

    [Fact]
    public void Text_without_a_colour_in_da_does_not_take_the_background_colour()
    {
        var device = RenderField("/FT /Tx /DA (/Helv 10 Tf) /V (Ab) /MK << /BG [1 0 0] >>");
        Assert.Equal(new double[] { 1, 0, 0 }, Components(device.Fills[0].Paint));
        Assert.Equal(new double[] { 0 }, Components(device.Fills[1].Paint));
    }
}
