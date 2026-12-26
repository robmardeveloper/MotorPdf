namespace MotorPdf.Core.Tests;

/// <summary>Appearances built for annotations without /AP (ISO 32000-1, 12.5.6). Page 200 x 100, so device y = 100 - y.</summary>
public partial class InterpreterTests
{
    private static RecordingDevice RenderAnnotation(string annotation, Action<RenderStats>? stats = null)
    {
        var pdf = TestPdf.Simple("/MediaBox [0 0 200 100] /Annots [4 0 R]");
        pdf.Object(4, $"<< /Type /Annot {annotation} >>");
        pdf.ClassicXref("<< /Size 100 /Root 1 0 R >>");
        var doc = ParsedDocument.Open(pdf.ToArray(), Parts(null));
        var device = new RecordingDevice(200, 100);
        var s = PageRenderer.Render(doc, doc.Pages[0], device);
        stats?.Invoke(s);
        return device;
    }

    private static double[] Components(Paint paint) => Assert.IsType<SolidPaint>(paint).Components;

    private static (double X0, double Y0, double X1, double Y1) Bounds(PdfPath path)
    {
        var p = path.Points;
        double x0 = double.MaxValue, y0 = double.MaxValue, x1 = double.MinValue, y1 = double.MinValue;
        for (int i = 0; i + 1 < p.Count; i += 2)
        {
            x0 = Math.Min(x0, p[i]); x1 = Math.Max(x1, p[i]);
            y0 = Math.Min(y0, p[i + 1]); y1 = Math.Max(y1, p[i + 1]);
        }
        return (x0, y0, x1, y1);
    }

    [Fact]
    public void Square_without_appearance_is_stroked_and_filled_inside_its_rect()
    {
        var device = RenderAnnotation("/Subtype /Square /Rect [10 10 50 40] /C [1 0 0] /IC [0 0 1] /BS << /W 2 >>");
        Assert.Equal(new[] { "fill", "stroke" }, device.Events.Where(e => e is "fill" or "stroke"));
        Assert.Equal(new double[] { 0, 0, 1 }, Components(device.Fills[0].Paint));
        // Half the line width in: 11..49 by 11..39, so the stroke stays inside Rect.
        Assert.Equal((11.0, 61.0, 49.0, 89.0), Bounds(device.Fills[0].Path));
        var stroke = device.Strokes[0];
        Assert.Equal(2, stroke.Style.LineWidth);
        Assert.Equal((11.0, 11.0, 49.0, 39.0), Bounds(stroke.Path));
    }

    [Fact]
    public void Square_with_no_colour_entries_has_a_black_border_one_point_wide()
    {
        var device = RenderAnnotation("/Subtype /Square /Rect [10 10 50 40]");
        Assert.Empty(device.Fills);
        var stroke = Assert.Single(device.Strokes);
        Assert.Equal(1, stroke.Style.LineWidth);
        Assert.Equal((10.5, 10.5, 49.5, 39.5), Bounds(stroke.Path));
    }

    [Theory]
    [InlineData("/C []")]                       // no colour
    [InlineData("/C [1 0 0] /Border [0 0 0]")] // no width
    [InlineData("/C [1 0 0] /BS << /W 0 >>")]
    [InlineData("/C [1 0 0] /F 2")]            // hidden
    [InlineData("/C [1 0 0] /F 32")]           // no view
    public void Square_that_shows_nothing_draws_nothing(string entries)
    {
        var device = RenderAnnotation($"/Subtype /Square /Rect [10 10 50 40] {entries}");
        Assert.Empty(device.Fills);
        Assert.Empty(device.Strokes);
    }

    [Fact]
    public void Square_dashes_come_from_bs_and_rd_shrinks_the_shape()
    {
        var device = RenderAnnotation("/Subtype /Square /Rect [10 10 50 40] /BS << /W 2 /S /D /D [4 2] >> /RD [5 1 5 1]");
        var stroke = Assert.Single(device.Strokes);
        Assert.Equal(new double[] { 4, 2 }, stroke.Style.DashArray);
        Assert.Equal((16.0, 12.0, 44.0, 38.0), Bounds(stroke.Path));
    }

    [Fact]
    public void Old_border_array_gives_width_and_dashes()
    {
        var device = RenderAnnotation("/Subtype /Square /Rect [10 10 50 40] /Border [0 0 3 [2]]");
        var stroke = Assert.Single(device.Strokes);
        Assert.Equal(3, stroke.Style.LineWidth);
        Assert.Equal(new double[] { 2 }, stroke.Style.DashArray);
    }

