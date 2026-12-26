namespace MotorPdf.Codecs.Filters;

/// <summary>
/// Undoes the PNG (Predictor 10 to 15) and TIFF (Predictor 2) predictors used by FlateDecode and LZWDecode.
/// The PNG filter type is read from the first byte of every row, whatever Predictor value is given.
/// </summary>
internal static class Predictor
{
    private readonly record struct Parameters(int Predictor, int Colors, int BitsPerComponent, int Columns);

    public static byte[] Apply(byte[] data, PdfDictionary? decodeParms, IPdfResolver resolver)
    {
        if (decodeParms is null) return data;
        var p = Read(decodeParms, resolver);
        if (p is null) return data;
        var limits = resolver.Limits;
        return p.Value.Predictor == 2 ? Tiff(data, p.Value, limits) : Png(data, p.Value, limits);
    }

    private static Parameters? Read(PdfDictionary parms, IPdfResolver r)
    {
        long predictor = parms.GetInteger(r, "Predictor") ?? 1;
        if (predictor != 2 && predictor < 10) return null; // 1 or unknown: no prediction
        long colors = parms.GetInteger(r, "Colors") ?? 1;
        long bpc = parms.GetInteger(r, "BitsPerComponent") ?? 8;
        long columns = parms.GetInteger(r, "Columns") ?? 1;
        // Table 8 only asks for 1 or more colours, so there is no upper bound here. A count so large that a row
        // cannot exist goes to the row size limit below.
        if (colors < 1) colors = 1;
        if (colors > int.MaxValue / 16) throw new PdfLimitException($"Predictor with {colors} colours is larger than the limit.");
        // Other out of range values: most readers ignore them rather than fail the stream.
        if (bpc is not (1 or 2 or 4 or 8 or 16)) bpc = 8;
        if (columns < 1 || columns > int.MaxValue / 64) columns = 1;
        return new Parameters((int)predictor, (int)colors, (int)bpc, (int)columns);
    }

    private static int RowBytes(in Parameters p, DecodeLimits limits)
    {
        long bits = (long)p.Colors * p.BitsPerComponent * p.Columns;
        long bytes = (bits + 7) / 8;
        if (bytes > limits.MaxDecodedStreamBytes || bytes > Array.MaxLength - 1)
            throw new PdfLimitException($"Predictor row of {bytes} bytes is larger than the limit.");
        return (int)bytes;
    }

    private static byte[] Png(byte[] data, in Parameters p, DecodeLimits limits)
    {
        int rowBytes = RowBytes(p, limits);
        int bpp = Math.Max(1, (p.Colors * p.BitsPerComponent + 7) / 8);
        int rows = (int)((data.Length + (long)rowBytes) / (rowBytes + 1)); // a final partial row counts
        // The predicted data stays alive while the output fills, so it counts against the limit.
        var output = new OutputBuffer(limits, (int)Math.Min((long)rows * rowBytes, int.MaxValue), held: data.Length);
        var previous = new byte[rowBytes];
        var current = new byte[rowBytes];
        var ct = limits.Cancellation;

        int pos = 0;
        while (pos < data.Length)
        {
            ct.ThrowIfCancellationRequested();
            int type = data[pos++];
            int n = Math.Min(rowBytes, data.Length - pos);
            data.AsSpan(pos, n).CopyTo(current);
            current.AsSpan(n).Clear();
            pos += n;

            switch (type)
            {
                case 1: // Sub
                    for (int i = bpp; i < n; i++) current[i] = (byte)(current[i] + current[i - bpp]);
                    break;
                case 2: // Up
                    for (int i = 0; i < n; i++) current[i] = (byte)(current[i] + previous[i]);
                    break;
                case 3: // Average
                    for (int i = 0; i < n; i++)
                    {
                        int left = i >= bpp ? current[i - bpp] : 0;
                        current[i] = (byte)(current[i] + ((left + previous[i]) >> 1));
                    }
                    break;
                case 4: // Paeth
                    for (int i = 0; i < n; i++)
                    {
                        int a = i >= bpp ? current[i - bpp] : 0;
                        int b = previous[i];
                        int c = i >= bpp ? previous[i - bpp] : 0;
                        current[i] = (byte)(current[i] + Paeth(a, b, c));
                    }
                    break;
                default: // 0 None, and unknown types are copied as they are
                    break;
            }

            output.Add(current.AsSpan(0, n));
            (previous, current) = (current, previous);
        }
        return output.ToArray();
    }

    private static int Paeth(int a, int b, int c)
    {
        int p = a + b - c;
        int pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
        if (pa <= pb && pa <= pc) return a;
        return pb <= pc ? b : c;
    }

    private static byte[] Tiff(byte[] data, in Parameters p, DecodeLimits limits)
    {
        int rowBytes = RowBytes(p, limits);
        var output = data; // undone in place: the data is the filter's own output, nobody else holds it
        var ct = limits.Cancellation;
        int colors = p.Colors, bpc = p.BitsPerComponent;

        for (int rowStart = 0; rowStart < output.Length; rowStart += rowBytes)
        {
            ct.ThrowIfCancellationRequested();
            int n = Math.Min(rowBytes, output.Length - rowStart);
            var row = output.AsSpan(rowStart, n);
            switch (bpc)
            {
                case 8:
                    for (int i = colors; i < n; i++) row[i] = (byte)(row[i] + row[i - colors]);
                    break;
                case 16:
                {
                    int step = colors * 2;
                    for (int i = step; i + 1 < n; i += 2)
                    {
                        int value = ((row[i] << 8) | row[i + 1]) + ((row[i - step] << 8) | row[i - step + 1]);
                        row[i] = (byte)(value >> 8);
                        row[i + 1] = (byte)value;
                    }
                    break;
                }
                default: // 1, 2 or 4 bits: work sample by sample
                {
                    int samples = n * 8 / bpc;
                    int mask = (1 << bpc) - 1;
                    for (int s = colors; s < samples; s++)
                    {
                        int value = (GetSample(row, s, bpc) + GetSample(row, s - colors, bpc)) & mask;
                        SetSample(row, s, bpc, value);
                    }
                    break;
                }
            }
        }
        return output;
    }

    private static int GetSample(Span<byte> row, int index, int bpc)
    {
        int bit = index * bpc;
        int shift = 8 - bpc - (bit & 7);
        return (row[bit >> 3] >> shift) & ((1 << bpc) - 1);
    }

    private static void SetSample(Span<byte> row, int index, int bpc, int value)
    {
        int bit = index * bpc;
        int shift = 8 - bpc - (bit & 7);
        int mask = ((1 << bpc) - 1) << shift;
        row[bit >> 3] = (byte)((row[bit >> 3] & ~mask) | (value << shift));
    }
}
