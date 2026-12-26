using MotorPdf.Graphics.Color;

namespace MotorPdf.Graphics;

// Spot inks in CMYK groups, for overprint simulation (ISO 32000-2, 8.6.7 and 11.7.4). A group that blends in CMYK
// keeps its four process inks exactly (see PageDevice.CmykGroups). When overprint is simulated it also keeps, next to
// them, one plane per spot ink: what a press would put on its own plate. A process colour that overprints a spot ink
// then leaves that ink where it is, as on paper, instead of replacing the CMYK the spot was turned into. The planes
// exist only while simulating, only in CMYK groups and only for inks that are painted. At most MaxSpots inks have a
// plane: the others are turned into process inks as before.
internal sealed partial class PageDevice
{
    /// <summary>Spot inks with a plane of their own, per page. Further inks go into the process inks, as before.</summary>
    internal const int MaxSpots = 8;

    /// <summary>The spot inks met on this page, in the order their planes were made.</summary>
    private readonly List<SpotInk> _spotInks = [];

    /// <summary>How the operation being painted sets the inks, when it is in a Separation or DeviceN with spot inks.</summary>
    private SpotPaint? _spotPaint;

    /// <summary>True when the group being painted keeps spot inks: a CMYK group while overprint is simulated.</summary>
    private bool KeepsSpots => _layer is { Spots: not null };

    /// <summary>One spot ink: its name and what each of its 256 tints puts down as process inks.</summary>
    private sealed class SpotInk
    {
        public required string Name { get; init; }
        public required double[] Cmyk { get; init; }
    }

    /// <summary>
    /// The plane of the spot ink named by component <paramref name="component"/> of <paramref name="ink"/>, made on
    /// first use. -1 when every plane is taken.
    /// </summary>
    private int SpotSlot(InkSpace ink, int component)
    {
        string name = ink.Colorants[component];
        int found = _spotInks.FindIndex(s => s.Name == name);
        if (found >= 0) return found;
        if (_spotInks.Count >= MaxSpots) return -1;

        // The ink alone: its own component at each tint and every other one at zero.
        var cmyk = new double[256 * 4];
        var rgb = new double[256 * 3];
        var tints = new double[ink.Components];
        var alt = new double[Math.Max(4, ink.BaseSpace?.Components ?? 0)];
        Span<double> one = stackalloc double[3];
        Span<double> fitted = stackalloc double[4];
        for (int t = 0; t < 256; t++)
        {
            tints[component] = t / 255.0;
            ink.ToRgb(tints, one);
            for (int c = 0; c < 3; c++) rgb[t * 3 + c] = Math.Clamp(double.IsFinite(one[c]) ? one[c] : 0, 0, 1);
            if (ink.BaseSpace is { Components: 4 } && ink.ToAlternate(tints, alt))
            {
                for (int k = 0; k < 4; k++) cmyk[t * 4 + k] = Math.Clamp(double.IsFinite(alt[k]) ? alt[k] : 0, 0, 1);
                continue;
            }

            FitInks(DeviceCmyk.Instance, rgb[t * 3], rgb[t * 3 + 1], rgb[t * 3 + 2], fitted);
            for (int k = 0; k < 4; k++) cmyk[t * 4 + k] = fitted[k];
        }

        _spotInks.Add(new SpotInk { Name = name, Cmyk = cmyk });
        return _spotInks.Count - 1;
    }

    /// <summary>
    /// Sets up <see cref="_spotPaint"/> for one painting operation in a group that keeps spot inks. Null when the
    /// colour has no spot ink, or when it cannot be followed ink by ink (too many components for an image or a
    /// shading, every plane taken, transfer functions): it is then painted as before.
    /// </summary>
    private SpotPaint? SpotPaintFor(IColorSpace? space, double[]? components, bool overprint)
    {
        if (!KeepsSpots || _transfer is not null || space is null) return null;
        var indexed = space as IndexedSpace;
        if ((indexed?.BaseSpace ?? space) is not InkSpace ink || ink.PaintsNothing) return null;
        if (!ink.Colorants.Any(n => Process(n) < 0 && n != "None")) return null;

        var paint = new SpotPaint();
        var targets = new int[ink.Components];
        for (int i = 0; i < ink.Components; i++)
        {
            string name = i < ink.Colorants.Count ? ink.Colorants[i] : "None";
            int process = Process(name);
            targets[i] = name switch
            {
                "None" => SpotPaint.Nothing,
                "All" => SpotPaint.All,
                _ when process >= 0 => process,
                _ => SpotSlot(ink, i) is var slot and >= 0 ? 4 + slot : -100,
            };
            if (targets[i] == -100) return null;
        }

        // Without overprint every other ink is taken off where the colour paints (8.6.7).
        if (!overprint)
        {
            for (int k = 0; k < 4; k++) paint.Set(k, 0);
            paint.SetOtherSpots(0);
        }

        if (components is not null && components.Length >= space.Components)
        {
            var values = components;
            if (indexed is not null)
            {
                values = new double[ink.Components];
                indexed.BaseComponents(components, values);
            }

            if (values.Length < ink.Components) return null;
            for (int i = 0; i < ink.Components; i++) paint.Take(targets[i], Unit(values[i]));
            return paint;
        }

        // An image or a shading: each pixel brings its own tints, up to three of them in its red, green and blue.
        var painted = Enumerable.Range(0, ink.Components).Where(i => targets[i] != SpotPaint.Nothing).ToArray();
        if (painted.Length > 3) return null;
        paint.FromPixels(painted, [.. painted.Select(i => targets[i])]);
        return paint;
    }

    private static int Process(string name) => name switch { "Cyan" => 0, "Magenta" => 1, "Yellow" => 2, "Black" => 3, _ => -1 };

