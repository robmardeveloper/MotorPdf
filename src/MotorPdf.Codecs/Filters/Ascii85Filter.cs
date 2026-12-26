namespace MotorPdf.Codecs.Filters;

/// <summary>
/// ASCII85Decode. Accepts 'z' for four zero bytes, white space anywhere, an optional "&lt;~" at the start,
/// and the end marker "~&gt;" or no end marker at all. A final group of n characters gives n-1 bytes.
/// </summary>
internal sealed class Ascii85Filter : IStreamFilter
{
    public string Name => "ASCII85Decode";

    public byte[] Decode(ReadOnlyMemory<byte> encoded, PdfDictionary? decodeParms, IPdfResolver resolver)
    {
        var data = encoded.Span;
        var output = new OutputBuffer(resolver.Limits, data.Length * 4 / 5);
        int i = 0;
        while (i < data.Length && IsWhite(data[i])) i++;
        if (i + 1 < data.Length && data[i] == (byte)'<' && data[i + 1] == (byte)'~') i += 2;

        Span<byte> group = stackalloc byte[4];
        uint value = 0;
        int count = 0;
        for (; i < data.Length; i++)
        {
            byte b = data[i];
            if (b == (byte)'~') break; // "~>" or a lone '~': the end either way
            if (b == (byte)'z' && count == 0)
            {
                output.Repeat(0, 4);
                continue;
            }
            if (b < (byte)'!' || b > (byte)'u') continue; // white space and stray characters
            value = unchecked(value * 85 + (uint)(b - '!')); // an overflowing group wraps instead of failing
            if (++count == 5)
            {
                Write(group, value);
                output.Add(group);
                value = 0;
                count = 0;
            }
        }

        if (count > 1)
        {
            // Pad the partial group with 'u' (84) and keep count-1 bytes.
            for (int k = count; k < 5; k++) value = unchecked(value * 85 + 84);
            Write(group, value);
            output.Add(group[..(count - 1)]);
        }
        return output.ToArray();
    }

    private static void Write(Span<byte> group, uint value)
    {
        group[0] = (byte)(value >> 24);
        group[1] = (byte)(value >> 16);
        group[2] = (byte)(value >> 8);
        group[3] = (byte)value;
    }

    private static bool IsWhite(byte b) => b is 0 or 9 or 10 or 12 or 13 or 32;
}
