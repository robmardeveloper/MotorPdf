namespace MotorPdf.Tests;

/// <summary>
/// Lab, CalRGB and CalGray say exactly which colour they are, like a colour with its own ICC profile. In a CMYK
/// blending group whose press profile has BToA tables they go through the connection space to the press's inks, for
/// their rendering intent, instead of being fitted from their RGB. Outside such a group nothing changes.
/// </summary>
public sealed class CieInCmykGroupTests
{
    private const string White = "[0.9505 1 1.089]";
    private static readonly double[] W = [0.9505, 1, 1.089];
    private static readonly double[] Gammas = [1.8, 2.2, 1.6];

    /// <summary>The sRGB primaries as columns of a CalRGB /Matrix: XA YA ZA XB YB ZB XC YC ZC.</summary>
    private static readonly double[] M = [0.4124, 0.2126, 0.0193, 0.3576, 0.7152, 0.1192, 0.1805, 0.0722, 0.9505];

    private static readonly string Spaces =
        $"/ColorSpace << /L [/Lab << /WhitePoint {White} /Range [-100 100 -100 100] >>] " +
        $"/K [/CalGray << /WhitePoint {White} /Gamma 2.2 >>] " +
        $"/C [/CalRGB << /WhitePoint {White} /Gamma [{string.Join(" ", Gammas)}] /Matrix [{string.Join(" ", M)}] >>] >>";

    private const string Group = "/Group << /S /Transparency /CS /DeviceCMYK >> ";

    private static string Page(bool group) =>
        $"/MediaBox [0 0 10 10] {(group ? Group : "")}/Resources << {Spaces} /XObject << /Im 6 0 R >> >>";

    private const string Intent =
        "/OutputIntents [<< /Type /OutputIntent /S /GTS_PDFX /OutputConditionIdentifier (Test) /DestOutputProfile 5 0 R >>] ";

    private const string Draw = "q 10 0 0 10 0 0 cm /Im Do Q";

    private static string Fill(string colour) => $"{colour} 0 0 10 10 re f";

    private static string Stream(byte[] profile)
    {
        string hex = Convert.ToHexString(profile);
        return $"<< /N 4 /Filter /ASCIIHexDecode /Length {hex.Length + 1} >>\nstream\n{hex}>\nendstream";
    }

    private static string Image(string space, string hex) =>
        $"<< /Type /XObject /Subtype /Image /Width 1 /Height 1 /ColorSpace {space} /BitsPerComponent 8 " +
        $"/Filter /ASCIIHexDecode /Length {hex.Length + 1} >>\nstream\n{hex}>\nendstream";

    private const string NoImage = "<< /Length 0 >>\nstream\n\nendstream";

    /// <summary>The page with the press profile as output intent, in the CMYK group or not, read at the centre.</summary>
    private static byte[] Render(byte[] press, string content, bool group = true, string image = NoImage) =>
        PdfDocumentTests.Pixel(PdfDocument.Open(Pdf.PagesWithCatalog(Intent, [Page(group)], [content],
            Stream(press), image).AsMemory()).RenderPage(0), 5, 5);

    /// <summary>The page with no output intent at all, so no press profile is anywhere.</summary>
    private static byte[] Plain(string content, string image = NoImage) =>
        PdfDocumentTests.Pixel(PdfDocument.Open(Pdf.Pages([Page(false)], [content], "<< /Length 0 >>\nstream\n\nendstream", image)
            .AsMemory()).RenderPage(0), 5, 5);

    private static string Show(byte[] p) => string.Join(",", p[..3]);

    private static void Near(byte[] expected, byte[] actual, int tolerance) =>
        Assert.True(Enumerable.Range(0, 3).All(i => Math.Abs(expected[i] - actual[i]) <= tolerance),
            $"expected {Show(expected)}, got {Show(actual)}");

    private static byte[] Constant(params double[] inks) =>
        IccCmykInGroupTests.WithTag(IccCmykInGroupTests.PressProfile(), "B2A1", IccCmykInGroupTests.Inverse((_, _, _) => inks));

    /// <summary>A BToA whose inks change with lightness and hue, so a wrong colour gives wrong inks.</summary>
    private static byte[] Varying() => IccCmykInGroupTests.WithTag(IccCmykInGroupTests.PressProfile(), "B2A1",
        IccCmykInGroupTests.Inverse((l, a, b) => [0.2 + 0.4 * a, 0.1 + 0.5 * b, 0.3 * (1 - a), 0.6 * (1 - l)]));

    private static readonly string[] Solids = ["/L cs 60 20 -30 sc", "/C cs 0.8 0.3 0.2 sc", "/K cs 0.5 sc"];

    public static TheoryData<string> Colours => new(Solids);

    [Theory]
    [MemberData(nameof(Colours))]
    public void Inside_a_CMYK_group_the_colour_takes_the_inks_of_the_press_table(string colour)
    {
        // The press's BToA sends every colour to 80 % cyan, so the colour shows the cyan of 0.8 0 0 0 k. Fitted from
        // its RGB it would keep its own hue or gray.
        var cyan = Render(Constant(0.8, 0, 0, 0), Fill("0.8 0 0 0 k"));
        Near(cyan, Render(Constant(0.8, 0, 0, 0), Fill(colour)), 2);
    }

