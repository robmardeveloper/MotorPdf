namespace MotorPdf.Codecs.Images.Jpx;

/// <summary>
/// The inverse wavelet transforms of JPEG 2000 (ISO 15444-1, annex F): the reversible 5-3 on integers and the
/// irreversible 9-7 on floats, both by lifting, with the signal mirrored at its ends.
/// <para>
/// A tile-component is kept with each level's sub-bands in place: at each level the low-pass part sits in the top
/// left corner and the HL, LH and HH bands to its right, below and diagonally. Each level rebuilds the next
/// larger corner, rows first and then columns, as the standard does.
/// </para>
/// </summary>
internal static class Wavelet
{
    private const int Pad = 4;

    private const float Alpha = -1.586134342059924f;
    private const float Beta = -0.052980118572961f;
    private const float Gamma = 0.882911075530934f;
    private const float Delta = 0.443506852043971f;
    private const float K = 1.230174104914001f;

    /// <summary>
    /// Rebuilds a level whose result covers [x0, x1) by [y0, y1) in that level's coordinates. The data is
    /// <paramref name="stride"/> wide and the level sits in its top left corner.
    /// </summary>
    public static void Inverse53(int[] data, int stride, int x0, int x1, int y0, int y1)
    {
        int w = x1 - x0, h = y1 - y0;
        var line = new int[Math.Max(w, h) + 2 * Pad];
        for (int y = 0; y < h; y++)
        {
            int row = y * stride;
            Interleave(data, row, 1, w, x0, line);
            Lift53(line, x0, x1);
            for (int x = 0; x < w; x++) data[row + x] = line[Pad + x];
        }
        for (int x = 0; x < w; x++)
        {
            Interleave(data, x, stride, h, y0, line);
            Lift53(line, y0, y1);
            for (int y = 0; y < h; y++) data[y * stride + x] = line[Pad + y];
        }
    }

    /// <inheritdoc cref="Inverse53"/>
    public static void Inverse97(float[] data, int stride, int x0, int x1, int y0, int y1)
    {
        int w = x1 - x0, h = y1 - y0;
        var line = new float[Math.Max(w, h) + 2 * Pad];
        for (int y = 0; y < h; y++)
        {
            int row = y * stride;
            Interleave(data, row, 1, w, x0, line);
            Lift97(line, x0, x1);
            for (int x = 0; x < w; x++) data[row + x] = line[Pad + x];
        }
        for (int x = 0; x < w; x++)
        {
            Interleave(data, x, stride, h, y0, line);
            Lift97(line, y0, y1);
            for (int y = 0; y < h; y++) data[y * stride + x] = line[Pad + y];
        }
    }

    /// <summary>
    /// Puts the low-pass samples (first in the data) at the even positions and the high-pass ones at the odd
    /// positions of [i0, i0 + n), counted from <see cref="Pad"/> in <paramref name="line"/>.
    /// </summary>
    private static void Interleave<T>(T[] data, int start, int step, int n, int i0, T[] line)
    {
        int lows = (i0 + n + 1) / 2 - (i0 + 1) / 2;
        int firstLow = i0 & 1; // position of the first even index in the line
        int firstHigh = 1 - firstLow;
        for (int k = 0, i = firstLow; i < n; k++, i += 2) line[Pad + i] = data[start + k * step];
        for (int k = 0, i = firstHigh; i < n; k++, i += 2) line[Pad + i] = data[start + (lows + k) * step];
    }

    /// <summary>Mirrors the samples around the first and the last (whole-sample symmetric extension, F.3.7).</summary>
    private static void Extend<T>(T[] line, int n)
    {
        for (int k = 1; k <= Pad; k++)
        {
            line[Pad - k] = line[Pad + Mirror(-k, n)];
            line[Pad + n - 1 + k] = line[Pad + Mirror(n - 1 + k, n)];
        }

        static int Mirror(int i, int n)
        {
            int period = 2 * (n - 1);
            i %= period;
            if (i < 0) i += period;
            return i < n ? i : period - i;
        }
    }

    private static void Lift53(int[] line, int i0, int i1)
    {
        int n = i1 - i0;
        if (n <= 0) return;
        if (n == 1)
        {
            // A single sample: a high-pass one was doubled by the forward transform.
            if ((i0 & 1) != 0) line[Pad] /= 2;
            return;
        }
        Extend(line, n);
        // Positions in the line: index i of the signal is at Pad + i - i0. Even signal indices are low-pass.
        int lo = (i0 & 1) == 0 ? 0 : 1; // first even signal index, relative to i0
        // X(2n) = Y(2n) - floor((Y(2n-1) + Y(2n+1) + 2) / 4), on every even sample that has both neighbours.
        for (int i = First(lo); i < n + Pad - 1; i += 2)
        {
            int p = Pad + i;
            line[p] -= (line[p - 1] + line[p + 1] + 2) >> 2;
        }
        // X(2n+1) = Y(2n+1) + floor((X(2n) + X(2n+2)) / 2), on the odd samples.
        for (int i = First(1 - lo); i < n + Pad - 1; i += 2)
        {
            int p = Pad + i;
            line[p] += (line[p - 1] + line[p + 1]) >> 1;
        }
    }

    /// <summary>
    /// The first position of the given parity (relative to the first sample) that has both neighbours in the line.
    /// Each step also works on the mirrored samples. The outermost ones go wrong, one more per step, but four
    /// samples of margin keep the errors outside the signal.
    /// </summary>
    private static int First(int parity) => ((1 - Pad - parity) & 1) == 0 ? 1 - Pad : 2 - Pad;

    private static void Lift97(float[] line, int i0, int i1)
    {
        int n = i1 - i0;
        if (n <= 0) return;
        if (n == 1)
        {
            if ((i0 & 1) != 0) line[Pad] /= 2;
            return;
        }
        Extend(line, n);
        int lo = (i0 & 1) == 0 ? 0 : 1;
        int hi = 1 - lo;
        for (int i = -Pad; i < n + Pad; i++) line[Pad + i] *= ((i - lo) & 1) == 0 ? K : 1 / K;
        Step(line, n, lo, Delta);
        Step(line, n, hi, Gamma);
        Step(line, n, lo, Beta);
        Step(line, n, hi, Alpha);
    }

    private static void Step(float[] line, int n, int parity, float factor)
    {
        for (int i = First(parity); i < n + Pad - 1; i += 2)
        {
            int p = Pad + i;
            line[p] -= factor * (line[p - 1] + line[p + 1]);
        }
    }
}
