namespace MotorPdf.Graphics.Color;

/// <summary>
/// An ICC colour profile (ICC.1, versions 2 and 4), reduced to what a screen needs: turning device values into sRGB.
/// The profile maps the values into its connection space (XYZ or CIELAB, both under D50) and from there Bradford adapts
/// them to D65 and the sRGB curve encodes them.
/// Two kinds of transform are read: matrix and curves (rXYZ, gXYZ, bXYZ with rTRC, gTRC, bTRC, or grayTRC alone)
/// and tables (lut8, lut16 or lutAtoB). Each rendering intent has its own table: A2B0 perceptual, A2B1 colorimetric
/// and A2B2 saturation. The one for the intent is used, then A2B0 if it is missing, as ICC asks, and then the other
/// tables and the matrix. Absolute colorimetric is the colorimetric table scaled by the media white point (wtpt).
/// Anything else, or a profile that breaks a rule, makes <see cref="Parse"/> return null and the caller keeps the
/// alternate space. A broken table is skipped for the next one or for the matrix.
/// Instances do not change once built, so one profile can serve several threads.
/// </summary>
internal sealed partial class IccProfile
{
    /// <summary>The PCS illuminant of every ICC profile.</summary>
    private static readonly double[] D50 = [0.9642, 1.0, 0.8249];

    /// <summary>XYZ under D50 to linear sRGB.</summary>
    private static readonly double[] D50ToLinear = Cie.LinearSrgbFrom(Cie.BradfordTo65(D50[0], D50[1], D50[2]));

    // Guards against hostile profiles: a CLUT this big is no real profile, and more inputs mean too many corners.
    private const int MaxInputs = 8;
    private const long MaxClutValues = 1 << 24;

    private readonly Transform _transform;
    private readonly bool _labPcs;
    private readonly Lazy<Clut>? _grid;

    /// <summary>The luminance Y of the profile's black, when black point compensation maps it to zero. Else 0.</summary>
    private readonly double _blackY;
    private IccProfile? _compensated;

    /// <summary>The profile bytes, to read the table of another intent. Set by <see cref="Parse"/>.</summary>
    private byte[] _data = [];
    /// <summary>The table tag in use, or null for the matrix and gray curves.</summary>
    private string? _table;
    /// <summary>Absolute colorimetric: the media white over D50, per X, Y and Z. Null for the other intents.</summary>
    private double[]? _absolute;
    /// <summary>One profile per intent, shared by all of them so each is read once.</summary>
    private IccProfile?[] _intents = new IccProfile?[4];
    private IccProfile? _uncompensated;

    /// <summary>The intent this profile converts with.</summary>
    public RenderingIntent Intent { get; private set; } = RenderingIntent.RelativeColorimetric;

    private IccProfile(int components, Transform transform, bool labPcs)
    {
        Components = components;
        _transform = transform;
        _labPcs = labPcs;
        // Tables with three to five inputs are slow to follow for every pixel of a photo. Like colour engines do,
        // the table chain is sampled once on a regular grid and the grid is interpolated. Matrix profiles and gray
        // are fast enough as they are.
        int points = components switch { 3 => 33, 4 => 17, 5 => 9, _ => 0 };
        if (transform is Pipeline && points > 0) _grid = new Lazy<Clut>(() => Sample(points));
    }

    /// <summary>A copy that shares the transform and the grid and scales the colours so that black lands on black.</summary>
    private IccProfile(IccProfile source, double blackY)
    {
        Components = source.Components;
        _transform = source._transform;
        _labPcs = source._labPcs;
        _grid = source._grid;
        _blackY = blackY;
        _data = source._data;
        _table = source._table;
        _intents = source._intents;
        Intent = source.Intent;
        _uncompensated = source;
    }

