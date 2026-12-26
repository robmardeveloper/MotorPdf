namespace MotorPdf.Graphics.Color;

/// <summary>
/// [/Indexed base hival lookup]: one component, an index into a palette of colours in the base space.
/// The palette is converted to RGB once, when the space is read.
/// </summary>
internal sealed class IndexedSpace : ColorSpaceBase
{
    private readonly double[] _rgb; // (hival + 1) * 3
    private readonly int _hival;
    private readonly byte[] _lookup;

    /// <param name="lookup">Palette bytes, n per entry, n being the base components. Missing bytes count as 0.</param>
    public IndexedSpace(IColorSpace baseSpace, int hival, ReadOnlySpan<byte> lookup) : base("Indexed", 1, [0])
    {
        BaseSpace = baseSpace;
        _hival = Math.Clamp(hival, 0, 255);
        _lookup = lookup.ToArray();
        int n = baseSpace.Components;
        _rgb = new double[(_hival + 1) * 3];
        Span<double> comps = stackalloc double[Math.Max(n, 1)];
        for (int i = 0; i <= _hival; i++)
        {
            Entry(i, comps);
            baseSpace.ToRgb(comps[..n], _rgb.AsSpan(i * 3, 3));
        }
    }

    /// <summary>The colour in the base space that the index in <paramref name="c"/> picks, into <paramref name="comps"/>.</summary>
    public void BaseComponents(ReadOnlySpan<double> c, Span<double> comps)
    {
        double v = c.Length > 0 && double.IsFinite(c[0]) ? Math.Round(c[0]) : 0;
        Entry((int)Math.Clamp(v, 0, _hival), comps);
    }

    private void Entry(int i, Span<double> comps)
    {
        int n = BaseSpace!.Components;
        var decode = BaseSpace.DefaultDecode(8);
        for (int j = 0; j < n && j < comps.Length; j++)
        {
            int at = i * n + j;
            double v = at < _lookup.Length ? _lookup[at] / 255.0 : 0;
            // Lookup bytes map onto the base range (it matters for Lab and ICC spaces with a /Range).
            comps[j] = 2 * j + 1 < decode.Length ? decode[2 * j] + v * (decode[2 * j + 1] - decode[2 * j]) : v;
        }
    }

    public int HighValue => _hival;

    /// <summary>The palette converted again through the base space with that intent.</summary>
    public override IColorSpace ForIntent(RenderingIntent intent)
    {
        var inner = BaseSpace!.ForIntent(intent);
        return ReferenceEquals(inner, BaseSpace) ? this : Variant(intent, () => new IndexedSpace(inner, _hival, _lookup));
    }

    public override IColorSpace ForBlackPoint(bool on)
    {
        var inner = BaseSpace!.ForBlackPoint(on);
        return ReferenceEquals(inner, BaseSpace) ? this : BlackPointVariant(on, () => new IndexedSpace(inner, _hival, _lookup));
    }

    public override IColorSpace? BaseSpace { get; }

    public override ReadOnlySpan<double> DefaultDecode(int bitsPerComponent)
    {
        int bpc = Math.Clamp(bitsPerComponent, 1, 16);
        return new double[] { 0, (1 << bpc) - 1 };
    }

    public override void ToRgb(ReadOnlySpan<double> c, Span<double> rgb)
    {
        double v = c.Length > 0 && double.IsFinite(c[0]) ? Math.Round(c[0]) : 0;
        int i = (int)Math.Clamp(v, 0, _hival);
        rgb[0] = _rgb[i * 3];
        rgb[1] = _rgb[i * 3 + 1];
        rgb[2] = _rgb[i * 3 + 2];
    }
}

/// <summary>
/// [/ICCBased stream]. When the embedded profile can be read, colours go through it (see <see cref="IccProfile"/>).
/// Otherwise the alternate space stands in or, failing that, the device space with the same number of components,
/// as the PDF specification allows.
/// </summary>
internal sealed class IccBasedSpace : ColorSpaceBase
{
    private readonly IColorSpace _alternate;
    private readonly double[] _range;
    private readonly IccProfile? _profile;
    private readonly IccProfile? _plain;
    private readonly bool _blackPoint;

