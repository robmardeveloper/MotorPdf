using System.Text;
using MotorPdf.Graphics.Color;
using static MotorPdf.Graphics.Tests.Pdf;
using static MotorPdf.Graphics.Tests.TestKit;

namespace MotorPdf.Graphics.Tests;

/// <summary>Transfer functions (10.5) and overprint simulated on the RGB page (8.6.7).</summary>
public class DeviceColourTests
{
    private static readonly GraphicsFactory Factory = new();
    private static readonly FakeResolver Resolver = new();

    private static PdfArray Nums(params double[] v) => A([.. v.Select(x => (PdfObject)R(x))]);

    /// <summary>Type 2 function from c0 to c1 over [0 1].</summary>
    private static IPdfFunction Line(double[] c0, double[] c1) =>
        Factory.CreateFunction(D(("FunctionType", I(2)), ("Domain", Nums(0, 1)), ("C0", Nums(c0)), ("C1", Nums(c1)), ("N", I(1))), Resolver);

    private static IPdfFunction Ps(string program, int inputs, int outputs) =>
        Factory.CreateFunction(Stream(D(("FunctionType", I(4)),
            ("Domain", Nums([.. Enumerable.Range(0, inputs).SelectMany(_ => new[] { 0.0, 1 })])),
            ("Range", Nums([.. Enumerable.Range(0, outputs).SelectMany(_ => new[] { 0.0, 1 })]))),
            Encoding.ASCII.GetBytes(program)), Resolver);

    private static readonly IPdfFunction Invert = Line([1], [0]);

    private static SolidPaint Gray(double v) => new(DeviceGray.Instance, [v]);
    private static SolidPaint Cmyk(double c, double m, double y, double k) => new(DeviceCmyk.Instance, [c, m, y, k]);

    private static Compositing With(bool overprint = false, int mode = 0, IPdfFunction[]? transfer = null) =>
        new(1, BlendMode.Normal, false, new DeviceColour(overprint, mode, transfer));

    private static PageDevice Preview(int w = 1, int h = 1) => new(w, h, transparentBackground: false) { SimulateOverprint = true };

    private static void Fill(IPageDevice d, Paint paint, Compositing compositing) =>
        d.FillPath(Rect(0, 0, d.Width, d.Height), FillRule.NonZero, paint, compositing, null);

    private static int[] At(PageDevice d, int x = 0, int y = 0)
    {
        var px = d.GetRgba();
        int o = (y * d.Width + x) * 4;
        return [px[o], px[o + 1], px[o + 2]];
    }

    /// <summary>What a colour looks like painted alone on white, without overprint.</summary>
    private static int[] Plain(Paint paint)
    {
        var d = new PageDevice(1, 1, transparentBackground: false);
        Fill(d, paint, Compositing.Normal);
        return At(d);
    }

    private static void Near(int[] expected, int[] actual, int tolerance = 2)
    {
        for (int i = 0; i < expected.Length; i++)
            Assert.True(Math.Abs(expected[i] - actual[i]) <= tolerance,
                $"expected {string.Join(",", expected)}, got {string.Join(",", actual)}");
    }

    // ---- Transfer functions ----

    [Fact]
    public void One_transfer_function_reshapes_every_channel_of_a_fill()
    {
        var d = Page(1, 1);
        Fill(d, Gray(0.25), With(transfer: [Invert]));
        Near([191, 191, 191], At(d));
    }

    [Fact]
    public void Four_transfer_functions_take_red_green_and_blue_in_order()
    {
        var identity = Line([0], [1]);
        var zero = Line([0], [0]);
        var d = Page(1, 1);
        Fill(d, new SolidPaint(DeviceRgb.Instance, [0.2, 0.2, 0.2]), With(transfer: [Invert, identity, zero, Invert]));
        Near([204, 51, 0], At(d));
    }

