namespace MotorPdf.Core.Tests;

/// <summary>The cloudy border effect (BE /S /C, 12.5.4). Page 200 x 100: fills are in device space, strokes in page space.</summary>
public partial class InterpreterTests
{
    /// <summary>Every point of the path, with its curves sampled, and the bounds of them.</summary>
    private static (double X0, double Y0, double X1, double Y1) CurveBounds(PdfPath path)
    {
        double x0 = double.MaxValue, y0 = double.MaxValue, x1 = double.MinValue, y1 = double.MinValue;
        void Add(double x, double y)
        {
            x0 = Math.Min(x0, x); x1 = Math.Max(x1, x);
            y0 = Math.Min(y0, y); y1 = Math.Max(y1, y);
        }
        var p = path.Points;
        int at = 0;
        double cx = 0, cy = 0;
        foreach (var verb in path.Verbs)
        {
            switch (verb)
            {
                case PathVerb.MoveTo or PathVerb.LineTo:
                    cx = p[at]; cy = p[at + 1]; at += 2;
                    Add(cx, cy);
                    break;
                case PathVerb.CubicTo:
                    for (int s = 1; s <= 32; s++)
                    {
                        double t = s / 32.0, u = 1 - t;
                        Add(u * u * u * cx + 3 * u * u * t * p[at] + 3 * u * t * t * p[at + 2] + t * t * t * p[at + 4],
                            u * u * u * cy + 3 * u * u * t * p[at + 1] + 3 * u * t * t * p[at + 3] + t * t * t * p[at + 5]);
                    }
                    cx = p[at + 4]; cy = p[at + 5]; at += 6;
                    break;
            }
        }
        return (x0, y0, x1, y1);
    }

    /// <summary>The number of corners where the path turns sharply: one where each bump meets the next.</summary>
    private static int Cusps(PdfPath path)
    {
        var p = path.Points;
        var ins = new List<(double X, double Y)>();
        var outs = new List<(double X, double Y)>();
        int at = 0;
        double cx = 0, cy = 0;
        foreach (var verb in path.Verbs)
        {
            if (verb == PathVerb.MoveTo) { cx = p[at]; cy = p[at + 1]; at += 2; }
            else if (verb == PathVerb.LineTo)
            {
                // A line back to the start when the path is closed has no direction: skip it.
                if (Math.Abs(p[at] - cx) + Math.Abs(p[at + 1] - cy) > 1e-9)
                {
                    ins.Add((p[at] - cx, p[at + 1] - cy)); outs.Add((p[at] - cx, p[at + 1] - cy));
                }
                cx = p[at]; cy = p[at + 1]; at += 2;
            }
            else if (verb == PathVerb.CubicTo)
            {
                ins.Add((p[at] - cx, p[at + 1] - cy)); outs.Add((p[at + 4] - p[at + 2], p[at + 5] - p[at + 3]));
                cx = p[at + 4]; cy = p[at + 5]; at += 6;
            }
        }
        int cusps = 0;
        for (int i = 0; i < ins.Count; i++)
        {
            var (a, b) = (outs[(i + ins.Count - 1) % ins.Count], ins[i]);
            double cos = (a.X * b.X + a.Y * b.Y) / Math.Sqrt((a.X * a.X + a.Y * a.Y) * (b.X * b.X + b.Y * b.Y));
            if (cos < Math.Cos(Math.PI / 18)) cusps++;
        }
        return cusps;
    }

    private static void AssertInside((double X0, double Y0, double X1, double Y1) b, double grow, double x0, double y0, double x1, double y1)
    {
        const double e = 1e-3;
        Assert.True(b.X0 - grow >= x0 - e && b.Y0 - grow >= y0 - e && b.X1 + grow <= x1 + e && b.Y1 + grow <= y1 + e, $"{b} + {grow} outside");
    }

    [Theory]
    [InlineData("/RD [12 12 12 12]", false)]   // more than the bumps need: they stay short of Rect
    [InlineData("/RD [4 4 4 4]", true)]        // just what they need: r 3.5 and half the width 0.5
    [InlineData("/RD [1 2 1 2]", true)]        // not enough: the base box shrinks
    [InlineData("", true)]                     // no RD
    public void Cloudy_square_stays_inside_rect_for_any_rd(string rd, bool touches)
    {
        var device = RenderAnnotation($"/Subtype /Square /Rect [10 10 110 60] /C [1 0 0] /IC [0 0 1] /BE << /S /C /I 0 >> {rd}");
        var stroke = Assert.Single(device.Strokes);
        var b = CurveBounds(stroke.Path);
        AssertInside(b, 0.5, 10, 10, 110, 60);
        bool reaches = Math.Abs(b.X0 - 0.5 - 10) < 0.01 && Math.Abs(b.Y1 + 0.5 - 60) < 0.01;
        Assert.Equal(touches, reaches);
        // The fill has the same outline.
        var f = CurveBounds(Assert.Single(device.Fills).Path);
        Assert.Equal(b.X0, f.X0, 6);
        Assert.Equal(100 - b.Y1, f.Y0, 6);
    }

