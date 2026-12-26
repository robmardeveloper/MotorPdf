using System.Diagnostics;
using static MotorPdf.Graphics.Tests.TestKit;

namespace MotorPdf.Graphics.Tests;

public class StrokeTests
{
    [Fact]
    public void Butt_cap_ends_exactly_at_the_end_points()
    {
        var d = Page(7, 6);
        Stroke(d, Open(1, 3, 5, 3), Style(2));
        AssertImage(d,
            ".......",
            ".......",
            ".####..",
            ".####..",
            ".......",
            ".......");
    }

    [Fact]
    public void Square_cap_goes_half_a_width_beyond_the_end_points()
    {
        var d = Page(7, 6);
        Stroke(d, Open(1, 3, 5, 3), Style(2, LineCap.Square));
        AssertImage(d,
            ".......",
            ".......",
            "######.",
            "######.",
            ".......",
            ".......");
    }

    [Fact]
    public void Round_cap_adds_a_half_disc_at_each_end()
    {
        var d = Page(10, 6);
        Stroke(d, Open(3, 3, 7, 3), Style(2, LineCap.Round));
        Assert.Equal(4 * 2 + Math.PI, Area(d), 0.03 * (8 + Math.PI));
        var a = Alpha(d);
        Assert.Equal(0, a[3, 0]); // nothing beyond the radius
        Assert.True(a[3, 2] > 150);  // the cap is there
    }

    [Fact]
    public void Miter_join_fills_the_outer_corner()
    {
        var d = Page(7, 7);
        Stroke(d, Open(1, 5, 5, 5, 5, 1), Style(2, join: LineJoin.Miter));
        AssertImage(d,
            ".......",
            "....##.",
            "....##.",
            "....##.",
            ".#####.",
            ".#####.",
            ".......");
    }

    [Fact]
    public void Bevel_join_cuts_the_outer_corner_in_half()
    {
        var d = Page(7, 7);
        Stroke(d, Open(1, 5, 5, 5, 5, 1), Style(2, join: LineJoin.Bevel));
        AssertImage(d,
            ".......",
            "....##.",
            "....##.",
            "....##.",
            ".#####.",
            ".####+.",
            ".......");
    }

    [Fact]
    public void Round_join_rounds_the_outer_corner_with_a_quarter_disc()
    {
        var d = Page(7, 7);
        Stroke(d, Open(1, 5, 5, 5, 5, 1), Style(2, join: LineJoin.Round));
        AssertImage(d,
            ".......",
            "....##.",
            "....##.",
            "....##.",
            ".#####.",
            ".####8.",
            ".......");
    }

    [Fact]
    public void Miter_limit_turns_sharp_corners_into_bevels()
    {
        // A 30 degree corner: the miter is 1 / sin(15 degrees) = 3.86 times the line width.
        var path = Open(2, 30, 40, 20, 2, 10);
        var mitered = Page(50, 40);
        Stroke(mitered, path, Style(4, miterLimit: 4));
        var bevelled = Page(50, 40);
        Stroke(bevelled, path, Style(4, miterLimit: 3.8));
        var bevel = Page(50, 40);
        Stroke(bevel, path, Style(4, join: LineJoin.Bevel));

        Assert.True(Area(mitered) > Area(bevelled) + 5);
        Assert.Equal(Area(bevel), Area(bevelled), 0.01);
    }

    [Fact]
    public void Closed_rectangle_has_full_corners_and_no_seams()
    {
        var d = Page(10, 10);
        Stroke(d, Rect(2, 2, 8, 8), Style(2));
        AssertImage(d,
            "..........",
            ".########.",
            ".########.",
            ".##....##.",
            ".##....##.",
            ".##....##.",
            ".##....##.",
            ".########.",
            ".########.",
            "..........");
    }

    [Fact]
    public void Many_short_collinear_segments_look_like_one_segment()
    {
        var xy = new List<double>();
        for (int i = 0; i <= 80; i++) { xy.Add(1 + i * 0.1); xy.Add(3); }
        var d = Page(11, 6);
        Stroke(d, Open([.. xy]), Style(2, join: LineJoin.Round));
        AssertImage(d,
            "...........",
            "...........",
            ".########..",
            ".########..",
            "...........",
            "...........");
    }

    [Fact]
    public void Dash_pattern_alternates_on_and_off()
    {
        var d = Page(12, 4);
        Stroke(d, Open(0, 2, 12, 2), Style(2, dash: [2, 2]));
        AssertImage(d,
            "............",
            "##..##..##..",
            "##..##..##..",
            "............");
    }

    [Fact]
    public void Dash_phase_starts_inside_the_pattern()
    {
        var d = Page(12, 4);
        Stroke(d, Open(0, 2, 12, 2), Style(2, dash: [2, 2], phase: 1));
        AssertImage(d,
            "............",
            "#..##..##..#",
            "#..##..##..#",
            "............");
    }

    [Fact]
    public void Odd_dash_array_repeats_with_on_and_off_swapped()
    {
        // [1 2] read twice: on 1, off 2, on 1, off 2... and [3] means on 3, off 3.
        var d = Page(12, 4);
        Stroke(d, Open(0, 2, 12, 2), Style(2, dash: [3]));
        AssertImage(d,
            "............",
            "###...###...",
            "###...###...",
            "............");
    }