    [Fact]
    public void Transfer_applies_to_strokes_images_and_shadings()
    {
        var stroke = Page(4, 4);
        var line = new PdfPath();
        line.MoveTo(0, 2);
        line.LineTo(4, 2);
        stroke.StrokePath(line, Matrix.Identity, new StrokeStyle(4, LineCap.Butt, LineJoin.Miter, 10, [], 0), Gray(0), With(transfer: [Invert]), null);
        Near([255, 255, 255], At(stroke, 1, 1));

        var image = new PageDevice(1, 1, transparentBackground: false);
        var black = new DecodedImage { Width = 1, Height = 1, Components = 1, BitsPerComponent = 8, Samples = [64] };
        image.DrawImage(new ImageToDraw(black, DeviceGray.Instance, null, false, null, null, null, null),
            new Matrix(1, 0, 0, 1, 0, 0), With(transfer: [Invert]), null);
        Near([191, 191, 191], At(image));

        var shading = Factory.CreateShading(D(("ShadingType", I(2)), ("ColorSpace", N("DeviceGray")),
            ("Coords", Nums(0, 0, 1, 0)), ("Function", D(("FunctionType", I(2)), ("Domain", Nums(0, 1)), ("C0", Nums(0)), ("C1", Nums(0)), ("N", I(1))))), Resolver);
        var sh = new PageDevice(1, 1, transparentBackground: false);
        sh.FillShading(shading, Matrix.Identity, With(transfer: [Invert]), null);
        Near([255, 255, 255], At(sh));
    }

    [Fact]
    public void A_transfer_function_that_does_not_fit_is_left_out()
    {
        var twoInputs = Ps("{ add }", 2, 1);
        var d = Page(1, 1);
        Fill(d, Gray(0.25), With(transfer: [twoInputs]));
        Near([64, 64, 64], At(d));

        var three = Page(1, 1);
        Fill(three, Gray(0.25), With(transfer: [Invert, Invert, Invert]));
        Near([64, 64, 64], At(three));
    }

    // Transfer applies only to a fully opaque object (11.7.5.2). Anything else gets the page default, no transfer.

    [Fact]
    public void A_translucent_fill_is_not_transferred()
    {
        var d = Page(1, 1);
        d.FillPath(Rect(0, 0, 1, 1), FillRule.NonZero, Gray(0),
            new Compositing(0.5, BlendMode.Normal, false, new DeviceColour(false, 0, [Invert])), null);
        var px = d.GetRgba();
        Near([0, 0, 0, 128], [px[0], px[1], px[2], px[3]]);
    }

    [Fact]
    public void A_fill_that_blends_with_multiply_is_not_transferred()
    {
        var d = new PageDevice(1, 1, transparentBackground: false);
        Fill(d, Gray(0.25), new Compositing(1, BlendMode.Multiply, false, new DeviceColour(false, 0, [Invert])));
        Near([64, 64, 64], At(d));
    }

    [Fact]
    public void A_fill_under_a_soft_mask_is_not_transferred_even_where_the_mask_is_full()
    {
        var mask = new SoftMask(SoftMaskKind.Luminosity, new Rect(0, 0, 1, 1), Matrix.Identity, DeviceGray.Instance, null, null,
            g => Fill(g, Gray(1), Compositing.Normal));
        var d = new PageDevice(1, 1, transparentBackground: false);
        d.FillPath(Rect(0, 0, 1, 1), FillRule.NonZero, Gray(0.25), With(transfer: [Invert]), mask);
        Near([64, 64, 64], At(d));
    }

    [Fact]
    public void An_image_with_a_soft_mask_is_not_transferred_even_where_the_mask_is_full()
    {
        var d = new PageDevice(1, 1, transparentBackground: false);
        var gray = new DecodedImage { Width = 1, Height = 1, Components = 1, BitsPerComponent = 8, Samples = [64] };
        var full = new DecodedImage { Width = 1, Height = 1, Components = 1, BitsPerComponent = 8, Samples = [255] };
        d.DrawImage(new ImageToDraw(gray, DeviceGray.Instance, null, false, null, full, null, null),
            Matrix.Identity, With(transfer: [Invert]), null);
        Near([64, 64, 64], At(d));
    }

