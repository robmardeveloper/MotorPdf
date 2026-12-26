namespace MotorPdf.Tests;

/// <summary>
/// A soft mask inside a knockout group (11.4.6 with 11.6.4.3): without /AIS the mask is opacity, so a later object
/// still knocks out all of an earlier one and shows at the mask's opacity. With /AIS true the mask is shape, so it
/// knocks out only that part.
/// </summary>
public sealed class KnockoutSoftMaskTests
{
    // Group 5 holds a red square and then, on its right half, a blue one under the soft mask /M with the gray group 6.
    private const string Page = "/MediaBox [0 0 10 10] /Resources << /XObject << /K 5 0 R >> >>";

    private const string Content = "1 0 0 rg 0 0 10 10 re f /M gs 0 0 1 rg 5 0 5 10 re f";

    private const string HalfGray = "0.5 g 0 0 10 10 re f";

    private static string Group(bool knockout, bool alphaIsShape) =>
        "<< /Type /XObject /Subtype /Form /BBox [0 0 10 10] " +
        $"/Group << /S /Transparency /CS /DeviceRGB /I true /K {(knockout ? "true" : "false")} >> " +
        $"/Resources << /ExtGState << /M << /SMask << /S /Luminosity /G 6 0 R >> {(alphaIsShape ? "/AIS true " : "")}>> >> >> " +
        $"/Length {Content.Length} >>\nstream\n{Content}\nendstream";

    private static readonly string MaskGroup =
        "<< /Type /XObject /Subtype /Form /BBox [0 0 10 10] /Group << /S /Transparency /CS /DeviceGray >> " +
        $"/Length {HalfGray.Length} >>\nstream\n{HalfGray}\nendstream";

    private static RenderedPage Render(bool knockout, bool alphaIsShape) =>
        PdfDocument.Open(Pdf.Pages([Page], ["/K Do"], Group(knockout, alphaIsShape), MaskGroup).AsMemory()).RenderPage(0);

    private static void Near(byte[] expected, byte[] actual) =>
        Assert.True(Enumerable.Range(0, 3).All(i => Math.Abs(expected[i] - actual[i]) <= 2),
            $"expected {string.Join(",", expected)}, got {string.Join(",", actual[..3])}");

    [Fact]
    public void In_a_knockout_group_a_soft_mask_is_opacity_and_the_earlier_object_is_knocked_out()
    {
        var page = Render(knockout: true, alphaIsShape: false);
        Near([255, 0, 0], PdfDocumentTests.Pixel(page, 2, 5));
        Near([128, 128, 255], PdfDocumentTests.Pixel(page, 7, 5)); // blue at 50 % over the white page, no red
    }

    [Fact]
    public void In_a_knockout_group_a_soft_mask_with_alpha_is_shape_knocks_out_only_its_part()
    {
        var page = Render(knockout: true, alphaIsShape: true);
        Near([255, 0, 0], PdfDocumentTests.Pixel(page, 2, 5));
        Near([128, 0, 128], PdfDocumentTests.Pixel(page, 7, 5)); // half the red stays, opaque blue takes the other half
    }

    [Fact]
    public void Outside_a_knockout_group_a_soft_mask_lets_the_earlier_object_show_through()
    {
        var page = Render(knockout: false, alphaIsShape: false);
        Near([255, 0, 0], PdfDocumentTests.Pixel(page, 2, 5));
        Near([128, 0, 128], PdfDocumentTests.Pixel(page, 7, 5)); // blue at 50 % over the red
    }

    // ---------------------------------------------------------------- constant alpha and nested groups

    private static string Form(string bbox, string group, string resources, string content) =>
        $"<< /Type /XObject /Subtype /Form /BBox [{bbox}] /Group << /S /Transparency /CS /DeviceRGB {group} >> " +
        $"/Resources << /ExtGState << /H << /ca 0.5 >> >> {resources}>> /Length {content.Length} >>\nstream\n{content}\nendstream";

    private static RenderedPage RenderGroups(params string[] objects) =>
        PdfDocument.Open(Pdf.Pages([Page], ["/K Do"], objects).AsMemory()).RenderPage(0);

    [Fact]
    public void In_a_knockout_group_constant_alpha_is_opacity_and_the_earlier_object_is_knocked_out()
    {
        var page = RenderGroups(Form("0 0 10 10", "/I true /K true", "", "/H gs 1 0 0 rg 0 0 10 10 re f 0 0 1 rg 5 0 5 10 re f"));
        Near([255, 128, 128], PdfDocumentTests.Pixel(page, 2, 5)); // red at 50 %
        Near([128, 128, 255], PdfDocumentTests.Pixel(page, 7, 5)); // only blue at 50 %
    }

