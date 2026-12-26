namespace MotorPdf.Codecs.Filters;

/// <summary>
/// ASCIIHexDecode. White space and stray characters are skipped, '>' ends the data, and a lone final
/// digit counts as if it were followed by 0.
/// </summary>
internal sealed class AsciiHexFilter : IStreamFilter
{
    public string Name => "ASCIIHexDecode";

    public byte[] Decode(ReadOnlyMemory<byte> encoded, PdfDictionary? decodeParms, IPdfResolver resolver)
    {
        var data = encoded.Span;
        var output = new OutputBuffer(resolver.Limits, data.Length / 2);
        int high = -1;
        foreach (byte b in data)
        {
            if (b == (byte)'>') break;
            int digit = HexValue(b);
            if (digit < 0) continue;
            if (high < 0) high = digit;
            else { output.Add((byte)((high << 4) | digit)); high = -1; }
        }
        if (high >= 0) output.Add((byte)(high << 4));
        return output.ToArray();
    }

    private static int HexValue(byte b) => b switch
    {
        >= (byte)'0' and <= (byte)'9' => b - '0',
        >= (byte)'a' and <= (byte)'f' => b - 'a' + 10,
        >= (byte)'A' and <= (byte)'F' => b - 'A' + 10,
        _ => -1,
    };
}
