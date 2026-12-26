namespace MotorPdf.Graphics.Functions;

/// <summary>
/// Builds a PDF function (ISO 32000-2, 7.10) from its dictionary or stream.
/// A function that cannot be built at all throws <see cref="PdfFormatException"/>, so the caller can fall back
/// (a Separation without a usable tint transform, a shading that is skipped). Once built, a function never throws.
/// </summary>
internal static class FunctionReader
{
    /// <summary>Stitching functions nest. Real files use one or two levels, a cycle needs a stop.</summary>
    private const int MaxDepth = 16;

    public static IPdfFunction Read(PdfObject? obj, IPdfResolver r, int depth = 0)
    {
        if (depth > MaxDepth) throw new PdfFormatException("Functions nested too deeply, or a reference cycle.");
        var resolved = r.Resolve(obj);
        var (dict, stream) = resolved switch
        {
            PdfStream s => (s.Dictionary, s),
            PdfDictionary d => (d, (PdfStream?)null),
            _ => throw new PdfFormatException("A function must be a dictionary or a stream."),
        };

        double[] domain = Numbers(dict.GetArray(r, "Domain"), r) ?? throw new PdfFormatException("Function without /Domain.");
        if (domain.Length < 2 || !IsRangeList(domain)) throw new PdfFormatException("Function with a bad /Domain.");
        double[]? range = Numbers(dict.GetArray(r, "Range"), r);
        if (range is not null && (range.Length < 2 || !IsRangeList(range))) range = null;

        long? type = dict.GetInteger(r, "FunctionType");
        return type switch
        {
            0 => SampledFunction.Create(dict, Data(stream, r, "0"), domain, range ?? throw Missing("0"), r),
            2 => ExponentialFunction.Create(dict, domain, range, r),
            3 => StitchingFunction.Create(dict, domain, range, r, depth),
            4 => PostScriptFunction.Create(Data(stream, r, "4"), domain, range ?? throw Missing("4"), r.Limits.MaxType4Operations),
            _ => throw new PdfFormatException($"Unknown /FunctionType {type}."),
        };
    }

    /// <summary>
    /// A shading's /Function: one function with n outputs, or an array of n functions with one output each.
    /// </summary>
    public static IPdfFunction ReadOneOrMany(PdfObject? obj, IPdfResolver r)
    {
        if (r.Resolve(obj) is not PdfArray array) return Read(obj, r);
        if (array.Count == 0 || array.Count > 32) throw new PdfFormatException("Bad array of functions.");
        var parts = new IPdfFunction[array.Count];
        for (int i = 0; i < parts.Length; i++) parts[i] = Read(array[i], r);
        return parts.Length == 1 ? parts[0] : new CombinedFunction(parts);
    }

    private static PdfFormatException Missing(string type) => new($"Function type {type} without /Range.");

    private static byte[] Data(PdfStream? stream, IPdfResolver r, string type)
    {
        if (stream is null) throw new PdfFormatException($"Function type {type} must be a stream.");
        return r.DecodeStream(stream);
    }

    /// <summary>Pairs of finite numbers with min ≤ max.</summary>
    private static bool IsRangeList(double[] v)
    {
        if (v.Length % 2 != 0) return false;
        for (int i = 0; i < v.Length; i += 2)
            if (v[i] > v[i + 1]) return false;
        return true;
    }

    /// <summary>An array of finite numbers, or null if any item is not one.</summary>
    public static double[]? Numbers(PdfArray? array, IPdfResolver r)
    {
        if (array is null) return null;
        var v = new double[array.Count];
        for (int i = 0; i < v.Length; i++)
        {
            switch (r.Resolve(array[i]))
            {
                case PdfInteger n: v[i] = n.Value; break;
                case PdfReal x when double.IsFinite(x.Value): v[i] = x.Value; break;
                default: return null;
            }
        }

        return v;
    }

    /// <summary>Linear map of x from [x0, x1] to [y0, y1]. A zero-width source gives y0.</summary>
    public static double Interpolate(double x, double x0, double x1, double y0, double y1) =>
        x1 == x0 ? y0 : y0 + (x - x0) * (y1 - y0) / (x1 - x0);

    /// <summary>Clamps to [lo, hi], with NaN read as lo.</summary>
    public static double Clip(double v, double lo, double hi) => v >= lo ? (v <= hi ? v : hi) : lo;

    /// <summary>Clips each output to /Range, if there is one.</summary>
    public static void ClipToRange(Span<double> output, double[]? range)
    {
        if (range is null) return;
        for (int i = 0; i < output.Length && 2 * i + 1 < range.Length; i++)
            output[i] = Clip(output[i], range[2 * i], range[2 * i + 1]);
    }
}

/// <summary>n functions with one output each, seen as one function with n outputs (shading /Function arrays).</summary>
internal sealed class CombinedFunction(IPdfFunction[] parts) : IPdfFunction
{
    public int Inputs => parts[0].Inputs;
    public int Outputs => parts.Length;

    public void Evaluate(ReadOnlySpan<double> input, Span<double> output)
    {
        Span<double> one = stackalloc double[Math.Max(1, MaxOutputs())];
        for (int i = 0; i < parts.Length && i < output.Length; i++)
        {
            one.Clear();
            parts[i].Evaluate(input, one[..Math.Max(1, parts[i].Outputs)]);
            output[i] = one[0];
        }
    }

    private int MaxOutputs()
    {
        int m = 1;
        foreach (var p in parts) m = Math.Max(m, p.Outputs);
        return m;
    }
}