    [Fact]
    public void An_image_with_alpha_from_its_codec_is_not_transferred_and_the_same_image_without_it_is()
    {
        // JPX with SMaskInData: its alpha counts as a /SMask (8.9.5), so the object is not fully opaque.
        var withAlpha = new PageDevice(1, 1, transparentBackground: false);
        var gray = new DecodedImage { Width = 1, Height = 1, Components = 1, BitsPerComponent = 8, Samples = [64], Alpha = [255] };
        withAlpha.DrawImage(new ImageToDraw(gray, DeviceGray.Instance, null, false, null, null, null, null),
            Matrix.Identity, With(transfer: [Invert]), null);
        Near([64, 64, 64], At(withAlpha));

        var without = new PageDevice(1, 1, transparentBackground: false);
        var plain = new DecodedImage { Width = 1, Height = 1, Components = 1, BitsPerComponent = 8, Samples = [64] };
        without.DrawImage(new ImageToDraw(plain, DeviceGray.Instance, null, false, null, null, null, null),
            Matrix.Identity, With(transfer: [Invert]), null);
        Near([191, 191, 191], At(without));
    }

    [Fact]
    public void An_opaque_fill_in_a_translucent_group_is_not_transferred()
    {
        var d = new PageDevice(1, 1, transparentBackground: false);
        d.BeginGroup(new TransparencyGroup(new Rect(0, 0, 1, 1), Matrix.Identity, null, true, false,
            new Compositing(0.5, BlendMode.Normal), null));
        Fill(d, Gray(0.25), With(transfer: [Invert]));
        d.EndGroup();
        // 64 at half over white. Transferred it would be 191 at half, 223.
        Near([160, 160, 160], At(d));
    }

    [Fact]
    public void An_opaque_fill_in_an_opaque_group_is_transferred()
    {
        var d = new PageDevice(1, 1, transparentBackground: false);
        d.BeginGroup(new TransparencyGroup(new Rect(0, 0, 1, 1), Matrix.Identity, null, true, false, Compositing.Normal, null));
        Fill(d, Gray(0.25), With(transfer: [Invert]));
        d.EndGroup();
        Near([191, 191, 191], At(d));
    }

    /// <summary>A pattern whose cell fills its whole period with <paramref name="paint"/> and <paramref name="compositing"/>.</summary>
    private static TilingPaint Cell(Paint paint, Compositing compositing) =>
        new(new Rect(0, 0, 1, 1), 1, 1, Matrix.Identity, (device, m) =>
        {
            var (ax, ay) = m.Transform(0, 0);
            var (bx, by) = m.Transform(1, 1);
            device.FillPath(Rect(ax, ay, bx, by), FillRule.NonZero, paint, compositing, null);
        }, null);

    [Fact]
    public void A_pattern_with_an_opaque_cell_takes_the_transfer_of_the_object_painted_with_it()
    {
        var d = new PageDevice(1, 1, transparentBackground: false);
        Fill(d, Cell(Gray(0.25), Compositing.Normal), With(transfer: [Invert]));
        Near([191, 191, 191], At(d));
    }

    [Fact]
    public void A_pattern_whose_cell_is_translucent_is_not_transferred()
    {
        var d = new PageDevice(1, 1, transparentBackground: false);
        Fill(d, Cell(Gray(0), new Compositing(0.5, BlendMode.Normal)), With(transfer: [Invert]));
        // Black at half over white. Transferred it would be white.
        Near([128, 128, 128], At(d));
    }

    // ---- Overprint ----

    [Fact]
    public void Overprint_is_off_unless_the_device_asks_for_it()
    {
        var d = new PageDevice(1, 1, transparentBackground: false);
        Fill(d, Cmyk(0, 0, 1, 0), Compositing.Normal);
        Fill(d, Cmyk(1, 0, 0, 0), With(overprint: true, mode: 1));
        Near(Plain(Cmyk(1, 0, 0, 0)), At(d));
    }

    [Fact]
    public void Mode_1_leaves_the_inks_a_cmyk_colour_does_not_use()
    {
        var d = Preview();
        Fill(d, Cmyk(0, 0, 1, 0), Compositing.Normal);
        Fill(d, Cmyk(1, 0, 0, 0), With(overprint: true, mode: 1));
        // Cyan over yellow gives green, close to painting both inks at once.
        Near(Plain(Cmyk(1, 0, 1, 0)), At(d), 3);
    }

