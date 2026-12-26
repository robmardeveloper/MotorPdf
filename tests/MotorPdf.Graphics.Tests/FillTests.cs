using static MotorPdf.Graphics.Tests.TestKit;

namespace MotorPdf.Graphics.Tests;

public class FillTests
{
    [Fact]
    public void Rectangle_on_pixel_borders_is_exact()
    {
        var d = Page(6, 5);
        Fill(d, Rect(1, 1, 5, 4));
        AssertImage(d,
            "......",
            ".####.",
            ".####.",
            ".####.",
            "......");
    }

    [Fact]
    public void Rectangle_on_half_pixels_has_half_covered_edges()
    {
        var d = Page(6, 5);
        Fill(d, Rect(0.5, 1, 4.5, 3.5));
        AssertImage(d,
            "......",
            "+###+.",
            "+###+.",
            "?+++?.",
            "......");
    }

    [Fact]
    public void Diagonal_edge_covers_half_of_each_pixel_it_crosses()
    {
        var d = Page(4, 4);
        Fill(d, Polygon(0, 0, 4, 0, 0, 4));
        AssertImage(d,
            "###+",
            "##+.",
            "#+..",
            "+...");
    }

    [Fact]
    public void Coverage_adds_up_to_the_exact_area_of_the_shape()
    {
        var d = Page(20, 20);
        Fill(d, Polygon(2.3, 1.7, 17.9, 5.2, 8.4, 14.6));
        double exact = Math.Abs((17.9 - 2.3) * (14.6 - 1.7) - (8.4 - 2.3) * (5.2 - 1.7)) / 2;
        Assert.Equal(exact, Area(d), exact * 0.005);
    }

    [Fact]
    public void Circle_from_bezier_curves_has_the_area_of_a_circle()
    {
        var d = Page(64, 64);
        Fill(d, Circle(32, 32, 20));
        Assert.Equal(Math.PI * 400, Area(d), Math.PI * 400 * 0.003);
    }

    [Fact]
    public void Nonzero_fills_a_hole_drawn_in_the_same_direction_and_evenodd_does_not()
    {
        var outer = new[] { 0.0, 0, 6, 0, 6, 6, 0, 6 };
        var inner = new[] { 2.0, 2, 4, 2, 4, 4, 2, 4 };
        var path = Polygon(outer);
        Polygon(inner).WriteTo(path, Matrix.Identity);

        var nonZero = Page(6, 6);
        Fill(nonZero, path, FillRule.NonZero);
        AssertImage(nonZero, "######", "######", "######", "######", "######", "######");

        var evenOdd = Page(6, 6);
        Fill(evenOdd, path, FillRule.EvenOdd);
        AssertImage(evenOdd, "######", "######", "##..##", "##..##", "######", "######");
    }

    [Fact]
    public void Hole_drawn_in_the_opposite_direction_stays_empty_with_nonzero()
    {
        var path = Polygon(0, 0, 6, 0, 6, 6, 0, 6);
        Polygon(2, 2, 2, 4, 4, 4, 4, 2).WriteTo(path, Matrix.Identity);
        var d = Page(6, 6);
        Fill(d, path, FillRule.NonZero);
        AssertImage(d, "######", "######", "##..##", "##..##", "######", "######");
    }

    [Fact]
    public void Centre_of_a_five_point_star_depends_on_the_fill_rule()
    {
        var pts = new double[10];
        for (int i = 0; i < 5; i++)
        {
            double angle = -Math.PI / 2 + i * 4 * Math.PI / 5; // every second vertex of a pentagon
            pts[2 * i] = 20 + 18 * Math.Cos(angle);
            pts[2 * i + 1] = 20 + 18 * Math.Sin(angle);
        }

        var nonZero = Page(40, 40);
        Fill(nonZero, Polygon(pts), FillRule.NonZero);
        Assert.Equal(255, Alpha(nonZero)[20, 20]);

        var evenOdd = Page(40, 40);
        Fill(evenOdd, Polygon(pts), FillRule.EvenOdd);
        Assert.Equal(0, Alpha(evenOdd)[20, 20]);
        Assert.Equal(255, Alpha(evenOdd)[5, 20]); // the top point is still filled
    }

    [Fact]
    public void Open_subpath_is_closed_for_filling()
    {
        var d = Page(4, 4);
        Fill(d, Open(0, 0, 4, 0, 0, 4));
        AssertImage(d, "###+", "##+.", "#+..", "+...");
    }

    [Fact]
    public void Parts_outside_the_page_are_cut_without_changing_the_inside()
    {
        var d = Page(6, 4);
        Fill(d, Rect(-10, 1, 3, 3));
        Fill(d, Rect(5, -2, 50, 2));
        AssertImage(d,
            ".....#",
            "###..#",
            "###...",
            "......");
    }

    [Fact]
    public void Shape_crossing_the_left_border_slanted_keeps_its_winding()
    {
        // Edge from (-4, 0) to (4, 4): at row y the edge is at x = 2y - 4, so the right part of each row is inside.
        var d = Page(6, 4);
        Fill(d, Polygon(-4, 0, 6, 0, 6, 4, 4, 4));
        AssertImage(d,
            "######",
            "######",
            "??####",
            "..??##");
        // Pixel (0, 2): the edge crosses it in the upper half, leaving a triangle of 1/4. Pixel (1, 2): 1/2 + 1/4.
        var a = Alpha(d);
        Assert.InRange(a[2, 0], 63, 65);
        Assert.InRange(a[2, 1], 190, 192);
        Assert.InRange(a[3, 2], 63, 65);
        Assert.InRange(a[3, 3], 190, 192);
    }

    [Fact]
    public void Huge_coordinates_fill_the_page_and_do_not_overflow()
    {
        var d = Page(5, 3);
        Fill(d, Rect(-1e20, -1e20, 1e20, 1e20));
        AssertImage(d, "#####", "#####", "#####");
    }

    [Fact]
    public void Path_with_a_non_finite_point_paints_nothing()
    {
        var d = Page(5, 3);
        Fill(d, Polygon(0, 0, 5, 0, double.NaN, 3, 0, 3));
        Fill(d, Polygon(0, 0, double.PositiveInfinity, 0, 5, 3));
        AssertImage(d, ".....", ".....", ".....");
    }

    [Fact]
    public void Tall_shape_is_rendered_in_bands_without_seams()
    {
        var d = Page(30, 300);
        Fill(d, Rect(3, 5, 27, 290));
        var a = Alpha(d);
        for (int y = 0; y < 300; y++)
        for (int x = 0; x < 30; x++)
            Assert.Equal(x is >= 3 and < 27 && y is >= 5 and < 290 ? 255 : 0, a[y, x]);
    }

    [Fact]
    public void Empty_and_degenerate_paths_paint_nothing()
    {
        var d = Page(5, 5);
        Fill(d, new PdfPath());
        Fill(d, Polygon(1, 1, 4, 1)); // zero area
        Fill(d, Rect(2, 2, 2, 4));
        Assert.Equal(0, Area(d));
    }

    [Fact]
    public void Shape_completely_outside_the_page_paints_nothing()
    {
        var d = Page(5, 5);
        Fill(d, Rect(10, 10, 20, 20));
        Fill(d, Rect(-20, -20, -10, -10));
        Assert.Equal(0, Area(d));
    }
}
