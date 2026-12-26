using System.Text;
using MotorPdf.Graphics.Color;
using static MotorPdf.Graphics.Tests.Pdf;
using static MotorPdf.Graphics.Tests.TestKit;

namespace MotorPdf.Graphics.Tests;

/// <summary>
/// Spot inks kept on planes of their own in CMYK groups while overprint is simulated (8.6.7, 11.7.4): a process
/// colour that overprints a spot ink leaves it on the paper, as on press.
/// </summary>
public class SpotInkTests
{
    private static readonly GraphicsFactory Factory = new();
    private static readonly FakeResolver Resolver = new();

    private static PdfArray Nums(params double[] v) => A([.. v.Select(x => (PdfObject)R(x))]);

    private static IPdfFunction Line(double[] c0, double[] c1) =>
        Factory.CreateFunction(D(("FunctionType", I(2)), ("Domain", Nums(0, 1)), ("C0", Nums(c0)), ("C1", Nums(c1)), ("N", I(1))), Resolver);

    private static IPdfFunction Ps(string program, int inputs, int outputs) =>
        Factory.CreateFunction(Stream(D(("FunctionType", I(4)),
            ("Domain", Nums([.. Enumerable.Range(0, inputs).SelectMany(_ => new[] { 0.0, 1 })])),
            ("Range", Nums([.. Enumerable.Range(0, outputs).SelectMany(_ => new[] { 0.0, 1 })]))),
            Encoding.ASCII.GetBytes(program)), Resolver);

    /// <summary>A spot ink whose alternate is the given CMYK at full tint.</summary>
    private static InkSpace Spot(string name, double c, double m, double y, double k) =>
        new("Separation", 1, DeviceCmyk.Instance, Line([0, 0, 0, 0], [c, m, y, k]), [name]);

    private static readonly InkSpace Green = Spot("Green", 0.5, 0, 1, 0);
    private static readonly InkSpace Orange = Spot("Orange", 0, 0.4, 0.6, 0);

    private static SolidPaint Cmyk(double c, double m, double y, double k) => new(DeviceCmyk.Instance, [c, m, y, k]);
    private static SolidPaint Tint(InkSpace ink, double t) => new(ink, [t]);

    private static Compositing Over(double alpha = 1, BlendMode blend = BlendMode.Normal) =>
        new(alpha, blend, false, new DeviceColour(true, 1, null));

    private static Compositing Plain(double alpha = 1, BlendMode blend = BlendMode.Normal) =>
        new(alpha, blend, false, new DeviceColour(false, 0, null));

    private static PageDevice Preview(int w = 1) => new(w, 1, transparentBackground: false) { SimulateOverprint = true };

    private static TransparencyGroup CmykGroup(bool isolated = true, bool knockout = false, int w = 1) =>
        new(new Rect(0, 0, w, 1), Matrix.Identity, DeviceCmyk.Instance, isolated, knockout, Compositing.Normal, null);

    private static void Fill(IPageDevice d, Paint paint, Compositing compositing, int x0 = 0, int x1 = -1) =>
        d.FillPath(Rect(x0, 0, x1 < 0 ? d.Width : x1, 1), FillRule.NonZero, paint, compositing, null);

    private static int[] At(PageDevice d, int x = 0)
    {
        var px = d.GetRgba();
        return [px[x * 4], px[x * 4 + 1], px[x * 4 + 2]];
    }

    /// <summary>What these process inks look like painted alone on white.</summary>
    private static int[] Shows(double c, double m, double y, double k)
    {
        var d = new PageDevice(1, 1, transparentBackground: false);
        Fill(d, Cmyk(c, m, y, k), Compositing.Normal);
        return At(d);
    }

    private static void Near(int[] expected, int[] actual, int tolerance = 3)
    {
        for (int i = 0; i < expected.Length; i++)
            Assert.True(Math.Abs(expected[i] - actual[i]) <= tolerance,
                $"expected {string.Join(",", expected)}, got {string.Join(",", actual)}");
    }

    /// <summary>Paints inside a CMYK group on a page that simulates overprint, and gives the pixel.</summary>
    private static int[] InGroup(Action<PageDevice> paint, bool simulate = true)
    {
        var d = new PageDevice(1, 1, transparentBackground: false) { SimulateOverprint = simulate };
        d.BeginGroup(CmykGroup());
        paint(d);
        d.EndGroup();
        return At(d);
    }

    // ---- Process over spot, spot over process ----

    [Fact]
    public void A_process_colour_that_overprints_a_spot_ink_leaves_it_on_the_paper()
    {
        // GWG 2.0: the cyan of the process colour adds to the spot's own, it does not replace it.
        var result = InGroup(d =>
        {
            Fill(d, Tint(Green, 1), Plain());
            Fill(d, Cmyk(0.2, 0, 0, 0), Over());
        });
        Near(Shows(0.7, 0, 1, 0), result);
    }

