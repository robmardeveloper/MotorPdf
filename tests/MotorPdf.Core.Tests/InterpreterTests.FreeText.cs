namespace MotorPdf.Core.Tests;

// Free text annotations without /AP (ISO 32000-1, 12.5.6.6). Page 200 x 100, so device y = 100 - page y. FakeFont
// draws each glyph as a box 0.5 em wide. Rect is [10 10 110 60]: without BS the border is 1 wide and the text starts
// 2 further in, at x = 13. The first baseline is 0.8 em under the top of the text area: 60 - 1 - 2 - 8 = 49 at size 10.
public partial class InterpreterTests
{
    private const string FreeText = "/Subtype /FreeText /Rect [10 10 110 60]";

    [Fact]
    public void Free_text_is_written_from_the_top_in_the_colour_of_da()
    {
        var device = RenderAnnotation($"{FreeText} /DA (/Helv 10 Tf 0 0 1 rg) /Contents (Ab)");
        Assert.Equal(new[] { (13.0, 51.0), (18.0, 51.0) }, Origins(device));
        Assert.All(device.Fills, f => Assert.Equal(new double[] { 0, 0, 1 }, Components(f.Paint)));
        // The border is 1 wide, half of it inside Rect, in the text colour.
        var stroke = Assert.Single(device.Strokes);
        Assert.Equal(1, stroke.Style.LineWidth);
        Assert.Equal((10.5, 10.5, 109.5, 59.5), Bounds(stroke.Path));
        Assert.Equal(new double[] { 0, 0, 1 }, Components(device.StrokePaints[0]));
    }

    [Fact]
    public void Free_text_is_filled_with_ic_under_the_border_and_the_text()
    {
        var device = RenderAnnotation($"{FreeText} /DA (/Helv 10 Tf 0 g) /IC [1 1 0] /Contents (Ab)");
        Assert.Equal(new[] { "fill", "stroke", "fill" }, device.Events.Where(e => e is "fill" or "stroke"));
        Assert.Equal(new double[] { 1, 1, 0 }, Components(device.Fills[0].Paint));
        Assert.Equal((10.0, 40.0, 110.0, 90.0), Bounds(device.Fills[0].Path));
    }

    [Fact]
    public void A_stroke_colour_in_da_is_the_border_colour()
    {
        var device = RenderAnnotation($"{FreeText} /DA (/Helv 10 Tf 0 g 1 0 0 RG) /Contents (Ab)");
        Assert.Equal(new double[] { 1, 0, 0 }, Components(Assert.Single(device.StrokePaints)));
        Assert.All(device.Fills, f => Assert.Equal(new double[] { 0 }, Components(f.Paint)));
    }

    [Theory]
    // DS gives what DA lacks: the size (20, so the baseline is 60 - 3 - 16 = 41) and the colour.
    [InlineData("font: Helvetica,sans-serif 20.0pt; color:#ff0000", 59.0, 23.0, new double[] { 1, 0, 0 })]
    [InlineData("font-size: 20pt; color: rgb(0, 255, 0)", 59.0, 23.0, new double[] { 0, 1, 0 })]
    [InlineData("color: #00f", 52.6, 19.0, new double[] { 0, 0, 1 })]
    public void Default_style_fills_in_size_and_colour(string ds, double y, double secondX, double[] colour)
    {
        var device = RenderAnnotation($"{FreeText} /DA (/Helv 0 Tf) /DS ({ds}) /Contents (Ab)");
        Assert.Equal(new[] { (13.0, y), (secondX, y) }, Origins(device));
        Assert.All(device.Fills, f => Assert.Equal(colour, Components(f.Paint)));
    }

    [Fact]
    public void Da_wins_over_ds()
    {
        var device = RenderAnnotation($"{FreeText} /DA (/Helv 10 Tf 0 g) /DS (font-size: 20pt; color: #ff0000) /Contents (Ab)");
        Assert.Equal(new[] { (13.0, 51.0), (18.0, 51.0) }, Origins(device));
        Assert.All(device.Fills, f => Assert.Equal(new double[] { 0 }, Components(f.Paint)));
    }

    [Fact]
    public void Free_text_with_no_da_is_black_at_twelve_points()
    {
        // 60 - 3 - 9.6 = 47.4
        var device = RenderAnnotation($"{FreeText} /Contents (Ab)");
        Assert.Equal(new[] { (13.0, 52.6), (19.0, 52.6) }, Origins(device));
        Assert.All(device.Fills, f => Assert.Equal(new double[] { 0 }, Components(f.Paint)));
    }

    [Theory]
    [InlineData("/Q 1", "", 55.0)]                  // centred: 13 + (94 - 10) / 2
    [InlineData("/Q 2", "", 97.0)]                  // right: 13 + 94 - 10
    [InlineData("", "/DS (text-align:right)", 97.0)]
    [InlineData("/Q 0", "/DS (text-align:right)", 13.0)]
    public void Free_text_is_aligned_by_q_or_else_by_ds(string q, string ds, double x)
    {
        var device = RenderAnnotation($"{FreeText} /DA (/Helv 10 Tf) {q} {ds} /Contents (Ab)");
        Assert.Equal(x, Origins(device)[0].X, 4);
    }