    /// <summary>
    /// The profile converting with <paramref name="intent"/>. The same instance when nothing changes: a matrix
    /// profile, or a profile with one table for every intent both ways.
    /// </summary>
    public IccProfile ForIntent(RenderingIntent intent)
    {
        if (_uncompensated is { } plain) return plain.ForIntent(intent).WithBlackPointCompensation();
        int i = (int)intent;
        if (intent == Intent || (uint)i >= 4) return this;
        if (_intents[i] is { } known) return known;
        var made = TryRead(_data, Components, intent);
        if (made is null || (made._table == _table && made._absolute is null && _absolute is null && made.InverseTag() == InverseTag()))
            made = this;
        else made._intents = _intents;
        _intents[i] = made;
        return made;
    }

    /// <summary>
    /// The profile with black point compensation: the darkest colour it can make is scaled in XYZ to the black of
    /// sRGB, and white stays white. That colour is the printable black of a CMYK press profile (see
    /// <see cref="PrintableBlackY"/>), else all inputs at 0 or at 1, whichever is darker. Without it a printing profile
    /// shows its black, and black ink alone, as a dark gray. The same profile when its black is already black, or is
    /// too light to be one.
    /// </summary>
    public IccProfile WithBlackPointCompensation()
    {
        // Absolute colorimetric keeps the paper and its black as they are: that is its purpose.
        if (_blackY > 0 || _absolute is not null) return this;
        if (_compensated is { } done) return done;
        double y = PrintableBlackY() ?? Math.Min(BlackY(0), BlackY(1));
        var result = y is > 1e-4 and < 0.5 ? new IccProfile(this, y) : this;
        _compensated = result;
        return result;
    }

    /// <summary>
    /// The luminance of the darkest colour a CMYK press profile prints, for the colorimetric intent: black in the
    /// connection space goes through the perceptual BToA table, which keeps the ink limit, and back. All four inks at
    /// 100 % are darker than any press prints, so taking them as the black would leave the real black gray. This is
    /// how LittleCMS finds the black point of such a profile. Null for other profiles and intents, without a
    /// perceptual table, or when that black is lighter than the black ink alone.
    /// </summary>
    private double? PrintableBlackY()
    {
        if (Components != 4 || Intent != RenderingIntent.RelativeColorimetric || _data.Length < 16
            || !_data.AsSpan(12, 4).SequenceEqual("prtr"u8))
            return null;
        var perceptual = ForIntent(RenderingIntent.Perceptual);
        Span<double> ink = stackalloc double[4];
        if (!perceptual.FromXyz([0, 0, 0], ink)) return null;
        Span<double> pcs = stackalloc double[3];
        _transform.Apply(ink, pcs);
        double y = _labPcs ? D50[1] * Cie.LabInverse((pcs[0] + 16) / 116) : pcs[1];
        // A press black is never lighter than its black ink alone. A table that says so is not trusted.
        ink.Clear();
        ink[3] = 1;
        _transform.Apply(ink, pcs);
        double blackInk = _labPcs ? D50[1] * Cie.LabInverse((pcs[0] + 16) / 116) : pcs[1];
        return double.IsFinite(y) && y <= blackInk ? Math.Max(0, y) : null;
    }

    /// <summary>The luminance of every input at <paramref name="value"/>.</summary>
    private double BlackY(double value)
    {
        Span<double> unit = stackalloc double[Components];
        unit.Fill(value);
        Span<double> pcs = stackalloc double[3];
        _transform.Apply(unit, pcs);
        double y = _labPcs ? D50[1] * Cie.LabInverse((pcs[0] + 16) / 116) : pcs[1];
        return double.IsFinite(y) ? Math.Max(0, y) : 1;
    }

    /// <summary>The number of device components the profile reads.</summary>
    public int Components { get; }

    // What identifies the bytes of a profile, worked out once per byte array: profiles read from the same stream, and
    // their variants for other intents, share the array.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<byte[], byte[]> Identities = new();

