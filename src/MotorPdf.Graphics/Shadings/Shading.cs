using MotorPdf.Graphics.Color;
using MotorPdf.Graphics.Raster;

namespace MotorPdf.Graphics.Shadings;

/// <summary>Gives the colour of a shading at the centre of a device pixel.</summary>
internal interface IShadingSampler
{
    /// <summary>False where the shading paints nothing (outside its domain, its extension or its mesh).</summary>
    bool TryColor(int x, int y, out byte r, out byte g, out byte b);

    /// <summary>How much of the pixel the shading covers, 0 to 255, where it paints: below 255 only on a smoothed edge.</summary>
    int Coverage(int x, int y) => 255;

    /// <summary>
    /// True outside the shading's /BBox, where nothing is painted, not even the /Background (8.7.4.5.1). Where
    /// <see cref="TryColor"/> is false inside the box, a shading pattern paints its background.
    /// </summary>
    bool OutsideBox(int x, int y) => false;
}

/// <summary>
/// What every shading has: type, colour space, optional /BBox and /Background, and the optional /Function that turns
/// one parameter (or two, for type 1) into colour components.
/// </summary>
internal abstract class ShadingBase(int type, IColorSpace space, Rect? bbox, double[]? background, IPdfFunction? function) : IShading
{
    public int Type { get; } = type;
    public IColorSpace ColorSpace { get; } = space;
    public Rect? BoundingBox { get; } = bbox;
    public double[]? Background { get; } = background;
    protected IPdfFunction? Function { get; } = function;

    /// <summary>The space the sampler being made reads its components through, when it is not the shading's own.</summary>
    [ThreadStatic] private static IColorSpace? _view;

    /// <summary>
    /// A sampler for device pixels. <paramref name="toDevice"/> maps shading space to device pixels and
    /// <paramref name="area"/> holds every pixel that will be asked for. Null when the shading cannot be drawn
    /// with this matrix (not invertible).
    /// </summary>
    /// <param name="view">
    /// A space with the same components to read them through in place of the shading's own, so that the red, green
    /// and blue of the sampler carry ink values (see PageDevice.SpotInks). Null: the shading's space.
    /// </param>
    public IShadingSampler? CreateSampler(in Matrix toDevice, PixelBox area, IColorSpace? view = null)
    {
        if (!toDevice.TryInvert(out var toShading)) return null;
        IShadingSampler? inner;
        _view = view;
        try
        {
            inner = CreateInner(toDevice, toShading, area);
        }
        finally
        {
            _view = null;
        }

        if (inner is null || BoundingBox is not { } box) return inner;
        return new BoxedSampler(inner, toShading, box);
    }

    /// <summary>True while a sampler is being made through a view: what it builds must not be kept for later ones.</summary>
    protected static bool Viewed => _view is not null;

    protected abstract IShadingSampler? CreateInner(in Matrix toDevice, in Matrix toShading, PixelBox area);

    /// <summary>A converter from the values the shading interpolates (parameters with a function, else components) to RGB.</summary>
    protected ColorConverter Converter() => new(_view ?? ColorSpace, Function);

    /// <summary>Outside the /BBox nothing is painted, not even the background.</summary>
    private sealed class BoxedSampler(IShadingSampler inner, Matrix toShading, Rect box) : IShadingSampler
    {
        public bool TryColor(int x, int y, out byte r, out byte g, out byte b)
        {
            if (OutsideBox(x, y))
            {
                r = g = b = 0;
                return false;
            }

            return inner.TryColor(x, y, out r, out g, out b);
        }

        public int Coverage(int x, int y) => inner.Coverage(x, y);

        public bool OutsideBox(int x, int y)
        {
            var (sx, sy) = toShading.Transform(x + 0.5, y + 0.5);
            return sx < box.X0 || sx > box.X1 || sy < box.Y0 || sy > box.Y1;
        }
    }
}

