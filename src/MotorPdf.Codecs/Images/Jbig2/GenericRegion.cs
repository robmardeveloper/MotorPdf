using MotorPdf.Codecs.Images.Arithmetic;
using MotorPdf.Codecs.Images.Ccitt;

namespace MotorPdf.Codecs.Images.Jbig2;

/// <summary>
/// The generic region decoding procedure (T.88, 6.2): MMR, or arithmetic coding with one of four templates,
/// typical prediction (TPGDON), adaptive template pixels and skipped pixels.
/// </summary>
internal static class GenericRegion
{
    /// <summary>Contexts of the "GB" family: up to 16 template pixels.</summary>
    public const int ContextCount = 1 << 16;

    /// <summary>The nominal places of the adaptive pixels, as (x, y) pairs (table 5).</summary>
    public static ReadOnlySpan<sbyte> NominalAt(int template) => template switch
    {
        0 => [3, -1, -3, -1, 2, -2, -2, -2],
        1 => [3, -1, 0, 0, 0, 0, 0, 0],
        _ => [2, -1, 0, 0, 0, 0, 0, 0],
    };

    /// <summary>
    /// MMR: T.6 with black as 1, starting and ending on a byte. The EOFB at the end is optional when the length
    /// is known, so it is skipped when it is there. <paramref name="consumed"/> counts the bytes used, EOFB included.
    /// Rows that could not be decoded stay 0.
    /// </summary>
    public static Jbig2Bitmap DecodeMmr(ReadOnlySpan<byte> data, int width, int height, CancellationToken cancellation, out int consumed)
    {
        var bitmap = new Jbig2Bitmap(width, height);
        consumed = 0;
        if (width == 0 || height == 0) return bitmap;
        var p = new CcittParameters(K: -1, EndOfLine: false, EncodedByteAlign: false, Columns: width, Rows: height,
            EndOfBlock: true, BlackIs1: true, DamagedRowsBeforeError: 0);
        var rows = new List<byte[]>();
        var decoder = new CcittDecoder(data, p, cancellation);
        decoder.Run(height, rows);
        long bit = decoder.BitPosition;
        if (bit + 24 <= (long)data.Length * 8 && ReadBits(data, bit, 24) == 0x001001) bit += 24;
        consumed = (int)Math.Min(data.Length, (bit + 7) >> 3);
        for (int y = 0; y < rows.Count && y < height; y++)
            rows[y].AsSpan(0, bitmap.Stride).CopyTo(bitmap.Data.AsSpan(y * bitmap.Stride));
        return bitmap;
    }

    private static int ReadBits(ReadOnlySpan<byte> data, long bit, int count)
    {
        int value = 0;
        for (int i = 0; i < count; i++, bit++)
            value = (value << 1) | ((data[(int)(bit >> 3)] >> (7 - (int)(bit & 7))) & 1);
        return value;
    }

    /// <summary>
    /// Arithmetic decoding (6.2.5). The context bits follow the templates of figures 3 to 6 in reading order,
    /// with the adaptive pixels in their nominal places, so the SLTP contexts of figures 8 to 11 are fixed numbers.
    /// </summary>
    public static Jbig2Bitmap DecodeArithmetic(MqDecoder mq, MqContexts contexts, int width, int height, int template,
        bool tpgdon, ReadOnlySpan<sbyte> at, Jbig2Bitmap? skip, CancellationToken cancellation)
    {
        Span<int> wide = stackalloc int[8];
        for (int i = 0; i < at.Length && i < 8; i++) wide[i] = at[i];
        return DecodeArithmetic(mq, contexts, width, height, template, tpgdon, (ReadOnlySpan<int>)wide, skip, cancellation);
    }