    [Theory]
    [InlineData(0, 52)]   // r 3.5, base 92 x 42, bumps 1.5 r apart: 2 (18 + 8)
    [InlineData(1, 32)]   // r 5.5, base 88 x 38: 2 (11 + 5)
    [InlineData(2, 24)]   // r 7.5, base 84 x 34: 2 (8 + 4)
    public void Cloud_intensity_makes_fewer_bigger_bumps(int intensity, int bumps)
    {
        var device = RenderAnnotation($"/Subtype /Square /Rect [10 10 110 60] /BE << /S /C /I {intensity} >>");
        var stroke = Assert.Single(device.Strokes);
        Assert.Equal(bumps, Cusps(stroke.Path));
        Assert.Equal(LineJoin.Round, stroke.Style.Join);
    }

    [Fact]
    public void Cloud_puts_a_bump_on_every_corner()
    {
        var cloud = AppearanceBuilder.Cloud(AppearanceBuilder.BoxOutline(new Rect(0, 0, 30, 10)), pinCorners: true, 4)!;
        // Sides 30 and 10, bumps at most 6 apart: 5 and 2 per side, 14 in all, the first on the corner (0, 0).
        Assert.Equal(14, cloud.Bumps);
        // The outline reaches r past each side and r past the corners, and no further.
        var path = new PdfPath();
        path.MoveTo(cloud.StartX, cloud.StartY);
        var c = cloud.Curves;
        for (int i = 0; i + 5 < c.Count; i += 6) path.CubicTo(c[i], c[i + 1], c[i + 2], c[i + 3], c[i + 4], c[i + 5]);
        Assert.Equal(14, Cusps(path));
        var (x0, y0, x1, y1) = CurveBounds(path);
        Assert.Equal(-4, x0, 2);
        Assert.Equal(34, x1, 2);
        Assert.Equal(-4, y0, 2);
        Assert.Equal(14, y1, 2);
    }

    [Fact]
    public void Cloud_with_dashes_keeps_them_and_without_c_only_fills()
    {
        var dashed = RenderAnnotation("/Subtype /Square /Rect [10 10 110 60] /BS << /W 2 /S /D /D [4 2] >> /BE << /S /C /I 1 >>");
        var stroke = Assert.Single(dashed.Strokes);
        Assert.Equal(new double[] { 4, 2 }, stroke.Style.DashArray);
        Assert.Equal(2, stroke.Style.LineWidth);
        AssertInside(CurveBounds(stroke.Path), 1, 10, 10, 110, 60);

        var noC = RenderAnnotation("/Subtype /Square /Rect [10 10 110 60] /C [] /IC [0 1 0] /BE << /S /C /I 1 >>");
        Assert.Empty(noC.Strokes);
        var fill = Assert.Single(noC.Fills);
        Assert.Equal(32, Cusps(fill.Path));
        // Without a stroke the bumps reach Rect: device y = 100 - y.
        var b = CurveBounds(fill.Path);
        AssertInside(b, 0, 10, 40, 110, 90);
        Assert.Equal(10, b.X0, 2);

        var width0 = RenderAnnotation("/Subtype /Square /Rect [10 10 110 60] /BS << /W 0 >> /IC [0 1 0] /BE << /S /C >>");
        Assert.Empty(width0.Strokes);
        Assert.Single(width0.Fills);
    }

    [Fact]
    public void Cloudy_circle_follows_the_ellipse_inside_rect()
    {
        var device = RenderAnnotation("/Subtype /Circle /Rect [10 10 110 60] /C [0 0 0] /BE << /S /C /I 0 >>");
        var stroke = Assert.Single(device.Strokes);
        var b = CurveBounds(stroke.Path);
        AssertInside(b, 0.5, 10, 10, 110, 60);
        Assert.Equal(10, b.X0 - 0.5, 1);
        Assert.Equal(60, b.Y1 + 0.5, 1);
        Assert.True(Cusps(stroke.Path) > 20);
    }

