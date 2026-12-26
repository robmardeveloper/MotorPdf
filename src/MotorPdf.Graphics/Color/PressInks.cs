namespace MotorPdf.Graphics.Color;

/// <summary>
/// The inks of a CMYK group whose press profile has BToA tables, for colours that say exactly which colour they are:
/// a colour in the same inks enters as it is, and a colour with its own ICC profile, or in Lab, CalRGB or CalGray, goes
/// through the connection space: to XYZ and the press's BToA table (for the colour's rendering intent) to inks. Indexed
/// colours use their base. Any other colour (DeviceRGB, DeviceGray...) is left to the caller, which fits it through RGB.
/// One per group space, so the tables built for it are shared by every group that uses it.
/// </summary>
internal sealed class PressInks
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<IColorSpace, PressInks?[]> ByGroup = new();

    private readonly IColorSpace _group;
    private readonly IccProfile _inverse;
    private readonly IccProfile?[] _byIntent = new IccProfile?[4];

    private PressInks(IColorSpace group, IccProfile inverse)
    {
        _group = group;
        _inverse = inverse;
    }

    /// <summary>The press inks of a CMYK group space, or null when its profile has no BToA table.</summary>
    public static PressInks? For(IColorSpace group)
    {
        var slot = ByGroup.GetValue(group, static g =>
        {
            var profile = g switch
            {
                DeviceCmyk device => device.ShownProfile,
                IccBasedSpace { Components: 4 } icc => icc.ShownProfile,
                _ => null,
            };
            return [profile is { HasInverse: true } ? new PressInks(g, profile) : null];
        });
        return slot[0];
    }

    /// <summary>
    /// True when the numbers of a colour in <paramref name="space"/> are inks of the group's space as they are.
    /// DeviceCMYK always is, as is an ICCBased CMYK space that falls back to it. An ICCBased CMYK space with its own
    /// profile only when the group uses the same profile: otherwise its numbers are inks of another press.
    /// </summary>
    public static bool SameInks(IColorSpace space, IColorSpace group)
    {
        if (space is DeviceCmyk) return true;
        if (space is not IccBasedSpace { Components: 4 } icc) return false;
        if (icc.Profile is not { } profile || ReferenceEquals(space, group)) return true;
        var groupProfile = group switch
        {
            DeviceCmyk device => device.Profile,
            IccBasedSpace { Components: 4 } other => other.Profile,
            _ => null,
        };
        return groupProfile is not null && profile.SameProfileAs(groupProfile);
    }

    /// <summary>The press's BToA side for a rendering intent.</summary>
    private IccProfile Inverse(RenderingIntent intent)
    {
        int i = (int)intent;
        if ((uint)i >= 4) return _inverse;
        return _byIntent[i] ??= _inverse.ForIntent(intent);
    }

    /// <summary>The inks (0..1) of one colour. False when it has no exact inks here and the caller fits it.</summary>
    public bool Solid(IColorSpace space, ReadOnlySpan<double> c, Span<double> cmyk)
    {
        if (space is IndexedSpace indexed)
        {
            var baseSpace = indexed.BaseSpace!;
            Span<double> comps = stackalloc double[Math.Max(1, baseSpace.Components)];
            indexed.BaseComponents(c, comps);
            return Solid(baseSpace, comps[..baseSpace.Components], cmyk);
        }

        if (SameInks(space, _group))
        {
            for (int k = 0; k < 4; k++) cmyk[k] = k < c.Length && double.IsFinite(c[k]) ? Math.Clamp(c[k], 0, 1) : 0;
            return true;
        }

        Span<double> xyz = stackalloc double[3];
        if (space is ICieSpace cie)
        {
            cie.ToXyz(c, xyz);
            return Inverse(cie.Intent).FromXyz(xyz, cmyk);
        }

        if (space is not IccBasedSpace { ShownProfile: not null } icc) return false;
        icc.ToXyz(c, xyz);
        return Inverse(icc.Intent).FromXyz(xyz, cmyk);
    }

    /// <summary>
    /// The converter for the pixels of an image in <paramref name="space"/>, or null when they have no exact inks
    /// here. An ICC space goes through a table of 17 points per axis made once for its profile and the press's, and
    /// a Lab, CalRGB or CalGray space through one made once for the space and the press's.
    /// </summary>
    public ImageInks? ForImage(IColorSpace space)
    {
        if (space is IndexedSpace { BaseSpace: { } b }
            && (SameInks(b, _group) || b is IccBasedSpace { ShownProfile: not null } || b is ICieSpace))
            return new ExactInks(this, space);
        if (SameInks(space, _group)) return new ExactInks(this, space);
        if (space is ICieSpace cie)
        {
            var cieInverse = Inverse(cie.Intent);
            var cieRange = cie.DefaultDecode(8).ToArray();
            return new TableInks(Tables.Get(cie, cieInverse, cieRange, () => BuildTable(cie.ToXyz, cie.Components, cieInverse, cieRange)),
                cie.Components, cieRange);
        }

        if (space is not IccBasedSpace { ShownProfile: { } profile, Components: >= 1 and <= 4 } icc) return null;
        var inverse = Inverse(icc.Intent);
        var range = icc.DefaultDecode(8).ToArray();
        return new TableInks(Tables.Get(profile, inverse, range, () => BuildTable((c, xyz) => icc.ToXyz(c, xyz), icc.Components, inverse, range)),
            icc.Components, range);
    }

    /// <summary>A colour's components to XYZ under D50.</summary>
    private delegate void XyzOf(ReadOnlySpan<double> c, Span<double> xyz);

    /// <summary>Turns the components of a pixel (in the image's space, after /Decode) into straight inks, 0..1.</summary>
    internal abstract class ImageInks
    {
        public abstract void Convert(ReadOnlySpan<double> c, Span<double> cmyk);
    }

    private sealed class ExactInks(PressInks press, IColorSpace space) : ImageInks
    {
        public override void Convert(ReadOnlySpan<double> c, Span<double> cmyk)
        {
            if (!press.Solid(space, c, cmyk)) cmyk.Clear();
        }
    }

    /// <summary>Grid points per input axis of a table.</summary>
    internal const int Points = 17;

    private static float[] BuildTable(XyzOf toXyz, int n, IccProfile inverse, double[] range)
    {
        int count = 1;
        for (int i = 0; i < n; i++) count *= Points;
        var table = new float[count * 4];
        Span<double> c = stackalloc double[n];
        Span<double> xyz = stackalloc double[3];
        Span<double> cmyk = stackalloc double[4];
        for (int index = 0; index < count; index++)
        {
            int rest = index;
            for (int i = n - 1; i >= 0; i--)
            {
                c[i] = range[2 * i] + rest % Points * (range[2 * i + 1] - range[2 * i]) / (Points - 1);
                rest /= Points;
            }

            toXyz(c, xyz);
            cmyk.Clear();
            inverse.FromXyz(xyz, cmyk);
            for (int k = 0; k < 4; k++) table[index * 4 + k] = (float)cmyk[k];
        }

        return table;
    }

    /// <summary>Interpolates a table between the 2ⁿ grid points around the colour.</summary>
    private sealed class TableInks(float[] table, int n, double[] range) : ImageInks
    {
        private readonly int[] _cell = new int[n];
        private readonly double[] _t = new double[n];

        public override void Convert(ReadOnlySpan<double> c, Span<double> cmyk)
        {
            for (int i = 0; i < n; i++)
            {
                double lo = range[2 * i], hi = range[2 * i + 1];
                double v = i < c.Length && double.IsFinite(c[i]) ? c[i] : lo;
                double f = hi == lo ? 0 : Math.Clamp((v - lo) / (hi - lo), 0, 1) * (Points - 1);
                int cell = Math.Min((int)f, Points - 2);
                _cell[i] = cell;
                _t[i] = f - cell;
            }

            cmyk[..4].Clear();
            for (int corner = 0; corner < 1 << n; corner++)
            {
                double w = 1;
                int at = 0;
                for (int i = 0; i < n; i++)
                {
                    int up = corner >> (n - 1 - i) & 1;
                    w *= up == 1 ? _t[i] : 1 - _t[i];
                    at = at * Points + _cell[i] + up;
                }

                if (w == 0) continue;
                for (int k = 0; k < 4; k++) cmyk[k] += w * table[at * 4 + k];
            }
        }
    }

    /// <summary>
    /// The tables made so far, one per source (an ICC profile, or a Lab or Cal space), press profile and range. The number is capped, so a file with
    /// many profiles cannot make it grow without end: past the cap the oldest table is dropped.
    /// </summary>
    internal static class Tables
    {
        public const int Max = 8;

        private static readonly List<(object Source, IccProfile Press, double[] Range, float[] Table)> Made = [];

        public static int Count
        {
            get { lock (Made) return Made.Count; }
        }

        public static float[] Get(object source, IccProfile press, double[] range, Func<float[]> build)
        {
            lock (Made)
            {
                foreach (var e in Made)
                    if (ReferenceEquals(e.Source, source) && ReferenceEquals(e.Press, press) && e.Range.AsSpan().SequenceEqual(range))
                        return e.Table;
            }

            var table = build();
            lock (Made)
            {
                if (Made.Count >= Max) Made.RemoveAt(0);
                Made.Add((source, press, range, table));
            }

            return table;
        }
    }
}