    [Fact]
    public void Mode_0_and_a_colour_with_every_ink_paint_as_usual()
    {
        var zero = Preview();
        Fill(zero, Cmyk(0, 0, 1, 0), Compositing.Normal);
        Fill(zero, Cmyk(1, 0, 0, 0), With(overprint: true, mode: 0));
        Near(Plain(Cmyk(1, 0, 0, 0)), At(zero));

        var full = Preview();
        Fill(full, Cmyk(0, 0, 1, 0), Compositing.Normal);
        Fill(full, Cmyk(0.5, 0.2, 0.1, 0.1), With(overprint: true, mode: 1));
        Near(Plain(Cmyk(0.5, 0.2, 0.1, 0.1)), At(full));

        var off = Preview();
        Fill(off, Cmyk(0, 0, 1, 0), Compositing.Normal);
        Fill(off, Cmyk(1, 0, 0, 0), With(overprint: false, mode: 1));
        Near(Plain(Cmyk(1, 0, 0, 0)), At(off));
    }

    [Fact]
    public void Gray_and_rgb_colours_paint_over_everything()
    {
        var d = Preview();
        Fill(d, Cmyk(0, 0, 1, 0), Compositing.Normal);
        Fill(d, Gray(0.5), With(overprint: true, mode: 1));
        Near([128, 128, 128], At(d));
    }

    [Fact]
    public void Overprint_on_bare_paper_looks_like_plain_painting()
    {
        var d = Preview();
        Fill(d, Cmyk(1, 0, 0, 0), With(overprint: true, mode: 1));
        Near(Plain(Cmyk(1, 0, 0, 0)), At(d));
    }

    [Fact]
    public void A_spot_colour_lies_over_what_is_below()
    {
        var red = new InkSpace("Separation", 1, DeviceRgb.Instance, Line([1, 1, 1], [1, 0, 0]), ["Spot"]);
        var d = Preview();
        Fill(d, Gray(0.5), Compositing.Normal);
        Fill(d, new SolidPaint(red, [1]), With(overprint: true));
        Near([128, 0, 0], At(d));

        var paper = Preview();
        Fill(paper, new SolidPaint(red, [1]), With(overprint: true));
        Near([255, 0, 0], At(paper));
    }

    [Fact]
    public void A_separation_named_after_a_process_ink_replaces_that_ink()
    {
        var cyan = new InkSpace("Separation", 1, DeviceCmyk.Instance, Line([0, 0, 0, 0], [1, 0, 0, 0]), ["Cyan"]);
        var d = Preview();
        Fill(d, Cmyk(0, 0, 1, 0), Compositing.Normal);
        Fill(d, new SolidPaint(cyan, [1]), With(overprint: true));
        Near(Plain(Cmyk(1, 0, 1, 0)), At(d), 3);
    }

    [Fact]
    public void DeviceN_replaces_its_process_inks_and_lays_its_spot_inks_over()
    {
        // Magenta and a spot ink that takes the green away: r = 1, g = 1 − spot, b = 1 − magenta.
        var space = new InkSpace("DeviceN", 2, DeviceRgb.Instance, Ps("{ 1 exch sub exch 1 exch sub 1 3 1 roll }", 2, 3), ["Magenta", "Spot"]);

        var process = Preview();
        Fill(process, Cmyk(0, 0, 1, 0), Compositing.Normal);
        Fill(process, new SolidPaint(space, [1, 0]), With(overprint: true));
        Near(Plain(Cmyk(0, 1, 1, 0)), At(process), 3);

        var spot = Preview();
        Fill(spot, Gray(0.5), Compositing.Normal);
        Fill(spot, new SolidPaint(space, [0, 1]), With(overprint: true));
        // Magenta at zero still replaces its ink, which the gray did not have much of, and the spot takes green away.
        var result = At(spot);
        Assert.True(result[1] < 10, $"green should be gone, got {string.Join(",", result)}");
        Assert.True(result[0] > 100 && result[2] > 100, $"red and blue should stay, got {string.Join(",", result)}");
    }