    [Fact]
    public void A_process_colour_that_does_not_overprint_takes_the_spot_ink_off()
    {
        var result = InGroup(d =>
        {
            Fill(d, Tint(Green, 1), Plain());
            Fill(d, Cmyk(0.2, 0, 0, 0), Plain());
        });
        Near(Shows(0.2, 0, 0, 0), result);
    }

    [Fact]
    public void A_spot_ink_that_overprints_keeps_the_process_inks_and_one_that_does_not_takes_them_off()
    {
        Near(Shows(0.5, 1, 1, 0), InGroup(d =>
        {
            Fill(d, Cmyk(0, 1, 0, 0), Plain());
            Fill(d, Tint(Green, 1), Over());
        }));

        Near(Shows(0.5, 0, 1, 0), InGroup(d =>
        {
            Fill(d, Cmyk(0, 1, 0, 0), Plain());
            Fill(d, Tint(Green, 1), Plain());
        }));
    }

    [Fact]
    public void Two_spot_inks_keep_a_plane_each()
    {
        // Orange overprints green: both stay, and a process colour over both keeps them too.
        Near(Shows(0.5, 0.4, 1, 0), InGroup(d =>
        {
            Fill(d, Tint(Green, 1), Plain());
            Fill(d, Tint(Orange, 1), Over());
        }));

        Near(Shows(0.5, 0.4, 1, 0.3), InGroup(d =>
        {
            Fill(d, Tint(Green, 1), Plain());
            Fill(d, Tint(Orange, 1), Over());
            Fill(d, Cmyk(0, 0, 0, 0.3), Over());
        }));

        // Without overprint the orange takes the green off.
        Near(Shows(0, 0.4, 0.6, 0), InGroup(d =>
        {
            Fill(d, Tint(Green, 1), Plain());
            Fill(d, Tint(Orange, 1), Plain());
        }));
    }

    [Fact]
    public void A_devicen_colour_sets_its_process_and_spot_inks_and_keeps_the_others()
    {
        // Magenta and Green: magenta replaces its own ink, green goes on its plane, yellow below stays.
        var space = new InkSpace("DeviceN", 2, DeviceCmyk.Instance, Ps("{ exch 1 index 0.5 mul exch 3 2 roll 0 }", 2, 4), ["Magenta", "Green"]);
        Near(Shows(0, 0.6, 0.3, 0), InGroup(d =>
        {
            Fill(d, Cmyk(0, 0, 0.3, 0), Plain());
            Fill(d, new SolidPaint(space, [0.6, 0]), Over());
        }));

        Near(Shows(0.5, 0, 1, 0), InGroup(d =>
        {
            Fill(d, Cmyk(0, 0.5, 0, 0), Plain());
            Fill(d, new SolidPaint(space, [0, 1]), Over());
        }));
    }

    // ---- /All and /None ----

    [Fact]
    public void Separation_all_sets_every_process_and_spot_ink_and_none_paints_nothing()
    {
        // All at half tint over a full green: every ink, the spot plane included, goes to half.
        var all = new InkSpace("Separation", 1, DeviceCmyk.Instance, Line([0, 0, 0, 0], [1, 1, 1, 1]), ["All"]);
        var allOver = InGroup(d =>
        {
            Fill(d, Tint(Green, 1), Plain());
            Fill(d, Tint(all, 0.5), Over());
            Fill(d, Cmyk(0.1, 0, 0, 0), Over());
        });
        var halfAll = InGroup(d =>
        {
            Fill(d, Tint(Green, 0.5), Plain());
            Fill(d, Cmyk(0.1, 0.5, 0.5, 0.5), Over());
        });
        Near(halfAll, allOver);

        var none = new InkSpace("Separation", 1, DeviceCmyk.Instance, Line([0, 0, 0, 0], [1, 1, 1, 1]), ["None"]);
        Near(Shows(0.5, 0, 1, 0), InGroup(d =>
        {
            Fill(d, Tint(Green, 1), Plain());
            Fill(d, Tint(none, 1), Plain());
        }));
    }

    // ---- Blend modes, opacity and knockout ----

    [Fact]
    public void Separable_blend_modes_blend_spot_inks_and_the_others_paint_them_as_normal()
    {
        // Multiply on complements: a half tint over a half tint gives three quarters.
        Near(Shows(0.375, 0, 0.75, 0), InGroup(d =>
        {
            Fill(d, Tint(Green, 0.5), Plain());
            Fill(d, Tint(Green, 0.5), Plain(blend: BlendMode.Multiply));
        }));

        // Luminosity is not separable: the spot ink is painted as with Normal, so the half tint stays half.
        Near(Shows(0.25, 0, 0.5, 0), InGroup(d =>
        {
            Fill(d, Tint(Green, 0.5), Plain());
            Fill(d, Tint(Green, 0.5), Plain(blend: BlendMode.Luminosity));
        }));
    }