    [Fact]
    public void Free_text_wraps_at_spaces_and_keeps_its_line_breaks()
    {
        // 24 wide inside: "aa bb" is 25 at size 10, so each word goes on its own line, 11.5 apart.
        var device = RenderAnnotation("/Subtype /FreeText /Rect [10 10 40 90] /DA (/Helv 10 Tf) /Contents (aa bb\\rcc)");
        var starts = Origins(device).Where((_, i) => i % 2 == 0).ToList();
        Assert.Equal(3, starts.Count);
        Assert.Equal(new[] { 21.0, 32.5, 44.0 }, starts.Select(s => Math.Round(s.Y, 4)));
        Assert.All(starts, s => Assert.Equal(13.0, s.X));
    }

    [Fact]
    public void Free_text_is_clipped_to_the_inside_of_its_border_and_rd()
    {
        var device = RenderAnnotation($"{FreeText} /DA (/Helv 10 Tf) /RD [10 5 0 0] /BS << /W 2 >> /Contents (Ab)");
        // Inside RD: 20..110 by 10..55, then 2 in for the border: 22..108 by 12..53.
        Assert.Contains(device.Clips, c => Bounds(c) == (22.0, 47.0, 108.0, 88.0));
        Assert.Equal((24.0, 57.0), Origins(device)[0]); // 53 - 2 - 8 = 43 on the page
    }

    [Fact]
    public void A_typewriter_has_no_border()
    {
        var device = RenderAnnotation($"{FreeText} /IT /FreeTextTypeWriter /DA (/Helv 10 Tf) /Contents (Ab)");
        Assert.Empty(device.Strokes);
        Assert.Equal((12.0, 50.0), Origins(device)[0]); // no border: 60 - 2 - 8 = 50
    }

    [Fact]
    public void A_callout_is_drawn_to_its_first_point_with_its_ending()
    {
        // The text box is the right part of Rect. The line goes from the box through its knee to (20, 80).
        var device = RenderAnnotation("/Subtype /FreeText /IT /FreeTextCallout /Rect [10 10 190 90] /RD [80 0 0 40] "
            + "/CL [20 80 60 60 90 30] /LE /OpenArrow /DA (/Helv 10 Tf 1 0 0 rg) /Contents (Ab)");
        Assert.Equal(3, device.Strokes.Count);
        Assert.Equal((20.0, 30.0, 90.0, 80.0), Bounds(device.Strokes[1].Path));
        // The open arrow has its tip at (20, 80).
        var arrow = device.Strokes[2].Path.Points;
        Assert.Contains(Enumerable.Range(0, arrow.Count / 2), i => Math.Abs(arrow[2 * i] - 20) < 1e-4 && Math.Abs(arrow[2 * i + 1] - 80) < 1e-4);
        Assert.All(device.StrokePaints, p => Assert.Equal(new double[] { 1, 0, 0 }, Components(p)));
    }

    [Fact]
    public void A_callout_line_is_ignored_without_the_callout_intent()
    {
        var device = RenderAnnotation("/Subtype /FreeText /Rect [10 10 190 90] /CL [20 80 60 60 90 30] /DA (/Helv 10 Tf) /Contents (Ab)");
        Assert.Single(device.Strokes);
    }

    [Fact]
    public void Free_text_with_nothing_to_show_draws_nothing()
    {
        var device = RenderAnnotation($"{FreeText} /DA (/Helv 10 Tf) /IC [1 0 0] /Contents (   )");
        Assert.Empty(device.Fills);
        Assert.Empty(device.Strokes);
    }

    [Fact]
    public void Free_text_with_its_own_appearance_keeps_it()
    {
        var pdf = TestPdf.Simple("/MediaBox [0 0 200 100] /Annots [4 0 R]");
        pdf.Object(4, $"<< /Type /Annot {FreeText} /DA (/Helv 10 Tf) /Contents (Ab) /AP << /N 5 0 R >> >>");
        var data = TestPdf.Latin1("0 0 1 rg 0 0 10 10 re f");
        pdf.Stream(5, $"<< /Type /XObject /Subtype /Form /BBox [0 0 100 50] /Length {data.Length} >>", data);
        pdf.ClassicXref("<< /Size 100 /Root 1 0 R >>");
        var doc = ParsedDocument.Open(pdf.ToArray(), Parts(null), cancellation: TestContext.Current.CancellationToken);
        var device = new RecordingDevice(200, 100);
        PageRenderer.Render(doc, doc.Pages[0], device);
        var fill = Assert.Single(device.Fills);
        Assert.Equal(new double[] { 0, 0, 1 }, Components(fill.Paint));
        Assert.Empty(device.Strokes);
    }

    [Fact]
    public void Free_text_opacity_comes_from_ca()
    {
        var device = RenderAnnotation($"{FreeText} /DA (/Helv 10 Tf) /CA 0.5 /Contents (Ab)");
        Assert.All(device.FillCompositings, c => Assert.Equal(0.5, c.Alpha, 6));
    }
}
