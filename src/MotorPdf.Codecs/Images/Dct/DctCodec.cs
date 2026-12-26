namespace MotorPdf.Codecs.Images.Dct;

/// <summary>
/// DCTDecode: JPEG baseline and progressive, with the colour transform of the Adobe APP14 segment
/// or of /ColorTransform in /DecodeParms. Gives 8 bits per component, one to four components.
/// <para>
/// Which transform applies (ISO 32000 table 13): the Adobe segment wins when present. Otherwise /ColorTransform,
/// and without it three components are YCbCr (unless the component ids are 'R', 'G', 'B') and four are not transformed.
/// CMYK samples are given as they are stored. Adobe files store them inverted, and the PDF that holds them
/// says so with /Decode [1 0 1 0 1 0 1 0], which the image code applies.
/// </para>
/// </summary>
internal sealed class DctCodec : IImageCodec
{
    public string Name => "DCTDecode";

    public DecodedImage Decode(ReadOnlySpan<byte> data, PdfDictionary? decodeParms, PdfDictionary imageDictionary, IPdfResolver resolver)
    {
        long fallbackHeight = imageDictionary.GetInteger(resolver, "Height") ?? 0;
        // The input stays alive in the caller while the codec works, so it counts from the start.
        var budget = new MemoryBudget(resolver.Limits, held: data.Length);
        var jpeg = new JpegDecoder(data, budget, (int)Math.Clamp(fallbackHeight, 0, ushort.MaxValue));
        jpeg.Decode();

        int count = jpeg.Components.Length;
        int width = jpeg.Width, height = jpeg.Height;
        long size = (long)width * height * count;
        budget.Take(size, "JPEG samples");
        var samples = new byte[size];

        for (int i = 0; i < count; i++)
        {
            var c = jpeg.Components[i];
            var plane = jpeg.ComponentPlane(c, out int stride);
            Upsample(plane, stride, c.BlocksPerColumn * 8, jpeg, c, samples, i, count);
            budget.Give(plane.Length);
        }

        bool transform = NeedsTransform(jpeg, decodeParms?.GetInteger(resolver, "ColorTransform"));
        if (transform && count == 3) YccToRgb(samples, 3);
        else if (transform && count == 4) YccToRgb(samples, 4, invert: true);

        return new DecodedImage { Width = width, Height = height, Components = count, BitsPerComponent = 8, Samples = samples };
    }

    internal static bool NeedsTransform(JpegDecoder jpeg, long? colorTransform)
    {
        int count = jpeg.Components.Length;
        if (count is not (3 or 4)) return false;
        if (jpeg.AdobeTransform is int adobe) return adobe != 0;
        if (colorTransform is long ct) return ct != 0;
        if (count == 4) return false;
        var c = jpeg.Components;
        return !(c[0].Id == 'R' && c[1].Id == 'G' && c[2].Id == 'B');
    }

    /// <summary>
    /// Writes one component into the interleaved samples. A component with half the horizontal resolution
    /// (and maybe half the vertical one) is enlarged with the triangle filter JFIF decoders use: each new sample
    /// is 3/4 of the nearest stored one and 1/4 of the next nearest, in each direction. Other ratios repeat samples.
    /// </summary>
    private static void Upsample(byte[] plane, int stride, int planeHeight, JpegDecoder jpeg, JpegDecoder.Component c,
        byte[] samples, int index, int count)
    {
        int width = jpeg.Width, height = jpeg.Height;
        int maxH = jpeg.Components.Max(x => x.H), maxV = jpeg.Components.Max(x => x.V);
        // Samples of this component that belong to the image. Neighbours past them repeat the last one.
        int usedWidth = Math.Min(stride, (width * c.H + maxH - 1) / maxH);
        int usedHeight = Math.Min(planeHeight, (height * c.V + maxV - 1) / maxV);

        if (c.H == maxH && c.V == maxV)
        {
            for (int y = 0; y < height; y++)
            {
                int src = y * stride, dst = y * width * count + index;
                for (int x = 0; x < width; x++, dst += count) samples[dst] = plane[src + x];
            }
            return;
        }

        if (c.H * 2 == maxH && (c.V == maxV || c.V * 2 == maxV))
        {
            bool vertical = c.V * 2 == maxV;
            var sums = new int[usedWidth];
            for (int y = 0; y < height; y++)
            {
                int row = vertical ? y >> 1 : y;
                row = Math.Min(row, usedHeight - 1);
                if (vertical)
                {
                    // Upper output rows lean on the stored row above, lower ones on the row below.
                    int other = (y & 1) == 0 ? Math.Max(row - 1, 0) : Math.Min(row + 1, usedHeight - 1);
                    for (int i = 0; i < usedWidth; i++) sums[i] = 3 * plane[row * stride + i] + plane[other * stride + i];
                }
                else
                {
                    for (int i = 0; i < usedWidth; i++) sums[i] = 4 * plane[row * stride + i];
                }
                int dst = y * width * count + index;
                for (int x = 0; x < width; x++, dst += count)
                {
                    int i = Math.Min(x >> 1, usedWidth - 1);
                    int neighbour = (x & 1) == 0 ? Math.Max(i - 1, 0) : Math.Min(i + 1, usedWidth - 1);
                    // The rounding alternates between columns so the result has no bias, as in the JPEG reference code.
                    int bias = vertical ? ((x & 1) == 0 ? 8 : 7) : ((x & 1) == 0 ? 4 : 8);
                    samples[dst] = (byte)((3 * sums[i] + sums[neighbour] + bias) >> 4);
                }
            }
            return;
        }

        var columns = new int[width];
        for (int x = 0; x < width; x++) columns[x] = Math.Min(x * c.H / maxH, usedWidth - 1);
        for (int y = 0; y < height; y++)
        {
            int row = Math.Min(y * c.V / maxV, usedHeight - 1) * stride;
            int dst = y * width * count + index;
            for (int x = 0; x < width; x++, dst += count) samples[dst] = plane[row + columns[x]];
        }
    }

    /// <summary>
    /// YCbCr to RGB with the JFIF formulas. With four components (YCCK) the first three become CMY,
    /// the inverse of RGB, and K is left as it is.
    /// </summary>
    private static void YccToRgb(byte[] samples, int count, bool invert = false)
    {
        for (int i = 0; i + count <= samples.Length; i += count)
        {
            float y = samples[i], cb = samples[i + 1] - 128f, cr = samples[i + 2] - 128f;
            int r = Clamp(y + 1.402f * cr);
            int g = Clamp(y - 0.344136f * cb - 0.714136f * cr);
            int b = Clamp(y + 1.772f * cb);
            if (invert) { r = 255 - r; g = 255 - g; b = 255 - b; }
            samples[i] = (byte)r;
            samples[i + 1] = (byte)g;
            samples[i + 2] = (byte)b;
        }
    }

    private static int Clamp(float v) => Math.Clamp((int)MathF.Round(v), 0, 255);
}
