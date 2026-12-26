namespace MotorPdf.Codecs.Filters;

/// <summary>
/// LZWDecode with variable code length (9 to 12 bits), EarlyChange (1 by default) and the predictors.
/// A code that is not in the table ends the stream. A full table without a clear code keeps 12-bit codes
/// and stops adding entries, as the common readers do.
/// </summary>
internal sealed class LzwFilter : IStreamFilter
{
    private const int ClearCode = 256, EndCode = 257, FirstFree = 258, MaxEntries = 4096;

    public string Name => "LZWDecode";

    public byte[] Decode(ReadOnlyMemory<byte> encoded, PdfDictionary? decodeParms, IPdfResolver resolver)
    {
        var data = encoded.Span;
        int earlyChange = 1;
        if (decodeParms is not null && decodeParms.GetInteger(resolver, "EarlyChange") is { } e)
            earlyChange = e == 0 ? 0 : 1;
        var raw = Run(data, earlyChange, resolver.Limits);
        return Predictor.Apply(raw, decodeParms, resolver);
    }

    internal static byte[] Run(ReadOnlySpan<byte> data, int earlyChange, DecodeLimits limits)
    {
        var output = new OutputBuffer(limits, data.Length * 3);

        // Every decoded string is written whole to the output, so a table entry is just a slice of the
        // output: where it starts and how long it is. Entries 0 to 255 are the single bytes.
        var start = new int[MaxEntries];
        var length = new int[MaxEntries];
        int next = FirstFree;
        int codeLength = 9;
        int previousStart = -1, previousLength = 0; // slice of the previous string, -1 after a clear

        int bytePos = 0;
        uint bitBuffer = 0;
        int bitCount = 0;

        while (true)
        {
            while (bitCount < codeLength && bytePos < data.Length)
            {
                bitBuffer = (bitBuffer << 8) | data[bytePos++];
                bitCount += 8;
            }
            if (bitCount < codeLength) break; // end of data without an end code
            int code = (int)((bitBuffer >> (bitCount - codeLength)) & ((1u << codeLength) - 1));
            bitCount -= codeLength;

            if (code == ClearCode)
            {
                next = FirstFree;
                codeLength = 9;
                previousStart = -1;
                continue;
            }
            if (code == EndCode) break;

            int outStart = output.Length;
            if (code < 256)
            {
                output.Add((byte)code);
            }
            else if (code < next && previousStart >= 0)
            {
                output.CopyFromSelf(start[code], length[code]);
            }
            else if (code == next && previousStart >= 0)
            {
                // The KwKwK case: the previous string followed by its own first byte.
                output.CopyFromSelf(previousStart, previousLength);
                output.Add(output[previousStart]);
            }
            else
            {
                break; // a code that is not in the table: keep what was decoded so far
            }

            if (previousStart >= 0 && next < MaxEntries)
            {
                // New entry: the previous string plus the first byte of this one. The previous string ends
                // right where this one starts, so the entry is a contiguous slice of the output.
                start[next] = previousStart;
                length[next] = previousLength + 1;
                next++;
                if (next + earlyChange >= (1 << codeLength) && codeLength < 12) codeLength++;
            }
            previousStart = outStart;
            previousLength = output.Length - outStart;
        }
        return output.ToArray();
    }
}
