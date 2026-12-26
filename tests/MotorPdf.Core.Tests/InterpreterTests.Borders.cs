namespace MotorPdf.Core.Tests;

// Borders drawn without /AP: links (12.5.6.5), the corner radii and dashes of Border (table 164) and the underline
// style of BS (12.5.4). Page 200 x 100, so device y = 100 - y. Stroke paths are in user space.
public partial class InterpreterTests
{
    private const string LinkRect = "/Subtype /Link /Rect [10 10 50 40]";

    private static bool HasCurves(PdfPath path) => path.Verbs.Contains(PathVerb.CubicTo);

    [Fact]
    public void Link_without_appearance_draws_its_border_in_c()
    {
        // No BS and no Border: solid and 1 wide (12.5.4), half the width inside Rect.
        var device = RenderAnnotation($"{LinkRect} /C [1 0 0]");
        Assert.Empty(device.Fills);
        var stroke = Assert.Single(device.Strokes);
        Assert.Equal(new double[] { 1, 0, 0 }, Components(Assert.Single(device.StrokePaints)));
        Assert.Equal(1, stroke.Style.LineWidth);
        Assert.Empty(stroke.Style.DashArray);
        Assert.Equal((10.5, 10.5, 49.5, 39.5), Bounds(stroke.Path));
        Assert.False(HasCurves(stroke.Path));
    }

    [Theory]
    [InlineData("")]                                   // no C: a link border has no colour of its own
    [InlineData("/C []")]                              // C empty: transparent
    [InlineData("/BS << /W 2 /S /D >>")]               // dashed, but still no C
    [InlineData("/C [1 0 0] /Border [0 0 0]")]         // width 0, as most links in real files have
    [InlineData("/C [1 0 0] /BS << /W 0 >>")]
    [InlineData("/C [1 0 0] /F 2")]                    // hidden
    [InlineData("/C [1 0 0] /F 32")]                   // no view
    public void Link_that_shows_nothing_draws_nothing(string entries)
    {
        var device = RenderAnnotation($"{LinkRect} {entries}");
        Assert.Empty(device.Fills);
        Assert.Empty(device.Strokes);
    }

    [Theory]
    [InlineData(0, 0)]   // without Print a link is not printed
    [InlineData(4, 1)]
    public void Link_prints_only_with_the_print_flag(int flags, int strokes)
    {
        var pdf = TestPdf.Simple("/MediaBox [0 0 200 100] /Annots [4 0 R]");
        pdf.Object(4, $"<< /Type /Annot {LinkRect} /C [0 0 1] /F {flags} >>");
        Assert.Equal(strokes, RenderDocument(pdf, print: true).Strokes.Count);
    }

    [Fact]
    public void Link_border_array_gives_width_dashes_and_round_corners()
    {
        var device = RenderAnnotation($"{LinkRect} /C [0] /Border [4 3 2 [3 1]]");
        var stroke = Assert.Single(device.Strokes);
        Assert.Equal(2, stroke.Style.LineWidth);
        Assert.Equal(new double[] { 3, 1 }, stroke.Style.DashArray);
        Assert.True(HasCurves(stroke.Path));
        // The curves stay on the line of the border: the box is still Rect less half the width.
        Assert.Equal((11.0, 11.0, 49.0, 39.0), Bounds(stroke.Path));
    }

    [Fact]
    public void Link_radii_larger_than_the_box_are_kept_to_half_its_sides()
    {
        var device = RenderAnnotation($"{LinkRect} /C [0] /Border [500 500 1]");
        var stroke = Assert.Single(device.Strokes);
        Assert.True(HasCurves(stroke.Path));
        Assert.Equal((10.5, 10.5, 49.5, 39.5), Bounds(stroke.Path));
    }

    [Fact]
    public void With_bs_the_border_array_and_its_radii_are_ignored()
    {
        var device = RenderAnnotation($"{LinkRect} /C [0] /Border [4 4 5] /BS << /W 2 >>");
        var stroke = Assert.Single(device.Strokes);
        Assert.Equal(2, stroke.Style.LineWidth);
        Assert.False(HasCurves(stroke.Path));
    }

    [Theory]
    [InlineData("/Border [0 0 1 [0 0]]")]          // all zeros
    [InlineData("/Border [0 0 1 [-2 2]]")]         // a negative
    [InlineData("/BS << /S /D /D [0] >>")]         // all zeros in BS: the default [3] is not used either
    public void Link_with_a_dash_array_that_is_not_valid_is_solid(string entries)
    {
        var stroke = Assert.Single(RenderAnnotation($"{LinkRect} /C [0] {entries}").Strokes);
        Assert.Empty(stroke.Style.DashArray);
    }

    [Fact]
    public void Link_underline_style_is_one_line_along_the_bottom()
    {
        var stroke = Assert.Single(RenderAnnotation($"{LinkRect} /C [0] /BS << /W 2 /S /U >>").Strokes);
        Assert.Equal(new[] { PathVerb.MoveTo, PathVerb.LineTo }, stroke.Path.Verbs);
        Assert.Equal(new double[] { 10, 11, 50, 11 }, stroke.Path.Points);
    }

    [Fact]
    public void Link_bevelled_style_is_drawn_as_a_plain_line()
    {
        var stroke = Assert.Single(RenderAnnotation($"{LinkRect} /C [0] /BS << /W 2 /S /B >>").Strokes);
        Assert.Equal((11.0, 11.0, 49.0, 39.0), Bounds(stroke.Path));
        Assert.Empty(stroke.Style.DashArray);
    }

    [Fact]
    public void Free_text_underline_style_is_one_line_along_the_bottom()
    {
        var device = RenderAnnotation("/Subtype /FreeText /Rect [10 10 90 40] /DA (/Helv 10 Tf 0 g) /Contents (Ab) /BS << /W 2 /S /U >>");
        var stroke = Assert.Single(device.Strokes);
        Assert.Equal(new[] { PathVerb.MoveTo, PathVerb.LineTo }, stroke.Path.Verbs);
        Assert.Equal(new double[] { 10, 11, 90, 11 }, stroke.Path.Points);
    }

    [Theory]
    [InlineData("/Border [0 0 1 [2 1]]", new double[] { 2, 1 })]
    [InlineData("/Border [0 0 1 [0 0]]", new double[0])]      // not valid: solid
    [InlineData("/Border [0 0 1 [-1 2]]", new double[0])]
    [InlineData("/Border [0 0 1]", new double[0])]
    [InlineData("/Border [0 0 1 [2 1]] /BS << /W 1 >>", new double[0])] // with BS, Border is ignored
    public void Widget_without_bs_takes_its_dashes_from_border(string entries, double[] dash)
    {
        var device = RenderField($"{Text} /V (Ab) {entries} /MK << /BC [0 0 1] >>");
        var stroke = Assert.Single(device.Strokes);
        Assert.Equal(dash, stroke.Style.DashArray);
    }

    [Fact]
    public void Widget_border_array_rounds_the_corners_of_its_frame()
    {
        var device = RenderField($"{Text} /V (Ab) /Border [3 3 1] /MK << /BC [0 0 1] >>");
        var stroke = Assert.Single(device.Strokes);
        Assert.True(HasCurves(stroke.Path));
        Assert.Equal((0.5, 0.5, 99.5, 19.5), Bounds(stroke.Path));
    }
}
