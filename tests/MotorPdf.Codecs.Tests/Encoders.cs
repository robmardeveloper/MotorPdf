using System.IO.Compression;

namespace MotorPdf.Codecs.Tests;

/// <summary>Encoders used only to build test data inside the tests.</summary>
internal static class Encoders
{
    public static byte[] Zlib(byte[] data)
    {
        using var ms = new MemoryStream();
        using (var z = new ZLibStream(ms, CompressionLevel.Optimal)) z.Write(data);
        return ms.ToArray();
    }

    public static byte[] Deflate(byte[] data)
    {
        using var ms = new MemoryStream();
        using (var z = new DeflateStream(ms, CompressionLevel.Optimal)) z.Write(data);
        return ms.ToArray();
    }

    public static byte[] Brotli(byte[] data)
    {
        using var ms = new MemoryStream();
        using (var z = new BrotliStream(ms, CompressionLevel.Optimal)) z.Write(data);
        return ms.ToArray();
    }

    public static byte[] Ascii85(byte[] data)
    {
        var sb = new List<byte>();
        for (int i = 0; i < data.Length; i += 4)
        {
            int n = Math.Min(4, data.Length - i);
            uint v = 0;
            for (int k = 0; k < 4; k++) v = (v << 8) | (k < n ? data[i + k] : 0u);
            var group = new byte[5];
            for (int k = 4; k >= 0; k--) { group[k] = (byte)('!' + v % 85); v /= 85; }
            sb.AddRange(group.Take(n + 1));
        }
        sb.Add((byte)'~'); sb.Add((byte)'>');
        return sb.ToArray();
    }

    /// <summary>
    /// Plain LZW encoder. The code length follows the decoder's own state, so EarlyChange 0 and 1 both work.
    /// It writes a clear code at the start and, if asked, whenever the table fills up.
    /// </summary>
    public static byte[] Lzw(byte[] data, int earlyChange = 1, bool clearWhenFull = true)
    {
        var bits = new BitWriter();
        var table = new Dictionary<(int, byte), int>();
        int encNext = 258;
        // What the decoder will know when it reads the next code.
        int decNext = 258, codeLength = 9;
        bool decHasPrevious = false;

        void WriteData(int code)
        {
            bits.Write(code, codeLength);
            if (decHasPrevious && decNext < 4096)
            {
                decNext++;
                if (decNext + earlyChange >= (1 << codeLength) && codeLength < 12) codeLength++;
            }
            decHasPrevious = true;
        }

        void WriteClear()
        {
            bits.Write(256, codeLength);
            table.Clear();
            encNext = decNext = 258;
            codeLength = 9;
            decHasPrevious = false;
        }

        WriteClear();
        int current = -1;
        foreach (byte b in data)
        {
            if (current < 0) { current = b; continue; }
            if (table.TryGetValue((current, b), out int code)) { current = code; continue; }
            WriteData(current);
            if (encNext < 4096) table[(current, b)] = encNext++;
            else if (clearWhenFull) WriteClear();
            current = b;
        }
        if (current >= 0) WriteData(current);
        bits.Write(257, codeLength);
        return bits.ToArray();
    }

    private sealed class BitWriter
    {
        private readonly List<byte> _bytes = [];
        private int _acc, _count;

        public void Write(int value, int length)
        {
            for (int i = length - 1; i >= 0; i--)
            {
                _acc = (_acc << 1) | ((value >> i) & 1);
                if (++_count == 8) { _bytes.Add((byte)_acc); _acc = 0; _count = 0; }
            }
        }

        public byte[] ToArray()
        {
            if (_count > 0) { _bytes.Add((byte)(_acc << (8 - _count))); _acc = 0; _count = 0; }
            return _bytes.ToArray();
        }
    }

    /// <summary>PNG prediction with one filter type per row (types cycle if <paramref name="type"/> is -1).</summary>
    public static byte[] PngPredict(byte[] data, int rowBytes, int bpp, int type)
    {
        var output = new List<byte>();
        var previous = new byte[rowBytes];
        for (int r = 0; r * rowBytes < data.Length; r++)
        {
            var row = data.Skip(r * rowBytes).Take(rowBytes).ToArray();
            int t = type >= 0 ? type : r % 5;
            output.Add((byte)t);
            for (int i = 0; i < row.Length; i++)
            {
                int a = i >= bpp ? row[i - bpp] : 0, b = previous[i], c = i >= bpp ? previous[i - bpp] : 0;
                int pred = t switch
                {
                    1 => a,
                    2 => b,
                    3 => (a + b) >> 1,
                    4 => Paeth(a, b, c),
                    _ => 0,
                };
                output.Add((byte)(row[i] - pred));
            }
            previous = row;
        }
        return output.ToArray();
    }

    private static int Paeth(int a, int b, int c)
    {
        int p = a + b - c;
        int pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
        if (pa <= pb && pa <= pc) return a;
        return pb <= pc ? b : c;
    }
}
