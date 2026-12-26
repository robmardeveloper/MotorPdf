using System.Text;
using MotorPdf.Codecs.Filters;

namespace MotorPdf.Codecs.Tests;

public class SimpleFilterTests
{
    private static readonly TestResolver R = new();
    private static byte[] A(string s) => Encoding.Latin1.GetBytes(s);

    [Theory]
    [InlineData("48656C6C6F>", "Hello")]
    [InlineData("48 65\n6c 6C\t6f", "Hello")]   // white space and no end marker
    [InlineData("414>", "A@")]                  // lone final digit counts as 40
    [InlineData("41xx42>4343", "AB")]           // stray characters skipped, stops at '>'
    [InlineData("", "")]
    public void AsciiHex(string input, string expected) =>
        Assert.Equal(A(expected), new AsciiHexFilter().Decode(A(input), null, R));

    [Theory]
    [InlineData("87cURD]j7BEbo7~>", "Hello world")]
    [InlineData("<~87cURD]j7BEbo7~>", "Hello world")]
    [InlineData("87cUR D]j7B\nEbo7", "Hello world")]   // spaces in the middle and no end marker
    [InlineData("z~>", "\0\0\0\0")]
    [InlineData("zz", "\0\0\0\0\0\0\0\0")]
    [InlineData("5l~>", "A")]                            // partial group of 2 characters gives 1 byte
    [InlineData("~>", "")]
    public void Ascii85(string input, string expected) =>
        Assert.Equal(A(expected), new Ascii85Filter().Decode(A(input), null, R));

    [Fact]
    public void Ascii85_RoundTripsEveryLength()
    {
        var rng = new Random(85);
        for (int n = 0; n < 40; n++)
        {
            var data = new byte[n];
            rng.NextBytes(data);
            Assert.Equal(data, new Ascii85Filter().Decode(Encoders.Ascii85(data), null, R));
        }
    }

    [Fact]
    public void Ascii85_OverflowingGroupDoesNotThrow() =>
        Assert.Equal(4, new Ascii85Filter().Decode(A("uuuuu~>"), null, R).Length);

    [Fact]
    public void RunLength_LiteralsRunsAndEnd()
    {
        byte[] input = [2, (byte)'a', (byte)'b', (byte)'c', 254, (byte)'x', 128, 0, (byte)'q'];
        Assert.Equal(A("abcxxx"), new RunLengthFilter().Decode(input, null, R));
    }

    [Fact]
    public void RunLength_TruncatedKeepsWhatIsThere()
    {
        Assert.Equal(A("ab"), new RunLengthFilter().Decode(new byte[] { 5, (byte)'a', (byte)'b' }, null, R));
        Assert.Equal(A("a"), new RunLengthFilter().Decode(new byte[] { 0, (byte)'a', 200 }, null, R));
    }

    [Fact]
    public void RunLength_BombHitsTheLimit()
    {
        var input = new byte[2000];
        for (int i = 0; i < input.Length; i += 2) { input[i] = 129; input[i + 1] = 7; } // 128 bytes per pair
        var small = new TestResolver(new DecodeLimits { MaxDecodedStreamBytes = 10_000 });
        Assert.Throws<PdfLimitException>(() => new RunLengthFilter().Decode(input, null, small));
    }

    [Fact]
    public void Cancellation_IsChecked()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var cancelled = new TestResolver(new DecodeLimits { Cancellation = cts.Token });
        var input = new byte[20_000];
        for (int i = 0; i < input.Length; i += 2) input[i] = 129;
        Assert.ThrowsAny<OperationCanceledException>(() => new RunLengthFilter().Decode(input, null, cancelled));
    }

    [Fact]
    public void Catalog_HasTheFiveFilters() =>
        Assert.Equal(
            ["FlateDecode", "LZWDecode", "ASCII85Decode", "ASCIIHexDecode", "RunLengthDecode", "BrotliDecode"],
            StandardFilters.All.Select(f => f.Name));
}
