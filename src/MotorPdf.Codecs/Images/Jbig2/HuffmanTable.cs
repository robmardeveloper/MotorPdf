using System.Buffers.Binary;

namespace MotorPdf.Codecs.Images.Jbig2;

/// <summary>Reads the Huffman-coded parts of a segment bit by bit, most significant bit first.</summary>
internal sealed class Jbig2BitReader(byte[] source, int start, int length)
{
    private long _bit = (long)start * 8;

    /// <summary>The whole buffer the data part lives in.</summary>
    public byte[] Source { get; } = source;

    /// <summary>The byte after the last one this reader may read.</summary>
    public int End { get; } = start + length;

    /// <summary>The byte the next aligned read starts at.</summary>
    public int BytePosition => (int)((_bit + 7) >> 3);

    public int ReadBit()
    {
        if ((_bit >> 3) >= End) throw new Jbig2DataException("Huffman-coded data ended early");
        int bit = (Source[_bit >> 3] >> (7 - (int)(_bit & 7))) & 1;
        _bit++;
        return bit;
    }

    /// <summary>Reads <paramref name="count"/> bits, 32 at most, as an unsigned number.</summary>
    public long ReadBits(int count)
    {
        long value = 0;
        for (int i = 0; i < count; i++) value = (value << 1) | (uint)ReadBit();
        return value;
    }

    /// <summary>Skips the bits left in the byte being read.</summary>
    public void Align() => _bit = (_bit + 7) & ~7L;

    /// <summary>Skips <paramref name="count"/> whole bytes, after aligning.</summary>
    public void SkipBytes(long count)
    {
        Align();
        long bit = _bit + count * 8;
        if (count < 0 || (bit >> 3) > End) throw new Jbig2DataException("Huffman-coded data ended early");
        _bit = bit;
    }
}

/// <summary>
/// A Huffman table of T.88 annex B: lines with a prefix length, a range length and the low end of the range,
/// plus the optional lower range, upper range and out-of-band lines. Codes are assigned as B.3 describes.
/// </summary>
internal sealed class HuffmanTable
{
    private enum Kind : byte { Normal, Lower, Upper, OutOfBand }

    private readonly record struct Line(int PrefixLength, int RangeLength, int RangeLow, Kind Kind);

    private const int MaxPrefixLength = 62;

    private readonly Line[] _lines;
    private readonly long[] _firstCode;
    private readonly int[] _count;
    private readonly int[] _offset;
    private readonly int[] _byCode;

    private HuffmanTable(List<Line> lines)
    {
        _lines = [.. lines];
        int max = 0;
        foreach (var line in lines)
        {
            if (line.PrefixLength > MaxPrefixLength) throw new Jbig2DataException("Huffman prefix is too long");
            max = Math.Max(max, line.PrefixLength);
        }

        // B.3: count the codes of each length, then give consecutive codes to the lines of each length in order.
        _count = new int[max + 1];
        foreach (var line in lines)
            if (line.PrefixLength > 0) _count[line.PrefixLength]++;
        _firstCode = new long[max + 1];
        _offset = new int[max + 1];
        for (int length = 1; length <= max; length++)
        {
            _firstCode[length] = (_firstCode[length - 1] + _count[length - 1]) << 1;
            _offset[length] = _offset[length - 1] + _count[length - 1];
        }

        _byCode = new int[lines.Count];
        var next = (int[])_offset.Clone();
        for (int i = 0; i < lines.Count; i++)
            if (lines[i].PrefixLength > 0) _byCode[next[lines[i].PrefixLength]++] = i;
    }

    /// <summary>
    /// Decodes one value. Returns false for the out-of-band value. A bit string that matches no code is broken data.
    /// </summary>
    public bool TryDecode(Jbig2BitReader reader, out int value)
    {
        long code = 0;
        for (int length = 1; length < _count.Length; length++)
        {
            code = (code << 1) | (uint)reader.ReadBit();
            long k = code - _firstCode[length];
            if (k < 0 || k >= _count[length]) continue;
            var line = _lines[_byCode[_offset[length] + k]];
            if (line.Kind == Kind.OutOfBand)
            {
                value = 0;
                return false;
            }
            long offset = reader.ReadBits(line.RangeLength);
            long result = line.Kind == Kind.Lower ? line.RangeLow - offset : line.RangeLow + offset;
            if (result is < int.MinValue or > int.MaxValue) throw new Jbig2DataException("Huffman value out of range");
            value = (int)result;
            return true;
        }
        throw new Jbig2DataException("Bits that match no Huffman code");
    }

