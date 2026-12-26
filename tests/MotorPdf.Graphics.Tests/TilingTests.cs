using MotorPdf.Graphics.Color;
using static MotorPdf.Graphics.Tests.TestKit;

namespace MotorPdf.Graphics.Tests;

public class TilingTests
{
    /// <summary>A cell that fills these pattern-space rectangles with black, as Core's nested interpreter would.</summary>
    private static Action<IPageDevice, Matrix> Squares(params (double X0, double Y0, double X1, double Y1)[] boxes) =>
        (device, m) =>
        {
            foreach (var (x0, y0, x1, y1) in boxes)
            {
                var (ax, ay) = m.Transform(x0, y0);
                var (bx, by) = m.Transform(x1, y0);
                var (cx, cy) = m.Transform(x1, y1);
                var (dx, dy) = m.Transform(x0, y1);
                device.FillPath(Polygon(ax, ay, bx, by, cx, cy, dx, dy), FillRule.NonZero, Black, Compositing.Normal, null);
            }
        };

    private static TilingPaint Tiling(Rect box, double xStep, double yStep, Action<IPageDevice, Matrix> cell, Matrix? m = null) =>
        new(box, xStep, yStep, m ?? Matrix.Identity, cell, null);

    private static PageDevice Filled(int w, int h, Paint paint, double alpha = 1)
    {
        var d = Page(w, h);
        d.FillPath(Rect(0, 0, w, h), FillRule.NonZero, paint, new Compositing(alpha, BlendMode.Normal), null);
        return d;
    }

    [Fact]
    public void A_cell_repeats_at_every_step()
    {
        var d = Filled(8, 8, Tiling(new Rect(0, 0, 4, 4), 4, 4, Squares((0, 0, 2, 2))));
        AssertImage(d,
            "##..##..",
            "##..##..",
            "........",
            "........",
            "##..##..",
            "##..##..",
            "........",
            "........");
    }

    [Fact]
    public void The_pattern_matrix_moves_and_scales_the_grid()
    {
        var moved = Filled(8, 2, Tiling(new Rect(0, 0, 4, 4), 4, 4, Squares((0, 0, 2, 2)), new Matrix(1, 0, 0, 1, 1, 0)));
        AssertImage(moved, ".##..##.", ".##..##.");

        var scaled = Filled(8, 1, Tiling(new Rect(0, 0, 4, 4), 4, 4, Squares((0, 0, 1, 4)), new Matrix(2, 0, 0, 2, 0, 0)));
        AssertImage(scaled, "##......");
    }

    [Fact]
    public void Steps_wider_than_the_cell_leave_gaps()
    {
        var d = Filled(10, 1, Tiling(new Rect(0, 0, 2, 2), 5, 5, Squares((0, 0, 2, 2))));
        AssertImage(d, "##...##...");
    }

    [Fact]
    public void Cells_larger_than_the_step_overlap_their_neighbours()
    {
        // The box is 6 wide with a step of 4: each cell reaches into the next one.
        var d = Filled(8, 1, Tiling(new Rect(0, 0, 6, 1), 4, 4, Squares((1, 0, 6, 1))));
        AssertImage(d, "########");
    }

    [Fact]
    public void A_cell_that_starts_before_the_origin_wraps_around()
    {
        var d = Filled(8, 1, Tiling(new Rect(-1, 0, 3, 1), 4, 4, Squares((-1, 0, 1, 1))));
        AssertImage(d, "#..##..#");
    }

    [Fact]
    public void Negative_steps_tile_the_same_way()
    {
        var d = Filled(8, 1, Tiling(new Rect(0, 0, 4, 4), -4, -4, Squares((0, 0, 2, 2))));
        AssertImage(d, "##..##..");
    }

    [Fact]
    public void A_rotated_pattern_turns_its_stripes()
    {
        // Horizontal stripes in pattern space, y from 0 to 2 every 4. Turned 90 degrees, (u, v) goes to (-v, u).
        var d = Filled(8, 3, Tiling(new Rect(0, 0, 4, 4), 4, 4, Squares((0, 0, 4, 2)), new Matrix(0, 1, -1, 0, 0, 0)));
        AssertImage(d, "..##..##", "..##..##", "..##..##");
    }

