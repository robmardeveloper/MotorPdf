using MotorPdf.Graphics.Color;
using static MotorPdf.Graphics.Tests.Pdf;
using static MotorPdf.Graphics.Tests.TestKit;

namespace MotorPdf.Graphics.Tests;

public class TransparencyTests
{
    private static SolidPaint Rgb(double r, double g, double b) => new(DeviceRgb.Instance, [r, g, b]);
    private static SolidPaint Gray(double v) => new(DeviceGray.Instance, [v]);

    private static void Paint(IPageDevice d, PdfPath path, Paint paint, double alpha = 1, BlendMode mode = BlendMode.Normal,
        SoftMask? mask = null, bool ais = false) =>
        d.FillPath(path, FillRule.NonZero, paint, new Compositing(alpha, mode, ais), mask);

    /// <summary>Not premultiplied, as GetRgba gives it.</summary>
    private static int[] At(PageDevice d, int x, int y)
    {
        var px = d.GetRgba();
        int o = (y * d.Width + x) * 4;
        return [px[o], px[o + 1], px[o + 2], px[o + 3]];
    }

    private static void Near(int[] expected, int[] actual, int tolerance = 2)
    {
        for (int i = 0; i < expected.Length; i++)
            Assert.True(Math.Abs(expected[i] - actual[i]) <= tolerance,
                $"expected {string.Join(",", expected)}, got {string.Join(",", actual)}");
    }

    private static TransparencyGroup Group(bool isolated = false, bool knockout = false, double alpha = 1,
        BlendMode mode = BlendMode.Normal, SoftMask? mask = null, bool ais = false) =>
        new(new Rect(0, 0, 4, 4), Matrix.Identity, null, isolated, knockout, new Compositing(alpha, mode, ais), mask);

    private static SoftMask Mask(SoftMaskKind kind, Action<IPageDevice> draw, double[]? backdrop = null, IPdfFunction? transfer = null) =>
        new(kind, new Rect(0, 0, 4, 4), Matrix.Identity, DeviceGray.Instance, backdrop, transfer, draw);

    // ---- Blend modes ----

    /// <summary>Gray backdrop 0.25 under a gray source, worked out by hand from 11.3.5.</summary>
    [Theory]
    [InlineData(nameof(BlendMode.Normal), 0.75, 0.75)]
    [InlineData(nameof(BlendMode.Multiply), 0.75, 0.1875)]
    [InlineData(nameof(BlendMode.Screen), 0.75, 0.8125)]
    [InlineData(nameof(BlendMode.Overlay), 0.75, 0.375)]
    [InlineData(nameof(BlendMode.Darken), 0.75, 0.25)]
    [InlineData(nameof(BlendMode.Lighten), 0.75, 0.75)]
    [InlineData(nameof(BlendMode.ColorDodge), 0.5, 0.5)]
    [InlineData(nameof(BlendMode.ColorBurn), 0.9, 0.1667)]
    [InlineData(nameof(BlendMode.HardLight), 0.75, 0.625)]
    [InlineData(nameof(BlendMode.SoftLight), 0.75, 0.375)]
    [InlineData(nameof(BlendMode.Difference), 0.75, 0.5)]
    [InlineData(nameof(BlendMode.Exclusion), 0.75, 0.625)]
    public void Separable_modes_follow_their_formulas(string mode, double source, double expected)
    {
        var d = Page(1, 1);
        Paint(d, Rect(0, 0, 1, 1), Gray(0.25));
        Paint(d, Rect(0, 0, 1, 1), Gray(source), mode: Enum.Parse<BlendMode>(mode));
        int v = (int)Math.Round(expected * 255);
        Near([v, v, v, 255], At(d, 0, 0), 3);
    }

    [Theory]
    [InlineData(nameof(BlendMode.Luminosity), 1, 0, 0, 0.5, 0.5, 0.5, 255, 73, 73)] // red given the luminosity of mid gray
    [InlineData(nameof(BlendMode.Color), 0.5, 0.5, 0.5, 1, 0, 0, 255, 73, 73)] // the same, seen from the other side
    [InlineData(nameof(BlendMode.Hue), 0.5, 0.5, 0.5, 1, 0, 0, 128, 128, 128)] // a gray backdrop has no saturation to keep
    [InlineData(nameof(BlendMode.Saturation), 1, 0, 0, 0.5, 0.5, 0.5, 77, 77, 77)] // gray takes red's saturation away
    public void Non_separable_modes_work_on_the_whole_colour(string mode, double br, double bg, double bb,
        double sr, double sg, double sb, int r, int g, int b)
    {
        var d = Page(1, 1);
        Paint(d, Rect(0, 0, 1, 1), Rgb(br, bg, bb));
        Paint(d, Rect(0, 0, 1, 1), Rgb(sr, sg, sb), mode: Enum.Parse<BlendMode>(mode));
        Near([r, g, b, 255], At(d, 0, 0), 3);
    }

