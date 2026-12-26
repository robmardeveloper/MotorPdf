namespace MotorPdf.Core.Tests;

// Rich text in text fields (RV with the RichText flag, table 228) and in the caption of a line (RC, 12.5.6.7). Fields
// use the page and box of the field tests, captions those of the caption tests.
public partial class InterpreterTests
{
    /// <summary>A text field whose value is rich text: Ff bit 26.</summary>
    private const string RichField = "/FT /Tx /DA (/Helv 10 Tf 0 g) /Ff 33554432";

    [Fact]
    public void Rich_value_is_shown_instead_of_v_when_the_field_has_the_rich_text_flag()
    {
        var device = RenderField($"{RichField} /V (Zzz) /RV (<p>A<b>b</b></p>)", Need);
        // One line in the middle of the box, as V would be.
        Assert.Equal(new[] { (13.0, 83.0), (18.0, 83.0) }, Origins(device));
    }

    [Fact]
    public void Rich_value_is_ignored_without_the_rich_text_flag()
    {
        var device = RenderField($"{Text} /V (Zzz) /RV (<p>Ab</p>)", Need);
        Assert.Equal(3, Origins(device).Count);
    }

    [Fact]
    public void Rich_value_is_used_without_an_appearance_too()
    {
        var device = RenderField($"{RichField} /V (Zzz) /RV (<p>Ab</p>)");
        Assert.Equal(new[] { (13.0, 83.0), (18.0, 83.0) }, Origins(device));
    }

    [Fact]
    public void Rich_value_replaces_the_old_text_with_need_appearances()
    {
        var device = RenderField($"{RichField} /V (Zzz) /RV (<p>Ab</p>)", Need,
            "1 0 0 rg 0 0 100 20 re f /Tx BMC BT /Helv 10 Tf 2 5 Td (Old Text) Tj ET EMC");
        Assert.Equal(new double[] { 1, 0, 0 }, Components(device.Fills[0].Paint));
        Assert.Equal(new[] { (13.0, 83.0), (18.0, 83.0) }, device.Fills.Skip(1).SelectMany(f => Origins(f.Path)));
    }

    [Fact]
    public void Single_line_field_puts_paragraphs_and_breaks_on_one_line()
    {
        var device = RenderField($"{RichField} /V (Z) /RV (<p>A</p><p>B<br/>C</p>)", Need);
        // The spaces show: FakeFont draws a box for them too.
        Assert.Equal(new[] { (13.0, 83.0), (18.0, 83.0), (23.0, 83.0), (28.0, 83.0), (33.0, 83.0) }, Origins(device));
    }

    [Fact]
    public void Multiline_field_wraps_rich_text_from_the_top()
    {
        // Rect [10 10 110 60]: the text starts 2 under the border, at page y 57, and its baseline is 8 lower.
        var device = RenderField("/FT /Tx /DA (/Helv 10 Tf 0 g) /Ff 33558528 /V (Z) /RV (<p>A</p><p>B</p>)", Need,
            rect: "[10 10 110 60]");
        Assert.Equal(new[] { (13.0, 51.0), (13.0, 62.5) }, Origins(device));
    }

    [Fact]
    public void Rich_value_takes_q_and_ds_of_the_field()
    {
        var device = RenderField($"{RichField} /Q 2 /DS (color:#ff0000) /V (Z) /RV (<p>Ab</p>)", Need);
        // Right aligned: 2 in from the border at 109.
        Assert.Equal(new[] { (97.0, 83.0), (102.0, 83.0) }, Origins(device));
        Assert.All(device.Fills, f => Assert.Equal(new double[] { 1, 0, 0 }, Components(f.Paint)));
    }

    [Fact]
    public void Rich_value_on_the_parent_field_is_used()
    {
        var device = RenderField("/Parent 6 0 R", Need,
            extraObject: "<< /FT /Tx /DA (/Helv 10 Tf 0 g) /Ff 33554432 /V (Zzz) /RV (<p>Ab</p>) /Kids [4 0 R] >>");
        Assert.Equal(2, Origins(device).Count);
    }

    [Theory]
    [InlineData("/Ff 33554432 /V (Zzz) /RV (<p>Ab)", 3)]                    // cannot be read: V
    [InlineData("/Ff 33554432 /V (Zzz) /RV (<p> </p>)", 3)]                 // nothing to show: V
    [InlineData("/Ff 33562624 /V (Zzz) /RV (<p>Ab</p>)", 0)]                // a password shows nothing
    [InlineData("/Ff 33554432 /MaxLen 2 /V (Zzz) /RV (<p>Abcd</p>)", 2)]    // cut to MaxLen
    [InlineData("/Ff 50331648 /MaxLen 5 /V (Zzz) /RV (<p>Ab</p>)", 3)]      // a comb shows V in its cells
    public void Rich_value_falls_back_to_v_or_follows_the_field_flags(string entries, int glyphs)
    {
        var device = RenderField($"/FT /Tx /DA (/Helv 10 Tf 0 g) {entries}", Need);
        Assert.Equal(glyphs, Origins(device).Count);
    }