    /// <param name="blackPoint">Convert with black point compensation, for this intent and the others.</param>
    /// <param name="intent">The rendering intent colours of this space are painted with.</param>
    public IccBasedSpace(IColorSpace alternate, double[] range, IccProfile? profile = null, bool blackPoint = false,
        RenderingIntent intent = RenderingIntent.RelativeColorimetric)
        : base("ICCBased", alternate.Components, InitialWithin(range), range)
    {
        _alternate = alternate;
        _range = range;
        _plain = profile is not null && profile.Components == alternate.Components ? profile : null;
        _blackPoint = blackPoint;
        _profile = blackPoint ? _plain?.WithBlackPointCompensation() : _plain;
        Intent = intent;
    }

    /// <summary>
    /// The rendering intent colours of this space are painted with. It is kept even when the profile has one table
    /// for every intent (a matrix profile), because a CMYK group still picks its BToA table by it.
    /// </summary>
    public RenderingIntent Intent { get; }

    /// <summary>True when colours go through the embedded profile, false when the alternate stands in.</summary>
    public bool UsesProfile => _profile is not null;

    public IColorSpace Alternate => _alternate;

    /// <summary>The embedded profile when colours go through it, before any intent or black point change. Else null.</summary>
    public IccProfile? Profile => _plain;

    /// <summary>The profile colours go to the screen through, with black point compensation if it is on. Else null.</summary>
    public IccProfile? ShownProfile => _profile;

    public override IColorSpace ForIntent(RenderingIntent intent)
    {
        if (_plain is null || intent == Intent) return this;
        var profile = _plain.ForIntent(intent);
        return Variant(intent, () => new IccBasedSpace(_alternate, _range, profile, _blackPoint, intent));
    }

    public override IColorSpace ForBlackPoint(bool on) =>
        _plain is null || on == _blackPoint ? this : BlackPointVariant(on, () => new IccBasedSpace(_alternate, _range, _plain, on, Intent));

    /// <summary>The colour in the profile's connection space as XYZ (D50), after the range. False without a profile.</summary>
    public bool ToXyz(ReadOnlySpan<double> c, Span<double> xyz)
    {
        if (_profile is null) return false;
        _profile.ToXyz(Clamped(c, stackalloc double[Components]), xyz);
        return true;
    }

    public override void ToRgb(ReadOnlySpan<double> c, Span<double> rgb)
    {
        var clamped = Clamped(c, stackalloc double[Components]);
        if (_profile is not null) _profile.ToRgb(clamped, rgb);
        else _alternate.ToRgb(clamped, rgb);
    }

    private Span<double> Clamped(ReadOnlySpan<double> c, Span<double> clamped)
    {
        for (int i = 0; i < clamped.Length; i++)
        {
            double v = i < c.Length && double.IsFinite(c[i]) ? c[i] : 0;
            clamped[i] = Math.Clamp(v, _range[2 * i], _range[2 * i + 1]);
        }

        return clamped;
    }

    /// <summary>The initial colour is 0 in every component, moved into the range if 0 is outside it.</summary>
    private static double[] InitialWithin(double[] range)
    {
        var c = new double[range.Length / 2];
        for (int i = 0; i < c.Length; i++) c[i] = Math.Clamp(0, range[2 * i], range[2 * i + 1]);
        return c;
    }
}

/// <summary>
/// A space that says exactly which colour each value is, without an ICC profile: Lab, CalGray and CalRGB.
/// In a CMYK group with a press profile, its colours go through the connection space to the press's BToA table,
/// like an ICCBased colour.
/// </summary>
internal interface ICieSpace : IColorSpace
{
    /// <summary>The rendering intent the colour asks for, which picks the press's BToA table.</summary>
    RenderingIntent Intent { get; }

