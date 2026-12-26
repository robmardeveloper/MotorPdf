namespace MotorPdf.Core.Tests;

// The caption of a line annotation (Cap, CP, CO, 12.5.6.7). The page is 200 by 100 and device y is 100 - page y.
// The caption is 9 points, and each glyph of the test font is half an em: 4.5 wide.
public partial class InterpreterTests
{
    private const string CaptionLine = "/Subtype /Line /Rect [0 0 200 100] /C [0 0 1] /Cap true /Contents (Ab)";

    private static List<(double X, double Y)> Rounded(IEnumerable<(double X, double Y)> points) =>
        points.Select(p => (Math.Round(p.X, 6), Math.Round(p.Y, 6))).ToList();

    private static double[] Rounded(IEnumerable<double> values) => values.Select(v => Math.Round(v, 6)).ToArray();

    [Fact]
    public void Inline_caption_breaks_the_line_and_sits_on_its_middle()
    {
        var device = RenderAnnotation($"{CaptionLine} /L [20 50 180 50]");
        // 9 wide, centred on x 100, with 2 points of room on each side.
        Assert.Equal(2, device.Strokes.Count);
        Assert.Equal(new double[] { 20, 50, 93.5, 50 }, Rounded(device.Strokes[0].Path.Points));
        Assert.Equal(new double[] { 106.5, 50, 180, 50 }, Rounded(device.Strokes[1].Path.Points));
        // The baseline is 0.35 em below the line, at page y 46.85.
        Assert.Equal(new[] { (95.5, 53.15), (100.0, 53.15) }, Rounded(Origins(device)));
        Assert.All(device.Fills, f => Assert.Equal(new double[] { 0, 0, 1 }, Components(f.Paint)));
    }

    [Fact]
    public void Top_caption_sits_above_an_unbroken_line()
    {
        var device = RenderAnnotation($"{CaptionLine} /CP /Top /L [20 50 180 50]");
        Assert.Equal(new double[] { 20, 50, 180, 50 }, Assert.Single(device.Strokes).Path.Points);
        // Half the line width and a descent of 0.25 em above it: page y 52.75.
        Assert.Equal(new[] { (95.5, 47.25), (100.0, 47.25) }, Rounded(Origins(device)));
    }

    [Fact]
    public void Caption_offset_moves_it_along_and_off_the_line()
    {
        var device = RenderAnnotation($"{CaptionLine} /CO [30 15] /L [20 50 180 50]");
        // Moved off the line, it no longer breaks it.
        Assert.Single(device.Strokes);
        Assert.Equal(new[] { (125.5, 38.15), (130.0, 38.15) }, Rounded(Origins(device)));
    }

    [Fact]
    public void Caption_of_a_line_drawn_to_the_left_still_reads_left_to_right()
    {
        var device = RenderAnnotation($"{CaptionLine} /CO [30 0] /L [180 50 20 50]");
        // Right is the way the text reads, so CO moves it to x 130 and the gap follows it.
        Assert.Equal(new[] { (125.5, 53.15), (130.0, 53.15) }, Rounded(Origins(device)));
        Assert.Equal(new double[] { 180, 50, 136.5, 50 }, Rounded(device.Strokes[0].Path.Points));
        Assert.Equal(new double[] { 123.5, 50, 20, 50 }, Rounded(device.Strokes[1].Path.Points));
    }

    [Fact]
    public void Caption_of_a_vertical_line_reads_upwards()
    {
        var device = RenderAnnotation($"{CaptionLine} /CP /Top /L [100 90 100 10]");
        // Up the page; above the line as the text reads is to its left.
        Assert.Equal(new[] { (97.25, 54.5), (97.25, 50.0) }, Rounded(Origins(device)));
    }

    [Fact]
    public void Caption_lines_are_stacked_around_the_line()
    {
        var device = RenderAnnotation("/Subtype /Line /Rect [0 0 200 100] /C [0 0 1] /Cap true /Contents (A\\nB) /L [20 50 180 50]");
        // Two lines 10.35 apart, centred on the line.
        Assert.Equal(new[] { (97.75, 47.975), (97.75, 58.325) }, Rounded(Origins(device)));
    }

    [Fact]
    public void Caption_longer_than_the_line_hides_it()
    {
        var device = RenderAnnotation("/Subtype /Line /Rect [0 0 200 100] /C [0 0 1] /Cap true /Contents (Abcdef) /L [90 50 110 50]");
        Assert.Empty(device.Strokes);
        Assert.Equal(6, Origins(device).Count);
    }

    [Theory]
    [InlineData("/Cap false /Contents (Ab)")]
    [InlineData("/Contents (Ab)")]
    [InlineData("/Cap true")]
    [InlineData("/Cap true /Contents (  )")]
    public void Line_without_a_caption_is_one_stroke(string entries)
    {
        var device = RenderAnnotation($"/Subtype /Line /Rect [0 0 200 100] /C [0 0 1] /L [20 50 180 50] {entries}");
        Assert.Equal(new double[] { 20, 50, 180, 50 }, Assert.Single(device.Strokes).Path.Points);
        Assert.Empty(device.Fills);
    }

    [Fact]
    public void Caption_follows_the_line_moved_by_its_leader_lines()
    {
        var device = RenderAnnotation($"{CaptionLine} /CP /Top /LL 10 /L [20 50 180 50]");
        Assert.Equal(new[] { (95.5, 57.25), (100.0, 57.25) }, Rounded(Origins(device)));
    }
}
