namespace MotorPdf.Codecs.Images.Jbig2;

/// <summary>
/// The JBIG2Decode filter (ISO 32000-2, 8.4.4 and 7.4.7). The stream holds the segments of one page in the
/// embedded organisation, and /JBIG2Globals the segments shared by several images, decoded first.
/// A file header shall not be there, and should be removed if it is (7.4.7), so a stream or globals that start
/// with one are read as a JBIG2 file.
/// JBIG2 writes 1 for black and PDF reads 0 as black in an image of one bit, so the output is inverted.
/// </summary>
internal sealed class Jbig2Codec : IImageCodec
{
    public string Name => "JBIG2Decode";

    public DecodedImage Decode(ReadOnlySpan<byte> data, PdfDictionary? decodeParms, PdfDictionary imageDictionary, IPdfResolver resolver)
    {
        var limits = resolver.Limits;
        var segments = new List<Jbig2Segment>();
        // Alive while the page is decoded: the input the caller keeps, its copy here and the decoded globals.
        long held = 2L * data.Length;
        if (decodeParms?.Get(resolver, "JBIG2Globals") is PdfStream globals)
        {
            var bytes = resolver.DecodeStream(globals);
            held += bytes.Length;
            segments.AddRange(Jbig2Segment.ReadFile(bytes));
        }
        segments.AddRange(Jbig2Segment.ReadFile(data.ToArray()));

        var decoder = new Jbig2Decoder(limits, held: held);
        decoder.Process(segments);
        var page = decoder.Page;

        long width = imageDictionary.GetInteger(resolver, "Width") is long w and > 0 ? w : page?.Width ?? 1;
        long height = imageDictionary.GetInteger(resolver, "Height") is long h and > 0 ? h : page?.Height ?? 1;
        // Each side first, so the product below cannot overflow.
        if (width > int.MaxValue || height > int.MaxValue || width * height > limits.MaxImagePixels)
            throw new PdfLimitException($"JBIG2 image of {width}x{height} pixels is over the limit");
        long rowBytes = (width + 7) / 8;
        // The samples are made while the page and everything the decoder keeps are still alive.
        if (rowBytes * height > decoder.Left.MaxDecodedStreamBytes)
            throw new PdfLimitException("JBIG2 image over the size limit, counting the copies alive while decoding");

        var samples = new byte[rowBytes * height];
        samples.AsSpan().Fill(0xFF);
        if (page is not null)
        {
            int rows = (int)Math.Min(height, page.Height);
            int copy = (int)Math.Min(rowBytes, page.Stride);
            for (int y = 0; y < rows; y++)
            {
                var source = page.Data.AsSpan(y * page.Stride, copy);
                var target = samples.AsSpan((int)(y * rowBytes), copy);
                for (int i = 0; i < copy; i++) target[i] = (byte)~source[i];
            }
            // Bits past the page width in the last copied byte stay white.
            int extra = (int)(Math.Min(width, page.Width) & 7);
            if (extra != 0 && page.Width < width)
            {
                byte mask = (byte)(0xFF >> extra);
                for (int y = 0; y < rows; y++) samples[y * rowBytes + copy - 1] |= mask;
            }
        }
        return new DecodedImage
        {
            Width = (int)width,
            Height = (int)height,
            Components = 1,
            BitsPerComponent = 1,
            Samples = samples,
        };
    }
}