    [Fact]
    public void Transparent_parts_of_the_cell_keep_what_is_below()
    {
        var d = Page(4, 1);
        d.FillPath(Rect(0, 0, 4, 1), FillRule.NonZero, new SolidPaint(DeviceRgb.Instance, [1, 0, 0]), Compositing.Normal, null);
        d.FillPath(Rect(0, 0, 4, 1), FillRule.NonZero, Tiling(new Rect(0, 0, 2, 1), 2, 1, Squares((0, 0, 1, 1))), Compositing.Normal, null);
        var px = d.GetRgba();
        Assert.Equal([0, 0, 0, 255], px[0..4]);
        Assert.Equal([255, 0, 0, 255], px[4..8]);
    }

    [Fact]
    public void Constant_alpha_and_clip_apply_to_patterns()
    {
        var paint = Tiling(new Rect(0, 0, 1, 1), 1, 1, Squares((0, 0, 1, 1)));
        Assert.InRange(Filled(2, 1, paint, 0.5).GetRgba()[3], 127, 128);

        var clipped = Page(4, 4);
        clipped.Clip(Rect(0, 0, 2, 4), FillRule.NonZero);
        clipped.FillPath(Rect(0, 0, 4, 4), FillRule.NonZero, paint, Compositing.Normal, null);
        Assert.Equal(8, Area(clipped), 3);
    }

    [Fact]
    public void Patterns_stroke_lines()
    {
        var d = Page(8, 4);
        var paint = Tiling(new Rect(0, 0, 4, 4), 4, 4, Squares((0, 0, 2, 4)));
        d.StrokePath(Open(0, 2, 8, 2), Matrix.Identity, Style(2), paint, Compositing.Normal, null);
        AssertImage(d, "........", "##..##..", "##..##..", "........");
    }

    [Fact]
    public void The_cell_is_drawn_once_per_page()
    {
        int calls = 0;
        var cell = Squares((0, 0, 1, 1));
        var paint = Tiling(new Rect(0, 0, 2, 2), 2, 2, (dev, m) => { calls++; cell(dev, m); });
        var d = Page(8, 8);
        d.FillPath(Rect(0, 0, 4, 4), FillRule.NonZero, paint, Compositing.Normal, null);
        int first = calls;
        d.FillPath(Rect(4, 4, 8, 8), FillRule.NonZero, paint, Compositing.Normal, null);
        Assert.Equal(first, calls);
        Assert.Equal(8, Area(d), 3); // two 4 x 4 areas, a quarter of each
    }

    [Fact]
    public void A_pattern_that_paints_with_itself_stops()
    {
        TilingPaint? self = null;
        self = Tiling(new Rect(0, 0, 2, 2), 2, 2, (dev, m) =>
        {
            Squares((0, 0, 1, 1))(dev, m);
            dev.FillPath(Rect(0, 0, 2, 2), FillRule.NonZero, self!, Compositing.Normal, null);
        });
        var d = Filled(4, 4, self);
        Assert.Equal(255, d.GetRgba()[3]);
    }

    [Fact]
    public void Patterns_that_cannot_show_paint_nothing()
    {
        var cell = Squares((0, 0, 1, 1));
        Assert.Equal(0, Area(Filled(4, 4, Tiling(new Rect(0, 0, 1, 1), 0, 1, cell))));
        Assert.Equal(0, Area(Filled(4, 4, Tiling(new Rect(0, 0, 1, 1), 1, double.NaN, cell))));
        Assert.Equal(0, Area(Filled(4, 4, Tiling(new Rect(0, 0, 1, 1), 1, 1, cell, new Matrix(0, 0, 0, 0, 0, 0)))));
    }

    [Fact]
    public void Huge_cells_are_drawn_at_a_lower_resolution()
    {
        // One step covers 100,000 device pixels each way: the tile is shrunk, the page still gets painted.
        var paint = Tiling(new Rect(0, 0, 1, 1), 1, 1, Squares((0, 0, 1, 1)), new Matrix(100000, 0, 0, 100000, 0, 0));
        Assert.Equal(16, Area(Filled(4, 4, paint)), 3);
    }

    [Fact]
    public void Many_tiny_cells_average_out()
    {
        // A step of a quarter pixel: the tile is one pixel, drawn at a larger scale.
        var d = Filled(4, 4, Tiling(new Rect(0, 0, 0.25, 0.25), 0.25, 0.25, Squares((0, 0, 0.25, 0.25))));
        Assert.Equal(16, Area(d), 3);
    }
}