    [Fact]
    public void Circle_is_an_ellipse_inscribed_in_its_rect()
    {
        var device = RenderAnnotation("/Subtype /Circle /Rect [0 0 100 50] /C [0] /IC [1]");
        var stroke = Assert.Single(device.Strokes);
        Assert.Equal(4, stroke.Path.Verbs.Count(v => v == PathVerb.CubicTo));
        var (x0, y0, x1, y1) = Bounds(stroke.Path);
        Assert.Equal(0.5, x0, 6);
        Assert.Equal(99.5, x1, 6);
        Assert.Equal(0.5, y0, 6);
        Assert.Equal(49.5, y1, 6);
        Assert.Equal(new double[] { 1 }, Components(Assert.Single(device.Fills).Paint));
    }

    [Fact]
    public void Line_goes_between_its_endpoints_and_draws_its_endings()
    {
        var device = RenderAnnotation("/Subtype /Line /Rect [0 0 200 100] /L [20 50 180 50] /C [0 0 1] /IC [1 0 0] /LE [/Circle /ClosedArrow]");
        var line = device.Strokes[0];
        Assert.Equal(new double[] { 20, 50, 180, 50 }, line.Path.Points);
        Assert.Equal(3, device.Strokes.Count);
        Assert.Equal(2, device.Fills.Count); // circle and closed arrow, filled with IC
        Assert.All(device.Fills, f => Assert.Equal(new double[] { 1, 0, 0 }, Components(f.Paint)));
        // The arrow's tip is the endpoint and its body lies back along the line.
        var (ax0, _, ax1, _) = Bounds(device.Strokes[2].Path);
        Assert.Equal(180, ax1, 6);
        Assert.True(ax0 < 180);
    }

    [Fact]
    public void Line_with_leader_lines_is_moved_off_its_endpoints()
    {
        // LL 10 is clockwise from a line drawn to the right: downwards.
        var device = RenderAnnotation("/Subtype /Line /Rect [0 0 200 100] /L [20 50 180 50] /LL 10 /LLE 3 /LLO 2");
        Assert.Equal(3, device.Strokes.Count);
        Assert.Equal(new double[] { 20, 48, 20, 37 }, device.Strokes[0].Path.Points);
        Assert.Equal(new double[] { 180, 48, 180, 37 }, device.Strokes[1].Path.Points);
        Assert.Equal(new double[] { 20, 40, 180, 40 }, device.Strokes[2].Path.Points);
    }

    [Fact]
    public void Polygon_is_closed_and_filled_and_polyline_is_open()
    {
        var polygon = RenderAnnotation("/Subtype /Polygon /Rect [0 0 100 100] /Vertices [10 10 90 10 50 90] /IC [0 1 0]");
        Assert.Single(polygon.Fills);
        Assert.Contains(PathVerb.Close, Assert.Single(polygon.Strokes).Path.Verbs);

        var polyline = RenderAnnotation("/Subtype /PolyLine /Rect [0 0 100 100] /Vertices [10 10 90 10 50 90] /IC [0 1 0]");
        Assert.Empty(polyline.Fills);
        Assert.DoesNotContain(PathVerb.Close, Assert.Single(polyline.Strokes).Path.Verbs);
    }

    [Fact]
    public void Ink_strokes_each_path_with_round_ends()
    {
        var device = RenderAnnotation("/Subtype /Ink /Rect [0 0 100 100] /InkList [[10 10 20 30 40 20] [50 50]] /C [1 0 0] /BS << /W 3 >>");
        Assert.Equal(2, device.Strokes.Count);
        Assert.Equal(new double[] { 10, 10, 20, 30, 40, 20 }, device.Strokes[0].Path.Points);
        Assert.Equal(LineCap.Round, device.Strokes[1].Style.Cap); // a single point still leaves a dot
        Assert.Equal(3, device.Strokes[0].Style.LineWidth);
    }