    /// <summary>The colour as XYZ under D50, the connection space of ICC profiles.</summary>
    void ToXyz(ReadOnlySpan<double> c, Span<double> xyz);
}

/// <summary>
/// [/Lab dict]: CIE L*a*b* with the given white point, converted to sRGB through XYZ with Bradford adaptation to D65.
/// </summary>
internal sealed class LabSpace : ColorSpaceBase, ICieSpace
{
    private readonly double[] _white, _range;
    private readonly double _xw, _yw, _zw;
    private readonly double[] _adapt; // 3x3, row-major: XYZ under the file's white point to XYZ under D65
    private readonly double[] _toD50; // 3x3, row-major: XYZ under the file's white point to XYZ under D50
    private readonly double _aMin, _aMax, _bMin, _bMax;

    public LabSpace(double[] whitePoint, double[] range, RenderingIntent intent = RenderingIntent.RelativeColorimetric)
        : base("Lab", 3, [0, Math.Clamp(0, range[0], range[1]), Math.Clamp(0, range[2], range[3])],
            [0, 100, range[0], range[1], range[2], range[3]])
    {
        (_white, _range) = (whitePoint, range);
        (_xw, _yw, _zw) = (whitePoint[0], whitePoint[1], whitePoint[2]);
        (_aMin, _aMax, _bMin, _bMax) = (range[0], range[1], range[2], range[3]);
        _adapt = Cie.BradfordTo65(_xw, _yw, _zw);
        _toD50 = Cie.BradfordTo50(_xw, _yw, _zw);
        Intent = intent;
    }

    public RenderingIntent Intent { get; }

    public override IColorSpace ForIntent(RenderingIntent intent) =>
        intent == Intent ? this : Variant(intent, () => new LabSpace(_white, _range, intent));

    public override void ToRgb(ReadOnlySpan<double> c, Span<double> rgb)
    {
        Span<double> xyz = stackalloc double[3];
        FileXyz(c, xyz);
        Cie.XyzToSrgb(_adapt, xyz[0], xyz[1], xyz[2], rgb);
    }

    public void ToXyz(ReadOnlySpan<double> c, Span<double> xyz)
    {
        Span<double> own = stackalloc double[3];
        FileXyz(c, own);
        Cie.Apply(_toD50, own[0], own[1], own[2], xyz);
    }

    /// <summary>The colour as XYZ under the file's white point.</summary>
    private void FileXyz(ReadOnlySpan<double> c, Span<double> xyz)
    {
        double l = Math.Clamp(Finite(c, 0), 0, 100);
        double a = Math.Clamp(Finite(c, 1), _aMin, _aMax);
        double b = Math.Clamp(Finite(c, 2), _bMin, _bMax);
        double fy = (l + 16) / 116, fx = fy + a / 500, fz = fy - b / 200;
        (xyz[0], xyz[1], xyz[2]) = (_xw * Cie.LabInverse(fx), _yw * Cie.LabInverse(fy), _zw * Cie.LabInverse(fz));
    }

    private static double Finite(ReadOnlySpan<double> c, int i) => i < c.Length && double.IsFinite(c[i]) ? c[i] : 0;
}

/// <summary>
/// [/CalGray dict] and [/CalRGB dict]: each component is raised to its gamma, the matrix turns the result into XYZ
/// under the file's white point, Bradford adapts it to D65 and the sRGB curve encodes it. CalGray is the one-column
/// case: its matrix is the white point itself. The black point is ignored, as most renderers do.
/// </summary>
internal sealed class CalSpace : ColorSpaceBase, ICieSpace
{
    private readonly double[] _white;
    private readonly double[]? _matrix;
    private readonly double[] _gamma;
    private readonly double[] _toLinear; // 3x3, row-major: gamma-applied components (padded to 3) to linear sRGB
    private readonly double[] _toD50; // 3x3, row-major: gamma-applied components (padded to 3) to XYZ under D50