    [Fact]
    public void Blending_with_nothing_below_gives_the_source()
    {
        var d = Page(1, 1);
        Paint(d, Rect(0, 0, 1, 1), Rgb(0.2, 0.4, 0.6), mode: BlendMode.Difference);
        Near([51, 102, 153, 255], At(d, 0, 0));
    }

    [Fact]
    public void Blend_modes_mix_with_partial_alpha_and_coverage()
    {
        // Multiply at 50 %: half of white over red, half of white·red = red. The result is red.
        var d = Page(2, 1);
        Paint(d, Rect(0, 0, 2, 1), Rgb(1, 0, 0));
        Paint(d, Rect(0, 0, 2, 1), Gray(1), alpha: 0.5, mode: BlendMode.Multiply);
        Near([255, 0, 0, 255], At(d, 0, 0));
        // Screen with black does nothing, and with half coverage still nothing.
        Paint(d, Rect(0, 0, 1.5, 1), Gray(0), mode: BlendMode.Screen);
        Near([255, 0, 0, 255], At(d, 1, 0));
    }

    // ---- Soft masks ----

    [Fact]
    public void A_luminosity_mask_lets_through_where_its_group_is_light()
    {
        var mask = Mask(SoftMaskKind.Luminosity, g => Paint(g, Rect(0, 0, 2, 4), Gray(1)));
        var d = Page(4, 1);
        Paint(d, Rect(0, 0, 4, 1), Gray(0), mask: mask);
        AssertImage(d, "##..");
    }

    [Fact]
    public void The_backdrop_colour_fills_the_mask_where_the_group_paints_nothing()
    {
        var mask = Mask(SoftMaskKind.Luminosity, g => Paint(g, Rect(0, 0, 2, 4), Gray(0)), backdrop: [1]);
        var d = Page(4, 1);
        Paint(d, Rect(0, 0, 4, 1), Gray(0), mask: mask);
        AssertImage(d, "..##");
    }

    [Fact]
    public void The_transfer_function_reshapes_the_mask()
    {
        var invert = new GraphicsFactory().CreateFunction(
            D(("FunctionType", I(2)), ("Domain", A(I(0), I(1))), ("C0", A(I(1))), ("C1", A(I(0))), ("N", I(1))), new FakeResolver());
        var mask = Mask(SoftMaskKind.Luminosity, g => Paint(g, Rect(0, 0, 2, 4), Gray(1)), transfer: invert);
        var d = Page(4, 1);
        Paint(d, Rect(0, 0, 4, 1), Gray(0), mask: mask);
        AssertImage(d, "..##");
    }

    [Fact]
    public void An_alpha_mask_uses_the_coverage_of_its_group()
    {
        var mask = Mask(SoftMaskKind.Alpha, g => Paint(g, Rect(0, 0, 3, 4), Gray(0), alpha: 0.5));
        var d = Page(4, 1);
        Paint(d, Rect(0, 0, 4, 1), Gray(0), mask: mask);
        AssertImage(d, "+++.");
    }

    [Fact]
    public void Masks_apply_to_strokes_images_and_shadings()
    {
        var mask = Mask(SoftMaskKind.Luminosity, g => Paint(g, Rect(0, 0, 2, 4), Gray(1)));
        var stroke = Page(4, 2);
        stroke.StrokePath(Open(0, 1, 4, 1), Matrix.Identity, Style(2), Black, Compositing.Normal, mask);
        AssertImage(stroke, "##..", "##..");

        var image = Page(4, 1);
        var black = new DecodedImage { Width = 1, Height = 1, Components = 1, BitsPerComponent = 8, Samples = [0] };
        image.DrawImage(new ImageToDraw(black, DeviceGray.Instance, null, false, null, null, null, null),
            new Matrix(4, 0, 0, 1, 0, 0), Compositing.Normal, mask);
        AssertImage(image, "##..");
    }

