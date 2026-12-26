namespace MotorPdf.Tests;

/// <summary>
/// The abbreviations G, RGB and CMYK name device spaces only in inline images. For cs and CS they are names like any
/// other, so a ColorSpace resource with that name is the space they select. Without such a resource the abbreviation
/// still selects its device space, as some files rely on.
/// </summary>
public sealed class ColorSpaceNameTests
{
    private static string Page(string spaces) => $"/MediaBox [0 0 10 10] /Resources << /ColorSpace << {spaces} >> >>";

    private static string Pixel(string spaces, string content) =>
        string.Join(",", PdfDocumentTests.Pixel(PdfDocument.Open(Pdf.Pages([Page(spaces)], content).AsMemory()).RenderPage(0), 5, 5)[..3]);

    [Theory]
    [InlineData("/G /DeviceRGB", "/G cs 1 0 0 sc", "255,0,0")]
    [InlineData("/G /DeviceRGB", "/G CS 0 0 1 SC 4 w 0 5 m 10 5 l S", "0,0,255")]
    [InlineData("/RGB [/Indexed /DeviceRGB 0 <00FF00>]", "/RGB cs 0 sc", "0,255,0")]
    [InlineData("/CMYK /DeviceRGB", "/CMYK cs 0 0 1 sc", "0,0,255")]
    public void A_resource_named_like_an_abbreviation_is_the_space_it_selects(string spaces, string colour, string expected) =>
        Assert.Equal(expected, Pixel(spaces, colour + (colour.EndsWith(" S") ? "" : " 0 0 10 10 re f")));

    [Theory]
    [InlineData("/G /DeviceRGB", "/DeviceGray cs 0.5 sc")]
    [InlineData("/DeviceGray /DeviceRGB", "/DeviceGray cs 0.5 sc")]
    [InlineData("/R /DeviceRGB", "/R cs 1 0 0 sc /G cs 0.5 sc")]
    public void DeviceGray_and_an_abbreviation_without_a_resource_stay_gray(string spaces, string colour) =>
        Assert.Equal("128,128,128", Pixel(spaces, colour + " 0 0 10 10 re f"));

    [Theory]
    [InlineData("/G /DeviceRGB", "G", "80", "128,128,128")]
    [InlineData("/RGB /DeviceGray", "RGB", "FF0000", "255,0,0")]
    [InlineData("/RGB /DeviceGray", "I /RGB 0 <FF0000>", "00", "255,0,0")]
    public void In_an_inline_image_the_abbreviation_is_the_device_space(string spaces, string name, string hex, string expected) =>
        Assert.Equal(expected, Pixel(spaces, $"q 10 0 0 10 0 0 cm BI /W 1 /H 1 /CS {(name.Contains(' ') ? $"[/{name}]" : "/" + name)} /BPC 8 /F /AHx ID {hex}> EI Q"));
}
