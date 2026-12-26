using System.Text;
using MotorPdf.Codecs.Filters;
using static MotorPdf.Codecs.Tests.TestResolver;

namespace MotorPdf.Codecs.Tests;

public class CompressionFilterTests
{
    private static readonly TestResolver R = new();

    private static byte[] Sample(int n, int seed = 1)
    {
        // Text-like data: compressible but not trivial.
        var rng = new Random(seed);
        var words = new[] { "page ", "stream ", "obj ", "endobj ", "0 0 1 rg ", "BT ", "ET ", "q ", "Q " };
        var sb = new StringBuilder();
        while (sb.Length < n) sb.Append(words[rng.Next(words.Length)]).Append(rng.Next(1000));
        return Encoding.Latin1.GetBytes(sb.ToString(0, n));
    }

    // ---- Flate ----

    [Fact]
    public void Flate_ZlibRoundTrip()
    {
        var data = Sample(100_000);
        Assert.Equal(data, new FlateFilter().Decode(Encoders.Zlib(data), null, R));
    }

    [Fact]
    public void Flate_WrongAdlerChecksumIsIgnored()
    {
        var data = Sample(5000);
        var z = Encoders.Zlib(data);
        z[^1] ^= 0xFF;
        Assert.Equal(data, new FlateFilter().Decode(z, null, R));
    }

    [Fact]
    public void Flate_RawDeflateWithoutHeader()
    {
        var data = Sample(5000);
        Assert.Equal(data, new FlateFilter().Decode(Encoders.Deflate(data), null, R));
    }

    [Fact]
    public void Flate_BrokenHeaderBytes()
    {
        var data = Sample(5000);
        var z = Encoders.Zlib(data);
        z[0] = 0x00; z[1] = 0x00; // not a zlib header and not valid deflate at byte 0
        _ = new FlateFilter().Decode(z, null, R); // must not throw
    }

    [Fact]
    public void Flate_TruncatedKeepsThePrefix()
    {
        var data = Sample(200_000);
        var z = Encoders.Zlib(data);
        var cut = z.AsSpan(0, z.Length / 2).ToArray();
        var result = new FlateFilter().Decode(cut, null, R);
        Assert.True(result.Length > 0);
        Assert.Equal(data.AsSpan(0, result.Length).ToArray(), result);
    }

    [Fact]
    public void Flate_GarbageDoesNotThrow()
    {
        var rng = new Random(7);
        for (int i = 0; i < 200; i++)
        {
            var junk = new byte[rng.Next(0, 300)];
            rng.NextBytes(junk);
            _ = new FlateFilter().Decode(junk, null, R);
        }
    }

    [Fact]
    public void Flate_BombHitsTheLimit()
    {
        var bomb = Encoders.Zlib(new byte[50_000_000]); // about 50 KB compressed
        var small = new TestResolver(new DecodeLimits { MaxDecodedStreamBytes = 1_000_000 });
        Assert.Throws<PdfLimitException>(() => new FlateFilter().Decode(bomb, null, small));
    }

    [Fact]
    public void Flate_CutStreamOfZerosReservesNoMoreThanTheLimit()
    {
        // A damaged bomb: the stream is cut, so what was inflated is kept. The memory reserved while decoding,
        // counting the pieces of the output and its final copy, stays under the limit.
        const int limit = 64 << 20;
        var encoded = Encoders.Zlib(new byte[30 << 20]);
        var cut = encoded.AsMemory(0, encoded.Length * 9 / 10);
        var small = new TestResolver(new DecodeLimits { MaxDecodedStreamBytes = limit });
        new FlateFilter().Decode(cut, null, small); // warms up the code, so the count below is only the decoding

        long before = GC.GetAllocatedBytesForCurrentThread();
        var output = new FlateFilter().Decode(cut, null, small);
        long reserved = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.InRange(output.Length, 20 << 20, 30 << 20);
        Assert.True(reserved <= limit, $"{reserved} bytes reserved for a limit of {limit}");
    }