    [Fact]
    public void Cloudy_polygon_bumps_go_outwards_whichever_way_its_vertices_turn()
    {
        foreach (var vertices in new[] { "30 20 90 20 60 80", "60 80 90 20 30 20" })
        {
            var device = RenderAnnotation($"/Subtype /Polygon /Rect [0 0 200 100] /Vertices [{vertices}] /BE << /S /C /I 0 >>");
            var b = CurveBounds(Assert.Single(device.Strokes).Path);
            // Bumps of radius 3.5 centred on the sides and corners: 3.5 past each extreme vertex.
            Assert.Equal(26.5, b.X0, 2);
            Assert.Equal(93.5, b.X1, 2);
            Assert.Equal(16.5, b.Y0, 2);
            Assert.Equal(83.5, b.Y1, 2);
        }
    }

    [Fact]
    public void Cloudy_polygon_with_an_inward_corner_is_one_outline()
    {
        // An L shape: the corner at (40, 40) points inwards.
        var device = RenderAnnotation("/Subtype /Polygon /Rect [0 0 200 100] /Vertices [10 10 90 10 90 40 40 40 40 90 10 90] /BE << /S /C /I 0 >>");
        var path = Assert.Single(device.Strokes).Path;
        Assert.Equal(1, path.Verbs.Count(v => v == PathVerb.MoveTo));
        var b = CurveBounds(path);
        Assert.Equal(6.5, b.X0, 2);
        Assert.Equal(93.5, b.Y1, 2);
    }

    [Theory]
    [InlineData("10 10 90 10 90 10 50 80")]          // a repeated vertex: a side of length 0
    [InlineData("10 10 90 10")]                      // fewer than 3 points
    [InlineData("10 10 50 10 90 10")]                // no area
    [InlineData("10 10 90 10 90 10.00001 50 10")]    // almost no area
    [InlineData("10 10 90 80 90 10 10 80")]          // sides that cross
    [InlineData("10 10 90 10 /X 50 80")]             // a value that is not a number
    [InlineData("10 10 90 10 50")]                   // an odd count
    public void Odd_polygon_gets_a_plain_border(string vertices)
    {
        var device = RenderAnnotation($"/Subtype /Polygon /Rect [0 0 200 100] /Vertices [{vertices}] /BE << /S /C /I 1 >>");
        foreach (var (path, _, _) in device.Strokes) Assert.DoesNotContain(PathVerb.CubicTo, path.Verbs);
    }

    [Fact]
    public void Polygon_closed_by_repeating_its_first_vertex_is_still_cloudy()
    {
        var device = RenderAnnotation("/Subtype /Polygon /Rect [0 0 200 100] /Vertices [30 20 90 20 60 80 30 20] /BE << /S /C /I 0 >>");
        Assert.Contains(PathVerb.CubicTo, Assert.Single(device.Strokes).Path.Verbs);
    }

    [Fact]
    public void Cloud_with_numbers_that_are_not_finite_is_refused()
    {
        Assert.Null(AppearanceBuilder.Cloud([(0, 0), (double.NaN, 0), (10, 10)], pinCorners: true, 4));
        Assert.Null(AppearanceBuilder.Cloud([(0, 0), (double.PositiveInfinity, 0), (10, 10)], pinCorners: true, 4));
        Assert.Null(AppearanceBuilder.Cloud([(0, 0), (1e308, 0), (1e308, 1e308)], pinCorners: true, 4));
        Assert.Null(AppearanceBuilder.Cloud([(0, 0), (10, 0), (10, 10)], pinCorners: true, double.NaN));
    }

    [Fact]
    public void More_than_ten_thousand_bumps_draw_a_plain_border()
    {
        // r 3.5, bumps 5.25 apart: 4 sides of 9000 make 6860, of 20000 make 15240.
        Assert.NotNull(AppearanceBuilder.Cloud(AppearanceBuilder.BoxOutline(new Rect(0, 0, 9000, 9000)), true, 3.5));
        Assert.Null(AppearanceBuilder.Cloud(AppearanceBuilder.BoxOutline(new Rect(0, 0, 20000, 20000)), true, 3.5));
        var device = RenderAnnotation("/Subtype /Square /Rect [0 0 20000 20000] /BE << /S /C /I 0 >>");
        Assert.DoesNotContain(PathVerb.CubicTo, Assert.Single(device.Strokes).Path.Verbs);
    }

    [Fact]
    public void Cloud_too_big_for_its_rect_falls_back_to_a_plain_border()
    {
        // Rect 10 x 10 and bumps that need 8 on each side.
        var device = RenderAnnotation("/Subtype /Square /Rect [10 10 20 20] /BE << /S /C /I 2 >>");
        Assert.DoesNotContain(PathVerb.CubicTo, Assert.Single(device.Strokes).Path.Verbs);
    }