/// <summary>Type 2: y = C0 + x^N (C1 - C0), one input.</summary>
internal sealed class ExponentialFunction : IPdfFunction
{
    private readonly double _d0, _d1, _n;
    private readonly double[] _c0, _c1;
    private readonly double[]? _range;

    private ExponentialFunction(double[] domain, double[]? range, double[] c0, double[] c1, double n)
    {
        (_d0, _d1, _n, _c0, _c1, _range) = (domain[0], domain[1], n, c0, c1, range);
    }

    public static ExponentialFunction Create(PdfDictionary dict, double[] domain, double[]? range, IPdfResolver r)
    {
        double[] c0 = FunctionReader.Numbers(dict.GetArray(r, "C0"), r) ?? [0];
        double[] c1 = FunctionReader.Numbers(dict.GetArray(r, "C1"), r) ?? [1];
        if (c0.Length == 0 || c1.Length == 0 || c0.Length > 32 || c1.Length > 32)
            throw new PdfFormatException("Function type 2 with bad /C0 or /C1.");
        // Mismatched lengths are a broken file. Keep the common part.
        int n = Math.Min(c0.Length, c1.Length);
        double exponent = dict.GetNumber(r, "N") is { } e && double.IsFinite(e) ? e : throw new PdfFormatException("Function type 2 without /N.");
        return new ExponentialFunction(domain, range, c0[..n], c1[..n], exponent);
    }

    public int Inputs => 1;
    public int Outputs => _c0.Length;

    public void Evaluate(ReadOnlySpan<double> input, Span<double> output)
    {
        double x = FunctionReader.Clip(input.Length > 0 ? input[0] : 0, _d0, _d1);
        // x^N is undefined for negative x with a fractional N, and for x = 0 with a negative N: those give 0.
        double p = _n == 1 ? x : Math.Pow(x, _n);
        if (!double.IsFinite(p)) p = 0;
        int count = Math.Min(Outputs, output.Length);
        for (int i = 0; i < count; i++) output[i] = _c0[i] + p * (_c1[i] - _c0[i]);
        FunctionReader.ClipToRange(output[..count], _range);
    }
}

/// <summary>Type 3: one input split by /Bounds into k pieces, each mapped through /Encode into its own function.</summary>
internal sealed class StitchingFunction : IPdfFunction
{
    private readonly double _d0, _d1;
    private readonly IPdfFunction[] _functions;
    private readonly double[] _bounds, _encode;
    private readonly double[]? _range;

    private StitchingFunction(double[] domain, double[]? range, IPdfFunction[] functions, double[] bounds, double[] encode)
    {
        (_d0, _d1, _range, _functions, _bounds, _encode) = (domain[0], domain[1], range, functions, bounds, encode);
        Outputs = functions[0].Outputs;
    }

    public static StitchingFunction Create(PdfDictionary dict, double[] domain, double[]? range, IPdfResolver r, int depth)
    {
        var list = dict.GetArray(r, "Functions");
        if (list is null || list.Count == 0 || list.Count > 1024) throw new PdfFormatException("Function type 3 without /Functions.");
        var functions = new IPdfFunction[list.Count];
        for (int i = 0; i < functions.Length; i++)
        {
            functions[i] = FunctionReader.Read(list[i], r, depth + 1);
            if (functions[i].Inputs != 1) throw new PdfFormatException("Function type 3 with a piece that takes more than one input.");
        }

        int k = functions.Length;
        double[] bounds = FunctionReader.Numbers(dict.GetArray(r, "Bounds"), r) ?? (k == 1 ? [] : throw new PdfFormatException("Function type 3 without /Bounds."));
        if (bounds.Length < k - 1) throw new PdfFormatException("Function type 3 with too few /Bounds.");
        bounds = bounds[..(k - 1)];
        for (int i = 1; i < bounds.Length; i++)
            if (bounds[i] < bounds[i - 1]) throw new PdfFormatException("Function type 3 with /Bounds out of order.");

        double[] encode = FunctionReader.Numbers(dict.GetArray(r, "Encode"), r) ?? [];
        if (encode.Length < 2 * k)
        {
            // Missing /Encode: each piece gets [0 1], the most common value.
            var filled = new double[2 * k];
            for (int i = 0; i < k; i++) (filled[2 * i], filled[2 * i + 1]) = 2 * i + 1 < encode.Length ? (encode[2 * i], encode[2 * i + 1]) : (0, 1);
            encode = filled;
        }

        return new StitchingFunction(domain, range, functions, bounds, encode);
    }

    public int Inputs => 1;
    public int Outputs { get; }

    public void Evaluate(ReadOnlySpan<double> input, Span<double> output)
    {
        double x = FunctionReader.Clip(input.Length > 0 ? input[0] : 0, _d0, _d1);

        // Piece i covers [Bounds[i-1], Bounds[i]), and the last piece also takes Domain[1].
        int i = 0;
        while (i < _bounds.Length && x >= _bounds[i]) i++;
        // When Bounds[0] equals Domain[0], the first piece is the single point [Domain[0], Bounds[0]].
        if (_bounds.Length > 0 && x == _d0 && _bounds[0] == _d0) i = 0;
        double lo = i == 0 ? _d0 : _bounds[i - 1];
        double hi = i == _bounds.Length ? _d1 : _bounds[i];

        Span<double> one = [FunctionReader.Interpolate(x, lo, hi, _encode[2 * i], _encode[2 * i + 1])];
        int count = Math.Min(Outputs, output.Length);
        Span<double> result = stackalloc double[Math.Max(1, _functions[i].Outputs)];
        _functions[i].Evaluate(one, result);
        for (int j = 0; j < count; j++) output[j] = j < result.Length ? result[j] : 0;
        FunctionReader.ClipToRange(output[..count], _range);
    }
}
