using System.Buffers.Binary;

namespace MotorPdf.Codecs.Images.Jbig2;

/// <summary>Broken JBIG2 data: the segment that hit it stops the decoding and the page keeps what it has.</summary>
internal sealed class Jbig2DataException(string message) : Exception(message);

/// <summary>One segment: its header (T.88, 7.2) and where its data part is.</summary>
internal sealed class Jbig2Segment
{
    public required uint Number { get; init; }
    public required int Type { get; init; }
    public required uint[] Referred { get; init; }
    public required uint Page { get; init; }
    public required byte[] Source { get; init; }
    public required int Start { get; init; }
    public required int Length { get; set; }

    /// <summary>An immediate generic region whose length was not known when it was written (7.2.7).</summary>
    public bool UnknownLength { get; init; }

    public ReadOnlySpan<byte> Data => Source.AsSpan(Start, Length);

    /// <summary>
    /// The embedded organisation of PDF (ISO 32000, 7.4.7): segment header and data, one after the other,
    /// with no file header. A header cut short ends the list. A data part cut short keeps what there is.
    /// </summary>
    public static List<Jbig2Segment> ReadEmbedded(byte[] data, int start = 0)
    {
        var segments = new List<Jbig2Segment>();
        int pos = start;
        while (pos < data.Length)
        {
            var header = ReadHeader(data, ref pos);
            if (header is null) break;
            int length = header.UnknownLength ? FindUnknownLength(data, pos) : (int)Math.Min(header.Length, data.Length - pos);
            var segment = WithData(header, pos, length);
            segments.Add(segment);
            pos += length;
            if (segment.Type == 51) break;
        }
        return segments;
    }

    /// <summary>
    /// A stand-alone JBIG2 file (annex D): the file header, then the segments in the sequential organisation,
    /// or all the headers first and then all the data parts in the random-access one.
    /// </summary>
    public static List<Jbig2Segment> ReadFile(byte[] data)
    {
        ReadOnlySpan<byte> id = [0x97, 0x4A, 0x42, 0x32, 0x0D, 0x0A, 0x1A, 0x0A];
        if (data.Length < 9 || !data.AsSpan(0, 8).SequenceEqual(id)) return ReadEmbedded(data);
        int flags = data[8];
        int pos = (flags & 2) == 0 ? 13 : 9;
        if ((flags & 1) != 0) return ReadEmbedded(data, pos);

        var headers = new List<Jbig2Segment>();
        while (pos < data.Length)
        {
            var header = ReadHeader(data, ref pos);
            if (header is null) break;
            headers.Add(header);
            if (header.Type == 51) break;
        }
        var segments = new List<Jbig2Segment>();
        foreach (var header in headers)
        {
            if (pos > data.Length) break;
            int length = header.UnknownLength ? FindUnknownLength(data, pos) : (int)Math.Min(header.Length, data.Length - pos);
            segments.Add(WithData(header, pos, length));
            pos += length;
        }
        return segments;
    }

    private static Jbig2Segment WithData(Jbig2Segment header, int start, int length) => new()
    {
        Number = header.Number,
        Type = header.Type,
        Referred = header.Referred,
        Page = header.Page,
        Source = header.Source,
        Start = start,
        Length = length,
        UnknownLength = header.UnknownLength,
    };

    /// <summary>Reads one segment header. Null when the data ends inside it or it is not valid.</summary>
    private static Jbig2Segment? ReadHeader(byte[] data, ref int pos)
    {
        int p = pos;
        if (data.Length - p < 6) return null;
        uint number = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(p));
        int flags = data[p + 4];
        p += 5;

        long count = data[p] >> 5;
        if (count is 5 or 6) return null;
        if (count == 7)
        {
            if (data.Length - p < 4) return null;
            count = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(p)) & 0x1FFFFFFF;
            p += 4;
            long retainBytes = (count + 8) / 8;
            if (retainBytes > data.Length - p) return null;
            p += (int)retainBytes;
        }
        else
        {
            p++;
        }

        int size = number <= 256 ? 1 : number <= 65536 ? 2 : 4;
        if (count * size > data.Length - p) return null;
        var referred = new uint[count];
        for (int i = 0; i < count; i++, p += size)
            referred[i] = size switch
            {
                1 => data[p],
                2 => BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(p)),
                _ => BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(p)),
            };

        int pageSize = (flags & 0x40) != 0 ? 4 : 1;
        if (data.Length - p < pageSize + 4) return null;
        uint page = pageSize == 1 ? data[p] : BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(p));
        p += pageSize;
        uint length = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(p));
        p += 4;

        int type = flags & 0x3F;
        bool unknown = length == 0xFFFFFFFF;
        if (unknown && type != 38) return null;
        pos = p;
        return new Jbig2Segment
        {
            Number = number,
            Type = type,
            Referred = referred,
            Page = page,
            Source = data,
            Start = p,
            Length = unknown ? 0 : (int)Math.Min(length, int.MaxValue),
            UnknownLength = unknown,
        };
    }

    /// <summary>
    /// The length of an immediate generic region written before it was known (7.2.7 and 7.4.6.4): the data ends
    /// with 0xFF 0xAC (arithmetic) or 0x00 0x00 (MMR) and a four-byte row count, all after the 18th byte.
    /// </summary>
    private static int FindUnknownLength(byte[] data, int start)
    {
        if (data.Length - start < 18) return data.Length - start;
        bool mmr = (data[start + 17] & 1) != 0;
        byte first = mmr ? (byte)0x00 : (byte)0xFF, second = mmr ? (byte)0x00 : (byte)0xAC;
        for (int i = start + 18; i + 6 <= data.Length; i++)
            if (data[i] == first && data[i + 1] == second) return i + 6 - start;
        return data.Length - start;
    }
}
