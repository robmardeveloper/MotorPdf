namespace MotorPdf.Graphics.Color;

/// <summary>Shared behaviour: inputs clamped to 0..1, NaN read as 0, default decode [0 1] per component.</summary>
internal abstract class ColorSpaceBase : IColorSpace
{
    private readonly double[] _initial;
    private readonly double[] _decode;

    protected ColorSpaceBase(string name, int components, double[] initial, double[]? decode = null)
    {
        Name = name;
        Components = components;
        _initial = initial;
        _decode = decode ?? UnitRanges(components);
    }

    public string Name { get; }
    public int Components { get; }
    public ReadOnlySpan<double> InitialColor => _initial;
    public virtual IColorSpace? BaseSpace => null;
    public virtual bool IsPattern => false;

    public virtual ReadOnlySpan<double> DefaultDecode(int bitsPerComponent) => _decode;

    public virtual IColorSpace ForIntent(RenderingIntent intent) => this;

    private IColorSpace?[]? _intents;

    /// <summary>The variant for <paramref name="intent"/>, made once. Two threads may both make it: either result is right.</summary>
    protected IColorSpace Variant(RenderingIntent intent, Func<IColorSpace> make)
    {
        int i = (int)intent;
        if ((uint)i >= 4) return this;
        var cache = _intents ?? System.Threading.Interlocked.CompareExchange(ref _intents, new IColorSpace?[4], null) ?? _intents!;
        return cache[i] ??= make();
    }

    public virtual IColorSpace ForBlackPoint(bool on) => this;

    private IColorSpace?[]? _blackPoints;

    /// <summary>The variant with black point compensation <paramref name="on"/> or off, made once.</summary>
    protected IColorSpace BlackPointVariant(bool on, Func<IColorSpace> make)
    {
        var cache = _blackPoints ?? System.Threading.Interlocked.CompareExchange(ref _blackPoints, new IColorSpace?[2], null) ?? _blackPoints!;
        return cache[on ? 1 : 0] ??= make();
    }

    public abstract void ToRgb(ReadOnlySpan<double> components, Span<double> rgb);

    /// <summary>Component i clamped to 0..1. Missing components and NaN count as 0.</summary>
    protected static double Unit(ReadOnlySpan<double> c, int i) => i < c.Length && c[i] > 0 ? (c[i] < 1 ? c[i] : 1) : 0;

    protected static double[] UnitRanges(int components)
    {
        var d = new double[components * 2];
        for (int i = 0; i < components; i++) d[2 * i + 1] = 1;
        return d;
    }
}

internal sealed class DeviceGray : ColorSpaceBase
{
    public static readonly DeviceGray Instance = new();
    private DeviceGray() : base("DeviceGray", 1, [0]) { }

    public override void ToRgb(ReadOnlySpan<double> c, Span<double> rgb) => rgb[0] = rgb[1] = rgb[2] = Unit(c, 0);
}

internal sealed class DeviceRgb : ColorSpaceBase
{
    public static readonly DeviceRgb Instance = new();
    private DeviceRgb() : base("DeviceRGB", 3, [0, 0, 0]) { }

    public override void ToRgb(ReadOnlySpan<double> c, Span<double> rgb)
    {
        rgb[0] = Unit(c, 0);
        rgb[1] = Unit(c, 1);
        rgb[2] = Unit(c, 2);
    }
}