    [Fact]
    public void Flate_CutStreamThatWouldNeedMoreThanTheLimitWithItsCopyThrows()
    {
        // 40 MiB of output and its copy do not fit in 64 MiB.
        var encoded = Encoders.Zlib(new byte[45 << 20]);
        var small = new TestResolver(new DecodeLimits { MaxDecodedStreamBytes = 64 << 20 });
        Assert.Throws<PdfLimitException>(() => new FlateFilter().Decode(encoded.AsMemory(0, encoded.Length * 9 / 10), null, small));
    }

    [Fact]
    public void Flate_ValidStreamOf200MegabytesOpensWithTheDefaultLimit()
    {
        var output = new FlateFilter().Decode(Encoders.Zlib(new byte[200 << 20]), null, R);
        Assert.Equal(200 << 20, output.Length);
    }

    // ---- Brotli ----

    [Fact]
    public void Brotli_RoundTrip()
    {
        var data = Sample(100_000);
        Assert.Equal(data, new BrotliFilter().Decode(Encoders.Brotli(data), null, R));
    }

    [Fact]
    public void Brotli_WithPngPredictor()
    {
        const int columns = 37, colors = 3;
        var data = Sample(columns * colors * 20, seed: 7);
        var predicted = Encoders.PngPredict(data, columns * colors, colors, -1);
        var parms = Dict(("Predictor", Int(12)), ("Colors", Int(colors)), ("Columns", Int(columns)));
        Assert.Equal(data, new BrotliFilter().Decode(Encoders.Brotli(predicted), parms, R));
    }

    [Fact]
    public void Brotli_CutStreamKeepsWhatWasDecoded()
    {
        var data = Sample(200_000);
        var encoded = Encoders.Brotli(data);
        var result = new BrotliFilter().Decode(encoded.AsMemory(0, encoded.Length / 2), null, R);
        Assert.True(result.Length < data.Length);
        Assert.Equal(data.AsSpan(0, result.Length).ToArray(), result);
    }

