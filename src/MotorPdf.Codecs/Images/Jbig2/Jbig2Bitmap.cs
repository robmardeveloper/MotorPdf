namespace MotorPdf.Codecs.Images.Jbig2;

/// <summary>How a region is drawn onto the page or onto another bitmap (T.88, 7.4.1.5 and 6.4.10).</summary>
internal enum CombinationOperator { Or = 0, And = 1, Xor = 2, Xnor = 3, Replace = 4 }

/// <summary>
/// A bitmap of one bit per pixel, 1 for black as JBIG2 counts it. Rows start on a byte and the first pixel
/// is the high bit. Reading outside the bitmap gives 0, as every JBIG2 template asks.
/// </summary>
internal sealed class Jbig2Bitmap
{
    public int Width { get; }
    public int Height { get; private set; }
    public int Stride { get; }
    public byte[] Data { get; private set; }

    public Jbig2Bitmap(int width, int height)
    {
        Width = width;
        Height = height;
        Stride = (width + 7) >> 3;
        Data = new byte[(long)Stride * height];
    }

    /// <summary>Checks a size against the limits before anything is allocated.</summary>
    public static void CheckSize(long width, long height, DecodeLimits limits)
    {
        if (width < 0 || height < 0 || width > int.MaxValue || height > int.MaxValue)
            throw new PdfLimitException($"JBIG2 bitmap of {width}x{height} pixels is over the limit");
        if (width * height > limits.MaxImagePixels)
            throw new PdfLimitException($"JBIG2 bitmap of {width}x{height} pixels is over the limit");
        // The callers lower the memory limit by what stays alive meanwhile (input, page, symbols, regions).
        if ((width + 7) / 8 * height > limits.MaxDecodedStreamBytes)
            throw new PdfLimitException($"JBIG2 bitmap of {width}x{height} pixels takes more memory than the limit leaves");
    }

    public int Get(int x, int y) =>
        (uint)x < (uint)Width && (uint)y < (uint)Height ? (Data[y * Stride + (x >> 3)] >> (7 - (x & 7))) & 1 : 0;

    public void Set(int x, int y, int value)
    {
        if ((uint)x >= (uint)Width || (uint)y >= (uint)Height) return;
        int i = y * Stride + (x >> 3);
        int mask = 0x80 >> (x & 7);
        Data[i] = (byte)(value != 0 ? Data[i] | mask : Data[i] & ~mask);
    }

    public void Fill(int value) => Data.AsSpan().Fill(value != 0 ? (byte)0xFF : (byte)0);

    /// <summary>Copies row <paramref name="from"/> onto row <paramref name="to"/>.</summary>
    public void CopyRow(int from, int to) =>
        Data.AsSpan(from * Stride, Stride).CopyTo(Data.AsSpan(to * Stride, Stride));

    /// <summary>The pixels of the rectangle at (<paramref name="x"/>, <paramref name="y"/>). Outside, they are 0.</summary>
    public Jbig2Bitmap Crop(int x, int y, int width, int height)
    {
        var result = new Jbig2Bitmap(width, height);
        for (int j = 0; j < height; j++)
        {
            if ((uint)(y + j) >= (uint)Height) continue;
            for (int i = 0; i < width; i++)
                if (Get(x + i, y + j) != 0) result.Set(i, j, 1);
        }
        return result;
    }

    /// <summary>Grows the bitmap to <paramref name="height"/> rows, filling the new ones with <paramref name="value"/>.</summary>
    public void GrowTo(int height, int value)
    {
        if (height <= Height) return;
        var data = new byte[(long)Stride * height];
        Data.CopyTo(data, 0);
        if (value != 0) data.AsSpan(Data.Length).Fill(0xFF);
        Data = data;
        Height = height;
    }

    /// <summary>Draws <paramref name="source"/> with its top left corner at (<paramref name="x"/>, <paramref name="y"/>). The part outside is dropped.</summary>
    public void Compose(Jbig2Bitmap source, int x, int y, CombinationOperator op)
    {
        int x0 = Math.Max(0, x), y0 = Math.Max(0, y);
        int x1 = (int)Math.Min(Width, (long)x + source.Width), y1 = (int)Math.Min(Height, (long)y + source.Height);
        for (int py = y0; py < y1; py++)
        {
            int row = py * Stride;
            for (int px = x0; px < x1; px++)
            {
                int s = source.Get(px - x, py - y);
                int i = row + (px >> 3);
                int shift = 7 - (px & 7);
                int d = (Data[i] >> shift) & 1;
                int r = op switch
                {
                    CombinationOperator.Or => d | s,
                    CombinationOperator.And => d & s,
                    CombinationOperator.Xor => d ^ s,
                    CombinationOperator.Xnor => (d ^ s) ^ 1,
                    _ => s,
                };
                if (r != d) Data[i] ^= (byte)(1 << shift);
            }
        }
    }
}