    [Fact]
    public void Zero_length_dashes_with_round_caps_draw_dots()
    {
        var d = Page(14, 5);
        Stroke(d, Open(2, 2, 12, 2), Style(2, LineCap.Round, dash: [0, 4]));
        Assert.Equal(3 * Math.PI, Area(d), 3 * Math.PI * 0.03);
        var a = Alpha(d);
        Assert.True(a[2, 2] > 150 && a[2, 6] > 150 && a[2, 10] > 150);
        // Round shapes keep their area, so their polygon reaches a hair past the radius: at most 1/255 here.
        Assert.True(a[2, 4] <= 1);
    }

    [Fact]
    public void Each_subpath_starts_the_dash_pattern_again()
    {
        var path = Open(0, 1.5, 6, 1.5);
        Open(0, 3.5, 6, 3.5).WriteTo(path, Matrix.Identity);
        var d = Page(6, 4);
        Stroke(d, path, Style(1, dash: [2, 1]));
        AssertImage(d,
            "......",
            "##.##.",
            "......",
            "##.##.");
    }

    [Fact]
    public void Zero_length_subpath_gets_a_dot_for_round_and_square_caps_only()
    {
        var round = Page(7, 7);
        Stroke(round, Open(3, 3, 3, 3), Style(4, LineCap.Round));
        Assert.Equal(4 * Math.PI, Area(round), 4 * Math.PI * 0.03);

        var square = Page(7, 7);
        Stroke(square, Open(3, 3, 3, 3), Style(4, LineCap.Square));
        AssertImage(square,
            ".......",
            ".####..",
            ".####..",
            ".####..",
            ".####..",
            ".......",
            ".......");

        var butt = Page(7, 7);
        Stroke(butt, Open(3, 3, 3, 3), Style(4));
        Assert.Equal(0, Area(butt));
    }

    [Fact]
    public void Line_width_zero_is_one_pixel_wide()
    {
        var d = Page(6, 5);
        Stroke(d, Open(1, 2.5, 5, 2.5), Style(0));
        AssertImage(d,
            "......",
            "......",
            ".####.",
            "......",
            "......");
    }

    [Fact]
    public void Line_width_zero_stays_one_pixel_wide_under_a_large_scale()
    {
        var d = Page(6, 5);
        Stroke(d, Open(0.1, 0.25, 0.5, 0.25), Style(0), new Matrix(10, 0, 0, 10, 0, 0));
        AssertImage(d,
            "......",
            "......",
            ".####.",
            "......",
            "......");
    }

    [Fact]
    public void Width_and_dashes_follow_the_ctm()
    {
        // In user space: width 1, dashes [1 1]. The CTM doubles everything.
        var d = Page(12, 6);
        Stroke(d, Open(0, 1.5, 6, 1.5), Style(1, dash: [1, 1]), new Matrix(2, 0, 0, 2, 0, 0));
        AssertImage(d,
            "............",
            "............",
            "##..##..##..",
            "##..##..##..",
            "............",
            "............");
    }

    [Fact]
    public void Non_uniform_ctm_stretches_the_width_in_one_direction_only()
    {
        // Scale x1, y3: a horizontal line of width 1 becomes 3 pixels tall, centred on y = 3.
        var d = Page(6, 6);
        Stroke(d, Open(1, 1, 5, 1), Style(1), new Matrix(1, 0, 0, 3, 0, 0));
        AssertImage(d,
            "......",
            ".++++.",
            ".####.",
            ".####.",
            ".++++.",
            "......");
    }

    [Fact]
    public void Curves_are_stroked_smoothly()
    {
        var d = Page(64, 64);
        Stroke(d, Circle(32, 32, 20), Style(4));
        // A ring between radius 18 and 22.
        Assert.Equal(Math.PI * (22 * 22 - 18 * 18), Area(d), Math.PI * 160 * 0.01);
        Assert.Equal(0, Alpha(d)[32, 32]);
        Assert.Equal(255, Alpha(d)[32, 52]);
    }

    [Fact]
    public void Dash_pattern_too_fine_to_draw_is_drawn_solid_without_hanging()
    {
        var solid = Page(200, 10);
        Stroke(solid, Open(0, 5, 200, 5), Style(2));
        var dashed = Page(200, 10);
        var watch = Stopwatch.StartNew();
        Stroke(dashed, Open(0, 5, 200, 5), Style(2, dash: [1e-9]));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5));
        Assert.Equal(Area(solid), Area(dashed));
    }

    [Fact]
    public void Broken_stroke_parameters_do_not_throw()
    {
        var d = Page(10, 10);
        Stroke(d, Open(1, 5, 9, 5), new StrokeStyle(double.NaN, LineCap.Round, LineJoin.Miter, -3, [1, -1], double.NaN));
        Stroke(d, Open(1, 5, 9, 5), new StrokeStyle(2, (LineCap)77, (LineJoin)99, double.PositiveInfinity, [0, 0], 0));
        Stroke(d, Open(1, 5, 9, 5), Style(2), new Matrix(0, 0, 0, 0, 0, 0));
        Stroke(d, Open(1, 5, 9, 5), Style(2), new Matrix(double.NaN, 0, 0, 1, 0, 0));
        Stroke(d, Open(1, double.NaN, 9, 5), Style(2));
        Assert.True(Area(d) > 0);
    }
}
