using System.IO.Compression;
using System.Runtime.InteropServices;

namespace MotorPdf.Codecs.Filters;

/// <summary>
/// FlateDecode. Uses the BCL deflate decoder in raw mode so a broken zlib header or a wrong Adler-32
/// checksum does not lose the data, which is common in real files.
/// </summary>
internal sealed class FlateFilter : IStreamFilter
{
    public string Name => "FlateDecode";

    public byte[] Decode(ReadOnlyMemory<byte> data, PdfDictionary? decodeParms, IPdfResolver resolver)
    {
        var raw = Inflate(data, resolver.Limits);
        return Predictor.Apply(raw, decodeParms, resolver);
    }

    internal static byte[] Inflate(ReadOnlyMemory<byte> data, DecodeLimits limits)
    {
        // Read in place when the bytes are part of an array, as they are when they come from the file.
        var input = MemoryMarshal.TryGetArray(data, out var segment) ? segment : new ArraySegment<byte>(data.ToArray());
        if (HasZlibHeader(input))
        {
            var result = InflateRaw(input, 2, limits, out bool failedAtOnce);
            if (!failedAtOnce) return result;
        }
        // No zlib header, or the header was a lie: try a raw deflate stream from the first byte.
        return InflateRaw(input, 0, limits, out _);
    }

    private static bool HasZlibHeader(ArraySegment<byte> d) =>
        d.Count >= 2 && (d[0] & 0x0F) == 8 && (d[0] >> 4) <= 7 && ((d[0] << 8) | d[1]) % 31 == 0;

    /// <param name="failedAtOnce">True when the stream was rejected before giving a single byte.</param>
    private static byte[] InflateRaw(ArraySegment<byte> input, int offset, DecodeLimits limits, out bool failedAtOnce)
    {
        var output = new OutputBuffer(limits, (int)Math.Min(input.Count * 4L, int.MaxValue));
        var chunk = new byte[16384];
        failedAtOnce = false;
        try
        {
            using var source = new MemoryStream(input.Array!, input.Offset + offset, input.Count - offset, writable: false);
            using var inflater = new DeflateStream(source, CompressionMode.Decompress);
            int read;
            while ((read = inflater.Read(chunk, 0, chunk.Length)) > 0)
                output.Add(chunk.AsSpan(0, read));
        }
        catch (InvalidDataException)
        {
            // Damaged data: keep what was decoded so far.
            failedAtOnce = output.Length == 0;
        }
        return output.ToArray();
    }
}