    [Fact]
    public void Spot_inks_take_opacity_and_knockout_as_the_process_inks_do()
    {
        // Half opacity: half the tint on bare paper.
        Near(Shows(0.25, 0, 0.5, 0), InGroup(d => Fill(d, Tint(Green, 1), Plain(alpha: 0.5))));

        // A fully transparent element in a knockout group takes the spot ink out again (11.4.6.4).
        var d = Preview(2);
        d.BeginGroup(CmykGroup(w: 2));
        d.BeginGroup(new TransparencyGroup(new Rect(0, 0, 2, 1), Matrix.Identity, DeviceCmyk.Instance, true, true, Compositing.Normal, null));
        Fill(d, Tint(Green, 1), Plain());
        Fill(d, Cmyk(1, 1, 1, 1), Plain(alpha: 0), x0: 1, x1: 2);
        d.EndGroup();
        d.EndGroup();
        Near(Shows(0.5, 0, 1, 0), At(d, 0));
        Near([255, 255, 255], At(d, 1));
    }

    // ---- Groups ----

    [Fact]
    public void A_non_isolated_group_starts_from_the_spot_inks_below_and_hands_its_own_back()
    {
        // The green is painted outside; inside, a process colour overprints it, and after the group it is still there.
        var result = InGroup(d =>
        {
            Fill(d, Tint(Green, 1), Plain());
            d.BeginGroup(new TransparencyGroup(new Rect(0, 0, 1, 1), Matrix.Identity, DeviceCmyk.Instance, false, false,
                new Compositing(1, BlendMode.Multiply), null));
            Fill(d, Cmyk(0.2, 0, 0, 0), Over());
            d.EndGroup();
            Fill(d, Cmyk(0, 0, 0, 0.2), Over());
        });
        Near(Shows(0.7, 0, 1, 0.2), result);
    }

    // ---- Images and shadings ----

    private static void Draw(PageDevice d, IColorSpace space, Compositing compositing, params byte[] samples) =>
        d.DrawImage(new ImageToDraw(new DecodedImage { Width = 1, Height = 1, Components = space.Components, BitsPerComponent = 8, Samples = samples },
            space, null, false, null, null, null, null), new Matrix(1, 0, 0, 1, 0, 0), compositing, null);

    [Fact]
    public void An_image_in_a_spot_ink_goes_on_its_plane()
    {
        // An image of green overprints magenta, and a process colour then overprints the image.
        Near(Shows(0.6, 1, 1, 0), InGroup(d =>
        {
            Fill(d, Cmyk(0, 1, 0, 0), Plain());
            Draw(d, Green, Over(), 255);
            Fill(d, Cmyk(0.1, 0, 0, 0), Over());
        }));

        // Through an Indexed space too.
        Near(Shows(0.5, 1, 1, 0), InGroup(d =>
        {
            Fill(d, Cmyk(0, 1, 0, 0), Plain());
            Draw(d, new IndexedSpace(Green, 0, [255]), Over(), 0);
        }));
    }

    [Fact]
    public void A_shading_in_a_spot_ink_goes_on_its_plane()
    {
        // A flat shading of full green over magenta, then cyan that overprints it.
        var shading = Factory.CreateShading(D(("ShadingType", I(2)), ("ColorSpace", A(N("Separation"), N("Green"), N("DeviceCMYK"),
                D(("FunctionType", I(2)), ("Domain", Nums(0, 1)), ("C0", Nums(0, 0, 0, 0)), ("C1", Nums(0.5, 0, 1, 0)), ("N", I(1))))),
            ("Coords", Nums(0, 0, 1, 0)), ("Function", D(("FunctionType", I(2)), ("Domain", Nums(0, 1)), ("C0", Nums(1)), ("C1", Nums(1)), ("N", I(1))))), Resolver);
        Near(Shows(0.6, 1, 1, 0), InGroup(d =>
        {
            Fill(d, Cmyk(0, 1, 0, 0), Plain());
            d.FillShading(shading, Matrix.Identity, Over(), null);
            Fill(d, Cmyk(0.1, 0, 0, 0), Over());
        }));
    }

    // ---- Limits ----

    [Fact]
    public void Past_the_last_plane_a_spot_ink_is_turned_into_process_inks_as_before()
    {
        // Eight inks take the planes. The ninth one goes into the process inks, so cyan that overprints it replaces
        // its cyan, as without planes.
        var result = InGroup(d =>
        {
            for (int i = 0; i < 8; i++) Fill(d, Tint(Spot($"Ink{i}", 0, 0, 0.1, 0), 1), Plain());
            Fill(d, Tint(Spot("Ninth", 0.5, 0, 1, 0), 1), Plain());
            Fill(d, Cmyk(0.2, 0, 0, 0), Over());
        });
        Near(Shows(0.2, 0, 1, 0), result);
    }

    [Fact]
    public void Without_simulation_nothing_changes()
    {
        var result = InGroup(d =>
        {
            Fill(d, Tint(Green, 1), Plain());
            Fill(d, Cmyk(0.2, 0, 0, 0), Over());
        }, simulate: false);
        Near(Shows(0.2, 0, 0, 0), result);
    }
}