/// <summary>
/// Turns interpolated values into 8-bit RGB: through the function when there is one, then the colour space.
/// Keeps the last result, because neighbouring pixels often ask for the same values. Not thread-safe: one per sampler.
/// </summary>
internal sealed class ColorConverter
{
    private readonly IColorSpace _space;
    private readonly IPdfFunction? _function;
    private readonly double[] _components;
    private readonly double[] _rgb = new double[3];
    private double[] _last = [];
    private byte _r, _g, _b;

    public ColorConverter(IColorSpace space, IPdfFunction? function)
    {
        _space = space;
        _function = function;
        _components = new double[Math.Max(space.Components, function?.Outputs ?? 0)];
    }

    /// <summary>How many values the converter reads: the function's inputs, or the space's components.</summary>
    public int Inputs => _function?.Inputs ?? _space.Components;

    public void Convert(ReadOnlySpan<double> values, out byte r, out byte g, out byte b)
    {
        if (_last.Length == values.Length && values.SequenceEqual(_last))
        {
            (r, g, b) = (_r, _g, _b);
            return;
        }

        Array.Clear(_components);
        if (_function is not null) _function.Evaluate(values, _components);
        else values[..Math.Min(values.Length, _components.Length)].CopyTo(_components);
        _rgb[0] = _rgb[1] = _rgb[2] = 0;
        _space.ToRgb(_components.AsSpan(0, _space.Components), _rgb);
        (_r, _g, _b) = (ToByte(_rgb[0]), ToByte(_rgb[1]), ToByte(_rgb[2]));
        if (_last.Length != values.Length) _last = new double[values.Length];
        values.CopyTo(_last);
        (r, g, b) = (_r, _g, _b);
    }

    private static byte ToByte(double v) => double.IsFinite(v) ? (byte)Math.Round(Math.Clamp(v, 0, 1) * 255) : (byte)0;
}

/// <summary>Type 1: colour = f(x, y) over a rectangular domain, mapped into shading space by /Matrix.</summary>
internal sealed class FunctionShading(IColorSpace space, Rect? bbox, double[]? background, IPdfFunction function,
    double[] domain, Matrix matrix) : ShadingBase(1, space, bbox, background, function)
{
    protected override IShadingSampler? CreateInner(in Matrix toDevice, in Matrix toShading, PixelBox area)
    {
        if (!Matrix.Multiply(matrix, toDevice).TryInvert(out var toDomain)) return null;
        return new Sampler(Converter(), toDomain, domain);
    }

    private sealed class Sampler(ColorConverter convert, Matrix toDomain, double[] domain) : IShadingSampler
    {
        private readonly double[] _xy = new double[2];

        public bool TryColor(int x, int y, out byte r, out byte g, out byte b)
        {
            var (u, v) = toDomain.Transform(x + 0.5, y + 0.5);
            if (!(u >= domain[0] && u <= domain[1] && v >= domain[2] && v <= domain[3]))
            {
                r = g = b = 0;
                return false;
            }

            (_xy[0], _xy[1]) = (u, v);
            convert.Convert(_xy, out r, out g, out b);
            return true;
        }
    }
}