    [Fact]
    public void Separation_all_and_none_do_not_overprint()
    {
        var all = new InkSpace("Separation", 1, DeviceGray.Instance, Line([1], [0]), ["All"]);
        var d = Preview();
        Fill(d, Cmyk(0, 0, 1, 0), Compositing.Normal);
        Fill(d, new SolidPaint(all, [1]), With(overprint: true));
        Near([0, 0, 0], At(d));
    }

    [Fact]
    public void An_image_in_a_spot_colour_lies_over_what_is_below()
    {
        var red = new InkSpace("Separation", 1, DeviceRgb.Instance, Line([1, 1, 1], [1, 0, 0]), ["Spot"]);
        var d = Preview();
        Fill(d, Gray(0.5), Compositing.Normal);
        var full = new DecodedImage { Width = 1, Height = 1, Components = 1, BitsPerComponent = 8, Samples = [255] };
        d.DrawImage(new ImageToDraw(full, red, null, false, null, null, null, null), new Matrix(1, 0, 0, 1, 0, 0), With(overprint: true), null);
        Near([128, 0, 0], At(d));
    }

    [Fact]
    public void Overprint_inside_an_isolated_group_starts_from_bare_paper()
    {
        var d = Preview();
        Fill(d, Cmyk(0, 0, 1, 0), Compositing.Normal);
        d.BeginGroup(new TransparencyGroup(new Rect(0, 0, 1, 1), Matrix.Identity, null, true, false, Compositing.Normal, null));
        Fill(d, Cmyk(1, 0, 0, 0), With(overprint: true, mode: 1));
        d.EndGroup();
        Near(Plain(Cmyk(1, 0, 0, 0)), At(d));
    }

    // ---- Overprint inside a CMYK group, where the inks of the backdrop are known ----

    /// <summary>DeviceN with Cyan, Yellow and Black, drawn in CMYK.</summary>
    private static readonly InkSpace CyanYellowBlack =
        new("DeviceN", 3, DeviceCmyk.Instance, Ps("{ 0 3 1 roll }", 3, 4), ["Cyan", "Yellow", "Black"]);

    private static TransparencyGroup CmykGroup() =>
        new(new Rect(0, 0, 1, 1), Matrix.Identity, DeviceCmyk.Instance, true, false, Compositing.Normal, null);

    private static Compositing Multiply(double alpha) =>
        new(alpha, BlendMode.Multiply, false, new DeviceColour(true, 1, null));

    [Fact]
    public void In_a_cmyk_group_a_devicen_colour_replaces_the_black_below_with_its_zero()
    {
        // GWG 19.0c: cyan at 100 and black at 0 over black. The black channel is named, so its 0 wins.
        var d = Preview();
        d.BeginGroup(CmykGroup());
        Fill(d, Cmyk(0, 0, 0, 1), Compositing.Normal);
        Fill(d, new SolidPaint(CyanYellowBlack, [1, 0, 0]), With(overprint: true, mode: 1));
        d.EndGroup();
        Near(Plain(Cmyk(1, 0, 0, 0)), At(d));
    }

    [Fact]
    public void In_a_cmyk_group_black_that_overprints_yellow_with_multiply_looks_as_without_simulation()
    {
        // GWG 16.8 inner shadow: the black only touches its own ink, which is what Multiply does to yellow anyway.
        int[] Draw(PageDevice d)
        {
            d.BeginGroup(CmykGroup());
            Fill(d, Cmyk(0, 0, 1, 0), Compositing.Normal);
            Fill(d, Cmyk(0, 0, 0, 1), Multiply(0.75));
            d.EndGroup();
            return At(d);
        }
        Near(Draw(new PageDevice(1, 1, transparentBackground: false)), Draw(Preview()));
    }

    [Fact]
    public void Without_a_cmyk_group_overprint_still_guesses_the_inks_from_the_rgb_below()
    {
        // The same two cases on the RGB page keep the pixels they had before the CMYK group learnt its inks.
        var devicen = Preview();
        Fill(devicen, Cmyk(0, 0, 0, 1), Compositing.Normal);
        Fill(devicen, new SolidPaint(CyanYellowBlack, [1, 0, 0]), With(overprint: true, mode: 1));
        Assert.Equal([0, 135, 206], At(devicen));

        var multiply = Preview();
        Fill(multiply, Cmyk(0, 0, 1, 0), Compositing.Normal);
        Fill(multiply, Cmyk(0, 0, 0, 1), Multiply(0.75));
        Assert.Equal([92, 84, 15], At(multiply));
    }

