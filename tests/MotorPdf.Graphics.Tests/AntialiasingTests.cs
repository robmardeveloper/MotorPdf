using MotorPdf.Graphics.Color;
using static MotorPdf.Graphics.Tests.Pdf;
using static MotorPdf.Graphics.Tests.TestKit;

namespace MotorPdf.Graphics.Tests;

/// <summary>
/// Painting without antialiasing: every path paints whole pixels, and exactly the ones the antialiased drawing touches.
/// Each test draws the same scene on both kinds of page.
/// </summary>
public class AntialiasingTests
{
    private static PageDevice Smooth(int w, int h) => new(w, h, transparentBackground: true);

    private static PageDevice Sharp(int w, int h) => new(w, h, transparentBackground: true) { Antialiasing = false };

    /// <summary>
    /// The sharp page has only empty and full pixels, the smooth one has some in between, and the sharp page paints a
    /// pixel exactly where the smooth one has any coverage.
    /// </summary>
    private static void Whole(Action<PageDevice> draw, int w = 12, int h = 12)
    {
        var smooth = Smooth(w, h);
        var sharp = Sharp(w, h);
        draw(smooth);
        draw(sharp);
        var a = Alpha(smooth);
        var b = Alpha(sharp);
        bool partial = false;
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            partial |= a[y, x] is > 0 and < 255;
            Assert.True(b[y, x] == (a[y, x] > 0 ? 255 : 0), $"pixel {x},{y}: smooth {a[y, x]}, sharp {b[y, x]}");
        }

