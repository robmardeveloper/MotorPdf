namespace MotorPdf.Codecs.Filters;

/// <summary>
/// RunLengthDecode. A length byte of 0 to 127 copies the next n+1 bytes, 129 to 255 repeats the next byte
/// 257-n times, and 128 ends the data. A run cut short by the end of the data keeps what is there.
/// </summary>
internal sealed class RunLengthFilter : IStreamFilter
{
    public string Name => "RunLengthDecode";

    public byte[] Decode(ReadOnlyMemory<byte> encoded, PdfDictionary? decodeParms, IPdfResolver resolver)
    {
        var data = encoded.Span;
        var output = new OutputBuffer(resolver.Limits, data.Length * 2);
        int i = 0;
        while (i < data.Length)
        {
            int n = data[i++];
            if (n == 128) break;
            if (n < 128)
            {
                int count = Math.Min(n + 1, data.Length - i);
                output.Add(data.Slice(i, count));
                i += count;
            }
            else
            {
                if (i >= data.Length) break;
                output.Repeat(data[i++], 257 - n);
            }
        }
        return output.ToArray();
    }
}