    [Fact]
    public void In_a_knockout_group_a_nested_group_knocks_out_with_its_shape_not_its_opacity()
    {
        // The nested group holds blue at 50 % and is painted at 50 %: blue at 25 % in all, but its shape is 1, so it
        // still knocks out all of the red. Taking its opacity, or its alpha, as shape would leave red showing.
        var page = RenderGroups(
            Form("0 0 10 10", "/I true /K true", "/XObject << /In 6 0 R >> ", "1 0 0 rg 0 0 10 10 re f /H gs /In Do"),
            Form("5 0 10 10", "/I true", "", "/H gs 0 0 1 rg 5 0 5 10 re f"));
        Near([255, 0, 0], PdfDocumentTests.Pixel(page, 2, 5));
        Near([191, 191, 255], PdfDocumentTests.Pixel(page, 7, 5));
    }

    // ---------------------------------------------------------------- zero opacity

    // A knockout group whose second element is fully transparent: it has shape on the right half, so there it puts
    // back the group's initial backdrop and takes out the red (11.4.6.4). GWG 16.1 (Opacity 0 %) of the Ghent suite.
    private static string ZeroForm(string group, string resources, string content) =>
        $"<< /Type /XObject /Subtype /Form /BBox [0 0 10 10] /Group << /S /Transparency {group} >> " +
        $"/Resources << /ExtGState << /Z << /ca 0 /CA 0 >> /One << /ca 1 /CA 1 >> >> {resources}>> " +
        $"/Length {content.Length} >>\nstream\n{content}\nendstream";

    private static RenderedPage RenderOn(string content, params string[] objects) =>
        PdfDocument.Open(Pdf.Pages([Page], [content], objects).AsMemory()).RenderPage(0);

    private const string RedThenZero = "1 0 0 rg 0 0 10 10 re f /Z gs ";

    [Theory]
    [InlineData("0 0 1 rg 5 0 5 10 re f", "")]
    [InlineData("5 0 5 10 re W n /S sh",
        "/Shading << /S << /ShadingType 2 /ColorSpace /DeviceRGB /Coords [5 0 10 0] " +
        "/Function << /FunctionType 2 /Domain [0 1] /C0 [0 0 1] /C1 [0 1 0] /N 1 >> >> >> ")]
    [InlineData("5 0 0 10 5 0 cm /Im Do", "/XObject << /Im 6 0 R >> ")]
    public void In_a_knockout_group_a_fully_transparent_element_takes_out_the_earlier_one(string zero, string resources)
    {
        var page = RenderOn("/K Do",
            ZeroForm("/CS /DeviceRGB /I true /K true", resources, RedThenZero + zero),
            "<< /Type /XObject /Subtype /Image /Width 1 /Height 1 /ColorSpace /DeviceRGB /BitsPerComponent 8 " +
            "/Filter /ASCIIHexDecode /Length 7 >>\nstream\n0000FF>\nendstream");
        Near([255, 0, 0], PdfDocumentTests.Pixel(page, 2, 5));
        Near([255, 255, 255], PdfDocumentTests.Pixel(page, 7, 5));
    }

    [Fact]
    public void Outside_a_knockout_group_a_fully_transparent_element_changes_nothing()
    {
        var page = RenderOn("/K Do", ZeroForm("/CS /DeviceRGB /I true /K false", "", RedThenZero + "0 0 1 rg 5 0 5 10 re f"));
        Near([255, 0, 0], PdfDocumentTests.Pixel(page, 7, 5));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void In_a_non_isolated_cmyk_knockout_group_a_fully_transparent_element_shows_the_page_below(bool nested)
    {
        // As in GWG 16.1: magenta inks, then black on the right half at opacity 0, alone or as a nested group.
        const string backdrop = "0.5 0.8 0.3 rg 0 0 10 10 re f ";
        string zero = nested ? "/Z gs /In Do" : "/Z gs 1 1 1 1 k 5 0 5 10 re f";
        var page = RenderOn(backdrop + "/K Do",
            ZeroForm("/CS /DeviceCMYK /I false /K true", "/XObject << /In 6 0 R >> ", "0 1 0 0 k 0 0 10 10 re f " + zero),
            ZeroForm("/CS /DeviceCMYK /I false /K false", "", "/One gs 1 1 1 1 k 5 0 5 10 re f"));
        var below = PdfDocumentTests.Pixel(RenderOn(backdrop), 7, 5);
        Near(below, PdfDocumentTests.Pixel(page, 7, 5));
        Assert.True(Math.Abs(PdfDocumentTests.Pixel(page, 2, 5)[1] - below[1]) > 60, "the magenta stays on the left half");
    }
}
