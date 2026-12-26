using MotorPdf.Graphics.Color;
using static MotorPdf.Graphics.Tests.TestKit;

namespace MotorPdf.Graphics.Tests;

public class ClipTests
{
    [Fact]
    public void Rectangle_clip_on_pixel_borders_limits_painting()
    {
        var d = Page(6, 5);
        d.Clip(Rect(1, 1, 4, 3), FillRule.NonZero);
        Fill(d, Rect(0, 0, 6, 5));
        AssertImage(d,
            "......",
            ".###..",
            ".###..",
            "......",
            "......");
    }

    [Fact]
    public void An_upright_rectangle_clip_on_half_pixels_takes_the_whole_pixels_it_touches()
    {
        var d = Page(6, 3);
        d.Clip(Rect(0.5, 0, 3.5, 3), FillRule.NonZero);
        Fill(d, Rect(0, 0, 6, 3));
        AssertImage(d, "####..", "####..", "####..");
    }

    [Fact]
    public void An_edge_just_short_of_a_pixel_border_lets_the_column_in_whole()
    {
        var d = Page(6, 1);
        d.Clip(Rect(0.98, 0, 3, 1), FillRule.NonZero);
        Fill(d, Rect(0, 0, 6, 1));
        AssertImage(d, "###...");
    }

    [Fact]
    public void An_edge_less_than_a_seventeenth_of_a_pixel_past_a_border_is_dropped()
    {
        // 3.05 floors to 51/17 = 3 on the grid and adds nothing, 3.06 floors to 52/17 and takes column 3.
        var d = Page(6, 1);
        d.Clip(Rect(1, 0, 3.05, 1), FillRule.NonZero);
        Fill(d, Rect(0, 0, 6, 1));
        AssertImage(d, ".##...");

        d = Page(6, 1);
        d.Clip(Rect(1, 0, 3.06, 1), FillRule.NonZero);
        Fill(d, Rect(0, 0, 6, 1));
        AssertImage(d, ".###..");
    }

    [Fact]
    public void Down_the_page_the_grid_is_a_fifteenth_of_a_pixel()
    {
        // 2.06 floors to 30/15 = 2 and adds nothing, 2.07 floors to 31/15 and takes row 2.
        var d = Page(1, 4);
        d.Clip(Rect(0, 1, 1, 2.06), FillRule.NonZero);
        Fill(d, Rect(0, 0, 1, 4));
        AssertImage(d, ".", "#", ".", ".");

        d = Page(1, 4);
        d.Clip(Rect(0, 1, 1, 2.07), FillRule.NonZero);
        Fill(d, Rect(0, 0, 1, 4));
        AssertImage(d, ".", "#", "#", ".");
    }

    [Fact]
    public void A_rectangle_turned_a_quarter_turn_takes_the_same_shortcut()
    {
        // The corners of "re" after a 90 degree turn: same rectangle, other starting corner and order.
        var d = Page(5, 3);
        d.Clip(Polygon(3.5, 0.5, 3.5, 2.5, 0.5, 2.5, 0.5, 0.5), FillRule.NonZero);
        Fill(d, Rect(0, 0, 5, 3));
        AssertImage(d, "####.", "####.", "####.");
    }

    [Fact]
    public void A_side_slanted_by_less_than_a_grid_step_still_counts_as_upright()
    {
        // 3.01 and 3 land on the same column of the grid, so the right side is vertical there.
        var d = Page(4, 2);
        d.Clip(Polygon(1, 0, 3, 0, 3.01, 2, 1, 2), FillRule.NonZero);
        Fill(d, Rect(0, 0, 4, 2));
        AssertImage(d, ".##.", ".##.");
    }

