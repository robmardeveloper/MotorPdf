using System.Text;
using static MotorPdf.Graphics.Tests.Pdf;
using static MotorPdf.Graphics.Tests.TestKit;

namespace MotorPdf.Graphics.Tests;

/// <summary>Separation and DeviceN with their tint transforms.</summary>
public class TintSpaceTests
{
    private readonly FakeResolver _r = new();
    private readonly GraphicsFactory _f = new();

    private IColorSpace Space(PdfObject o) => _f.CreateColorSpace(o, _r);

    private static double[] Rgb(IColorSpace s, params double[] c)
    {
        var rgb = new double[3];
        s.ToRgb(c, rgb);
        return rgb;
    }

    private static void Near(double[] expected, double[] actual, double tolerance = 1e-9)
    {
        for (int i = 0; i < 3; i++) Assert.Equal(expected[i], actual[i], tolerance);
    }

    private static PdfArray Nums(params double[] v) => A([.. v.Select(x => (PdfObject)R(x))]);

    /// <summary>Type 2 function from tint 0..1 to an RGB colour, white at 0.</summary>
    private static PdfDictionary ToRgb(double r, double g, double b) =>
        D(("FunctionType", I(2)), ("Domain", Nums(0, 1)), ("C0", Nums(1, 1, 1)), ("C1", Nums(r, g, b)), ("N", I(1)));

    [Fact]
    public void Separation_goes_through_its_tint_transform()
    {
        var s = Space(A(N("Separation"), N("Orange"), N("DeviceRGB"), ToRgb(1, 0.5, 0)));
        Near([1, 0.5, 0], Rgb(s, 1));
        Near([1, 0.75, 0.5], Rgb(s, 0.5));
        Near([1, 1, 1], Rgb(s, 0));
        Near([1, 0.5, 0], Rgb(s, 3));   // tint clamped to 1
    }

    [Fact]
    public void Separation_into_cmyk_with_a_postscript_tint()
    {
        // { 0 exch 0 0 } turns t into C=0 M=t Y=0 K=0.
        var tint = Stream(D(("FunctionType", I(4)), ("Domain", Nums(0, 1)), ("Range", Nums(0, 1, 0, 1, 0, 1, 0, 1))),
            Encoding.ASCII.GetBytes("{ 0 exch 0 0 }"));
        var s = Space(A(N("Separation"), N("Magentaish"), N("DeviceCMYK"), tint));
        var expected = Rgb(Space(N("DeviceCMYK")), 0, 1, 0, 0);
        Near(expected, Rgb(s, 1));
    }

    [Fact]
    public void DeviceN_maps_several_tints()
    {
        // Two colorants into RGB: red = first tint, green = second tint.
        var tint = Stream(D(("FunctionType", I(4)), ("Domain", Nums(0, 1, 0, 1)), ("Range", Nums(0, 1, 0, 1, 0, 1))),
            Encoding.ASCII.GetBytes("{ 0 }"));
        var s = Space(A(N("DeviceN"), A(N("A"), N("B")), N("DeviceRGB"), tint));
        Assert.Equal(2, s.Components);
        Assert.Equal([1.0, 1], s.InitialColor.ToArray());
        Near([0.25, 0.75, 0], Rgb(s, 0.25, 0.75));
    }

    [Fact]
    public void A_broken_tint_transform_falls_back_to_plain_ink()
    {
        var s = Space(A(N("Separation"), N("Spot"), N("DeviceRGB"), I(42)));
        Near([0.25, 0.25, 0.25], Rgb(s, 0.75));
        Assert.Equal("DeviceRGB", s.BaseSpace!.Name);

        var noAlternate = Space(A(N("Separation"), N("Spot"), N("Pattern"), ToRgb(1, 0, 0)));
        Near([0.5, 0.5, 0.5], Rgb(noAlternate, 0.5));
    }

    [Fact]
    public void All_is_registration_black_whatever_the_transform()
    {
        var s = Space(A(N("Separation"), N("All"), N("DeviceRGB"), ToRgb(1, 0, 0)));
        Near([0, 0, 0], Rgb(s, 1));
        Near([0.6, 0.6, 0.6], Rgb(s, 0.4));
    }

    [Fact]
    public void None_paints_nothing()
    {
        var none = Space(A(N("Separation"), N("None"), N("DeviceRGB"), ToRgb(1, 0, 0)));
        var d = Page(4, 4);
        d.FillPath(Rect(0, 0, 4, 4), FillRule.NonZero, new SolidPaint(none, [1]), Compositing.Normal, null);
        Assert.All(Alpha(d).Cast<byte>(), a => Assert.Equal(0, a));

        var spot = Space(A(N("Separation"), N("Spot"), N("DeviceRGB"), ToRgb(1, 0, 0)));
        d.FillPath(Rect(0, 0, 4, 4), FillRule.NonZero, new SolidPaint(spot, [1]), Compositing.Normal, null);
        Assert.Equal(new byte[] { 255, 0, 0, 255 }, d.GetRgba()[..4]);
    }

    [Fact]
    public void Indexed_over_separation_builds_its_palette_through_the_tint()
    {
        var sep = A(N("Separation"), N("Orange"), N("DeviceRGB"), ToRgb(1, 0.5, 0));
        var s = Space(A(N("Indexed"), sep, I(1), S(0, 255)));
        Near([1, 1, 1], Rgb(s, 0));
        Near([1, 0.5, 0], Rgb(s, 1));
    }
}