    [Theory]
    [InlineData("10 40 90 40 10 20 90 20")] // the order writers use: top left, top right, bottom left, bottom right
    [InlineData("10 20 90 20 90 40 10 40")] // the order of the standard: counterclockwise
    public void Highlight_fills_each_quad_in_multiply_and_defaults_to_yellow(string quad)
    {
        var device = RenderAnnotation($"/Subtype /Highlight /Rect [0 0 100 100] /QuadPoints [{quad}]");
        var fill = Assert.Single(device.Fills);
        Assert.Equal(new double[] { 1, 1, 0 }, Components(fill.Paint));
        Assert.Equal(BlendMode.Multiply, device.FillCompositings[0].Blend);
        Assert.Equal((10.0, 60.0, 90.0, 80.0), Bounds(fill.Path));
        Assert.Equal(new[] { PathVerb.MoveTo, PathVerb.LineTo, PathVerb.LineTo, PathVerb.LineTo, PathVerb.Close }, fill.Path.Verbs);
    }

    [Theory]
    [InlineData("Underline", 22)]
    [InlineData("StrikeOut", 34)]
    public void Underline_and_strikeout_run_across_the_quad(string subtype, double y)
    {
        var device = RenderAnnotation($"/Subtype /{subtype} /Rect [0 0 100 100] /QuadPoints [10 48 90 48 10 20 90 20] /C [0 0 1]");
        var stroke = Assert.Single(device.Strokes);
        Assert.Equal(10, stroke.Path.Points[0], 6);
        Assert.Equal(y, stroke.Path.Points[1], 6);
        Assert.Equal(90, stroke.Path.Points[2], 6);
        Assert.Equal(2, stroke.Style.LineWidth, 6); // a fourteenth of the 28-point height
    }

    [Fact]
    public void Squiggly_zigzags_along_the_bottom()
    {
        var device = RenderAnnotation("/Subtype /Squiggly /Rect [0 0 100 100] /QuadPoints [10 48 90 48 10 20 90 20]");
        var stroke = Assert.Single(device.Strokes);
        var (x0, y0, x1, y1) = Bounds(stroke.Path);
        Assert.Equal((10.0, 20.0, 90.0, 24.0), (x0, y0, x1, y1));
        Assert.True(stroke.Path.Verbs.Count > 10);
    }

    [Theory]
    [InlineData("[10 48 90 48 10 20 90 20]")] // the order Acrobat writes: top left, top right, bottom left, bottom right
    [InlineData("[10 20 90 20 90 48 10 48]")] // the order of the standard: anticlockwise from the bottom left
    public void Underline_is_the_same_in_either_order_of_the_points(string points)
    {
        var device = RenderAnnotation($"/Subtype /Underline /Rect [0 0 100 100] /QuadPoints {points} /C [0 0 1]");
        var (x0, y0, x1, y1) = Bounds(Assert.Single(device.Strokes).Path);
        Assert.Equal((10.0, 22.0, 90.0, 22.0), (Math.Round(x0, 6), Math.Round(y0, 6), Math.Round(x1, 6), Math.Round(y1, 6)));
    }

    [Fact]
    public void Underline_follows_text_turned_a_quarter()
    {
        // Text running upwards between x = 50 and x = 60: its first edge is vertical, so its bottom is the right side.
        var device = RenderAnnotation("/Subtype /Underline /Rect [0 0 100 100] /QuadPoints [60 10 60 90 50 90 50 10] /C [0 0 1]");
        var (x0, y0, x1, y1) = Bounds(Assert.Single(device.Strokes).Path);
        Assert.Equal(60 - 10.0 / 14, x0, 4); // the content is written with four decimals
        Assert.Equal(x0, x1, 6);
        Assert.Equal((10.0, 90.0), (Math.Round(y0, 6), Math.Round(y1, 6)));
    }

    [Fact]
    public void Many_long_squiggles_share_one_budget_of_teeth()
    {
        // 2,000 quadrilaterals a million wide and 1 high would ask for 10,000 teeth each.
        var quads = new System.Text.StringBuilder("[");
        for (int i = 0; i < 2_000; i++) quads.Append("0 1 1000000 1 0 0 1000000 0 ");
        var device = RenderAnnotation($"/Subtype /Squiggly /Rect [0 0 100 100] /QuadPoints {quads}]");
        Assert.Equal(2_000, device.Strokes.Count);
        int verbs = device.Strokes.Sum(s => s.Path.Verbs.Count);
        Assert.InRange(verbs, 100_000, 100_000 + 2_000 * 3);
        // Each one still reaches the end of its quadrilateral.
        Assert.All(device.Strokes, s => Assert.Equal(1_000_000, Bounds(s.Path).X1, 6));
    }

