namespace MotorPdf.Core.Tests;

public partial class InterpreterTests
{
    [Fact]
    public void Short_image_data_counts_its_copy_into_the_full_buffer()
    {
        // 100 x 100 gray needs 10,000 bytes and the stream gives 4. Filling the missing rows copies the 4 bytes into
        // a full buffer, so for a moment 10,004 bytes are alive. The samples alone fit 10,002, the copy does not.
        Assert.Empty(RenderShortImage(10_002).Images);
        Assert.Single(RenderShortImage(10_004).Images);
    }

    private static RecordingDevice RenderShortImage(long limit)
    {
        var pdf = TestPdf.Simple("/MediaBox [0 0 200 100] /Contents 4 0 R /Resources << /XObject << /I 5 0 R >> >>");
        Stream(pdf, 4, "", TestPdf.Latin1("/I Do"));
        Stream(pdf, 5, "/Type /XObject /Subtype /Image /Width 100 /Height 100 /ColorSpace /DeviceGray /BitsPerComponent 8",
            [0, 0, 0, 0]);
        pdf.ClassicXref("<< /Size 100 /Root 1 0 R >>");
        var doc = ParsedDocument.Open(pdf.ToArray(), Parts(DecodeLimits.Default with { MaxDecodedStreamBytes = limit }),
            cancellation: TestContext.Current.CancellationToken);
        var device = new RecordingDevice(200, 100);
        PageRenderer.Render(doc, doc.Pages[0], device);
        return device;
    }
}