    [Theory]
    [MemberData(nameof(Colours))]
    public void Outside_a_CMYK_group_the_press_profile_does_not_change_the_colour(string colour)
    {
        var plain = Plain(Fill(colour));
        Assert.Equal(Show(plain), Show(Render(Constant(0.8, 0, 0, 0), Fill(colour), group: false)));
        Assert.NotEqual(Show(Render(Constant(0.8, 0, 0, 0), Fill("0.8 0 0 0 k"))), Show(plain));
    }

    [Theory]
    [InlineData("/Perceptual ri ", true)]
    [InlineData("/RelativeColorimetric ri ", false)]
    [InlineData("", false)]
    public void The_rendering_intent_picks_the_press_table(string intent, bool perceptual)
    {
        // Perceptual BToA0 gives half black and colorimetric BToA1 no ink at all, for every colour.
        var press = IccCmykInGroupTests.WithTag(Constant(0, 0, 0, 0), "B2A0", IccCmykInGroupTests.Inverse((_, _, _) => [0, 0, 0, 0.5]));
        byte[] expected = perceptual ? Render(press, Fill("0 0 0 0.5 k")) : [255, 255, 255];
        foreach (var colour in Solids) Near(expected, Render(press, intent + Fill(colour)), 2);
    }

    /// <summary>L*, a* and b* of an XYZ colour against the white point of the page's spaces.</summary>
    private static string LabOf(double x, double y, double z)
    {
        static double F(double t) => t > 216.0 / 24389 ? Math.Cbrt(t) : (24389.0 / 27 * t + 16) / 116;
        double fx = F(x / W[0]), fy = F(y / W[1]), fz = F(z / W[2]);
        return FormattableString.Invariant($"/L cs {116 * fy - 16:0.####} {500 * (fx - fy):0.####} {200 * (fy - fz):0.####} sc");
    }

    [Fact]
    public void CalGray_takes_the_inks_of_the_same_colour_in_Lab()
    {
        // CalGray 0.5 is the white point times 0.5 raised to its gamma: a neutral of that lightness in Lab. With inks
        // that change with lightness and hue, both must land on the same pixel, and not on the RGB fit.
        double y = Math.Pow(0.5, 2.2);
        var lab = Render(Varying(), Fill(LabOf(y * W[0], y * W[1], y * W[2])));
        var gray = Render(Varying(), Fill("/K cs 0.5 sc"));
        Near(lab, gray, 2);
        var fitted = Render(IccCmykInGroupTests.PressProfile(), Fill("/K cs 0.5 sc"));
        Assert.True(Enumerable.Range(0, 3).Any(i => Math.Abs(fitted[i] - gray[i]) > 10), $"{Show(gray)} is the fit {Show(fitted)}");
    }

    [Fact]
    public void CalRGB_takes_the_inks_of_the_same_colour_in_Lab()
    {
        // CalRGB is its components raised to their gammas, through the matrix to XYZ: the same colour in Lab must take
        // the same inks.
        double[] c = [0.8, 0.3, 0.2];
        var v = c.Select((u, i) => Math.Pow(u, Gammas[i])).ToArray();
        double X(int row) => M[row] * v[0] + M[3 + row] * v[1] + M[6 + row] * v[2];
        var lab = Render(Varying(), Fill(LabOf(X(0), X(1), X(2))));
        var rgb = Render(Varying(), Fill("/C cs 0.8 0.3 0.2 sc"));
        Near(lab, rgb, 2);
        var fitted = Render(IccCmykInGroupTests.PressProfile(), Fill("/C cs 0.8 0.3 0.2 sc"));
        Assert.True(Enumerable.Range(0, 3).Any(i => Math.Abs(fitted[i] - rgb[i]) > 10), $"{Show(rgb)} is the fit {Show(fitted)}");
    }

    [Fact]
    public void Lab_inside_a_CMYK_group_is_not_the_RGB_fit()
    {
        var press = Render(Varying(), Fill("/L cs 60 20 -30 sc"));
        var fitted = Render(IccCmykInGroupTests.PressProfile(), Fill("/L cs 60 20 -30 sc"));
        Assert.True(Enumerable.Range(0, 3).Any(i => Math.Abs(fitted[i] - press[i]) > 10), $"{Show(press)} is the fit {Show(fitted)}");
    }

    [Theory]
    [InlineData("/L", "99A040", "/L cs 60 25.4902 -49.8039 sc")]
    [InlineData("/C", "CC4D33", "/C cs 0.8 0.301961 0.2 sc")]
    [InlineData("/K", "80", "/K cs 0.501961 sc")]
    public void An_image_takes_the_same_inks_as_a_solid_of_its_colour(string space, string hex, string solid)
    {
        // The image goes through a table of 17 points per axis made for its space and the press, the solid exactly.
        string image = Image(space switch
        {
            "/L" => $"[/Lab << /WhitePoint {White} /Range [-100 100 -100 100] >>]",
            "/C" => $"[/CalRGB << /WhitePoint {White} /Gamma [{string.Join(" ", Gammas)}] /Matrix [{string.Join(" ", M)}] >>]",
            _ => $"[/CalGray << /WhitePoint {White} /Gamma 2.2 >>]",
        }, hex);
        var picture = Render(Varying(), Draw, image: image);
        Near(Render(Varying(), Fill(solid)), picture, 2);
        Near(Plain(Draw, image), Render(Varying(), Draw, group: false, image: image), 0);
        var cyan = Render(Constant(0.8, 0, 0, 0), Fill("0.8 0 0 0 k"));
        Near(cyan, Render(Constant(0.8, 0, 0, 0), Draw, image: image), 2);
    }
}
