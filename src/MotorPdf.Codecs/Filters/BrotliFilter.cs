using System.Buffers;
using System.IO.Compression;

namespace MotorPdf.Codecs.Filters;

/// <summary>
/// BrotliDecode (RFC 7932). It is a proposed extension to PDF 2.0 and not part of ISO 32000-2:2020, but real files use
/// it, even for their cross-reference and object streams. Uses the BCL Brotli decoder. The predictors and the
/// damaged-data rule are the same as FlateDecode.
/// </summary>
internal sealed class BrotliFilter : IStreamFilter
{
    public string Name => "BrotliDecode";

    public byte[] Decode(ReadOnlyMemory<byte> data, PdfDictionary? decodeParms, IPdfResolver resolver)
    {
        var raw = Decompress(data, resolver.Limits);
        return Predictor.Apply(raw, decodeParms, resolver);
    }

    internal static byte[] Decompress(ReadOnlyMemory<byte> data, DecodeLimits limits)
    {
        // BrotliDecoder reports damaged or cut data as a status, not an exception (BrotliStream throws on damaged data).
        var input = data.Span;
        var output = new OutputBuffer(limits, (int)Math.Min(input.Length * 4L, int.MaxValue));
        var chunk = new byte[16384];
        using var decoder = new BrotliDecoder();
        while (true)
        {
            var status = decoder.Decompress(input, chunk, out int consumed, out int written);
            output.Add(chunk.AsSpan(0, written));
            input = input[consumed..];
            // Done, damaged (keep what was decoded so far) or cut short (no more input to give).
            if (status != OperationStatus.DestinationTooSmall || (consumed == 0 && written == 0)) break;
        }
        return output.ToArray();
    }
}
