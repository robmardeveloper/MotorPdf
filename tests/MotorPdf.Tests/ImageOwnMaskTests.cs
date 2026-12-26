namespace MotorPdf.Tests;

/// <summary>
/// An image with its own mask (/SMask, or /Mask as a stream or a colour key) is drawn without the soft mask of the
/// graphics state (11.6.4.3). Here that soft mask hides everything, so only such an image shows.
/// </summary>
public sealed class ImageOwnMaskTests
{
    // Image 5, mask group 6, and object 7 for the image's own mask.
    private const string Page = "/MediaBox [0 0 10 10] /Resources << /XObject << /Im 5 0 R >> " +
        "/ExtGState << /G << /SMask << /S /Luminosity /G 6 0 R >> >> >> >>";

    private const string Black = "0 g 0 0 10 10 re f";

    private static readonly string HidingGroup =
        "<< /Type /XObject /Subtype /Form /BBox [0 0 10 10] /Group << /S /Transparency /CS /DeviceGray >> " +
        $"/Length {Black.Length} >>\nstream\n{Black}\nendstream";

    private const string Draw = "/G gs q 10 0 0 10 0 0 cm /Im Do Q";

    private static string Image(string entries, string hex) =>
        $"<< /Type /XObject /Subtype /Image /Width 1 /Height 1 /BitsPerComponent 8 {entries} " +
        $"/Filter /ASCIIHexDecode /Length {hex.Length + 1} >>\nstream\n{hex}>\nendstream";

    private static string RedImage(string more) => Image($"/ColorSpace /DeviceRGB {more}", "FF0000");

    private static string Show(byte[] p) => string.Join(",", p[..3]);

    private static byte[] Pixel(string content, params string[] objects) =>
        PdfDocumentTests.Pixel(PdfDocument.Open(Pdf.Pages([Page], [content], objects).AsMemory()).RenderPage(0), 5, 5);

    private static readonly string OpaqueGray = Image("/ColorSpace /DeviceGray", "FF");

    private const string PaintedStencil =
        "<< /Type /XObject /Subtype /Image /Width 1 /Height 1 /ImageMask true /BitsPerComponent 1 " +
        "/Filter /ASCIIHexDecode /Length 3 >>\nstream\n00>\nendstream";

    public static TheoryData<string, string> OwnMasks => new()
    {
        { "/SMask 7 0 R", OpaqueGray },
        { "/Mask 7 0 R", PaintedStencil },
        { "/Mask [0 0 0 0 0 0]", "null" },
    };

    [Theory]
    [MemberData(nameof(OwnMasks))]
    public void An_image_with_its_own_mask_ignores_the_soft_mask_of_the_graphics_state(string mask, string maskObject)
    {
        var pixel = Pixel(Draw, RedImage(mask), HidingGroup, maskObject);
        Assert.True(pixel[0] > 240 && pixel[1] < 15 && pixel[2] < 15, $"expected red, got {Show(pixel)}");
    }

    [Fact]
    public void An_image_without_its_own_mask_is_hidden_by_the_soft_mask_of_the_graphics_state()
    {
        var pixel = Pixel(Draw, RedImage(""), HidingGroup);
        Assert.True(pixel[0] > 240 && pixel[1] > 240 && pixel[2] > 240, $"expected white, got {Show(pixel)}");
    }

    [Fact]
    public void A_stencil_mask_is_hidden_by_the_soft_mask_of_the_graphics_state()
    {
        var pixel = Pixel("1 0 0 rg " + Draw, PaintedStencil, HidingGroup);
        Assert.True(pixel[0] > 240 && pixel[1] > 240 && pixel[2] > 240, $"expected white, got {Show(pixel)}");
    }

    [Fact]
    public void A_stencil_mask_shows_without_a_soft_mask_in_the_graphics_state()
    {
        // Guard for the test above: the same stencil, drawn without /G, paints red.
        var pixel = Pixel("1 0 0 rg q 10 0 0 10 0 0 cm /Im Do Q", PaintedStencil, HidingGroup);
        Assert.True(pixel[0] > 240 && pixel[1] < 15 && pixel[2] < 15, $"expected red, got {Show(pixel)}");
    }
}