    [Fact]
    public void Rich_caption_is_shown_instead_of_contents_where_contents_would_be()
    {
        var device = RenderAnnotation($"{CaptionLine} /RC (<p>A<b>b</b></p>) /L [20 50 180 50]");
        Assert.Equal(new double[] { 20, 50, 93.5, 50 }, Rounded(device.Strokes[0].Path.Points));
        Assert.Equal(new double[] { 106.5, 50, 180, 50 }, Rounded(device.Strokes[1].Path.Points));
        Assert.Equal(new[] { (95.5, 53.15), (100.0, 53.15) }, Rounded(Origins(device)));
        Assert.All(device.Fills, f => Assert.Equal(new double[] { 0, 0, 1 }, Components(f.Paint)));
    }

    [Fact]
    public void Rich_caption_is_as_high_as_its_largest_text()
    {
        // An 18 point b: the line is 13.5 wide and its baseline 0.35 of 18 below the line.
        var device = RenderAnnotation($"{CaptionLine} /RC (<p>A<span style=\"font-size:18pt\">b</span></p>) /L [20 50 180 50]");
        Assert.Equal(new[] { (93.25, 56.3), (97.75, 56.3) }, Rounded(Origins(device)));
        Assert.Equal(new double[] { 20, 50, 91.25, 50 }, Rounded(device.Strokes[0].Path.Points));
        Assert.Equal(new double[] { 108.75, 50, 180, 50 }, Rounded(device.Strokes[1].Path.Points));
    }

    [Fact]
    public void Rich_caption_on_top_clears_the_line_by_its_last_line()
    {
        // Half the line width and a descent of 0.25 of 18: page y 55.
        var device = RenderAnnotation($"{CaptionLine} /CP /Top /RC (<p><span style=\"font-size:18pt\">Ab</span></p>) /L [20 50 180 50]");
        Assert.Equal(new[] { (91.0, 45.0), (100.0, 45.0) }, Rounded(Origins(device)));
    }

    [Fact]
    public void Rich_caption_has_its_own_colours_and_lines()
    {
        var device = RenderAnnotation($"{CaptionLine} /RC (<p>A</p><p style=\"color:#ff0000\">B</p>) /L [20 50 180 50]");
        // Stacked as two lines of Contents are.
        Assert.Equal(new[] { (97.75, 47.975), (97.75, 58.325) }, Rounded(Origins(device)));
        Assert.Equal(new double[] { 0, 0, 1 }, Components(device.Fills[0].Paint));
        Assert.Equal(new double[] { 1, 0, 0 }, Components(device.Fills[1].Paint));
    }

    [Theory]
    [InlineData("", 95.5)]                         // centred
    [InlineData(" style=\"text-align:left\"", 91.0)]   // lined up with the left of the widest line
    [InlineData(" style=\"text-align:right\"", 100.0)]
    public void Rich_caption_lines_are_aligned_with_the_widest_one(string style, double x)
    {
        var device = RenderAnnotation($"{CaptionLine} /RC (<p>Abcd</p><p{style}>Ab</p>) /L [20 50 180 50]");
        Assert.Equal(x, Rounded(Origins(device))[4].X);
    }

    [Fact]
    public void Rich_caption_of_a_vertical_line_reads_upwards()
    {
        var device = RenderAnnotation($"{CaptionLine} /CP /Top /RC (<p>Ab</p>) /L [100 90 100 10]");
        Assert.Equal(new[] { (97.25, 54.5), (97.25, 50.0) }, Rounded(Origins(device)));
    }

    [Theory]
    [InlineData("/Cap true /RC (<p>Ab)", 3)]      // cannot be read: Contents
    [InlineData("/Cap false /RC (<p>Ab</p>)", 0)] // no caption at all
    public void Rich_caption_falls_back_to_contents_or_needs_cap(string entries, int glyphs)
    {
        var device = RenderAnnotation($"/Subtype /Line /Rect [0 0 200 100] /C [0 0 1] {entries} /Contents (Abc) /L [20 50 180 50]");
        Assert.Equal(glyphs, Origins(device).Count);
    }
}