    /// <summary>A plane for spot ink tints, premultiplied by alpha: zero is no ink, which is how a new plane starts.</summary>
    private byte[] RentSpotPlane()
    {
        var plane = RentPlane();
        Array.Clear(plane);
        return plane;
    }

    /// <summary>
    /// The spot planes a new CMYK group starts with: none when isolated, else copies of its parent's, with a second
    /// copy kept as the backdrop for knockout and for taking the backdrop out at the end.
    /// </summary>
    private (byte[]?[] Spots, byte[]?[]? Backdrop) StartSpots(TransparencyGroup group, Layer? parent)
    {
        var spots = new byte[]?[MaxSpots];
        if (group.Isolated || parent?.Spots is not { } from) return (spots, group.Isolated ? null : new byte[]?[MaxSpots]);
        var backdrop = new byte[]?[MaxSpots];
        for (int s = 0; s < MaxSpots; s++)
        {
            if (from[s] is not { } plane) continue;
            spots[s] = RentPlane();
            Array.Copy(plane, spots[s]!, plane.Length);
            backdrop[s] = RentPlane();
            Array.Copy(plane, backdrop[s]!, plane.Length);
        }

        return (spots, backdrop);
    }

    private void FreeSpots(Layer layer)
    {
        foreach (var planes in new[] { layer.Spots, layer.SpotBackdrop })
            if (planes is not null)
                foreach (var plane in planes)
                    if (plane is not null) _freePlanes.Push(plane);
    }

    /// <summary>
    /// The colour shown for straight process inks <paramref name="cmyk"/> and straight spot tints
    /// <paramref name="spots"/> (one per spot plane, 0 where there is none), through the group's space.
    /// </summary>
    private (int R, int G, int B) Look(InkFit fit, Span<double> cmyk, ReadOnlySpan<double> spots)
    {
        // As on press, the inks lie on top of each other: each spot adds the process inks of its alternate, and
        // each ink is limited to full after adding.
        for (int s = 0; s < spots.Length; s++)
        {
            if (spots[s] <= 0) continue;
            int t = (int)Math.Round(spots[s] * 255) * 4;
            var table = _spotInks[s].Cmyk;
            for (int k = 0; k < 4; k++) cmyk[k] = Math.Min(1, cmyk[k] + table[t + k]);
        }

        return fit.Show(cmyk[0], cmyk[1], cmyk[2], cmyk[3]);
    }

    /// <summary>
    /// What one painting operation does to each ink of a CMYK group: set it to a value, or keep it (overprint).
    /// Inks 0 to 3 are cyan, magenta, yellow and black, and 4 + s is spot plane s.
    /// </summary>
    private sealed class SpotPaint
    {
        /// <summary>A component that paints no ink (/None).</summary>
        public const int Nothing = -1;

        /// <summary>A component that paints every ink (/All).</summary>
        public const int All = -2;

        private readonly double[] _values = new double[4 + MaxSpots];
        private readonly bool[] _sets = new bool[4 + MaxSpots];
        private bool _setsOtherSpots;
        private double _otherSpots;
        private int[]? _pixelComponents, _pixelTargets;

        /// <summary>True when each pixel of an image or shading brings its own tints (see <see cref="View"/>).</summary>
        public bool PixelTints => _pixelTargets is not null;

        /// <summary>Sets ink <paramref name="ink"/> to <paramref name="value"/>, 0..1.</summary>
        public void Set(int ink, double value)
        {
            _sets[ink] = true;
            _values[ink] = value;
        }

        /// <summary>Spot inks not set otherwise take <paramref name="value"/>.</summary>
        public void SetOtherSpots(double value)
        {
            _setsOtherSpots = true;
            _otherSpots = value;
        }

        /// <summary>The value <paramref name="ink"/> gets, or false when the ink keeps what is below.</summary>
        public bool Sets(int ink, out double value)
        {
            if (_sets[ink])
            {
                value = _values[ink];
                return true;
            }

            value = _otherSpots;
            return ink >= 4 && _setsOtherSpots;
        }

        /// <summary>A component with this target and value: /All sets every ink, /None none.</summary>
        public void Take(int target, double value)
        {
            if (target == Nothing) return;
            if (target == All)
            {
                for (int k = 0; k < 4; k++) Set(k, value);
                for (int s = 4; s < _sets.Length; s++) _sets[s] = false;
                SetOtherSpots(value);
                return;
            }

            Set(target, value);
        }

        public void FromPixels(int[] components, int[] targets)
        {
            _pixelComponents = components;
            _pixelTargets = targets;
        }

        /// <summary>The space read so that the red, green and blue of each pixel are its tints, in component order.</summary>
        public IColorSpace View(IColorSpace space) => new Overprint.InkView(space, _pixelComponents!);

        /// <summary>Reads the tints of one pixel, premultiplied by <paramref name="a"/>, as <see cref="View"/> gave them.</summary>
        public void TakePixel(int r, int g, int b, int a)
        {
            var targets = _pixelTargets!;
            for (int i = 0; i < targets.Length; i++)
            {
                int v = i == 0 ? r : i == 1 ? g : b;
                Take(targets[i], a <= 0 ? 0 : Math.Clamp(v / (double)a, 0, 1));
            }
        }

        /// <summary>For a group ending onto a parent that keeps spot inks: every ink is set from the group.</summary>
        public static SpotPaint Group()
        {
            var paint = new SpotPaint();
            for (int k = 0; k < 4 + MaxSpots; k++) paint._sets[k] = true;
            return paint;
        }

        /// <summary>Sets ink <paramref name="ink"/> for the next pixel of a group (see <see cref="Group"/>).</summary>
        public void Value(int ink, double value) => _values[ink] = value;
    }
}
