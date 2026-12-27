namespace MotorPdf.Graphics.Color;

/// <summary>
/// The other direction of an output profile: from the connection space to device values, with the BToA tables
/// (B2A0 perceptual, B2A1 colorimetric, B2A2 saturation). A press profile builds its gamut mapping into these tables,
/// so a colour the press cannot print lands on the inks the profile chose for it, not on the nearest inks by RGB.
/// The table for the intent is used, and B2A0 when it is missing, as ICC asks. A profile without any of them, or with
/// a table this reader does not take, has no inverse and the caller keeps its own fit.
/// </summary>
internal sealed partial class IccProfile
{
    /// <summary>XYZ under D50 from linear sRGB: the inverse of <see cref="D50ToLinear"/>.</summary>
    private static readonly double[] LinearToD50 = Invert(D50ToLinear);

    /// <summary>The inverse table, read the first time it is asked for. <see cref="NoInverse"/> when there is none.</summary>
    private Transform? _inverse;
    private static readonly Transform NoInverse = new MatrixTrc([], []);

    /// <summary>True when the profile has a BToA table this reader can follow.</summary>
    public bool HasInverse => Inverse() is not null;

    /// <summary>
    /// XYZ under D50 to device values (0..1) through the BToA table of the profile's intent, undoing the white of
    /// absolute colorimetric and black point compensation the same way <see cref="ToXyz(ReadOnlySpan{double}, Span{double})"/> applied them. False, and
    /// nothing written, when the profile has no inverse.
    /// </summary>
    public bool FromXyz(ReadOnlySpan<double> xyz, Span<double> device)
    {
        if (Inverse() is not { } inverse) return false;
        double x = xyz[0], y = xyz[1], z = xyz[2];
        if (_blackY > 0)
        {
            double keep = 1 - _blackY;
            (x, y, z) = (x * keep + _blackY * D50[0], y * keep + _blackY * D50[1], z * keep + _blackY * D50[2]);
        }

        if (_absolute is { } white) (x, y, z) = (x / white[0], y / white[1], z / white[2]);

        Span<double> pcs = stackalloc double[3];
        if (_labPcs)
        {
            double fx = LabForward(x / D50[0]), fy = LabForward(y / D50[1]), fz = LabForward(z / D50[2]);
            (pcs[0], pcs[1], pcs[2]) = (116 * fy - 16, 500 * (fx - fy), 200 * (fy - fz));
        }
        else
        {
            (pcs[0], pcs[1], pcs[2]) = (x, y, z);
        }

        inverse.Apply(pcs, device);
        for (int i = 0; i < Components; i++) device[i] = double.IsFinite(device[i]) ? Math.Clamp(device[i], 0, 1) : 0;
        return true;
    }

    /// <summary>sRGB (0..1, encoded) to XYZ under D50, the way <see cref="ToRgb"/> goes the other way.</summary>
    public static void SrgbToXyz(double r, double g, double b, Span<double> xyz) =>
        Cie.Apply(LinearToD50, Decode(r), Decode(g), Decode(b), xyz);

