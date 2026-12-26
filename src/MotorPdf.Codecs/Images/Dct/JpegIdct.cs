namespace MotorPdf.Codecs.Images.Dct;

/// <summary>
/// The 8x8 inverse DCT of T.81 A.3.3, done as two passes of eight one-dimensional transforms (rows, then columns)
/// with a table of cosines. It is the plain formula, not a fast factorization: easier to check, and fast enough here.
/// </summary>
internal static class JpegIdct
{
    /// <summary>Cos[u * 8 + x] = C(u) / 2 * cos((2x + 1) u pi / 16).</summary>
    private static readonly float[] Cos = BuildCos();

    private static float[] BuildCos()
    {
        var t = new float[64];
        for (int u = 0; u < 8; u++)
        {
            double cu = u == 0 ? 1 / Math.Sqrt(2) : 1;
            for (int x = 0; x < 8; x++) t[u * 8 + x] = (float)(cu / 2 * Math.Cos((2 * x + 1) * u * Math.PI / 16));
        }
        return t;
    }

    /// <param name="block">Dequantized coefficients in natural order (row v, column u). Overwritten.</param>
    /// <param name="output">64 samples, scaled to 8 bits when the precision is 12.</param>
    public static void Transform(Span<float> block, Span<byte> output, int precision)
    {
        float shift = precision == 12 ? 2048 : 128;
        int max = precision == 12 ? 4095 : 255;
        int down = precision == 12 ? 4 : 0;

        // Only the DC term: the block is flat.
        bool flat = true;
        for (int i = 1; i < 64 && flat; i++) flat = block[i] == 0;
        if (flat)
        {
            int value = Math.Clamp((int)MathF.Round(block[0] / 8 + shift), 0, max) >> down;
            output.Fill((byte)value);
            return;
        }

        Span<float> rows = stackalloc float[64];
        // Rows: for each v, transform along u.
        for (int v = 0; v < 8; v++)
        {
            var src = block.Slice(v * 8, 8);
            for (int x = 0; x < 8; x++)
            {
                float sum = 0;
                for (int u = 0; u < 8; u++) sum += Cos[u * 8 + x] * src[u];
                rows[v * 8 + x] = sum;
            }
        }
        // Columns: for each x, transform along v.
        for (int x = 0; x < 8; x++)
        {
            for (int y = 0; y < 8; y++)
            {
                float sum = 0;
                for (int v = 0; v < 8; v++) sum += Cos[v * 8 + y] * rows[v * 8 + x];
                output[y * 8 + x] = (byte)(Math.Clamp((int)MathF.Round(sum + shift), 0, max) >> down);
            }
        }
    }
}