    /// <param name="white">White point XYZ, already checked (X and Z positive, Y positive).</param>
    /// <param name="gamma">One gamma per component, already checked positive.</param>
    /// <param name="matrix">CalRGB's /Matrix as in the file, [XA YA ZA XB YB ZB XC YC ZC]. Ignored for CalGray.</param>
    public CalSpace(string name, double[] white, double[] gamma, double[]? matrix,
        RenderingIntent intent = RenderingIntent.RelativeColorimetric)
        : base(name, gamma.Length, new double[gamma.Length])
    {
        (_white, _gamma, _matrix) = (white, gamma, matrix);
        // Columns of the component-to-XYZ matrix. For CalGray, A goes to the white point and B and C do not exist.
        double[] m = gamma.Length == 1 ? [white[0], white[1], white[2], 0, 0, 0, 0, 0, 0] : matrix ?? [1, 0, 0, 0, 1, 0, 0, 0, 1];
        double[] toXyz = [m[0], m[3], m[6], m[1], m[4], m[7], m[2], m[5], m[8]];
        _toLinear = Cie.Multiply(Cie.LinearSrgbFrom(Cie.BradfordTo65(white[0], white[1], white[2])), toXyz);
        _toD50 = Cie.Multiply(Cie.BradfordTo50(white[0], white[1], white[2]), toXyz);
        Intent = intent;
    }

    public RenderingIntent Intent { get; }

    public override IColorSpace ForIntent(RenderingIntent intent) =>
        intent == Intent ? this : Variant(intent, () => new CalSpace(Name, _white, _gamma, _matrix, intent));

    public override void ToRgb(ReadOnlySpan<double> c, Span<double> rgb)
    {
        Span<double> v = stackalloc double[3];
        Gamma(c, v);
        Cie.Apply(_toLinear, v[0], v[1], v[2], rgb);
        for (int i = 0; i < 3; i++) rgb[i] = Cie.Encode(Math.Clamp(rgb[i], 0, 1));
    }

    public void ToXyz(ReadOnlySpan<double> c, Span<double> xyz)
    {
        Span<double> v = stackalloc double[3];
        Gamma(c, v);
        Cie.Apply(_toD50, v[0], v[1], v[2], xyz);
    }

    /// <summary>Each component raised to its gamma, padded to three with zeros.</summary>
    private void Gamma(ReadOnlySpan<double> c, Span<double> v)
    {
        v.Clear();
        for (int i = 0; i < _gamma.Length; i++)
        {
            double u = Unit(c, i);
            v[i] = _gamma[i] == 1 ? u : Math.Pow(u, _gamma[i]);
        }
    }
}

/// <summary>/Pattern or [/Pattern base]. Core paints with a <see cref="Paint"/>. For uncoloured patterns the components are in the base space.</summary>
internal sealed class PatternSpace(IColorSpace? baseSpace) : ColorSpaceBase(
    "Pattern", baseSpace?.Components ?? 0, baseSpace is null ? [] : baseSpace.InitialColor.ToArray())
{
    public override IColorSpace? BaseSpace { get; } = baseSpace;

    public override bool IsPattern => true;

    public override IColorSpace ForIntent(RenderingIntent intent)
    {
        if (BaseSpace?.ForIntent(intent) is not { } inner || ReferenceEquals(inner, BaseSpace)) return this;
        return Variant(intent, () => new PatternSpace(inner));
    }

    public override IColorSpace ForBlackPoint(bool on)
    {
        if (BaseSpace?.ForBlackPoint(on) is not { } inner || ReferenceEquals(inner, BaseSpace)) return this;
        return BlackPointVariant(on, () => new PatternSpace(inner));
    }

    /// <summary>Converts with the base space, so Core can build a <see cref="SolidPaint"/> for an uncoloured pattern with this space.</summary>
    public override void ToRgb(ReadOnlySpan<double> c, Span<double> rgb)
    {
        if (BaseSpace is not null) BaseSpace.ToRgb(c, rgb);
        else rgb[0] = rgb[1] = rgb[2] = 0;
    }
}