    // ---- Images that carry process inks ----

    /// <summary>DeviceN with only Cyan, drawn in CMYK.</summary>
    private static readonly InkSpace OnlyCyan =
        new("DeviceN", 1, DeviceCmyk.Instance, Ps("{ 0 0 0 }", 1, 4), ["Cyan"]);

    private static void Draw(PageDevice d, IColorSpace space, params byte[] samples) =>
        d.DrawImage(new ImageToDraw(new DecodedImage { Width = 1, Height = 1, Components = space.Components, BitsPerComponent = 8, Samples = samples },
            space, null, false, null, null, null, null), new Matrix(1, 0, 0, 1, 0, 0), With(overprint: true, mode: 1), null);

    [Fact]
    public void An_indexed_image_over_a_process_ink_keeps_the_inks_it_does_not_name()
    {
        // GWG 19.0b: an Indexed image over DeviceN Cyan, on black. Only cyan changes, so the result is cyan plus black.
        var d = Preview();
        d.BeginGroup(CmykGroup());
        Fill(d, Cmyk(0, 0, 0, 1), Compositing.Normal);
        Draw(d, new IndexedSpace(OnlyCyan, 0, [255]), 0);
        d.EndGroup();
        Near(Plain(Cmyk(1, 0, 0, 1)), At(d), 3);

        // On the RGB page the black below is guessed back from its RGB, but the image still does not cover it.
        var page = Preview();
        Fill(page, Cmyk(0, 0, 0, 1), Compositing.Normal);
        Draw(page, new IndexedSpace(OnlyCyan, 0, [255]), 0);
        var cyan = Plain(Cmyk(1, 0, 0, 0));
        var result = At(page);
        Assert.True(result[1] < cyan[1] - 50 && result[2] < cyan[2] - 50, $"cyan alone is {string.Join(",", cyan)}, got {string.Join(",", result)}");
    }

    [Fact]
    public void An_indexed_fill_overprints_like_its_base_space()
    {
        var d = Preview();
        d.BeginGroup(CmykGroup());
        Fill(d, Cmyk(0, 0, 0, 1), Compositing.Normal);
        Fill(d, new SolidPaint(new IndexedSpace(OnlyCyan, 0, [255]), [0]), With(overprint: true, mode: 1));
        d.EndGroup();
        Near(Plain(Cmyk(1, 0, 0, 1)), At(d), 3);
    }

    [Fact]
    public void In_a_cmyk_group_a_devicen_image_replaces_the_inks_it_names()
    {
        // GWG 19.0d: cyan 100, yellow and black at 0, over black. The named black goes to 0 on every pixel.
        var d = Preview();
        d.BeginGroup(CmykGroup());
        Fill(d, Cmyk(0, 0, 0, 1), Compositing.Normal);
        Draw(d, CyanYellowBlack, 255, 0, 0);
        d.EndGroup();
        Near(Plain(Cmyk(1, 0, 0, 0)), At(d));
    }

    [Fact]
    public void An_indexed_image_in_a_spot_colour_lies_over_what_is_below()
    {
        var red = new InkSpace("Separation", 1, DeviceRgb.Instance, Line([1, 1, 1], [1, 0, 0]), ["Spot"]);
        var d = Preview();
        Fill(d, Gray(0.5), Compositing.Normal);
        Draw(d, new IndexedSpace(red, 0, [255]), 0);
        Near([128, 0, 0], At(d));
    }

    [Fact]
    public void A_devicen_image_with_the_four_process_inks_paints_as_usual()
    {
        var all = new InkSpace("DeviceN", 4, DeviceCmyk.Instance, Ps("{ }", 4, 4), ["Cyan", "Magenta", "Yellow", "Black"]);
        var d = Preview();
        Fill(d, Cmyk(0, 0, 1, 0), Compositing.Normal);
        Draw(d, all, 255, 0, 0, 0);
        Near(Plain(Cmyk(1, 0, 0, 0)), At(d));
    }
}