    /// <summary>Decodes a value where the out-of-band value has no meaning.</summary>
    public int Decode(Jbig2BitReader reader) =>
        TryDecode(reader, out int value) ? value : throw new Jbig2DataException("Out-of-band value where a number was expected");

    /// <summary>A table whose line <c>i</c> stands for the value <c>i</c> with a code of <c>lengths[i]</c> bits (0 for none).</summary>
    public static HuffmanTable FromLengths(ReadOnlySpan<int> lengths)
    {
        var lines = new List<Line>(lengths.Length);
        for (int i = 0; i < lengths.Length; i++) lines.Add(new Line(lengths[i], 0, i, Kind.Normal));
        return new HuffmanTable(lines);
    }

    /// <summary>A table of <paramref name="count"/> values coded with <paramref name="bits"/> bits each, code <c>i</c> for value <c>i</c>.</summary>
    public static HuffmanTable FixedLength(int count, int bits)
    {
        var lengths = new int[count];
        Array.Fill(lengths, bits);
        return FromLengths(lengths);
    }

    /// <summary>A table defined by a tables segment (7.4.13).</summary>
    public static HuffmanTable Parse(byte[] source, int start, int length)
    {
        var d = source.AsSpan(start, length);
        if (d.Length < 9) throw new Jbig2DataException("Tables segment is too short");
        int flags = d[0];
        bool oob = (flags & 1) != 0;
        int prefixBits = ((flags >> 1) & 7) + 1;
        int rangeBits = ((flags >> 4) & 7) + 1;
        int low = BinaryPrimitives.ReadInt32BigEndian(d[1..]);
        int high = BinaryPrimitives.ReadInt32BigEndian(d[5..]);
        if (low > high || low == int.MinValue) throw new Jbig2DataException("Tables segment with a wrong range");

        var reader = new Jbig2BitReader(source, start + 9, length - 9);
        var lines = new List<Line>();
        long current = low;
        while (current < high)
        {
            int prefix = (int)reader.ReadBits(prefixBits);
            int range = (int)reader.ReadBits(rangeBits);
            if (range > 32) throw new Jbig2DataException("Tables segment with a range over 32 bits");
            lines.Add(new Line(prefix, range, (int)current, Kind.Normal));
            current += 1L << range;
        }
        lines.Add(new Line((int)reader.ReadBits(prefixBits), 32, low - 1, Kind.Lower));
        lines.Add(new Line((int)reader.ReadBits(prefixBits), 32, high, Kind.Upper));
        if (oob) lines.Add(new Line((int)reader.ReadBits(prefixBits), 0, 0, Kind.OutOfBand));
        return new HuffmanTable(lines);
    }

    // Built once and never changed, so every decoder can share them, also from several threads.
    private static readonly HuffmanTable[] _standard = [.. Enumerable.Range(0, 16).Select(n => n == 0 ? null! : BuildStandard(n))];

    /// <summary>The standard table B.<paramref name="number"/>, 1 to 15.</summary>
    public static HuffmanTable Standard(int number) => _standard[number];

