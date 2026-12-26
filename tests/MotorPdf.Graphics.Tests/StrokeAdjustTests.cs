using static MotorPdf.Graphics.Tests.TestKit;

namespace MotorPdf.Graphics.Tests;

/// <summary>Stroke adjustment, SA in the graphics state (10.7.5).</summary>
public class StrokeAdjustTests
{
    private static StrokeStyle Adjusted(double width, LineCap cap = LineCap.Butt) =>
        new(width, cap, LineJoin.Miter, 10, [], 0, Adjust: true);

    [Fact]
    public void A_thin_line_between_two_rows_fills_one_whole_row()
    {
        var plain = Page(8, 6);
        Stroke(plain, Open(1, 3, 6, 3), Style(1));
        AssertImage(plain,
            "........",
            "........",
            ".+++++..",
            ".+++++..",
            "........",
            "........");

        var adjusted = Page(8, 6);
        Stroke(adjusted, Open(1, 3, 6, 3), Adjusted(1));
        AssertImage(adjusted,
            "........",
            "........",
            "........",
            ".#####..",
            "........",
            "........");
    }

    [Fact]
    public void The_width_is_rounded_to_whole_pixels_and_an_even_width_sits_between_pixels()
    {
        var d = Page(8, 6);
        Stroke(d, Open(1, 3.3, 6, 3.3), Adjusted(1.6));
        AssertImage(d,
            "........",
            "........",
            ".#####..",
            ".#####..",
            "........",
            "........");
    }

    // The widths below are device pixels. The matrix scales both axes by 2, as a page drawn at scale 2 does, so the
    // width given in user space is half of it. The line runs along y = 3.3 on the device.
    private static readonly Matrix Two = new(2, 0, 0, 2, 0, 0);

    private static PageDevice Line(double devicePixels, bool adjust)
    {
        var d = Page(8, 6);
        var style = adjust ? Adjusted(devicePixels / 2) : Style(devicePixels / 2);
        Stroke(d, Open(0.5, 1.65, 3, 1.65), style, Two);
        return d;
    }

    [Theory]
    [InlineData(0.25)]
    [InlineData(0.5)]
    [InlineData(0.99)]
    public void A_line_thinner_than_one_pixel_keeps_its_width_and_its_place(double devicePixels)
    {
        // SA would make it a whole dark pixel, so it leaves it as it is: thin and antialiased.
        Assert.Equal(Alpha(Line(devicePixels, adjust: false)), Alpha(Line(devicePixels, adjust: true)));
        var a = Alpha(Line(devicePixels, adjust: true));
        Assert.True(a[3, 2] is > 0 and < 255);
    }

    [Fact]
    public void A_line_one_pixel_wide_fills_one_whole_row() =>
        AssertImage(Line(1, adjust: true),
            "........",
            "........",
            "........",
            ".#####..",
            "........",
            "........");

    [Fact]
    public void A_line_one_and_a_half_pixels_wide_fills_two_whole_rows()
    {
        // 1.5 rounds to 2, an even width, so the line is centred on the border at y = 3, the nearest to 3.3.
        AssertImage(Line(1.5, adjust: true),
            "........",
            "........",
            ".#####..",
            ".#####..",
            "........",
            "........");
    }

    [Fact]
    public void Without_sa_a_quarter_pixel_line_is_thin_and_antialiased()
    {
        var a = Alpha(Line(0.25, adjust: false));
        for (int y = 0; y < 6; y++)
        for (int x = 0; x < 8; x++)
            Assert.True(a[y, x] < 128, $"pixel {x},{y} is {a[y, x]}");
        Assert.True(a[3, 2] > 0);
    }