/// <summary>
/// Separation and DeviceN. On a screen there are no separate inks, so the tint values go through the tint transform
/// into the alternate space, and from there to RGB.
/// Without a usable alternate space or tint transform, each colorant is read as a subtractive ink: tint 0 is white
/// and tint 1 is black. The colorant /All (registration marks) is always read that way. The colorant /None paints nothing.
/// </summary>
internal sealed class InkSpace : ColorSpaceBase
{
    private readonly IPdfFunction? _tint;
    private readonly bool _asInk;

    /// <param name="alternate">The alternate space from the file, kept for <see cref="BaseSpace"/>. Null when missing or unusable.</param>
    /// <param name="tint">The tint transform, or null when missing or broken.</param>
    /// <param name="colorants">The colorant names, to spot /All and /None.</param>
    public InkSpace(string name, int components, IColorSpace? alternate, IPdfFunction? tint, IReadOnlyList<string> colorants)
        : base(name, components, Ones(components))
    {
        BaseSpace = alternate;
        Colorants = colorants;
        _tint = alternate is null ? null : tint;
        PaintsNothing = colorants.Count > 0 && colorants.All(c => c == "None");
        _asInk = _tint is null || (colorants.Count == 1 && colorants[0] == "All");
    }

    public override IColorSpace? BaseSpace { get; }

    /// <summary>The colorant names, in component order.</summary>
    public IReadOnlyList<string> Colorants { get; }

    /// <summary>Only /None colorants: painting with this space leaves no mark.</summary>
    public bool PaintsNothing { get; }

    /// <summary>The tints still go through the tint transform, then into the alternate space with that intent.</summary>
    public override IColorSpace ForIntent(RenderingIntent intent)
    {
        if (_asInk || BaseSpace is null) return this;
        var inner = BaseSpace.ForIntent(intent);
        return ReferenceEquals(inner, BaseSpace) ? this : Variant(intent, () => new InkSpace(Name, Components, inner, _tint, Colorants));
    }

    public override IColorSpace ForBlackPoint(bool on)
    {
        if (_asInk || BaseSpace is null) return this;
        var inner = BaseSpace.ForBlackPoint(on);
        return ReferenceEquals(inner, BaseSpace) ? this : BlackPointVariant(on, () => new InkSpace(Name, Components, inner, _tint, Colorants));
    }

    public override void ToRgb(ReadOnlySpan<double> c, Span<double> rgb)
    {
        if (_asInk)
        {
            double light = 1;
            for (int i = 0; i < Components; i++) light *= 1 - Unit(c, i);
            rgb[0] = rgb[1] = rgb[2] = light;
            return;
        }

        Span<double> tints = stackalloc double[Components];
        for (int i = 0; i < tints.Length; i++) tints[i] = Unit(c, i);
        Span<double> alt = stackalloc double[Math.Max(BaseSpace!.Components, _tint!.Outputs)];
        alt.Clear();
        _tint.Evaluate(tints, alt);
        BaseSpace.ToRgb(alt[..BaseSpace.Components], rgb);
    }

    /// <summary>
    /// The components of the alternate space for these tints, through the tint transform. False when the space has
    /// none to use (no alternate, no tint transform, or /All, which is shown as an ink of its own).
    /// </summary>
    public bool ToAlternate(ReadOnlySpan<double> c, Span<double> alt)
    {
        if (_asInk || BaseSpace is null || alt.Length < BaseSpace.Components) return false;
        Span<double> tints = stackalloc double[Components];
        for (int i = 0; i < tints.Length; i++) tints[i] = Unit(c, i);
        Span<double> all = stackalloc double[Math.Max(BaseSpace.Components, _tint!.Outputs)];
        all.Clear();
        _tint.Evaluate(tints, all);
        all[..BaseSpace.Components].CopyTo(alt);
        return true;
    }