    private static HuffmanTable BuildStandard(int number) => number switch
    {
        // Normal lines as (range low, prefix length, range length), then the lower line (range low, prefix length),
        // the upper line and the out-of-band line. A prefix length of 0 means the table has no such line.
        1 => Build([0, 1, 4, 16, 2, 8, 272, 3, 16], 0, 0, 65808, 3, 0),
        2 => Build([0, 1, 0, 1, 2, 0, 2, 3, 0, 3, 4, 3, 11, 5, 6], 0, 0, 75, 6, 6),
        3 => Build([-256, 8, 8, 0, 1, 0, 1, 2, 0, 2, 3, 0, 3, 4, 3, 11, 5, 6], -257, 8, 75, 7, 6),
        4 => Build([1, 1, 0, 2, 2, 0, 3, 3, 0, 4, 4, 3, 12, 5, 6], 0, 0, 76, 5, 0),
        5 => Build([-255, 7, 8, 1, 1, 0, 2, 2, 0, 3, 3, 0, 4, 4, 3, 12, 5, 6], -256, 7, 76, 6, 0),
        6 => Build([-2048, 5, 10, -1024, 4, 9, -512, 4, 8, -256, 4, 7, -128, 5, 6, -64, 5, 5, -32, 4, 5,
            0, 2, 7, 128, 3, 7, 256, 3, 8, 512, 4, 9, 1024, 4, 10], -2049, 6, 2048, 6, 0),
        7 => Build([-1024, 4, 9, -512, 3, 8, -256, 4, 7, -128, 5, 6, -64, 5, 5, -32, 4, 5, 0, 4, 5,
            32, 5, 5, 64, 5, 6, 128, 4, 7, 256, 3, 8, 512, 3, 9, 1024, 3, 10], -1025, 5, 2048, 5, 0),
        8 => Build([-15, 8, 3, -7, 9, 1, -5, 8, 1, -3, 9, 0, -2, 7, 0, -1, 4, 0, 0, 2, 1, 2, 5, 0, 3, 6, 0,
            4, 3, 4, 20, 6, 1, 22, 4, 4, 38, 4, 5, 70, 5, 6, 134, 5, 7, 262, 6, 7, 390, 7, 8, 646, 6, 10],
            -16, 9, 1670, 9, 2),
        9 => Build([-31, 8, 4, -15, 9, 2, -11, 8, 2, -7, 9, 1, -5, 7, 1, -3, 4, 1, -1, 3, 1, 1, 3, 1, 3, 5, 1,
            5, 6, 1, 7, 3, 5, 39, 6, 2, 43, 4, 5, 75, 4, 6, 139, 5, 7, 267, 5, 8, 523, 6, 8, 779, 7, 9, 1291, 6, 11],
            -32, 9, 3339, 9, 2),
        10 => Build([-21, 7, 4, -5, 8, 0, -4, 7, 0, -3, 5, 0, -2, 2, 2, 2, 5, 0, 3, 6, 0, 4, 7, 0, 5, 8, 0,
            6, 2, 6, 70, 5, 5, 102, 6, 5, 134, 6, 6, 198, 6, 7, 326, 6, 8, 582, 6, 9, 1094, 6, 10, 2118, 7, 11],
            -22, 8, 4166, 8, 2),
        11 => Build([1, 1, 0, 2, 2, 1, 4, 4, 0, 5, 4, 1, 7, 5, 1, 9, 5, 2, 13, 6, 2, 17, 7, 2, 21, 7, 3,
            29, 7, 4, 45, 7, 5, 77, 7, 6], 0, 0, 141, 7, 0),
        12 => Build([1, 1, 0, 2, 2, 0, 3, 3, 1, 5, 5, 0, 6, 5, 1, 8, 6, 1, 10, 7, 0, 11, 7, 1, 13, 7, 2,
            17, 7, 3, 25, 7, 4, 41, 8, 5], 0, 0, 73, 8, 0),
        13 => Build([1, 1, 0, 2, 3, 0, 3, 4, 0, 4, 5, 0, 5, 4, 1, 7, 3, 3, 15, 6, 1, 17, 6, 2, 21, 6, 3,
            29, 6, 4, 45, 6, 5, 77, 7, 6], 0, 0, 141, 7, 0),
        14 => Build([-2, 3, 0, -1, 3, 0, 0, 1, 0, 1, 3, 0, 2, 3, 0], 0, 0, 0, 0, 0),
        15 => Build([-24, 7, 4, -8, 6, 2, -4, 5, 1, -2, 4, 0, -1, 3, 0, 0, 1, 0, 1, 3, 0, 2, 4, 0, 3, 5, 1,
            5, 6, 2, 9, 7, 4], -25, 7, 25, 7, 0),
        _ => throw new ArgumentOutOfRangeException(nameof(number)),
    };

    private static HuffmanTable Build(int[] normal, int lowerLow, int lowerPrefix, int upperLow, int upperPrefix, int oobPrefix)
    {
        var lines = new List<Line>();
        for (int i = 0; i < normal.Length; i += 3) lines.Add(new Line(normal[i + 1], normal[i + 2], normal[i], Kind.Normal));
        if (lowerPrefix > 0) lines.Add(new Line(lowerPrefix, 32, lowerLow, Kind.Lower));
        if (upperPrefix > 0) lines.Add(new Line(upperPrefix, 32, upperLow, Kind.Upper));
        if (oobPrefix > 0) lines.Add(new Line(oobPrefix, 0, 0, Kind.OutOfBand));
        return new HuffmanTable(lines);
    }
}
