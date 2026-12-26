using MotorPdf.Graphics.Color;

namespace MotorPdf.Graphics.Tests;

/// <summary>A device gray in a CMYK group is black ink only (10.4.2).</summary>
public partial class IccProfileTests
{
    [Fact]
    public void A_gray_that_overprints_a_spot_ink_keeps_it_and_paints_black_ink_only()
    {
        // GWG 3.0 b: gray at 50 % with op true over a spot ink must look like 0 0 0 0.5 k over it. The press's black
        // is warm here, so a gray fitted through RGB would come in as black plus cyan and show a different colour.
        var press = DeviceCmyk.WithProfile(IccProfile.Parse(CmykLut(true, 20, 12), 4)!, false);
        var green = new InkSpace("Separation", 1, DeviceCmyk.Instance,
            new GraphicsFactory().CreateFunction(Pdf.D(("FunctionType", Pdf.I(2)), ("Domain", Pdf.A(Pdf.R(0), Pdf.R(1))),
                ("C0", Pdf.A(Pdf.R(0), Pdf.R(0), Pdf.R(0), Pdf.R(0))), ("C1", Pdf.A(Pdf.R(0.5), Pdf.R(0), Pdf.R(1), Pdf.R(0))),
                ("N", Pdf.I(1))), new FakeResolver()), ["Green"]);
        var over = new Compositing(1, BlendMode.Normal, false, new DeviceColour(true, 0, null));

        int[] Paint(Paint? below, Paint top)
        {
            var d = new PageDevice(1, 1, transparentBackground: false) { SimulateOverprint = true };
            d.BeginGroup(new TransparencyGroup(new Rect(0, 0, 1, 1), Matrix.Identity, press, true, false, Compositing.Normal, null));
            if (below is not null) d.FillPath(TestKit.Rect(0, 0, 1, 1), FillRule.NonZero, below, Compositing.Normal, null);
            d.FillPath(TestKit.Rect(0, 0, 1, 1), FillRule.NonZero, top, over, null);
            d.EndGroup();
            var px = d.GetRgba();
            return [px[0], px[1], px[2]];
        }

        var spot = new SolidPaint(green, [1]);
        var black = Paint(spot, new SolidPaint(press, [0, 0, 0, 0.5]));
        Assert.Equal(black, Paint(spot, new SolidPaint(DeviceGray.Instance, [0.5])));
        Assert.Equal(black, Paint(spot, new SolidPaint(new GrayAsBlack(press), [0.5])));

        // The spot ink stays: the same gray on white paper is another colour.
        Assert.NotEqual(black, Paint(null, new SolidPaint(DeviceGray.Instance, [0.5])));
    }
}
