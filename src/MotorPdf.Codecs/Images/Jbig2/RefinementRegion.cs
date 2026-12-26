using MotorPdf.Codecs.Images.Arithmetic;

namespace MotorPdf.Codecs.Images.Jbig2;

/// <summary>
/// The generic refinement region decoding procedure (T.88, 6.3): each pixel is decoded with a context made of
/// pixels already decoded and pixels of a reference bitmap, with typical prediction (TPGRON) when asked.
/// </summary>
internal static class RefinementRegion
{
    /// <summary>Contexts of the "GR" family: up to 13 template pixels.</summary>
    public const int ContextCount = 1 << 13;

    /// <summary>The nominal places of the two adaptive pixels of template 0, as (x, y) pairs.</summary>
    public static ReadOnlySpan<sbyte> NominalAt => [-1, -1, -1, -1];

    /// <param name="at">GRATX1, GRATY1, GRATX2, GRATY2. Only template 0 uses them.</param>
    public static Jbig2Bitmap Decode(MqDecoder mq, MqContexts contexts, int width, int height, int template,
        Jbig2Bitmap reference, int dx, int dy, bool tpgron, ReadOnlySpan<sbyte> at, CancellationToken cancellation)
    {
        var b = new Jbig2Bitmap(width, height);
        var r = reference;
        // Figures 14 and 15: everything 0 but the reference pixel under the one being decoded.
        int sltp = template == 0 ? 0x100 : 0x080;
        int ax1 = at[0], ay1 = at[1], ax2 = at[2], ay2 = at[3];
        bool ltp = false;
        for (int y = 0; y < height; y++)
        {
            cancellation.ThrowIfCancellationRequested();
            if (tpgron) ltp ^= mq.Decode(contexts, sltp) != 0;
            int ry = y - dy;
            for (int x = 0; x < width; x++)
            {
                int rx = x - dx;
                if (ltp)
                {
                    // Figure 16: when the 3 x 3 pixels of the reference agree, the pixel takes their value.
                    int sum = 0;
                    for (int j = -1; j <= 1; j++)
                        for (int i = -1; i <= 1; i++)
                            sum += r.Get(rx + i, ry + j);
                    if (sum == 0) continue;
                    if (sum == 9)
                    {
                        b.Set(x, y, 1);
                        continue;
                    }
                }

                int cx = template == 0
                    ? b.Get(x - 1, y) | b.Get(x + 1, y - 1) << 1 | b.Get(x, y - 1) << 2 | b.Get(x + ax1, y + ay1) << 3
                      | r.Get(rx + 1, ry + 1) << 4 | r.Get(rx, ry + 1) << 5 | r.Get(rx - 1, ry + 1) << 6
                      | r.Get(rx + 1, ry) << 7 | r.Get(rx, ry) << 8 | r.Get(rx - 1, ry) << 9
                      | r.Get(rx + 1, ry - 1) << 10 | r.Get(rx, ry - 1) << 11 | r.Get(rx + ax2, ry + ay2) << 12
                    : b.Get(x - 1, y) | b.Get(x + 1, y - 1) << 1 | b.Get(x, y - 1) << 2 | b.Get(x - 1, y - 1) << 3
                      | r.Get(rx + 1, ry + 1) << 4 | r.Get(rx, ry + 1) << 5
                      | r.Get(rx + 1, ry) << 6 | r.Get(rx, ry) << 7 | r.Get(rx - 1, ry) << 8
                      | r.Get(rx, ry - 1) << 9;
                if (mq.Decode(contexts, cx) != 0) b.Set(x, y, 1);
            }
        }
        return b;
    }
}