    [Fact]
    public void Each_mask_is_drawn_once()
    {
        int calls = 0;
        var mask = Mask(SoftMaskKind.Luminosity, g => { calls++; Paint(g, Rect(0, 0, 4, 4), Gray(1)); });
        var d = Page(4, 1);
        Paint(d, Rect(0, 0, 1, 1), Gray(0), mask: mask);
        Paint(d, Rect(2, 0, 3, 1), Gray(0), mask: mask);
        Assert.Equal(1, calls);
    }

    [Fact]
    public void A_mask_drawn_with_itself_stops()
    {
        SoftMask? self = null;
        self = Mask(SoftMaskKind.Luminosity, g => Paint(g, Rect(0, 0, 4, 4), Gray(1), mask: self));
        var d = Page(2, 1);
        Paint(d, Rect(0, 0, 2, 1), Gray(0), mask: self);
        Assert.Equal(255, At(d, 0, 0)[3]);
    }

    // ---- Groups ----

    [Fact]
    public void Group_opacity_applies_to_the_group_as_a_whole()
    {
        // Two overlapping black squares in a group at 50 %: the overlap is no darker than the rest.
        var d = Page(3, 1);
        d.BeginGroup(Group(isolated: true, alpha: 0.5));
        Paint(d, Rect(0, 0, 2, 1), Black);
        Paint(d, Rect(1, 0, 3, 1), Black);
        d.EndGroup();
        AssertImage(d, "+++");

        // Painted one by one at 50 %, the overlap builds up to 75 %.
        var loose = Page(3, 1);
        Paint(loose, Rect(0, 0, 2, 1), Black, alpha: 0.5);
        Paint(loose, Rect(1, 0, 3, 1), Black, alpha: 0.5);
        AssertImage(loose, "+?+");
        Assert.InRange(Alpha(loose)[0, 1], 189, 193);
    }

    [Fact]
    public void An_isolated_group_blends_with_nothing_below()
    {
        var isolated = Page(1, 1);
        Paint(isolated, Rect(0, 0, 1, 1), Rgb(1, 0, 0));
        isolated.BeginGroup(Group(isolated: true));
        Paint(isolated, Rect(0, 0, 1, 1), Gray(0.5), mode: BlendMode.Multiply);
        isolated.EndGroup();
        Near([128, 128, 128, 255], At(isolated, 0, 0));

        var open = Page(1, 1);
        Paint(open, Rect(0, 0, 1, 1), Rgb(1, 0, 0));
        open.BeginGroup(Group(isolated: false));
        Paint(open, Rect(0, 0, 1, 1), Gray(0.5), mode: BlendMode.Multiply);
        open.EndGroup();
        Near([128, 0, 0, 255], At(open, 0, 0));
    }

    [Fact]
    public void A_gray_group_blends_in_gray()
    {
        static TransparencyGroup GrayGroup(bool isolated) =>
            new(new Rect(0, 0, 4, 4), Matrix.Identity, DeviceGray.Instance, isolated, false, new Compositing(1, BlendMode.Normal), null);

        // Red reaches the page as its gray, 0.3 of white.
        var plain = Page(1, 1);
        plain.BeginGroup(GrayGroup(isolated: true));
        Paint(plain, Rect(0, 0, 1, 1), Rgb(1, 0, 0));
        plain.EndGroup();
        Near([77, 77, 77, 255], At(plain, 0, 0));

        // Blending happens between grays: red times green is 0.3 · 0.59 there, not black as in RGB.
        var blend = Page(1, 1);
        blend.BeginGroup(GrayGroup(isolated: true));
        Paint(blend, Rect(0, 0, 1, 1), Rgb(1, 0, 0));
        Paint(blend, Rect(0, 0, 1, 1), Rgb(0, 1, 0), mode: BlendMode.Multiply);
        blend.EndGroup();
        Near([45, 45, 45, 255], At(blend, 0, 0));

        // A non-isolated gray group over red, painting half-transparent blue: the backdrop counts as its gray too,
        // and only the group's own contribution reaches the page.
        var open = Page(1, 1);
        Paint(open, Rect(0, 0, 1, 1), Rgb(1, 0, 0));
        open.BeginGroup(GrayGroup(isolated: false));
        Paint(open, Rect(0, 0, 1, 1), Rgb(0, 0, 1), alpha: 0.5);
        open.EndGroup();
        // Blue's gray is 0.11 (28); half of it over the red page.
        Near([(255 + 28) / 2, 14, 14, 255], At(open, 0, 0));

        // Without a colour space nothing changes.
        var none = Page(1, 1);
        none.BeginGroup(Group(isolated: true));
        Paint(none, Rect(0, 0, 1, 1), Rgb(1, 0, 0));
        none.EndGroup();
        Near([255, 0, 0, 255], At(none, 0, 0));
    }