/// <summary>
/// Types 2 (axial) and 3 (radial): a parameter s from 0 to 1 along the axis or between the two circles, mapped onto
/// /Domain [t0 t1] and through the function. /Extend continues the end colours past s = 0 and s = 1.
/// The colours are read from a table of the function, sampled finely enough that the steps cannot be seen.
/// </summary>
internal sealed class GradientShading(int type, IColorSpace space, Rect? bbox, double[]? background, IPdfFunction function,
    double[] coords, double t0, double t1, bool extendStart, bool extendEnd) : ShadingBase(type, space, bbox, background, function)
{
    private const int TableSize = 1024;
    private readonly double[] _coords = coords;
    private byte[]? _table;

    protected override IShadingSampler? CreateInner(in Matrix toDevice, in Matrix toShading, PixelBox area)
    {
        var table = Viewed ? BuildTable() : _table ??= BuildTable();
        return Type == 2
            ? new AxialSampler(this, table, toShading)
            : new RadialSampler(this, table, toShading);
    }

    private byte[] BuildTable()
    {
        var convert = Converter();
        var table = new byte[TableSize * 3];
        var t = new double[1];
        for (int i = 0; i < TableSize; i++)
        {
            t[0] = t0 + (t1 - t0) * i / (TableSize - 1);
            convert.Convert(t, out table[i * 3], out table[i * 3 + 1], out table[i * 3 + 2]);
        }

        return table;
    }

    /// <summary>Colour at s, or false when s is outside 0..1 and that end is not extended.</summary>
    private bool Lookup(byte[] table, double s, out byte r, out byte g, out byte b)
    {
        r = g = b = 0;
        if (double.IsNaN(s)) return false;
        if (s < 0)
        {
            if (!extendStart) return false;
            s = 0;
        }
        else if (s > 1)
        {
            if (!extendEnd) return false;
            s = 1;
        }

        int i = (int)Math.Round(s * (TableSize - 1)) * 3;
        (r, g, b) = (table[i], table[i + 1], table[i + 2]);
        return true;
    }

    private sealed class AxialSampler(GradientShading s, byte[] table, Matrix toShading) : IShadingSampler
    {
        private readonly double _dx = s._coords[2] - s._coords[0], _dy = s._coords[3] - s._coords[1];

        public bool TryColor(int x, int y, out byte r, out byte g, out byte b)
        {
            double len2 = _dx * _dx + _dy * _dy;
            if (len2 == 0)
            {
                r = g = b = 0;
                return false; // both ends at the same point: nothing to paint
            }

            var (px, py) = toShading.Transform(x + 0.5, y + 0.5);
            double t = ((px - s._coords[0]) * _dx + (py - s._coords[1]) * _dy) / len2;
            return s.Lookup(table, t, out r, out g, out b);
        }
    }

    /// <summary>
    /// The circle at s has centre c0 + s (c1 - c0) and radius r0 + s (r1 - r0). A point takes the largest s whose
    /// circle passes through it with a radius of 0 or more, within the allowed range: later circles are drawn on top.
    /// </summary>
    private sealed class RadialSampler(GradientShading s, byte[] table, Matrix toShading) : IShadingSampler
    {
        private readonly double _cdx = s._coords[3] - s._coords[0], _cdy = s._coords[4] - s._coords[1], _dr = s._coords[5] - s._coords[2];

        public bool TryColor(int x, int y, out byte r, out byte g, out byte b)
        {
            var (px, py) = toShading.Transform(x + 0.5, y + 0.5);
            double pdx = px - s._coords[0], pdy = py - s._coords[1], r0 = s._coords[2];
            // |p - c(s)|² = r(s)²  →  a s² - 2 b s + c = 0
            double a = _cdx * _cdx + _cdy * _cdy - _dr * _dr;
            double bb = pdx * _cdx + pdy * _cdy + r0 * _dr;
            double c = pdx * pdx + pdy * pdy - r0 * r0;

            if (Math.Abs(a) < 1e-12)
            {
                if (bb != 0 && TryRoot(c / (2 * bb), out r, out g, out b)) return true;
            }
            else
            {
                double disc = bb * bb - a * c;
                if (disc >= 0)
                {
                    double root = Math.Sqrt(disc);
                    double s1 = (bb + root) / a, s2 = (bb - root) / a;
                    if (s1 < s2) (s1, s2) = (s2, s1);
                    if (TryRoot(s1, out r, out g, out b) || TryRoot(s2, out r, out g, out b)) return true;
                }
            }

            r = g = b = 0;
            return false;
        }

        private bool TryRoot(double t, out byte r, out byte g, out byte b)
        {
            r = g = b = 0;
            if (!double.IsFinite(t) || s._coords[2] + t * _dr < 0) return false;
            return s.Lookup(table, t, out r, out g, out b);
        }
    }
}
