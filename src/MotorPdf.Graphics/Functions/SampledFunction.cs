namespace MotorPdf.Graphics.Functions;

/// <summary>
/// Type 0: a table of samples over an m-dimensional grid, read with multilinear interpolation.
/// /Order 3 (cubic spline) is allowed to fall back to linear by the specification, and does here.
/// Samples are read straight from the stream bytes. Samples past the end of the data read as 0.
/// </summary>
internal sealed class SampledFunction : IPdfFunction
{
    /// <summary>2^m corners are blended per evaluation, so m is kept small.</summary>
    private const int MaxInputs = 12;

    private readonly double[] _domain, _range, _encode, _decode;
    private readonly int[] _size;
    private readonly long[] _stride;   // in samples, per input dimension
    private readonly int _bits;
    private readonly double _maxSample;
    private readonly byte[] _data;

    private SampledFunction(double[] domain, double[] range, int[] size, int bits, double[] encode, double[] decode, byte[] data)
    {
        (_domain, _range, _size, _bits, _encode, _decode, _data) = (domain, range, size, bits, encode, decode, data);
        _maxSample = bits == 32 ? uint.MaxValue : (1L << bits) - 1;
        _stride = new long[size.Length];
        long s = Outputs;
        for (int i = 0; i < size.Length; i++)
        {
            _stride[i] = s;
            s *= size[i];
        }
    }

    public static SampledFunction Create(PdfDictionary dict, byte[] data, double[] domain, double[] range, IPdfResolver r)
    {
        int m = domain.Length / 2, n = range.Length / 2;
        if (m > MaxInputs || n > 32) throw new PdfFormatException("Function type 0 with too many inputs or outputs.");

        double[] sizeNumbers = FunctionReader.Numbers(dict.GetArray(r, "Size"), r) ?? throw new PdfFormatException("Function type 0 without /Size.");
        if (sizeNumbers.Length < m) throw new PdfFormatException("Function type 0 with a short /Size.");
        var size = new int[m];
        long total = n;
        for (int i = 0; i < m; i++)
        {
            double v = Math.Floor(sizeNumbers[i]);
            if (v < 1 || v > int.MaxValue) throw new PdfFormatException("Function type 0 with a bad /Size.");
            size[i] = (int)v;
            total = total > long.MaxValue / size[i] ? long.MaxValue : total * size[i];
        }

        // The table is never copied, but a huge grid on a short stream is a broken or hostile file.
        if (total > r.Limits.MaxImagePixels) throw new PdfLimitException("Function type 0 has too many samples.");

        int bits = (int)(dict.GetInteger(r, "BitsPerSample") ?? 0);
        if (bits is not (1 or 2 or 4 or 8 or 12 or 16 or 24 or 32)) throw new PdfFormatException("Function type 0 with bad /BitsPerSample.");

        double[] encode = FunctionReader.Numbers(dict.GetArray(r, "Encode"), r) ?? [];
        if (encode.Length < 2 * m)
        {
            encode = new double[2 * m];
            for (int i = 0; i < m; i++) encode[2 * i + 1] = size[i] - 1;
        }

        double[] decode = FunctionReader.Numbers(dict.GetArray(r, "Decode"), r) ?? [];
        if (decode.Length < 2 * n) decode = range;

        return new SampledFunction(domain[..(2 * m)], range[..(2 * n)], size, bits, encode, decode, data);
    }

    public int Inputs => _size.Length;
    public int Outputs => _range.Length / 2;

    public void Evaluate(ReadOnlySpan<double> input, Span<double> output)
    {
        int m = Inputs, n = Math.Min(Outputs, output.Length);
        Span<long> low = stackalloc long[m];
        Span<double> frac = stackalloc double[m];
        long baseIndex = 0;
        for (int i = 0; i < m; i++)
        {
            double x = FunctionReader.Clip(i < input.Length ? input[i] : 0, _domain[2 * i], _domain[2 * i + 1]);
            double e = FunctionReader.Interpolate(x, _domain[2 * i], _domain[2 * i + 1], _encode[2 * i], _encode[2 * i + 1]);
            e = FunctionReader.Clip(e, 0, _size[i] - 1);
            long i0 = (long)Math.Floor(e);
            if (i0 >= _size[i] - 1) i0 = Math.Max(0, _size[i] - 2);
            frac[i] = _size[i] == 1 ? 0 : e - i0;
            low[i] = i0;
            baseIndex += i0 * _stride[i];
        }

        // Blend the 2^m corners of the cell. Corners with weight 0 are skipped, so whole-number inputs read one sample.
        Span<double> sum = stackalloc double[n];
        int corners = 1 << m;
        for (int corner = 0; corner < corners; corner++)
        {
            double w = 1;
            long index = baseIndex;
            for (int i = 0; i < m && w != 0; i++)
            {
                if ((corner & (1 << i)) != 0)
                {
                    w *= frac[i];
                    index += _stride[i];
                }
                else
                {
                    w *= 1 - frac[i];
                }
            }

            if (w == 0) continue;
            for (int j = 0; j < n; j++) sum[j] += w * Sample(index + j);
        }

        for (int j = 0; j < n; j++)
        {
            double v = FunctionReader.Interpolate(sum[j], 0, _maxSample, _decode[2 * j], _decode[2 * j + 1]);
            output[j] = FunctionReader.Clip(v, _range[2 * j], _range[2 * j + 1]);
        }
    }

    /// <summary>Sample number <paramref name="index"/>, counting every output of every grid point, high bit first.</summary>
    private double Sample(long index)
    {
        long bit = index * _bits;
        long at = bit >> 3;
        if (at + (_bits + 7) / 8 > _data.Length) return 0;
        switch (_bits)
        {
            case 8: return _data[at];
            case 16: return (_data[at] << 8) | _data[at + 1];
            case 24: return (_data[at] << 16) | (_data[at + 1] << 8) | _data[at + 2];
            case 32: return (uint)((_data[at] << 24) | (_data[at + 1] << 16) | (_data[at + 2] << 8) | _data[at + 3]);
            case 12:
                return (bit & 7) == 0
                    ? (_data[at] << 4) | (at + 1 < _data.Length ? _data[at + 1] >> 4 : 0)
                    : ((_data[at] & 0x0F) << 8) | (at + 1 < _data.Length ? _data[at + 1] : 0);
            default: // 1, 2, 4: inside one byte
                int shift = 8 - (int)(bit & 7) - _bits;
                return (_data[at] >> shift) & ((1 << _bits) - 1);
        }
    }
}