    /// <summary>
    /// The same, with adaptive pixels that may lie further than a byte allows: a pattern dictionary places
    /// the first one a whole pattern to the left (table 27).
    /// </summary>
    public static Jbig2Bitmap DecodeArithmetic(MqDecoder mq, MqContexts contexts, int width, int height, int template,
        bool tpgdon, ReadOnlySpan<int> at, Jbig2Bitmap? skip, CancellationToken cancellation)
    {
        var b = new Jbig2Bitmap(width, height);
        int sltp = template switch { 0 => 0x9B25, 1 => 0x0795, 2 => 0x00E5, _ => 0x0195 };
        int ax1 = at[0], ay1 = at[1], ax2 = at[2], ay2 = at[3], ax3 = at[4], ay3 = at[5], ax4 = at[6], ay4 = at[7];
        bool ltp = false;
        for (int y = 0; y < height; y++)
        {
            cancellation.ThrowIfCancellationRequested();
            if (tpgdon)
            {
                ltp ^= mq.Decode(contexts, sltp) != 0;
                if (ltp)
                {
                    if (y > 0) b.CopyRow(y - 1, y);
                    continue;
                }
            }

            // Sliding windows over the fixed pixels of the two rows above and of this row.
            int line2, line1, line0 = 0;
            switch (template)
            {
                case 0: line2 = Window(b, -1, y - 2, 3); line1 = Window(b, -2, y - 1, 5); break;
                case 1: line2 = Window(b, -1, y - 2, 4); line1 = Window(b, -2, y - 1, 5); break;
                case 2: line2 = Window(b, -1, y - 2, 3); line1 = Window(b, -2, y - 1, 4); break;
                default: line2 = 0; line1 = Window(b, -3, y - 1, 5); break;
            }

            for (int x = 0; x < width; x++)
            {
                int pixel = 0;
                if (skip is null || skip.Get(x, y) == 0)
                {
                    int cx = template switch
                    {
                        0 => b.Get(x + ax4, y + ay4) << 15 | line2 << 12 | b.Get(x + ax3, y + ay3) << 11
                             | b.Get(x + ax2, y + ay2) << 10 | line1 << 5 | b.Get(x + ax1, y + ay1) << 4 | line0,
                        1 => line2 << 9 | line1 << 4 | b.Get(x + ax1, y + ay1) << 3 | line0,
                        2 => line2 << 7 | line1 << 3 | b.Get(x + ax1, y + ay1) << 2 | line0,
                        _ => line1 << 5 | b.Get(x + ax1, y + ay1) << 4 | line0,
                    };
                    pixel = mq.Decode(contexts, cx);
                    if (pixel != 0) b.Set(x, y, 1);
                }

                switch (template)
                {
                    case 0:
                        line2 = ((line2 << 1) | b.Get(x + 2, y - 2)) & 0x7;
                        line1 = ((line1 << 1) | b.Get(x + 3, y - 1)) & 0x1F;
                        line0 = ((line0 << 1) | pixel) & 0xF;
                        break;
                    case 1:
                        line2 = ((line2 << 1) | b.Get(x + 3, y - 2)) & 0xF;
                        line1 = ((line1 << 1) | b.Get(x + 3, y - 1)) & 0x1F;
                        line0 = ((line0 << 1) | pixel) & 0x7;
                        break;
                    case 2:
                        line2 = ((line2 << 1) | b.Get(x + 2, y - 2)) & 0x7;
                        line1 = ((line1 << 1) | b.Get(x + 2, y - 1)) & 0xF;
                        line0 = ((line0 << 1) | pixel) & 0x3;
                        break;
                    default:
                        line1 = ((line1 << 1) | b.Get(x + 2, y - 1)) & 0x1F;
                        line0 = ((line0 << 1) | pixel) & 0xF;
                        break;
                }
            }
        }
        return b;
    }

    /// <summary>Pixels (<paramref name="x"/> .. x + count - 1, <paramref name="y"/>), the first one in the high bit.</summary>
    private static int Window(Jbig2Bitmap b, int x, int y, int count)
    {
        int value = 0;
        for (int i = 0; i < count; i++) value = (value << 1) | b.Get(x + i, y);
        return value;
    }
}