    private static double[] Ones(int n)
    {
        var a = new double[n];
        Array.Fill(a, 1.0);
        return a;
    }
}

/// <summary>CIE helpers: Bradford chromatic adaptation (to D65 or D50) and XYZ (D65) to sRGB.</summary>
internal static class Cie
{
    // Bradford cone response matrix and its inverse (published constants).
    private static readonly double[] Bradford = [0.8951, 0.2664, -0.1614, -0.7502, 1.7135, 0.0367, 0.0389, -0.0685, 1.0296];
    private static readonly double[] BradfordInverse =
        [0.9869929, -0.1470543, 0.1599627, 0.4323053, 0.5183603, 0.0492912, -0.0085287, 0.0400428, 0.9684867];

    // XYZ (D65) to linear sRGB (IEC 61966-2-1).
    private static readonly double[] XyzToLinearSrgb =
        [3.2404542, -1.5371385, -0.4985314, -0.9692660, 1.8760108, 0.0415560, 0.0556434, -0.2040259, 1.0572252];

    public const double D65X = 0.95047, D65Y = 1.0, D65Z = 1.08883;

    /// <summary>D50, the white of the ICC connection space.</summary>
    public const double D50X = 0.9642, D50Y = 1.0, D50Z = 0.8249;

    /// <summary>Lab's inverse companding: t³ above 6/29, the linear part below.</summary>
    public static double LabInverse(double t) => t > 6.0 / 29 ? t * t * t : 3 * (6.0 / 29) * (6.0 / 29) * (t - 4.0 / 29);

    public static double[] BradfordTo65(double xw, double yw, double zw) => BradfordTo(xw, yw, zw, D65X, D65Y, D65Z);

    public static double[] BradfordTo50(double xw, double yw, double zw) => BradfordTo(xw, yw, zw, D50X, D50Y, D50Z);

    private static double[] BradfordTo(double xw, double yw, double zw, double xd, double yd, double zd)
    {
        Span<double> src = stackalloc double[3];
        Span<double> dst = stackalloc double[3];
        Apply(Bradford, xw, yw, zw, src);
        Apply(Bradford, xd, yd, zd, dst);
        var scale = new double[9];
        for (int i = 0; i < 3; i++) scale[i * 4] = src[i] != 0 ? dst[i] / src[i] : 1;
        return Multiply(BradfordInverse, Multiply(scale, Bradford));
    }

    public static void XyzToSrgb(double[] adapt, double x, double y, double z, Span<double> rgb)
    {
        Span<double> d65 = stackalloc double[3];
        Apply(adapt, x, y, z, d65);
        Apply(XyzToLinearSrgb, d65[0], d65[1], d65[2], rgb);
        for (int i = 0; i < 3; i++) rgb[i] = Encode(Math.Clamp(rgb[i], 0, 1));
    }

    /// <summary>sRGB transfer curve, linear light to encoded value.</summary>
    public static double Encode(double v) => v <= 0.0031308 ? 12.92 * v : 1.055 * Math.Pow(v, 1 / 2.4) - 0.055;

    public static void Apply(double[] m, double x, double y, double z, Span<double> r)
    {
        r[0] = m[0] * x + m[1] * y + m[2] * z;
        r[1] = m[3] * x + m[4] * y + m[5] * z;
        r[2] = m[6] * x + m[7] * y + m[8] * z;
    }

    /// <summary>XYZ under D65 to linear sRGB, after the given adaptation.</summary>
    public static double[] LinearSrgbFrom(double[] adapt) => Multiply(XyzToLinearSrgb, adapt);

    public static double[] Multiply(double[] a, double[] b)
    {
        var r = new double[9];
        for (int i = 0; i < 3; i++)
        for (int j = 0; j < 3; j++)
            r[i * 3 + j] = a[i * 3] * b[j] + a[i * 3 + 1] * b[3 + j] + a[i * 3 + 2] * b[6 + j];
        return r;
    }
}