    private static SolidPaint Cmyk(double c, double m, double y, double k) => new(DeviceCmyk.Instance, [c, m, y, k]);

    /// <summary>What DeviceCMYK shows for these inks, opaque.</summary>
    private static int[] Shown(double c, double m, double y, double k)
    {
        var rgb = new double[3];
        DeviceCmyk.Instance.ToRgb([c, m, y, k], rgb);
        return [(int)Math.Round(rgb[0] * 255), (int)Math.Round(rgb[1] * 255), (int)Math.Round(rgb[2] * 255), 255];
    }

    private static TransparencyGroup CmykGroup(bool isolated, bool knockout = false) =>
        new(new Rect(0, 0, 4, 4), Matrix.Identity, DeviceCmyk.Instance, isolated, knockout, new Compositing(1, BlendMode.Normal), null);

    [Fact]
    public void A_cmyk_group_blends_the_inks()
    {
        // Cyan times magenta is the ink pair: full cyan and full magenta, not the product of their RGB.
        var d = Page(1, 1);
        d.BeginGroup(CmykGroup(isolated: true));
        Paint(d, Rect(0, 0, 1, 1), Cmyk(1, 0, 0, 0));
        Paint(d, Rect(0, 0, 1, 1), Cmyk(0, 1, 0, 0), mode: BlendMode.Multiply);
        d.EndGroup();
        Near(Shown(1, 1, 0, 0), At(d, 0, 0));

        var rgbGroup = Page(1, 1);
        rgbGroup.BeginGroup(Group(isolated: true));
        Paint(rgbGroup, Rect(0, 0, 1, 1), Cmyk(1, 0, 0, 0));
        Paint(rgbGroup, Rect(0, 0, 1, 1), Cmyk(0, 1, 0, 0), mode: BlendMode.Multiply);
        rgbGroup.EndGroup();
        var inRgb = At(rgbGroup, 0, 0);
        Assert.True(inRgb.Zip(Shown(1, 1, 0, 0)).Sum(p => Math.Abs(p.First - p.Second)) > 10,
            $"the RGB group should differ: {string.Join(",", inRgb)}");

        // Half-transparent black over yellow mixes the inks halfway: half yellow and half black.
        var half = Page(1, 1);
        half.BeginGroup(CmykGroup(isolated: true));
        Paint(half, Rect(0, 0, 1, 1), Cmyk(0, 0, 1, 0));
        Paint(half, Rect(0, 0, 1, 1), Cmyk(0, 0, 0, 1), alpha: 0.5);
        half.EndGroup();
        Near(Shown(0, 0, 0.5, 0.5), At(half, 0, 0), 3);
    }

    [Fact]
    public void A_cmyk_group_takes_other_colours_as_the_inks_that_show_them()
    {
        // An RGB colour the inks can make arrives unchanged.
        var inside = Shown(0.2, 0.5, 0.1, 0.1);
        var d = Page(1, 1);
        d.BeginGroup(CmykGroup(isolated: true));
        Paint(d, Rect(0, 0, 1, 1), Rgb(inside[0] / 255.0, inside[1] / 255.0, inside[2] / 255.0));
        d.EndGroup();
        Near(inside, At(d, 0, 0), 3);

        // Pure RGB red is outside what the inks make: it arrives as the closest ink red, duller.
        var red = Page(1, 1);
        red.BeginGroup(CmykGroup(isolated: true));
        Paint(red, Rect(0, 0, 1, 1), Rgb(1, 0, 0));
        red.EndGroup();
        var got = At(red, 0, 0);
        Assert.True(got[0] > 200 && got[1] < 80 && got[2] < 80 && got != new[] { 255, 0, 0, 255 }, string.Join(",", got));
    }