    [Theory]
    [InlineData(new byte[0])]
    [InlineData(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF })]
    [InlineData(new byte[] { 0x1B, 0x03, 0x00 })]
    public void Brotli_EmptyOrJunkDoesNotThrow(byte[] junk)
    {
        _ = new BrotliFilter().Decode(junk, null, R);
    }

    [Fact]
    public void Brotli_BombHitsTheLimit()
    {
        var bomb = Encoders.Brotli(new byte[50_000_000]);
        var small = new TestResolver(new DecodeLimits { MaxDecodedStreamBytes = 1_000_000 });
        Assert.Throws<PdfLimitException>(() => new BrotliFilter().Decode(bomb, null, small));
    }

    // ---- Predictors ----

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(-1)] // a different type on every row
    public void Png_PredictorEveryType(int type)
    {
        const int columns = 37, colors = 3;
        var data = Sample(columns * colors * 20, seed: type + 10);
        var predicted = Encoders.PngPredict(data, columns * colors, colors, type);
        var parms = Dict(("Predictor", Int(12)), ("Colors", Int(colors)), ("Columns", Int(columns)));
        Assert.Equal(data, new FlateFilter().Decode(Encoders.Zlib(predicted), parms, R));
    }

    [Fact]
    public void Png_Predictor16BitsAndPartialLastRow()
    {
        // 16-bit samples: 2 bytes per pixel and component. The last row is cut short.
        const int columns = 5;
        var data = Sample(columns * 2 * 4 + 3);
        var predicted = Encoders.PngPredict(data, columns * 2, 2, -1);
        var parms = Dict(("Predictor", Int(15)), ("BitsPerComponent", Int(16)), ("Columns", Int(columns)));
        Assert.Equal(data, new FlateFilter().Decode(Encoders.Zlib(predicted), parms, R));
    }

    [Fact]
    public void Png_DefaultsWhenParametersMissing()
    {
        // Colors 1, BitsPerComponent 8, Columns 1: one byte per row.
        byte[] predicted = [2, 5, 2, 1, 2, 1];
        var parms = Dict(("Predictor", Int(10)));
        Assert.Equal(new byte[] { 5, 6, 7 }, new FlateFilter().Decode(Encoders.Zlib(predicted), parms, R));
    }

    [Fact]
    public void Tiff_Predictor8Bits()
    {
        byte[] encoded = [10, 20, 1, 1, 1, 1, /* row 2 */ 0, 0, 5, 5, 5, 5];
        var parms = Dict(("Predictor", Int(2)), ("Colors", Int(2)), ("Columns", Int(3)));
        Assert.Equal(new byte[] { 10, 20, 11, 21, 12, 22, 0, 0, 5, 5, 10, 10 },
            new FlateFilter().Decode(Encoders.Zlib(encoded), parms, R));
    }

    [Fact]
    public void Tiff_Predictor16Bits()
    {
        byte[] encoded = [0x01, 0x00, 0x00, 0xFF, 0x00, 0x01];
        var parms = Dict(("Predictor", Int(2)), ("BitsPerComponent", Int(16)), ("Columns", Int(3)));
        Assert.Equal(new byte[] { 0x01, 0x00, 0x01, 0xFF, 0x02, 0x00 },
            new FlateFilter().Decode(Encoders.Zlib(encoded), parms, R));
    }

    [Fact]
    public void Tiff_Predictor1Bit()
    {
        // Samples 1,0,0,0,1,0,0,0 as differences give 1,1,1,1,0,0,0,0.
        byte[] encoded = [0b1000_1000];
        var parms = Dict(("Predictor", Int(2)), ("BitsPerComponent", Int(1)), ("Columns", Int(8)));
        Assert.Equal(new byte[] { 0b1111_0000 }, new FlateFilter().Decode(Encoders.Zlib(encoded), parms, R));
    }

    [Theory]
    [InlineData(12)] // PNG
    [InlineData(2)]  // TIFF
    public void Predictor_MoreThan32ColoursAreKept(int predictor)
    {
        // Table 8 only asks for 1 or more colours. 40 colours of 8 bits: 40 bytes per pixel.
        const int columns = 3, colors = 40;
        var data = Sample(columns * colors * 4, seed: 7);
        byte[] predicted = predictor == 2 ? TiffPredict(data, columns * colors, colors) : Encoders.PngPredict(data, columns * colors, colors, -1);
        var parms = Dict(("Predictor", Int(predictor)), ("Colors", Int(colors)), ("Columns", Int(columns)));
        Assert.Equal(data, new FlateFilter().Decode(Encoders.Zlib(predicted), parms, R));
    }

    private static byte[] TiffPredict(byte[] data, int rowBytes, int step)
    {
        var output = (byte[])data.Clone();
        for (int row = 0; row < data.Length; row += rowBytes)
            for (int i = rowBytes - 1; i >= step; i--) output[row + i] = (byte)(data[row + i] - data[row + i - step]);
        return output;
    }

    [Fact]
    public void Predictor_AbsurdColourCountHitsTheLimit()
    {
        var parms = Dict(("Predictor", Int(12)), ("Colors", Int(1L << 40)), ("Columns", Int(1)));
        Assert.Throws<PdfLimitException>(() => new FlateFilter().Decode(Encoders.Zlib([0, 1, 2]), parms, R));
    }

    [Fact]
    public void Predictor_HugeColumnsHitTheLimit()
    {
        var parms = Dict(("Predictor", Int(12)), ("Colors", Int(32)), ("Columns", Int(30_000_000)), ("BitsPerComponent", Int(16)));
        var small = new TestResolver(new DecodeLimits { MaxDecodedStreamBytes = 1_000_000 });
        Assert.Throws<PdfLimitException>(() => new FlateFilter().Decode(Encoders.Zlib([0, 1, 2]), parms, small));
    }

    // ---- LZW ----

    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    public void Lzw_RoundTrip(int earlyChange)
    {
        var data = Sample(60_000); // big enough to fill the table several times
        var parms = earlyChange == 1 ? null : Dict(("EarlyChange", Int(0)));
        Assert.Equal(data, new LzwFilter().Decode(Encoders.Lzw(data, earlyChange), parms, R));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    public void Lzw_CodeWidthGrowsWhereTheStandardSays(int earlyChange)
    {
        // Written bit by bit here, not with the test encoder. After the clear code the n-th code (from 0) may be
        // the entry 257 + n, so it needs 10 bits from n = 255 and 11 bits from n = 767. EarlyChange 1 widens the
        // code one place earlier (7.4.4.2, table 9). Only literals are sent, so the output is the codes themselves.
        var literals = Enumerable.Range(0, 900).Select(i => (byte)(i * 7 + 3)).ToArray();
        var bits = new List<bool>();
        void Put(int code, int width) { for (int b = width - 1; b >= 0; b--) bits.Add(((code >> b) & 1) != 0); }
        int Width(int n) => n >= 767 - earlyChange ? 11 : n >= 255 - earlyChange ? 10 : 9;
        Put(256, 9);
        for (int n = 0; n < literals.Length; n++) Put(literals[n], Width(n));
        Put(257, Width(literals.Length));
        var encoded = new byte[(bits.Count + 7) / 8];
        for (int i = 0; i < bits.Count; i++) if (bits[i]) encoded[i >> 3] |= (byte)(0x80 >> (i & 7));
        var parms = Dict(("EarlyChange", Int(earlyChange)));
        Assert.Equal(literals, new LzwFilter().Decode(encoded, parms, R));
    }

    [Fact]
    public void Lzw_KwKwKCase()
    {
        var data = Encoding.Latin1.GetBytes("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");
        Assert.Equal(data, new LzwFilter().Decode(Encoders.Lzw(data), null, R));
    }

    [Fact]
    public void Lzw_SpecExample()
    {
        // The example from the PDF specification (7.4.4.2): 45 45 45 45 45 65 45 45 45 66.
        byte[] encoded = [0x80, 0x0B, 0x60, 0x50, 0x22, 0x0C, 0x0C, 0x85, 0x01];
        Assert.Equal(new byte[] { 45, 45, 45, 45, 45, 65, 45, 45, 45, 66 }, new LzwFilter().Decode(encoded, null, R));
    }

    [Fact]
    public void Lzw_FullTableWithoutClearCode()
    {
        var data = Sample(60_000, seed: 3);
        var encoded = Encoders.Lzw(data, clearWhenFull: false);
        Assert.Equal(data, new LzwFilter().Decode(encoded, null, R));
    }

    [Fact]
    public void Lzw_InvalidCodeStopsWithThePrefix()
    {
        // Clear, 'A', then code 300 which is not in the table yet.
        byte[] encoded = Bits((256, 9), (65, 9), (300, 9), (66, 9));
        Assert.Equal(new byte[] { 65 }, new LzwFilter().Decode(encoded, null, R));
    }

    [Fact]
    public void Lzw_TruncatedAndGarbageDoNotThrow()
    {
        var data = Sample(10_000);
        var encoded = Encoders.Lzw(data);
        var cut = new LzwFilter().Decode(encoded.AsMemory(0, encoded.Length / 2), null, R);
        Assert.Equal(data.AsSpan(0, cut.Length).ToArray(), cut);

        var rng = new Random(11);
        for (int i = 0; i < 200; i++)
        {
            var junk = new byte[rng.Next(0, 500)];
            rng.NextBytes(junk);
            _ = new LzwFilter().Decode(junk, null, R);
        }
    }

    [Fact]
    public void Lzw_BombHitsTheLimit()
    {
        var bomb = Encoders.Lzw(new byte[3_000_000]);
        var small = new TestResolver(new DecodeLimits { MaxDecodedStreamBytes = 100_000 });
        Assert.Throws<PdfLimitException>(() => new LzwFilter().Decode(bomb, null, small));
    }

    private static byte[] Bits(params (int Value, int Length)[] codes)
    {
        var bytes = new List<byte>();
        int acc = 0, count = 0;
        foreach (var (v, len) in codes)
            for (int i = len - 1; i >= 0; i--)
            {
                acc = (acc << 1) | ((v >> i) & 1);
                if (++count == 8) { bytes.Add((byte)acc); acc = 0; count = 0; }
            }
        if (count > 0) bytes.Add((byte)(acc << (8 - count)));
        return bytes.ToArray();
    }
}