    [Fact]
    public void Other_border_effects_stay_plain()
    {
        foreach (var be in new[] { "/BE << /S /S /I 2 >>", "/BE << /I 2 >>", "/BE 5" })
        {
            var device = RenderAnnotation($"/Subtype /Square /Rect [10 10 110 60] {be}");
            Assert.DoesNotContain(PathVerb.CubicTo, Assert.Single(device.Strokes).Path.Verbs);
        }
    }

    [Fact]
    public void Intensity_out_of_range_is_clamped()
    {
        var high = RenderAnnotation("/Subtype /Square /Rect [10 10 110 60] /BE << /S /C /I 7 >>");
        Assert.Equal(24, Cusps(Assert.Single(high.Strokes).Path));
        var low = RenderAnnotation("/Subtype /Square /Rect [10 10 110 60] /BE << /S /C /I -3 >>");
        Assert.Equal(52, Cusps(Assert.Single(low.Strokes).Path));
    }

    [Fact]
    public void Valid_appearance_wins_over_the_cloud()
    {
        var pdf = TestPdf.Simple("/MediaBox [0 0 200 100] /Annots [4 0 R]");
        pdf.Object(4, "<< /Type /Annot /Subtype /Square /Rect [10 10 110 60] /BE << /S /C >> /AP << /N 5 0 R >> >>");
        var data = "0 0 10 10 re f"u8.ToArray();
        pdf.Stream(5, $"<< /Type /XObject /Subtype /Form /BBox [0 0 100 50] /Length {data.Length} >>", data);
        pdf.ClassicXref("<< /Size 100 /Root 1 0 R >>");
        var doc = ParsedDocument.Open(pdf.ToArray(), Parts(null), cancellation: TestContext.Current.CancellationToken);
        var device = new RecordingDevice(200, 100);
        PageRenderer.Render(doc, doc.Pages[0], device);
        Assert.Empty(device.Strokes);
        Assert.DoesNotContain(PathVerb.CubicTo, Assert.Single(device.Fills).Path.Verbs);
    }

    [Fact]
    public void Cloudy_free_text_puts_its_text_inside_the_cloud()
    {
        var device = RenderAnnotation("/Subtype /FreeText /Rect [10 10 110 60] /Contents (Hi) /DA (/Helv 10 Tf 0 0 1 rg) /BE << /S /C /I 1 >>");
        var stroke = Assert.Single(device.Strokes);
        var b = CurveBounds(stroke.Path);
        AssertInside(b, 0.5, 10, 10, 110, 60);
        Assert.Equal(32, Cusps(stroke.Path));
        // The base box is 16..104 by 16..54: the text starts 2 in from its left side.
        var text = device.Fills.Where(f => Components(f.Paint) is [0, 0, 1]).ToList();
        Assert.NotEmpty(text);
        Assert.True(CurveBounds(text[0].Path).X0 >= 16);
    }

    [Fact]
    public void Clouds_drawn_in_parallel_match_the_ones_drawn_one_by_one()
    {
        var pdf = TestPdf.Simple("/MediaBox [0 0 200 100] /Annots [4 0 R 5 0 R 6 0 R]");
        pdf.Object(4, "<< /Type /Annot /Subtype /Square /Rect [10 10 110 60] /IC [1 0 0] /BE << /S /C /I 1 >> >>");
        pdf.Object(5, "<< /Type /Annot /Subtype /Circle /Rect [100 10 190 90] /BE << /S /C /I 2 >> >>");
        pdf.Object(6, "<< /Type /Annot /Subtype /Polygon /Rect [0 0 200 100] /Vertices [30 20 90 20 60 80] /BE << /S /C >> >>");
        pdf.ClassicXref("<< /Size 100 /Root 1 0 R >>");
        var doc = ParsedDocument.Open(pdf.ToArray(), Parts(null), cancellation: TestContext.Current.CancellationToken);
        string Draw()
        {
            var device = new RecordingDevice(200, 100);
            PageRenderer.Render(doc, doc.Pages[0], device);
            return string.Join(";", device.Strokes.Select(s => string.Join(",", s.Path.Points)))
                + "|" + string.Join(";", device.Fills.Select(f => string.Join(",", f.Path.Points)));
        }
        string serial = Draw();
        Assert.Contains(",", serial);
        var parallel = new string[32];
        Parallel.For(0, parallel.Length, i => parallel[i] = Draw());
        Assert.All(parallel, p => Assert.Equal(serial, p));
    }
}