    [Fact]
    public void A_non_isolated_cmyk_group_starts_from_the_backdrop_inks()
    {
        // Cyan on the page, magenta multiplied in a non-isolated CMYK group: the backdrop turns back into cyan ink.
        var d = Page(1, 1);
        Paint(d, Rect(0, 0, 1, 1), Cmyk(1, 0, 0, 0));
        d.BeginGroup(CmykGroup(isolated: false));
        Paint(d, Rect(0, 0, 1, 1), Cmyk(0, 1, 0, 0), mode: BlendMode.Multiply);
        d.EndGroup();
        Near(Shown(1, 1, 0, 0), At(d, 0, 0), 4);

        // Knockout: the second element replaces the first, both over the backdrop.
        var k = Page(1, 1);
        Paint(k, Rect(0, 0, 1, 1), Cmyk(0, 0, 1, 0));
        k.BeginGroup(CmykGroup(isolated: false, knockout: true));
        Paint(k, Rect(0, 0, 1, 1), Cmyk(1, 0, 0, 0), mode: BlendMode.Multiply);
        Paint(k, Rect(0, 0, 1, 1), Cmyk(0, 1, 0, 0), mode: BlendMode.Multiply);
        k.EndGroup();
        Near(Shown(0, 1, 1, 0), At(k, 0, 0), 4);

        // Nothing painted in the group: the page keeps its colour.
        var empty = Page(1, 1);
        Paint(empty, Rect(0, 0, 1, 1), Rgb(1, 0, 0));
        empty.BeginGroup(CmykGroup(isolated: false));
        empty.EndGroup();
        Near([255, 0, 0, 255], At(empty, 0, 0));
    }

    [Fact]
    public void A_white_group_painted_with_hue_over_a_partly_covered_ink_stays_white()
    {
        // GWG 16.2: a magenta cross and a white cross on top, each in a non-isolated group painted with Hue, on the
        // edge of a pixel. Taking the backdrop out of the white group must give white again, not a trace of magenta
        // that Hue stretches to full saturation. The result is the one of the same crosses painted without groups.
        int[] Edge(bool groups)
        {
            var d = Page(1, 1);
            d.BeginGroup(CmykGroup(isolated: true));
            Paint(d, Rect(0, 0, 1, 1), Cmyk(0.25, 0.25, 0.25, 0));
            d.BeginGroup(CmykGroup(isolated: true));
            foreach (var ink in new[] { Cmyk(0, 0.5, 0, 0), Cmyk(0, 0, 0, 0) })
            {
                if (!groups)
                {
                    Paint(d, Rect(0, 0, 0.5, 1), ink, mode: BlendMode.Hue);
                    continue;
                }

                d.BeginGroup(new(new Rect(0, 0, 4, 4), Matrix.Identity, DeviceCmyk.Instance, false, false,
                    new Compositing(1, BlendMode.Hue), null));
                Paint(d, Rect(0, 0, 0.5, 1), ink);
                d.EndGroup();
            }

            d.EndGroup();
            d.EndGroup();
            return At(d, 0, 0);
        }

        Near(Edge(groups: false), Edge(groups: true));
    }

    [Fact]
    public void A_non_isolated_group_takes_its_backdrop_out_before_compositing()
    {
        // Inside, multiply turns red into dark red. The group is then laid over red at 50 %: (0.5 + 1) / 2 = 0.75.
        var d = Page(1, 1);
        Paint(d, Rect(0, 0, 1, 1), Rgb(1, 0, 0));
        d.BeginGroup(Group(alpha: 0.5));
        Paint(d, Rect(0, 0, 1, 1), Gray(0.5), mode: BlendMode.Multiply);
        d.EndGroup();
        Near([191, 0, 0, 255], At(d, 0, 0));
    }

    [Fact]
    public void A_non_isolated_group_with_partial_alpha_keeps_the_backdrop_out_of_its_colour()
    {
        // A half-transparent blue square in a non-isolated group, over red, with the group blended by Screen.
        // The group alone is blue at 50 %, so the result is red screened by that: (1, 0, 0.5).
        var d = Page(1, 1);
        Paint(d, Rect(0, 0, 1, 1), Rgb(1, 0, 0));
        d.BeginGroup(Group(mode: BlendMode.Screen));
        Paint(d, Rect(0, 0, 1, 1), Rgb(0, 0, 1), alpha: 0.5);
        d.EndGroup();
        Near([255, 0, 128, 255], At(d, 0, 0), 3);
    }