    [Fact]
    public void The_dots_of_a_dotted_line_keep_their_size()
    {
        // Dashes of zero length with round caps paint dots 1.4 pixels across. A dot has no side to fit to the pixels,
        // so SA leaves it as it is instead of shrinking it to the rounded width of one pixel.
        StrokeStyle Dotted(bool adjust) => new(1.4, LineCap.Round, LineJoin.Miter, 10, [0, 3], 0, Adjust: adjust);
        var plain = Page(12, 6);
        Stroke(plain, Open(1.5, 3.2, 10.5, 3.2), Dotted(adjust: false));
        var adjusted = Page(12, 6);
        Stroke(adjusted, Open(1.5, 3.2, 10.5, 3.2), Dotted(adjust: true));
        Assert.Equal(Alpha(plain), Alpha(adjusted));
        Assert.True(Alpha(adjusted)[3, 1] > 0);
    }

    [Fact]
    public void The_edges_of_a_rectangle_land_on_whole_pixels()
    {
        var d = Page(8, 7);
        Stroke(d, Rect(1.3, 1.3, 5.7, 4.7), Adjusted(1));
        AssertImage(d,
            "........",
            ".#####..",
            ".#...#..",
            ".#...#..",
            ".#####..",
            "........",
            "........");
    }

    [Fact]
    public void A_hairline_is_also_fitted_to_the_pixels()
    {
        var plain = Page(8, 4);
        Stroke(plain, Open(4, 0, 4, 4), Style(0));
        var a = Alpha(plain);
        Assert.True(a[1, 3] is > 100 and < 160 && a[1, 4] is > 100 and < 160);

        var adjusted = Page(8, 4);
        Stroke(adjusted, Open(4, 0, 4, 4), Adjusted(0));
        AssertImage(adjusted,
            "....#...",
            "....#...",
            "....#...",
            "....#...");
    }

    [Fact]
    public void Adjustment_works_through_a_flipped_and_scaled_matrix()
    {
        // The usual page matrix: two pixels per unit and y pointing up. Width 0.5 is one pixel, and y = 1.6 lands at
        // 6.8 on the device, inside row 6.
        var d = Page(8, 10);
        Stroke(d, Open(0.5, 1.6, 3, 1.6), Adjusted(0.5), new Matrix(2, 0, 0, -2, 0, 10));
        AssertImage(d,
            "........",
            "........",
            "........",
            "........",
            "........",
            "........",
            ".#####..",
            "........",
            "........",
            "........");
    }

    [Fact]
    public void Slanted_lines_and_turned_pages_are_left_as_they_are()
    {
        // A slanted line keeps its place, only its width is rounded to whole pixels.
        var plain = Page(12, 12);
        Stroke(plain, Open(1, 1, 10, 8), Style(2));
        var adjusted = Page(12, 12);
        Stroke(adjusted, Open(1, 1, 10, 8), Adjusted(1.5));
        Assert.Equal(Alpha(plain), Alpha(adjusted));

        var turn = new Matrix(Math.Cos(Math.PI / 6), Math.Sin(Math.PI / 6), -Math.Sin(Math.PI / 6), Math.Cos(Math.PI / 6), 4, 2);
        var plainTurned = Page(12, 12);
        Stroke(plainTurned, Open(1, 1, 7, 1), Style(1.5), turn);
        var adjustedTurned = Page(12, 12);
        Stroke(adjustedTurned, Open(1, 1, 7, 1), Adjusted(1.5), turn);
        Assert.Equal(Alpha(plainTurned), Alpha(adjustedTurned));
    }

    [Theory]
    [InlineData(2, 0, 0, 2, true)]
    [InlineData(2, 0, 0, -2, true)]
    [InlineData(0, 3, -3, 0, true)]
    [InlineData(2, 0, 0, 3, false)]
    [InlineData(1, 0.5, 0, 1, false)]
    [InlineData(0, 0, 0, 0, false)]
    public void Only_matrices_that_keep_the_axes_and_the_proportions_are_adjusted(double a, double b, double c, double dd, bool keeps) =>
        Assert.Equal(keeps, PageDevice.KeepsAxes(new Matrix(a, b, c, dd, 5, 7)));
}