        Assert.True(partial, "the scene should have partly covered pixels when smoothed");
    }

    [Fact]
    public void Antialiasing_is_on_by_default()
    {
        Assert.True(Smooth(1, 1).Antialiasing);
        Assert.True(new GraphicsFactory().Antialiasing);
    }

    [Fact]
    public void A_fill_paints_whole_pixels() => Whole(d => Fill(d, Circle(6, 6, 4.3)));

    [Fact]
    public void A_stroke_paints_whole_pixels() => Whole(d => Stroke(d, Open(1.2, 1.7, 10.6, 9.3), Style(1.3, LineCap.Round)));

    [Fact]
    public void A_clip_cuts_at_whole_pixels() => Whole(d =>
    {
        d.Clip(Circle(6, 6, 4.3), FillRule.NonZero);
        Fill(d, Rect(0, 0, 12, 12));
    });

    [Fact]
    public void A_soft_mask_is_drawn_with_whole_pixels() => Whole(d =>
    {
        // A luminosity mask: a white circle over the black backdrop lets the fill through.
        var mask = new SoftMask(SoftMaskKind.Luminosity, new Rect(0, 0, 12, 12), Matrix.Identity, DeviceGray.Instance, null, null,
            m => m.FillPath(Circle(6, 6, 4.3), FillRule.NonZero, new SolidPaint(DeviceGray.Instance, [1]), Compositing.Normal, null));
        d.FillPath(Rect(0, 0, 12, 12), FillRule.NonZero, Black, Compositing.Normal, mask);
    });

    [Fact]
    public void The_edges_of_an_image_are_whole_pixels() => Whole(d =>
    {
        // Slightly turned, since an upright image lands on whole pixels either way.
        var image = new DecodedImage { Width = 2, Height = 2, Components = 1, BitsPerComponent = 8, Samples = [0, 80, 160, 240] };
        d.DrawImage(new ImageToDraw(image, DeviceGray.Instance, null, false, null, null, null, null),
            new Matrix(7.4, 0.4, 0, -6.6, 2.3, 9.1), Compositing.Normal, null);
    });

    [Fact]
    public void An_upright_image_off_the_grid_is_the_same_with_and_without_antialiasing()
    {
        var image = new DecodedImage { Width = 2, Height = 2, Components = 1, BitsPerComponent = 8, Samples = [0, 80, 160, 240] };
        var draw = new ImageToDraw(image, DeviceGray.Instance, null, false, null, null, null, null);
        var smooth = Smooth(12, 12);
        var sharp = Sharp(12, 12);
        smooth.DrawImage(draw, new Matrix(7.4, 0, 0, -6.6, 2.3, 9.1), Compositing.Normal, null);
        sharp.DrawImage(draw, new Matrix(7.4, 0, 0, -6.6, 2.3, 9.1), Compositing.Normal, null);
        Assert.Equal(smooth.GetRgba(), sharp.GetRgba());
    }

    [Fact]
    public void A_smoothed_stencil_mask_is_whole_pixels_inside_too()
    {
        // A 1-bit checkerboard enlarged with /Interpolate: the bilinear blend between its squares is cut at half.
        var stencil = new DecodedImage { Width = 2, Height = 2, Components = 1, BitsPerComponent = 1, Samples = [0b0100_0000, 0b1000_0000] };
        var draw = new ImageToDraw(stencil, null, null, true, Black, null, null, null);
        var smooth = Smooth(8, 8);
        var sharp = Sharp(8, 8);
        smooth.DrawImage(draw, new Matrix(8, 0, 0, -8, 0, 8), Compositing.Normal, null);
        sharp.DrawImage(draw, new Matrix(8, 0, 0, -8, 0, 8), Compositing.Normal, null);
        var a = Alpha(smooth);
        var b = Alpha(sharp);
        Assert.Contains(a.Cast<byte>(), v => v is > 0 and < 255);
        for (int y = 0; y < 8; y++)
        for (int x = 0; x < 8; x++)
            Assert.Equal(a[y, x] >= 128 ? 255 : 0, b[y, x]);
    }

    [Fact]
    public void A_tiling_pattern_draws_its_cell_with_whole_pixels()
    {
        // Each cell holds a square that does not sit on pixel borders, so its own edges would be smoothed.
        var cell = new TilingPaint(new Rect(0, 0, 4, 4), 4, 4, Matrix.Identity, (device, m) =>
        {
            var (ax, ay) = m.Transform(0.6, 0.6);
            var (bx, by) = m.Transform(2.7, 2.7);
            device.FillPath(Rect(ax, ay, bx, by), FillRule.NonZero, Black, Compositing.Normal, null);
        }, null);
        Whole(d => d.FillPath(Rect(0, 0, 12, 12), FillRule.NonZero, cell, Compositing.Normal, null));
    }

    [Fact]
    public void A_mesh_with_AntiAlias_has_hard_edges()
    {
        // A white triangle over the lower-left half of a 10 x 10 square, with its outer edge smoothed by /AntiAlias.
        byte[] data = [0, 0, 0, 255, 0, 10, 0, 255, 0, 0, 10, 255];
        var mesh = Stream(D(("ShadingType", I(4)), ("ColorSpace", N("DeviceGray")), ("BitsPerCoordinate", I(8)),
            ("BitsPerComponent", I(8)), ("BitsPerFlag", I(8)), ("Decode", A(I(0), I(255), I(0), I(255), I(0), I(1))),
            ("AntiAlias", PdfBoolean.True)), data);
        var shading = new GraphicsFactory().CreateShading(mesh, new FakeResolver());
        var smooth = Smooth(10, 10);
        var sharp = Sharp(10, 10);
        smooth.FillShading(shading, Matrix.Identity, Compositing.Normal, null);
        sharp.FillShading(shading, Matrix.Identity, Compositing.Normal, null);
        var a = Alpha(smooth);
        var b = Alpha(sharp);
        Assert.Contains(a.Cast<byte>(), v => v is > 0 and < 255);
        for (int y = 0; y < 10; y++)
        for (int x = 0; x < 10; x++)
            Assert.Equal(a[y, x] >= 128 ? 255 : 0, b[y, x]);
    }

    [Fact]
    public void Two_shapes_meeting_edge_to_edge_leave_no_seam()
    {
        // Two halves of a square split along a diagonal: smoothed, the shared edge lets the white page show through.
        static PageDevice Halves(PageDevice d)
        {
            Fill(d, Polygon(0, 0, 10, 0, 0, 10));
            Fill(d, Polygon(10, 0, 10, 10, 0, 10));
            return d;
        }

        var smooth = Alpha(Halves(Smooth(10, 10)));
        var sharp = Alpha(Halves(Sharp(10, 10)));
        Assert.Contains(smooth.Cast<byte>(), v => v < 255);
        Assert.All(sharp.Cast<byte>(), v => Assert.Equal(255, v));
    }
}