    [Fact]
    public void A_group_can_have_its_own_blend_mode_and_mask()
    {
        var mask = Mask(SoftMaskKind.Luminosity, g => Paint(g, Rect(0, 0, 1, 4), Gray(1)));
        var d = Page(2, 1);
        Paint(d, Rect(0, 0, 2, 1), Gray(0.5));
        d.BeginGroup(Group(isolated: true, mode: BlendMode.Multiply, mask: mask));
        Paint(d, Rect(0, 0, 2, 1), Gray(0.5));
        d.EndGroup();
        Near([64, 64, 64, 255], At(d, 0, 0));
        Near([128, 128, 128, 255], At(d, 1, 0));
    }

    [Fact]
    public void In_a_knockout_group_later_shapes_replace_earlier_ones()
    {
        var d = Page(3, 1);
        d.BeginGroup(Group(isolated: true, knockout: true));
        Paint(d, Rect(0, 0, 2, 1), Black, alpha: 0.5);
        Paint(d, Rect(1, 0, 3, 1), Black, alpha: 0.5);
        d.EndGroup();
        AssertImage(d, "+++");
    }

    [Fact]
    public void A_non_isolated_knockout_group_knocks_out_to_the_backdrop()
    {
        // Over red, a blue square at 50 % and then a green one at 50 % on top: green replaces blue, red still shows.
        var d = Page(1, 1);
        Paint(d, Rect(0, 0, 1, 1), Rgb(1, 0, 0));
        d.BeginGroup(Group(knockout: true));
        Paint(d, Rect(0, 0, 1, 1), Rgb(0, 0, 1), alpha: 0.5);
        Paint(d, Rect(0, 0, 1, 1), Rgb(0, 1, 0), alpha: 0.5);
        d.EndGroup();
        Near([128, 128, 0, 255], At(d, 0, 0));
    }

    [Fact]
    public void Alpha_is_shape_changes_what_a_knockout_replaces()
    {
        // With AIS, 50 % is shape: half of the red is replaced by opaque blue. Without it, blue at 50 % replaces all of it.
        var withAis = Page(1, 1);
        withAis.BeginGroup(Group(isolated: true, knockout: true));
        Paint(withAis, Rect(0, 0, 1, 1), Rgb(1, 0, 0));
        Paint(withAis, Rect(0, 0, 1, 1), Rgb(0, 0, 1), alpha: 0.5, ais: true);
        withAis.EndGroup();
        Near([128, 0, 128, 255], At(withAis, 0, 0));

        var without = Page(1, 1);
        without.BeginGroup(Group(isolated: true, knockout: true));
        Paint(without, Rect(0, 0, 1, 1), Rgb(1, 0, 0));
        Paint(without, Rect(0, 0, 1, 1), Rgb(0, 0, 1), alpha: 0.5);
        without.EndGroup();
        Near([0, 0, 255, 128], At(without, 0, 0));
    }

    [Fact]
    public void Nested_groups_compose()
    {
        var d = Page(2, 1);
        d.BeginGroup(Group(isolated: true, alpha: 0.5));
        d.BeginGroup(Group(isolated: true, alpha: 0.5));
        Paint(d, Rect(0, 0, 1, 1), Black);
        d.EndGroup();
        Paint(d, Rect(1, 0, 2, 1), Black);
        d.EndGroup();
        Assert.InRange(Alpha(d)[0, 0], 62, 66);
        Assert.InRange(Alpha(d)[0, 1], 126, 129);
    }

    [Fact]
    public void Deep_nesting_and_unbalanced_calls_do_not_break_the_page()
    {
        var d = Page(1, 1);
        d.EndGroup(); // more ends than begins: ignored
        for (int i = 0; i < 40; i++) d.BeginGroup(Group(isolated: true, alpha: 0.99));
        Paint(d, Rect(0, 0, 1, 1), Black);
        // Left open: the page closes them when read.
        Assert.True(At(d, 0, 0)[3] > 200);
    }

    [Fact]
    public void A_plain_group_paints_straight_through()
    {
        var d = Page(2, 1);
        d.BeginGroup(Group());
        Paint(d, Rect(0, 0, 1, 1), Black);
        d.EndGroup();
        AssertImage(d, "#.");
    }
}