    /// <summary>
    /// True when both come from the same profile, even when it was embedded twice in different streams (an output
    /// intent and an ICCBased space often carry the same FOGRA39 or ISO Coated profile). The profile ID of the header
    /// decides when both have one, and otherwise a hash of the bytes. The intent and black point compensation in use
    /// do not count.
    /// </summary>
    public bool SameProfileAs(IccProfile other)
    {
        if (ReferenceEquals(this, other) || (_data.Length > 0 && ReferenceEquals(_data, other._data))) return true;
        if (_data.Length == 0 || other._data.Length == 0) return false;
        return Identity(_data).AsSpan().SequenceEqual(Identity(other._data));
    }

    /// <summary>The profile ID (bytes 84 to 99 of the header) when it is not zero, else a SHA-256 of the bytes.</summary>
    private static byte[] Identity(byte[] data) => Identities.GetValue(data, static d =>
    {
        if (d.Length >= 100 && d.AsSpan(84, 16).ContainsAnyExcept((byte)0)) return [1, .. d.AsSpan(84, 16)];
        return [2, .. System.Security.Cryptography.SHA256.HashData(d)];
    });

    /// <summary>Reads the profile, or returns null when it cannot be used for <paramref name="components"/> inputs.</summary>
    public static IccProfile? Parse(byte[] data, int components, RenderingIntent intent = RenderingIntent.RelativeColorimetric)
    {
        var profile = TryRead(data, components, intent);
        if (profile is not null && (uint)intent < 4) profile._intents[(int)intent] = profile;
        return profile;
    }