    private static double Decode(double v) => v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);

    private static double LabForward(double t) => t > 216.0 / 24389 ? Math.Cbrt(t) : (24389.0 / 27 * t + 16) / 116;

    private Transform? Inverse()
    {
        var known = Volatile.Read(ref _inverse);
        if (known is null)
        {
            known = ReadInverse() ?? NoInverse;
            Volatile.Write(ref _inverse, known);
        }

        return ReferenceEquals(known, NoInverse) ? null : known;
    }

    /// <summary>The BToA tags to try for this profile's intent, in order: its own, then B2A0.</summary>
    private string[] InverseNames()
    {
        string own = Intent switch { RenderingIntent.Perceptual => "B2A0", RenderingIntent.Saturation => "B2A2", _ => "B2A1" };
        return own == "B2A0" ? [own] : [own, "B2A0"];
    }

    /// <summary>Where the first BToA tag for the intent is, so two intents that share it can share one profile.</summary>
    private (int Offset, int Size)? InverseTag()
    {
        if (_data.Length == 0) return null;
        try
        {
            var tags = ReadTags(new Bytes(_data));
            foreach (string name in InverseNames())
                if (tags.TryGetValue(name, out var t)) return t;
        }
        catch (FormatException)
        {
        }

        return null;
    }

    private Transform? ReadInverse()
    {
        if (_data.Length == 0) return null;
        try
        {
            var b = new Bytes(_data);
            var tags = ReadTags(b);
            foreach (string name in InverseNames())
            {
                if (!tags.TryGetValue(name, out var t)) continue;
                try
                {
                    if (InverseLut(b.Slice(t.Offset, t.Size), Components, _labPcs) is { } lut) return lut;
                }
                catch (FormatException)
                {
                    // A broken table: B2A0 may still do.
                }
            }
        }
        catch (FormatException)
        {
        }

        return null;
    }

    private static Transform? InverseLut(Bytes tag, int outputs, bool lab)
    {
        string type = tag.Tag(0);
        if (type is not ("mft1" or "mft2" or "mBA ")) return null;
        if (tag.U8(8) != 3 || tag.U8(9) != outputs) return null;
        return type == "mBA " ? BtoA(tag, outputs, lab) : LegacyInverse(tag, outputs, type == "mft2", lab);
    }

    /// <summary>
    /// lut8Type and lut16Type from the PCS: matrix (only for XYZ), input tables, CLUT, output tables. lut16 keeps the
    /// version 2 Lab encoding (L 100 at 0xFF00), lut8 the plain one, and XYZ is 1.0 at 0x8000.
    /// </summary>
    private static Transform LegacyInverse(Bytes tag, int outputs, bool wide, bool lab)
    {
        int grid = tag.U8(10);
        int inEntries = wide ? tag.U16(48) : 256, outEntries = wide ? tag.U16(50) : 256;
        if (grid < 2 || inEntries < 2 || outEntries < 2) throw new FormatException();
        var matrix = new double[9];
        for (int i = 0; i < 9; i++) matrix[i] = tag.S15(12 + 4 * i);
        int at = wide ? 52 : 48, size = wide ? 2 : 1;
        double max = wide ? 65535 : 255;

        double[] ReadValues(long n)
        {
            if (n > MaxClutValues) throw new FormatException();
            var values = new double[n];
            for (int i = 0; i < n; i++, at += size) values[i] = (wide ? tag.U16(at) : tag.U8(at)) / max;
            return values;
        }

        var inCurves = new Curve[3];
        for (int i = 0; i < 3; i++) inCurves[i] = new TableCurve(ReadValues(inEntries));
        int[] grids = [grid, grid, grid];
        var clut = new Clut(grids, outputs, ReadValues(Clut.Size(grids, outputs)));
        var outCurves = new Curve[outputs];
        for (int i = 0; i < outputs; i++) outCurves[i] = new TableCurve(ReadValues(outEntries));

        double scale = !lab ? 65535.0 / 32768 : wide ? 65535.0 / 65280 : 1;
        return new InversePipeline(new PcsEncoding(lab, scale), lab ? null : matrix, inCurves, null, null, clut, outCurves, outputs);
    }

    /// <summary>lutBtoAType: B curves, matrix, M curves, CLUT, A curves, each one optional except B.</summary>
    private static Transform BtoA(Bytes tag, int outputs, bool lab)
    {
        long bOffset = tag.U32(12), matrixOffset = tag.U32(16), mOffset = tag.U32(20), clutOffset = tag.U32(24), aOffset = tag.U32(28);
        if (bOffset == 0) throw new FormatException();
        var bCurves = Curves(tag, bOffset, 3);

        Curve[]? mCurves = null, aCurves = null;
        double[]? matrix = null;
        if (mOffset != 0)
        {
            mCurves = Curves(tag, mOffset, 3);
            if (matrixOffset == 0) throw new FormatException();
            matrix = new double[12];
            for (int i = 0; i < 12; i++) matrix[i] = tag.S15((int)matrixOffset + 4 * i);
        }

        Clut? clut = null;
        if (clutOffset != 0)
        {
            if (aOffset == 0) throw new FormatException();
            var grids = new int[3];
            for (int i = 0; i < 3; i++)
            {
                grids[i] = tag.U8((int)clutOffset + i);
                if (grids[i] < 2) throw new FormatException();
            }

            int precision = tag.U8((int)clutOffset + 16);
            if (precision is not (1 or 2)) throw new FormatException();
            long n = Clut.Size(grids, outputs);
            if (n > MaxClutValues) throw new FormatException();
            var values = new double[n];
            int at = (int)clutOffset + 20;
            for (int i = 0; i < n; i++, at += precision) values[i] = precision == 1 ? tag.U8(at) / 255.0 : tag.U16(at) / 65535.0;
            clut = new Clut(grids, outputs, values);
            aCurves = Curves(tag, aOffset, outputs);
        }
        else
        {
            // Without a CLUT the channels pass straight through, which only fits three outputs.
            if (outputs != 3) throw new FormatException();
            if (aOffset != 0) aCurves = Curves(tag, aOffset, 3);
        }

        // Version 4 Lab: L 0..100 and a, b −128..127 over 0..1. XYZ: 1.0 at 0x8000.
        return new InversePipeline(new PcsEncoding(lab, lab ? 1 : 65535.0 / 32768), null, bCurves, mCurves, matrix, clut, aCurves, outputs);
    }

    /// <summary>
    /// PCS values to device values: encode to 0..1, then each stage in turn. The legacy matrix is 3 × 3, the lutBtoA
    /// one 3 × 3 plus an offset.
    /// </summary>
    private sealed class InversePipeline(PcsEncoding encoding, double[]? legacyMatrix, Curve[] first, Curve[]? m,
        double[]? matrix, Clut? clut, Curve[]? last, int outputs) : Transform
    {
        public override void Apply(ReadOnlySpan<double> input, Span<double> device)
        {
            Span<double> three = stackalloc double[3];
            input[..3].CopyTo(three);
            encoding.Encode(three);
            if (legacyMatrix is not null)
            {
                double x = three[0], y = three[1], z = three[2];
                for (int i = 0; i < 3; i++)
                    three[i] = Math.Clamp(legacyMatrix[3 * i] * x + legacyMatrix[3 * i + 1] * y + legacyMatrix[3 * i + 2] * z, 0, 1);
            }

            for (int i = 0; i < 3; i++) three[i] = first[i].Eval(Math.Clamp(three[i], 0, 1));

            if (m is not null && matrix is not null)
            {
                double x = three[0], y = three[1], z = three[2];
                for (int i = 0; i < 3; i++)
                    three[i] = m[i].Eval(Math.Clamp(matrix[3 * i] * x + matrix[3 * i + 1] * y + matrix[3 * i + 2] * z + matrix[9 + i], 0, 1));
            }

            if (clut is not null) clut.Apply(three, device);
            else three.CopyTo(device);

            if (last is not null)
                for (int i = 0; i < outputs; i++) device[i] = last[i].Eval(Math.Clamp(device[i], 0, 1));
        }
    }

    private static double[] Invert(double[] m)
    {
        double a = m[0], b = m[1], c = m[2], d = m[3], e = m[4], f = m[5], g = m[6], h = m[7], k = m[8];
        double det = a * (e * k - f * h) - b * (d * k - f * g) + c * (d * h - e * g);
        return
        [
            (e * k - f * h) / det, (c * h - b * k) / det, (b * f - c * e) / det,
            (f * g - d * k) / det, (a * k - c * g) / det, (c * d - a * f) / det,
            (d * h - e * g) / det, (b * g - a * h) / det, (a * e - b * d) / det,
        ];
    }
}
