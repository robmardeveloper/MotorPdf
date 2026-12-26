using MotorPdf.Codecs.Images.Jbig2;

namespace MotorPdf.Codecs.Tests;

public partial class Jbig2Tests
{
    [Fact]
    public void Jbig2_counts_the_input_the_page_and_the_samples_up_to_the_byte()
    {
        // A 400 x 400 page is 20,000 bytes and so are the samples made from it, while the page is still alive.
        // The input counts twice: the caller keeps it and the codec reads a copy.
        var data = Segment(0, 48, 1, PageInfo(400, 400));
        DecodedImage Decode(long limit) => new Jbig2Codec().Decode(data, null, SizeDict(400, 400),
            new TestResolver(DecodeLimits.Default with { MaxDecodedStreamBytes = limit }));

        long peak = 2L * data.Length + 2 * 20_000;
        Assert.Equal(20_000, Decode(peak).Samples.Length);
        Assert.Throws<PdfLimitException>(() => Decode(peak - 1));
        // The page fits alone, and the samples too.
        Assert.Throws<PdfLimitException>(() => Decode(20_000));
    }
}
