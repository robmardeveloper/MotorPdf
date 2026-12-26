namespace MotorPdf.Tests;

/// <summary>
/// Black point compensation (8.6.5.9): on by default for every ICC conversion, off with the render option, and
/// /UseBlackPtComp in an ExtGState turns it on or off for what is painted after it, until Q or /Default.
/// </summary>
public sealed class BlackPointTests
{
    // Object 5 is a printing profile whose black ink alone is only L = 20, a dark gray.
    private static string Profile(byte[]? profile = null)
    {
        string hex = Convert.ToHexString(profile ?? PdfDocumentTests.GrayBlackCmykProfile());
        return $"<< /N 4 /Filter /ASCIIHexDecode /Length {hex.Length + 1} >>\nstream\n{hex}>\nendstream";
    }

    private const string Resources = "/MediaBox [0 0 10 10] /Resources << /ColorSpace << /P [/ICCBased 5 0 R] >> " +
        "/ExtGState << /On << /UseBlackPtComp /ON >> /Off << /UseBlackPtComp /OFF >> /Def << /UseBlackPtComp /Default >> >> " +
        "/Shading << /Sh << /ShadingType 2 /ColorSpace [/ICCBased 5 0 R] /Coords [0 0 10 0] " +
        "/Function << /FunctionType 2 /Domain [0 1] /C0 [0 0 0 1] /C1 [0 0 0 1] /N 1 >> >> >> >>";

    private const string Fill = "/P cs 0 0 0 1 sc 0 0 10 10 re f";

    private static byte[] Render(string content, bool option = true, string? intent = null, byte[]? profile = null)
    {
        var pdf = Pdf.PagesWithCatalog(intent ?? "", [Resources], [content], Profile(profile));
        return PdfDocumentTests.Pixel(PdfDocument.Open(pdf.AsMemory()).RenderPage(0, new RenderOptions { BlackPointCompensation = option }), 5, 5);
    }

    private static bool Black(byte[] p) => p[0] < 4 && p[1] < 4 && p[2] < 4;
    private static bool Gray(byte[] p) => p[0] is > 40 and < 60;
    private static string Show(byte[] p) => string.Join(",", p[..3]);

    [Theory]
    [InlineData(Fill, true)]
    [InlineData("/Off gs " + Fill, false)]
    [InlineData("/Off gs /Def gs " + Fill, true)]
    [InlineData("q /Off gs Q " + Fill, true)]
    [InlineData("/Off gs /P CS 0 0 0 1 SC 10 w 0 5 m 10 5 l S", false)]
    [InlineData("/Off gs q 10 0 0 10 0 0 cm BI /W 1 /H 1 /CS /P /BPC 8 /F /AHx ID 000000FF> EI Q", false)]
    [InlineData("q 10 0 0 10 0 0 cm BI /W 1 /H 1 /CS /P /BPC 8 /F /AHx ID 000000FF> EI Q", true)]
    [InlineData("/Off gs /Sh sh", false)]
    [InlineData("/Sh sh", true)]
    public void The_graphics_state_turns_compensation_off_for_what_it_paints(string content, bool black)
    {
        var pixel = Render(content);
        Assert.True(black ? Black(pixel) : Gray(pixel), Show(pixel));
    }

    [Theory]
    [InlineData(Fill, false)]
    [InlineData("/On gs " + Fill, true)]
    [InlineData("/On gs /Def gs " + Fill, false)]
    [InlineData("q /On gs Q " + Fill, false)]
    public void The_graphics_state_turns_it_on_when_the_option_is_off(string content, bool black)
    {
        var pixel = Render(content, option: false);
        Assert.True(black ? Black(pixel) : Gray(pixel), Show(pixel));
    }

    [Theory]
    [InlineData("0 0 0 1 k 0 0 10 10 re f", true)]
    [InlineData("/Off gs 0 0 0 1 k 0 0 10 10 re f", false)]
    [InlineData("0 g 0 0 10 10 re f", true)]
    [InlineData("/Off gs 0 g 0 0 10 10 re f", false)]
    public void It_reaches_the_output_intent_of_a_PDF_X_file(string content, bool black)
    {
        const string intent = "/OutputIntents [<< /Type /OutputIntent /S /GTS_PDFX /OutputConditionIdentifier (Test) /DestOutputProfile 5 0 R >>] ";
        var pixel = Render(content, intent: intent);
        Assert.True(black ? Black(pixel) : Gray(pixel), Show(pixel));
    }

    [Fact]
    public void A_press_profile_takes_the_black_its_perceptual_table_prints()
    {
        // In this press all inks make L = 5 and black ink alone L = 20. Its BToA0 prints black as 50 % yellow over
        // black ink, L = 14.5: that is its black point, so that colour shows as black. Taking all inks as the black
        // would leave it a dark gray, which is what happens without the table.
        var press = IccCmykInGroupTests.PressProfile();
        var withTable = IccCmykInGroupTests.WithTag(press, "B2A0", IccCmykInGroupTests.Inverse((_, _, _) => [0, 0, 0.5, 1]));
        const string printable = "/P cs 0 0 0.5 1 sc 0 0 10 10 re f";
        var compensated = Render(printable, profile: withTable);
        var allInks = Render(printable, profile: press);
        // The yellow tints it a little, so the black is not exact.
        Assert.True(compensated.Take(3).Sum(v => (int)v) < 20, Show(compensated));
        Assert.True(allInks.Take(3).Sum(v => (int)v) > 60, Show(allInks));
    }

    [Fact]
    public void A_table_whose_black_is_lighter_than_black_ink_is_not_trusted()
    {
        // BToA0 says black is 50 % black ink (L = 60), lighter than black ink alone: the black stays all inks.
        var press = IccCmykInGroupTests.PressProfile();
        var odd = IccCmykInGroupTests.WithTag(press, "B2A0", IccCmykInGroupTests.Inverse((_, _, _) => [0, 0, 0, 0.5]));
        const string allInks = "/P cs 1 1 1 1 sc 0 0 10 10 re f";
        Assert.Equal(Show(Render(allInks, profile: press)), Show(Render(allInks, profile: odd)));
    }
}