    [Fact]
    public void A_rectangle_turned_45_degrees_keeps_a_smoothed_clip()
    {
        var d = Page(6, 6);
        d.Clip(Polygon(3, 0, 6, 3, 3, 6, 0, 3), FillRule.NonZero);
        Fill(d, Rect(0, 0, 6, 6));
        var a = Alpha(d);
        Assert.InRange(a[0, 2], 1, 254); // the diagonal crosses this pixel
        Assert.InRange(a[2, 0], 1, 254);
        Assert.Equal(255, a[3, 3]);
    }

    [Fact]
    public void A_rectangle_that_is_filled_keeps_its_smoothed_edges()
    {
        var d = Page(6, 1);
        Fill(d, Rect(0.5, 0, 3.5, 1));
        AssertImage(d, "+##+..");
    }

    [Fact]
    public void An_even_odd_rectangle_clip_takes_the_same_shortcut()
    {
        var d = Page(6, 3);
        d.Clip(Rect(0.5, 0, 3.5, 3), FillRule.EvenOdd);
        Fill(d, Rect(0, 0, 6, 3));
        AssertImage(d, "####..", "####..", "####..");
    }

    [Fact]
    public void Clip_and_shape_edges_in_the_same_pixel_multiply()
    {
        var d = Page(3, 1);
        // A fifth corner in the middle of the left side: the same area, but not a rectangle, so the clip is smoothed.
        d.Clip(Polygon(0, 0, 1.5, 0, 1.5, 1, 0, 1, 0, 0.5), FillRule.NonZero);
        Fill(d, Rect(1.5, 0, 3, 1).WithMove(Rect(0.5, 0, 1.5, 1))); // only the second rectangle meets the clip
        var a = Alpha(d);
        Assert.InRange(a[0, 0], 125, 130); // shape half, clip full
        Assert.InRange(a[0, 1], 125, 130); // shape full (the two rectangles meet at 1.5 without a seam), clip half
        Assert.Equal(0, a[0, 2]);          // outside the clip
    }

    [Fact]
    public void Save_and_restore_bring_back_the_previous_clip()
    {
        var d = Page(4, 2);
        d.SaveState();
        d.Clip(Rect(0, 0, 1, 2), FillRule.NonZero);
        d.RestoreState();
        Fill(d, Rect(0, 0, 4, 2));
        AssertImage(d, "####", "####");
    }

    [Fact]
    public void Nested_clips_intersect()
    {
        var d = Page(6, 6);
        d.Clip(Rect(0, 0, 4, 4), FillRule.NonZero);
        d.SaveState();
        d.Clip(Circle(4, 4, 2.5), FillRule.NonZero); // not a rectangle: takes the coverage path
        d.Clip(Rect(2, 2, 6, 6), FillRule.NonZero);
        Fill(d, Rect(0, 0, 6, 6));
        AssertImage(d,
            "......",
            "......",
            "..?#..",
            "..##..",
            "......",
            "......");
    }

    [Fact]
    public void Even_odd_clip_leaves_the_hole_unpainted()
    {
        var path = Rect(0, 0, 6, 6);
        Rect(2, 2, 4, 4).WriteTo(path, Matrix.Identity);
        var d = Page(6, 6);
        d.Clip(path, FillRule.EvenOdd);
        Fill(d, Rect(0, 0, 6, 6));
        AssertImage(d, "######", "######", "##..##", "##..##", "######", "######");
    }

    [Fact]
    public void Empty_clip_paints_nothing_and_stays_empty()
    {
        var d = Page(4, 4);
        d.Clip(new PdfPath(), FillRule.NonZero);
        Fill(d, Rect(0, 0, 4, 4));
        d.Clip(Rect(0, 0, 4, 4), FillRule.NonZero);
        Stroke(d, Open(0, 2, 4, 2), Style(2));
        Assert.Equal(0, Area(d));
    }

    [Fact]
    public void Clip_applies_to_strokes()
    {
        var d = Page(8, 4);
        d.Clip(Rect(2, 0, 6, 4), FillRule.NonZero);
        Stroke(d, Open(0, 2, 8, 2), Style(2));
        AssertImage(d, "........", "..####..", "..####..", "........");
    }
}