    private static IccProfile? TryRead(byte[] data, int components, RenderingIntent intent)
    {
        try
        {
            var profile = Read(new Bytes(data), components, intent);
            profile._data = data;
            profile.Intent = intent;
            return profile;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>Device values, each 0..1, to sRGB 0..1.</summary>
    public void ToRgb(ReadOnlySpan<double> input, Span<double> rgb) => Convert(input, rgb, _grid?.Value);

    /// <summary>The same as <see cref="ToRgb"/> without the sampled grid, for tests.</summary>
    internal void ToRgbExact(ReadOnlySpan<double> input, Span<double> rgb) => Convert(input, rgb, null);

    private void Convert(ReadOnlySpan<double> input, Span<double> rgb, Clut? grid)
    {
        Span<double> xyz = stackalloc double[3];
        ToXyz(input, xyz, grid);
        Cie.Apply(D50ToLinear, xyz[0], xyz[1], xyz[2], rgb);
        for (int i = 0; i < 3; i++) rgb[i] = Cie.Encode(Math.Clamp(rgb[i], 0, 1));
    }

    /// <summary>
    /// Device values, each 0..1, to XYZ under D50, as they would go to the screen (with the intent's white and black
    /// point compensation) but before sRGB cuts them to its gamut.
    /// </summary>
    public void ToXyz(ReadOnlySpan<double> input, Span<double> xyz) => ToXyz(input, xyz, _grid?.Value);

    private void ToXyz(ReadOnlySpan<double> input, Span<double> xyz, Clut? grid)
    {
        Span<double> unit = stackalloc double[Components];
        for (int i = 0; i < unit.Length; i++)
        {
            double v = i < input.Length && double.IsFinite(input[i]) ? input[i] : 0;
            unit[i] = Math.Clamp(v, 0, 1);
        }

        Span<double> pcs = stackalloc double[3];
        if (grid is not null) grid.Apply(unit, pcs);
        else _transform.Apply(unit, pcs);
        double x = pcs[0], y = pcs[1], z = pcs[2];
        if (_labPcs)
        {
            double fy = (pcs[0] + 16) / 116, fx = fy + pcs[1] / 500, fz = fy - pcs[2] / 200;
            (x, y, z) = (D50[0] * Cie.LabInverse(fx), D50[1] * Cie.LabInverse(fy), D50[2] * Cie.LabInverse(fz));
        }

        if (_absolute is { } white) (x, y, z) = (x * white[0], y * white[1], z * white[2]);

        if (_blackY > 0)
        {
            // Black point compensation: the black point (on the neutral axis, at the white's chromaticity) goes to
            // zero and white stays where it was.
            double scale = 1 / (1 - _blackY);
            (x, y, z) = ((x - _blackY * D50[0]) * scale, (y - _blackY * D50[1]) * scale, (z - _blackY * D50[2]) * scale);
        }

        (xyz[0], xyz[1], xyz[2]) = (x, y, z);
    }

    /// <summary>
    /// The profile's output (XYZ or Lab) at every point of a grid with <paramref name="points"/> steps per input.
    /// The grid holds connection-space values, not sRGB: they are smooth where sRGB would be cut at its gamut.
    /// </summary>
    private Clut Sample(int points)
    {
        var grids = Enumerable.Repeat(points, Components).ToArray();
        var values = new double[Clut.Size(grids, 3)];
        Span<double> input = stackalloc double[Components];
        Span<int> step = stackalloc int[Components];
        for (int at = 0; at < values.Length; at += 3)
        {
            for (int i = 0; i < Components; i++) input[i] = step[i] / (double)(points - 1);
            _transform.Apply(input, values.AsSpan(at, 3));
            for (int i = Components - 1; i >= 0 && ++step[i] == points; i--) step[i] = 0; // the last input varies fastest
        }

        return new Clut(grids, 3, values);
    }

    private static IccProfile Read(Bytes b, int components, RenderingIntent intent)
    {
        var profile = ReadTransform(b, components, intent, out var tags);
        if (intent == RenderingIntent.AbsoluteColorimetric) profile._absolute = MediaWhite(b, tags);
        return profile;
    }

    /// <summary>The tables to try for an intent: its own, then the perceptual one, then the rest.</summary>
    private static IEnumerable<string> Tables(RenderingIntent intent)
    {
        string own = intent switch { RenderingIntent.Perceptual => "A2B0", RenderingIntent.Saturation => "A2B2", _ => "A2B1" };
        return new[] { own, "A2B0", "A2B1", "A2B2" }.Distinct();
    }

    /// <summary>wtpt over D50, or null when it is missing, broken or already D50.</summary>
    private static double[]? MediaWhite(Bytes b, Dictionary<string, (int Offset, int Size)> tags)
    {
        if (!tags.TryGetValue("wtpt", out var t) || t.Size < 20) return null;
        var tag = b.Slice(t.Offset, t.Size);
        if (tag.Tag(0) != "XYZ ") return null;
        var scale = new double[3];
        for (int i = 0; i < 3; i++)
        {
            double v = tag.S15(8 + 4 * i);
            if (!double.IsFinite(v) || v <= 0 || v > 2) return null;
            scale[i] = v / D50[i];
        }

        return scale.All(s => Math.Abs(s - 1) < 1e-4) ? null : scale;
    }

    private static IccProfile ReadTransform(Bytes b, int components, RenderingIntent intent, out Dictionary<string, (int Offset, int Size)> tags)
    {
        if (b.Length < 132 || b.Tag(36) != "acsp") throw new FormatException();
        string deviceClass = b.Tag(12), dataSpace = b.Tag(16), pcs = b.Tag(20);
        if (deviceClass is "link" or "abst" or "nmcl") throw new FormatException();
        if (Channels(dataSpace) != components || components < 1 || components > MaxInputs) throw new FormatException();
        if (pcs is not ("XYZ " or "Lab ")) throw new FormatException();
        bool lab = pcs == "Lab ";
        tags = ReadTags(b);

        foreach (string name in Tables(intent))
        {
            if (!tags.TryGetValue(name, out var t)) continue;
            try
            {
                var lut = Lut(b.Slice(t.Offset, t.Size), components, lab);
                if (lut is not null) return new IccProfile(components, lut, lab) { _table = name };
            }
            catch (FormatException)
            {
                // A broken table: the next one, or the matrix, may still do.
            }
        }

        if (components == 1 && tags.TryGetValue("kTRC", out var k))
            return new IccProfile(1, new GrayTrc(ReadCurve(b.Slice(k.Offset, k.Size), out _), lab), lab);

        if (components == 3 && !lab)
        {
            var columns = new double[9];
            var curves = new Curve[3];
            string[] xyz = ["rXYZ", "gXYZ", "bXYZ"], trc = ["rTRC", "gTRC", "bTRC"];
            for (int i = 0; i < 3; i++)
            {
                if (!tags.TryGetValue(xyz[i], out var x) || !tags.TryGetValue(trc[i], out var c)) throw new FormatException();
                var tag = b.Slice(x.Offset, x.Size);
                if (tag.Tag(0) != "XYZ ") throw new FormatException();
                for (int j = 0; j < 3; j++) columns[j * 3 + i] = tag.S15(8 + 4 * j);
                curves[i] = ReadCurve(b.Slice(c.Offset, c.Size), out _);
            }

            return new IccProfile(3, new MatrixTrc(curves, columns), lab);
        }

        throw new FormatException();
    }

    /// <summary>The tag table: offset and size of each tag that fits in the data, the first one of each name.</summary>
    private static Dictionary<string, (int Offset, int Size)> ReadTags(Bytes b)
    {
        var tags = new Dictionary<string, (int Offset, int Size)>();
        long count = b.U32(128);
        if (count > (b.Length - 132) / 12) throw new FormatException();
        for (int i = 0; i < count; i++)
        {
            int at = 132 + 12 * i;
            long offset = b.U32(at + 4), size = b.U32(at + 8);
            if (offset + size > b.Length || size < 8) continue;
            tags.TryAdd(b.Tag(at), ((int)offset, (int)size));
        }

        return tags;
    }

    /// <summary>Channels of an ICC colour space signature. 0 for the ones this reader does not take.</summary>
    private static int Channels(string space) => space switch
    {
        "GRAY" => 1,
        "RGB " or "CMY " or "HSV " or "HLS " or "YCbr" or "Yxy " or "Luv " => 3,
        "CMYK" => 4,
        _ when space.Length == 4 && space.EndsWith("CLR", StringComparison.Ordinal)
            && int.TryParse(space[..1], System.Globalization.NumberStyles.HexNumber, null, out int n) && n >= 2 => n,
        _ => 0,
    };

    // ---- Table tags ----

    private static Transform? Lut(Bytes tag, int inputs, bool lab)
    {
        string type = tag.Tag(0);
        if (type is not ("mft1" or "mft2" or "mAB ")) return null;
        if (tag.U8(8) != inputs || tag.U8(9) != 3) return null;
        return type == "mAB " ? AtoB(tag, inputs, lab) : Legacy(tag, inputs, type == "mft2", lab);
    }

    /// <summary>lut8Type and lut16Type: input tables, CLUT, output tables. The matrix only applies to XYZ input, which is not read.</summary>
    private static Transform Legacy(Bytes tag, int inputs, bool wide, bool lab)
    {
        int grid = tag.U8(10);
        int inEntries = wide ? tag.U16(48) : 256, outEntries = wide ? tag.U16(50) : 256;
        if (grid < 2 || inEntries < 2 || outEntries < 2) throw new FormatException();
        int at = wide ? 52 : 48, size = wide ? 2 : 1;
        double max = wide ? 65535 : 255;

        double[] ReadValues(long n)
        {
            if (n > MaxClutValues) throw new FormatException();
            var values = new double[n];
            for (int i = 0; i < n; i++, at += size) values[i] = (wide ? tag.U16(at) : tag.U8(at)) / max;
            return values;
        }

        var inCurves = new Curve[inputs];
        for (int i = 0; i < inputs; i++) inCurves[i] = new TableCurve(ReadValues(inEntries));
        var grids = Enumerable.Repeat(grid, inputs).ToArray();
        var clut = new Clut(grids, 3, ReadValues(Clut.Size(grids, 3)));
        var outCurves = new Curve[3];
        for (int i = 0; i < 3; i++) outCurves[i] = new TableCurve(ReadValues(outEntries));

        // lut16 keeps the version 2 Lab encoding (L 0..100 at 0xFF00), lut8 the plain one.
        double scale = !lab ? 65535.0 / 32768 : wide ? 65535.0 / 65280 : 1;
        return new Pipeline(inCurves, clut, null, null, outCurves, new PcsEncoding(lab, scale));
    }

    /// <summary>lutAtoBType: A curves, CLUT, M curves, matrix, B curves, each one optional except B.</summary>
    private static Transform AtoB(Bytes tag, int inputs, bool lab)
    {
        long bOffset = tag.U32(12), matrixOffset = tag.U32(16), mOffset = tag.U32(20), clutOffset = tag.U32(24), aOffset = tag.U32(28);
        if (bOffset == 0) throw new FormatException();
        var bCurves = Curves(tag, bOffset, 3);

        Curve[]? aCurves = null, mCurves = null;
        Clut? clut = null;
        double[]? matrix = null;
        if (clutOffset != 0)
        {
            if (aOffset == 0) throw new FormatException();
            aCurves = Curves(tag, aOffset, inputs);
            var grids = new int[inputs];
            for (int i = 0; i < inputs; i++)
            {
                grids[i] = tag.U8((int)clutOffset + i);
                if (grids[i] < 2) throw new FormatException();
            }

            int precision = tag.U8((int)clutOffset + 16);
            if (precision is not (1 or 2)) throw new FormatException();
            long n = Clut.Size(grids, 3);
            if (n > MaxClutValues) throw new FormatException();
            var values = new double[n];
            int at = (int)clutOffset + 20;
            for (int i = 0; i < n; i++, at += precision) values[i] = precision == 1 ? tag.U8(at) / 255.0 : tag.U16(at) / 65535.0;
            clut = new Clut(grids, 3, values);
        }
        else
        {
            // Without a CLUT the channels pass straight through, which only fits three inputs.
            if (inputs != 3) throw new FormatException();
            if (aOffset != 0) aCurves = Curves(tag, aOffset, 3);
        }

        if (mOffset != 0)
        {
            mCurves = Curves(tag, mOffset, 3);
            if (matrixOffset == 0) throw new FormatException();
            matrix = new double[12];
            for (int i = 0; i < 12; i++) matrix[i] = tag.S15((int)matrixOffset + 4 * i);
        }

        // Version 4 Lab: L 0..100 and a, b −128..127 over 0..1. XYZ: 1.0 at 0x8000.
        return new Pipeline(aCurves, clut, mCurves, matrix, bCurves, new PcsEncoding(lab, lab ? 1 : 65535.0 / 32768));
    }

    private static Curve[] Curves(Bytes tag, long offset, int count)
    {
        var curves = new Curve[count];
        int at = (int)offset;
        for (int i = 0; i < count; i++)
        {
            curves[i] = ReadCurve(tag.Slice(at, tag.Length - at), out int used);
            at += (used + 3) & ~3; // each curve starts on a 4-byte boundary
        }

        return curves;
    }

    /// <summary>A curveType or parametricCurveType. <paramref name="used"/> is its length in bytes.</summary>
    private static Curve ReadCurve(Bytes tag, out int used)
    {
        switch (tag.Tag(0))
        {
            case "curv":
            {
                long n = tag.U32(8);
                if (n > (tag.Length - 12) / 2) throw new FormatException();
                used = 12 + 2 * (int)n;
                if (n == 0) return new GammaCurve(1);
                if (n == 1) return new GammaCurve(tag.U16(12) / 256.0);
                var table = new double[n];
                for (int i = 0; i < n; i++) table[i] = tag.U16(12 + 2 * i) / 65535.0;
                return new TableCurve(table);
            }
            case "para":
            {
                int function = tag.U16(8);
                int count = function switch { 0 => 1, 1 => 3, 2 => 4, 3 => 5, 4 => 7, _ => throw new FormatException() };
                var p = new double[7];
                for (int i = 0; i < count; i++) p[i] = tag.S15(12 + 4 * i);
                used = 12 + 4 * count;
                return new ParametricCurve(function, p);
            }
            default:
                throw new FormatException();
        }
    }

    // ---- Pieces of a transform ----

    private abstract class Curve
    {
        public abstract double Eval(double x);
    }

    private sealed class GammaCurve(double gamma) : Curve
    {
        public override double Eval(double x) => gamma == 1 ? x : Math.Pow(x, gamma);
    }

    /// <summary>Samples spread evenly over 0..1, read with linear interpolation.</summary>
    private sealed class TableCurve(double[] table) : Curve
    {
        public override double Eval(double x)
        {
            double at = Math.Clamp(x, 0, 1) * (table.Length - 1);
            int i = Math.Min((int)at, table.Length - 2);
            double f = at - i;
            return table[i] + (table[i + 1] - table[i]) * f;
        }
    }

    /// <summary>The five parametric functions of ICC.1 (table 68), with parameters g, a, b, c, d, e, f.</summary>
    private sealed class ParametricCurve(int function, double[] p) : Curve
    {
        public override double Eval(double x)
        {
            double g = p[0], a = p[1], b = p[2], c = p[3], d = p[4], e = p[5], f = p[6];
            double y = function switch
            {
                0 => Pow(x, g),
                1 => x >= -b / a ? Pow(a * x + b, g) : 0,
                2 => x >= -b / a ? Pow(a * x + b, g) + c : c,
                3 => x >= d ? Pow(a * x + b, g) : c * x,
                _ => x >= d ? Pow(a * x + b, g) + e : c * x + f,
            };
            return double.IsFinite(y) ? Math.Clamp(y, 0, 1) : 0;
        }

        private static double Pow(double v, double g) => v <= 0 ? 0 : Math.Pow(v, g);
    }

    /// <summary>A grid of output values over the input cube, read with multilinear interpolation. The first input varies slowest.</summary>
    private sealed class Clut(int[] grids, int outputs, double[] values)
    {
        public static long Size(int[] grids, int outputs)
        {
            long n = outputs;
            foreach (int g in grids)
            {
                n *= g;
                if (n > MaxClutValues) return n;
            }

            return n;
        }

        public void Apply(ReadOnlySpan<double> input, Span<double> output)
        {
            int n = grids.Length;
            Span<int> lower = stackalloc int[n];
            Span<double> frac = stackalloc double[n];
            Span<int> stride = stackalloc int[n];
            int s = outputs;
            for (int i = n - 1; i >= 0; i--)
            {
                stride[i] = s;
                s *= grids[i];
                double at = Math.Clamp(input[i], 0, 1) * (grids[i] - 1);
                lower[i] = Math.Min((int)at, grids[i] - 2);
                frac[i] = at - lower[i];
            }

            output[..outputs].Clear();
            for (int corner = 0; corner < 1 << n; corner++)
            {
                double weight = 1;
                int index = 0;
                for (int i = 0; i < n; i++)
                {
                    bool high = (corner >> i & 1) != 0;
                    weight *= high ? frac[i] : 1 - frac[i];
                    index += (lower[i] + (high ? 1 : 0)) * stride[i];
                }

                if (weight == 0) continue;
                for (int o = 0; o < outputs; o++) output[o] += weight * values[index + o];
            }
        }
    }

    /// <summary>How 0..1 values map onto the PCS: Lab to L, a, b, XYZ to X, Y, Z.</summary>
    private sealed class PcsEncoding(bool lab, double scale)
    {
        public void Decode(Span<double> v)
        {
            if (lab)
            {
                v[0] = v[0] * scale * 100;
                v[1] = v[1] * scale * 255 - 128;
                v[2] = v[2] * scale * 255 - 128;
            }
            else
            {
                for (int i = 0; i < 3; i++) v[i] *= scale;
            }
        }

        /// <summary>The other way: PCS values to 0..1, for a BToA table.</summary>
        public void Encode(Span<double> v)
        {
            if (lab)
            {
                v[0] = v[0] / 100 / scale;
                v[1] = (v[1] + 128) / 255 / scale;
                v[2] = (v[2] + 128) / 255 / scale;
            }
            else
            {
                for (int i = 0; i < 3; i++) v[i] /= scale;
            }
        }
    }

    private abstract class Transform
    {
        /// <summary>Device values (0..1) to PCS values (XYZ, or L, a, b).</summary>
        public abstract void Apply(ReadOnlySpan<double> input, Span<double> pcs);
    }

    private sealed class MatrixTrc(Curve[] curves, double[] matrix) : Transform
    {
        public override void Apply(ReadOnlySpan<double> input, Span<double> pcs) =>
            Cie.Apply(matrix, curves[0].Eval(input[0]), curves[1].Eval(input[1]), curves[2].Eval(input[2]), pcs);
    }

    /// <summary>grayTRC: the curve gives the luminance Y, and the colour is the PCS white scaled by it.</summary>
    private sealed class GrayTrc(Curve curve, bool lab) : Transform
    {
        public override void Apply(ReadOnlySpan<double> input, Span<double> pcs)
        {
            double y = curve.Eval(input[0]);
            if (lab)
            {
                pcs[0] = y > 216.0 / 24389 ? 116 * Math.Cbrt(y) - 16 : y * 24389 / 27;
                pcs[1] = pcs[2] = 0;
                return;
            }

            for (int i = 0; i < 3; i++) pcs[i] = D50[i] * y;
        }
    }

    private sealed class Pipeline(Curve[]? a, Clut? clut, Curve[]? m, double[]? matrix, Curve[] b, PcsEncoding encoding) : Transform
    {
        public override void Apply(ReadOnlySpan<double> input, Span<double> pcs)
        {
            Span<double> v = stackalloc double[input.Length];
            for (int i = 0; i < v.Length; i++) v[i] = a is null ? input[i] : a[i].Eval(input[i]);

            Span<double> three = stackalloc double[3];
            if (clut is not null) clut.Apply(v, three);
            else v[..3].CopyTo(three);

            if (m is not null && matrix is not null)
            {
                for (int i = 0; i < 3; i++) three[i] = m[i].Eval(three[i]);
                double x = three[0], y = three[1], z = three[2];
                for (int i = 0; i < 3; i++)
                    three[i] = Math.Clamp(matrix[3 * i] * x + matrix[3 * i + 1] * y + matrix[3 * i + 2] * z + matrix[9 + i], 0, 1);
            }

            for (int i = 0; i < 3; i++) pcs[i] = b[i].Eval(three[i]);
            encoding.Decode(pcs);
        }
    }

    /// <summary>Big-endian reads that throw <see cref="FormatException"/> outside the data.</summary>
    private readonly struct Bytes(byte[] data, int start, int length)
    {
        public Bytes(byte[] data) : this(data, 0, data.Length) { }

        public int Length => length;

        public Bytes Slice(long offset, long size)
        {
            if (offset < 0 || size < 0 || offset + size > length) throw new FormatException();
            return new Bytes(data, start + (int)offset, (int)size);
        }

        public int U8(int at) => data[Check(at, 1)];

        public int U16(int at)
        {
            int i = Check(at, 2);
            return data[i] << 8 | data[i + 1];
        }

        public long U32(int at)
        {
            int i = Check(at, 4);
            return (long)data[i] << 24 | (long)data[i + 1] << 16 | (long)data[i + 2] << 8 | data[i + 3];
        }

        public double S15(int at) => (int)U32(at) / 65536.0;

        public string Tag(int at)
        {
            int i = Check(at, 4);
            return System.Text.Encoding.ASCII.GetString(data, i, 4);
        }

        private int Check(int at, int size)
        {
            if (at < 0 || at + size > length) throw new FormatException();
            return start + at;
        }
    }
}
