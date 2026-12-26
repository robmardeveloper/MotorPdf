namespace MotorPdf.Core.Tests;

public partial class InterpreterTests
{
    private static RecordingDevice RenderMasked(string maskEntries, string imageExtra = "", string content = "/I Do",
        string resources = "")
    {
        var pdf = TestPdf.Simple($"/MediaBox [0 0 200 100] /Contents 4 0 R /Resources << /XObject << /I 5 0 R >> {resources} >>");
        Stream(pdf, 4, "", TestPdf.Latin1(content));
        Stream(pdf, 5, $"/Type /XObject /Subtype /Image /Width 2 /Height 1 /ColorSpace /DeviceGray /BitsPerComponent 8 /Mask 6 0 R {imageExtra}",
            [0, 0]);
        Stream(pdf, 6, $"/Type /XObject /Subtype /Image /Width 2 /Height 1 {maskEntries}", [0b0100_0000]);
        Stream(pdf, 7, "/Type /XObject /Subtype /Image /Width 2 /Height 1 /ColorSpace /DeviceGray /BitsPerComponent 8", [255, 0]);
        return RenderDocument(pdf);
    }

    [Fact]
    public void A_mask_stream_given_as_a_gray_image_is_read_as_a_soft_mask()
    {
        // Without /ImageMask the samples are opacity, as other readers take them: 1 paints, 0 hides.
        var gray = Assert.Single(RenderMasked("/ColorSpace /DeviceGray /BitsPerComponent 1 /Decode [0 1]").Images).Image;
        Assert.Null(gray.StencilMask);
        Assert.NotNull(gray.SoftMask);
        Assert.Equal([0, 1], gray.SoftMaskDecode!);

        // A real image mask stays a stencil mask, where 1 hides.
        var stencil = Assert.Single(RenderMasked("/ImageMask true /BitsPerComponent 1").Images).Image;
        Assert.NotNull(stencil.StencilMask);
        Assert.Null(stencil.SoftMask);

        // An /SMask wins: the gray /Mask is left as it was.
        var both = Assert.Single(RenderMasked("/ColorSpace /DeviceGray /BitsPerComponent 1", "/SMask 7 0 R").Images).Image;
        Assert.Equal(255, both.SoftMask!.Samples[0]);
        Assert.NotNull(both.StencilMask);
    }

    [Fact]
    public void A_stencil_filled_with_a_shading_pattern_carries_the_pattern()
    {
        var pdf = TestPdf.Simple("/MediaBox [0 0 200 100] /Contents 4 0 R /Resources << /XObject << /S 5 0 R >> " +
            "/Pattern << /P << /PatternType 2 /Shading << /ShadingType 2 /ColorSpace /DeviceRGB >> >> >> >>");
        Stream(pdf, 4, "", TestPdf.Latin1("/Pattern cs /P scn /S Do"));
        Stream(pdf, 5, "/Type /XObject /Subtype /Image /Width 2 /Height 1 /ImageMask true", [0b0100_0000]);
        var image = Assert.Single(RenderDocument(pdf).Images).Image;
        Assert.Null(image.Space);
        Assert.Null(image.StencilPaint);
        Assert.IsType<ShadingPaint>(image.StencilPattern);
    }
}