    [Fact]
    public void Constant_opacity_applies_to_the_generated_appearance()
    {
        var device = RenderAnnotation("/Subtype /Square /Rect [10 10 50 40] /IC [1 0 0] /CA 0.5");
        Assert.Equal(0.5, device.FillCompositings[0].Alpha);
        Assert.Equal(0.5, device.StrokeCompositings[0].Alpha);
    }

    [Theory]
    [InlineData("/AP << /N 5 >>")]           // /N is not a stream
    [InlineData("/AP << >>")]                 // no /N
    [InlineData("/AP 7")]
    public void Broken_appearance_is_replaced_by_a_generated_one(string ap)
    {
        var device = RenderAnnotation($"/Subtype /Square /Rect [10 10 50 40] {ap}");
        Assert.Single(device.Strokes);
    }

    [Theory]
    [InlineData("/Subtype /Text /Rect [0 0 20 20]")]       // icons are not defined by the standard
    [InlineData("/Subtype /Link /Rect [0 0 20 20] /Border [0 0 0] /C [1 0 0]")] // a link draws its border, but this one is 0 wide
    [InlineData("/Subtype /Stamp /Rect [0 0 20 20]")]
    [InlineData("/Subtype /FreeText /Rect [0 0 20 20] /IC [1 0 0]")] // no text to show
    [InlineData("/Subtype /Line /Rect [0 0 20 20]")]       // no /L
    [InlineData("/Subtype /Highlight /Rect [0 0 20 20]")]  // no /QuadPoints
    public void Annotations_without_a_defined_look_draw_nothing(string entries)
    {
        var device = RenderAnnotation(entries);
        Assert.Empty(device.Fills);
        Assert.Empty(device.Strokes);
    }

    [Fact]
    public void Broken_entries_never_throw()
    {
        string[] values = ["", "null", "/X", "(s)", "-1", "1e400", "[]", "[1]", "[/X 1 2 3]", "[1 2 3 4 5 6 7]", "<< >>",
            "[[1 2] (x) [3]]", "[1e30 -1e30 1 1]", "99999999999999999999", "[0 0 0 0]", "[-5 -5 -5 -5]"];
        string[] keys = ["C", "IC", "BS", "Border", "RD", "L", "LE", "LL", "LLE", "LLO", "Vertices", "InkList", "QuadPoints", "CA"];
        string[] subtypes = ["Square", "Circle", "Line", "PolyLine", "Polygon", "Ink", "Highlight", "Underline", "StrikeOut", "Squiggly"];
        var random = new Random(132);
        for (int i = 0; i < 600; i++)
        {
            var entries = string.Join(' ', Enumerable.Range(0, 4).Select(_ => $"/{keys[random.Next(keys.Length)]} {values[random.Next(values.Length)]}"));
            int errors = -1;
            RenderAnnotation($"/Subtype /{subtypes[random.Next(subtypes.Length)]} /Rect [0 0 100 100] {entries}", s => errors = s.Errors);
            Assert.Equal(0, errors);
        }
    }

    [Fact]
    public void Generated_appearances_are_the_same_in_parallel()
    {
        var pdf = TestPdf.Simple("/MediaBox [0 0 200 100] /Annots [4 0 R 5 0 R 6 0 R]");
        pdf.Object(4, "<< /Subtype /Circle /Rect [0 0 100 50] /IC [1 0 0] /CA 0.5 >>");
        pdf.Object(5, "<< /Subtype /Line /Rect [0 0 200 100] /L [20 50 180 50] /LE [/OpenArrow /Diamond] >>");
        pdf.Object(6, "<< /Subtype /Highlight /Rect [0 0 100 100] /QuadPoints [10 40 90 40 10 20 90 20] >>");
        pdf.ClassicXref("<< /Size 100 /Root 1 0 R >>");
        var doc = ParsedDocument.Open(pdf.ToArray(), Parts(null), cancellation: TestContext.Current.CancellationToken);

        static string Summary(RecordingDevice d) => string.Join(';', d.Events) + "|" +
            string.Join(';', d.Fills.Select(f => string.Join(',', f.Path.Points))) + "|" +
            string.Join(';', d.Strokes.Select(s => string.Join(',', s.Path.Points)));

        var serial = new RecordingDevice(200, 100);
        PageRenderer.Render(doc, doc.Pages[0], serial);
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