public class DeviceTests
{
    [Fact]
    public void Page_starts_white_or_transparent()
    {
        var white = new PageDevice(2, 1, transparentBackground: false).GetRgba();
        Assert.All(white, b => Assert.Equal(255, b));
        var clear = new PageDevice(2, 1, transparentBackground: true).GetRgba();
        Assert.All(clear, b => Assert.Equal(0, b));
    }

    [Fact]
    public void Colour_is_converted_with_its_space()
    {
        var d = new PageDevice(2, 1, transparentBackground: false);
        d.FillPath(Rect(0, 0, 1, 1), FillRule.NonZero, new SolidPaint(DeviceRgb.Instance, [1, 0, 0]), Compositing.Normal, null);
        d.FillPath(Rect(1, 0, 2, 1), FillRule.NonZero, new SolidPaint(DeviceCmyk.Instance, [1, 0, 0, 0]), Compositing.Normal, null);
        Assert.Equal(new byte[] { 255, 0, 0, 255, 0, 185, 242, 255 }, d.GetRgba()); // CMYK cyan: 184.54 and 241.70
    }

    [Fact]
    public void Constant_alpha_blends_with_what_is_below()
    {
        var d = new PageDevice(1, 1, transparentBackground: false);
        d.FillPath(Rect(0, 0, 1, 1), FillRule.NonZero, Black, new Compositing(0.5, BlendMode.Normal), null);
        Assert.Equal(new byte[] { 127, 127, 127, 255 }, d.GetRgba()); // 128 of black over white

        var t = new PageDevice(1, 1, transparentBackground: true);
        t.FillPath(Rect(0, 0, 1, 1), FillRule.NonZero, new SolidPaint(DeviceRgb.Instance, [0, 0, 1]), new Compositing(0.5, BlendMode.Normal), null);
        Assert.Equal(new byte[] { 0, 0, 255, 128 }, t.GetRgba()); // colour not premultiplied in the output
    }

    [Fact]
    public void Antialiased_edge_over_white_gives_grey()
    {
        var d = new PageDevice(1, 1, transparentBackground: false);
        d.FillPath(Rect(0, 0, 0.5, 1), FillRule.NonZero, Black, Compositing.Normal, null);
        var px = d.GetRgba();
        Assert.InRange(px[0], 126, 129);
        Assert.Equal(255, px[3]);
    }

    [Fact]
    public void Fully_transparent_paint_and_bad_alpha_are_handled()
    {
        var d = new PageDevice(1, 1, transparentBackground: false);
        d.FillPath(Rect(0, 0, 1, 1), FillRule.NonZero, Black, new Compositing(0, BlendMode.Normal), null);
        Assert.Equal(255, d.GetRgba()[0]);
        d.FillPath(Rect(0, 0, 1, 1), FillRule.NonZero, Black, new Compositing(double.NaN, BlendMode.Normal), null);
        Assert.Equal(0, d.GetRgba()[0]);
    }

    [Fact]
    public void Extra_restore_is_ignored()
    {
        var d = Page(2, 2);
        d.RestoreState();
        d.RestoreState();
        Fill(d, Rect(0, 0, 2, 2));
        Assert.Equal(4, Area(d));
    }

    [Fact]
    public void Factory_refuses_pages_over_the_pixel_limit()
    {
        var f = new GraphicsFactory(new DecodeLimits { MaxImagePixels = 100 });
        Assert.Throws<PdfLimitException>(() => f.CreatePage(11, 10, false));
        Assert.Equal(10, f.CreatePage(10, 10, false).Width);
    }
}

internal static class PathExtensions
{
    /// <summary>Appends another path as further subpaths.</summary>
    public static PdfPath WithMove(this PdfPath first, PdfPath second)
    {
        second.WriteTo(first, Matrix.Identity);
        return first;
    }
}
