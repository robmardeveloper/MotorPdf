using System.Runtime.CompilerServices;
using MotorPdf.Graphics.Color;

namespace MotorPdf.Graphics;

// Device colour (ISO 32000-2, 8.6.7 and 10.5): transfer functions, and overprint simulated on an RGB page.
// The page has no separations, so overprint can only be imitated. It is off by default, as in other viewers.
// When it is on, the backdrop is turned back into the CMYK inks that would give it, the painted inks replace their
// own components and the result goes back to RGB the way DeviceCMYK colours do. Spot inks darken what is below them.
// Inside a group that blends in CMYK the inks of the backdrop are known, so process inks overprint on them directly
// and nothing is guessed (see PutInks). An image in Separation or DeviceN made only of process inks carries those
// inks in place of its colour, so that each pixel replaces its own inks (see Overprint.View).
internal sealed partial class PageDevice
{
    /// <summary>Simulates overprint, as an overprint preview does. Off by default.</summary>
    public bool SimulateOverprint { get; init; }

    /// <summary>Transfer functions turned into tables, once per function array.</summary>
    private readonly ConditionalWeakTable<IPdfFunction[], byte[]> _transferTables = new();

    // Per painting operation, set by PrepareColour.
    /// <summary>Red, green and blue tables of 256 entries each, one after the other. Null: no transfer.</summary>
    private byte[]? _transfer;
    private Overprint? _overprint;

    /// <summary>True when the colour being painted overprints: in a group with spot planes it leaves them as they are.</summary>
    private bool _overprintsSpots;

    /// <summary>
    /// True once something not fully opaque was painted on this device. A pattern cell drawn here keeps it, and then
    /// the transfer function of the object painted with the pattern does not apply (see FullyOpaque).
    /// </summary>
    internal bool PaintedNonOpaque { get; private set; }

    /// <summary>
    /// Sets up transfer and overprint for one painting operation. <paramref name="current"/> is true when the colour
    /// is the current colour of the graphics state (fills, strokes, text, stencil masks), the only case where
    /// overprint mode 1 applies.
    /// </summary>
    /// <param name="image">True for an image, whose pixels can carry their own process inks.</param>
    /// <param name="ownAlpha">True for an image with alpha of its own: a /SMask, or alpha from the codec.</param>
    private void PrepareColour(Compositing compositing, IColorSpace? space, double[]? components, bool current, bool image = false,
        bool ownAlpha = false)
    {
        var colour = compositing.Colour;
        bool opaque = !ownAlpha && FullyOpaque(compositing);
        if (!opaque) PaintedNonOpaque = true;
        _transfer = opaque && colour?.Transfer is { Length: > 0 } functions ? _transferTables.GetValue(functions, BuildTransfer) : null;
        _overprint = SimulateOverprint && colour is { Overprint: true } && space is not null
            ? Overprint.For(space, components, colour.OverprintMode, current, _transfer, colour.DeviceCmyk, image)
            : null;
        _spotPaint = SpotPaintFor(space, components, SimulateOverprint && colour is { Overprint: true });
        if (_spotPaint is not null) _overprint = null;

        // Overprint leaves the spot inks alone even when the colour paints all four process inks (8.6.7).
        _overprintsSpots = KeepsSpots && SimulateOverprint && colour is { Overprint: true };
        if (_overprint is not null || _spotPaint is not null || _overprintsSpots) _simple = false;
        NoteSourceCmyk(current ? space : null, components);
    }

    /// <summary>Transfer and overprint for a fill or a stroke with this paint.</summary>
    private void PrepareColour(Compositing compositing, Paint? paint)
    {
        switch (paint)
        {
            case SolidPaint solid: PrepareColour(compositing, solid.Space, solid.Components, current: true); break;
            case ShadingPaint shading: PrepareColour(compositing, shading.Shading.ColorSpace, null, current: false); break;
            default: PrepareColour(compositing, null, null, current: false); break;
        }
    }

    /// <summary>
    /// True when the object being painted is fully opaque, the only case where its transfer function applies
    /// (11.7.5.2): constant alpha 1, blend mode Normal or Compatible, no soft mask, and the same for every group it is
    /// in. Otherwise the page default applies, which is no transfer. Call after Prepare, which sets the soft mask.
    /// </summary>
    private bool FullyOpaque(Compositing compositing)
    {
        if (ConstantAlpha(compositing) != 255 || compositing.Blend != BlendMode.Normal || _opMask is not null) return false;
        foreach (var layer in _layers)
        {
            var c = layer.Group.Compositing;
            if (ConstantAlpha(c) != 255 || c.Blend != BlendMode.Normal || layer.Group.Mask is not null) return false;
        }

        return true;
    }

    /// <summary>One function applies to the three channels. With four, the first three are red, green and blue (10.5).</summary>
    private static byte[] BuildTransfer(IPdfFunction[] functions)
    {
        var table = new byte[768];
        for (int ch = 0; ch < 3; ch++)
        {
            var f = functions.Length == 1 ? functions[0] : functions.Length == 4 ? functions[ch] : null;
            TransferTable(f).CopyTo(table, ch * 256);
        }

        return table;
    }

    /// <summary>Runs a premultiplied colour with alpha <paramref name="a"/> through the transfer tables.</summary>
    private static void ApplyTransfer(byte[] table, ref int r, ref int g, ref int b, int a)
    {
        if (a <= 0) return;
        if (a == 255)
        {
            r = table[r];
            g = table[256 + g];
            b = table[512 + b];
            return;
        }

        r = Through(table, 0, r, a);
        g = Through(table, 256, g, a);
        b = Through(table, 512, b, a);
    }

    private static int Through(byte[] table, int start, int v, int a)
    {
        int straight = Math.Min(255, (v * 255 + a / 2) / a);
        return (table[start + straight] * a + 127) / 255;
    }

    private void ApplyTransfer(ref byte r, ref byte g, ref byte b, int a)
    {
        if (_transfer is not { } t) return;
        int ri = r, gi = g, bi = b;
        ApplyTransfer(t, ref ri, ref gi, ref bi, a);
        (r, g, b) = ((byte)ri, (byte)gi, (byte)bi);
    }

    /// <summary>How one painting operation overprints what is below it.</summary>
    private sealed class Overprint
    {
        /// <summary>Which of cyan, magenta, yellow and black the paint sets, and to what.</summary>
        private readonly bool[] _paints = new bool[4];
        private readonly double[] _cmyk = new double[4];
        private bool _anyProcess;

        /// <summary>The spot inks of the paint, as a colour that multiplies what is below.</summary>
        private (double R, double G, double B) _spot = (1, 1, 1);

        /// <summary>Images and shadings in Separation or DeviceN: each source pixel is an ink laid over the backdrop.</summary>
        private bool _ink;

        /// <summary>
        /// Images in Separation or DeviceN with process inks only, up to three: each pixel carries the values of those
        /// inks in its red, green and blue, in this order of components and inks.
        /// </summary>
        private int[]? _pixelComponents, _pixelInks;

        private byte[]? _transfer;

        /// <summary>
        /// True when the paint only sets process inks (cyan, magenta, yellow, black), or none at all: no spot ink and
        /// no ink image or shading. A CMYK group can then overprint on its exact inks.
        /// </summary>
        public bool ProcessOnly => !_ink && _spot == (1, 1, 1);

        /// <summary>True when each pixel of the image brings its own process inks (see <see cref="View"/>).</summary>
        public bool PixelInks => _pixelInks is not null;

        /// <summary>True when the paint sets ink <paramref name="k"/> (0 cyan, 1 magenta, 2 yellow, 3 black).</summary>
        public bool Paints(int k) => _paints[k];

        /// <summary>The value the paint gives ink <paramref name="k"/>, 0..1.</summary>
        public double Ink(int k) => _cmyk[k];

        /// <summary>Null when overprint changes nothing: every ink of the page is painted, as with RGB or gray.</summary>
        /// <param name="deviceCmyk">The colour was chosen as DeviceCMYK and DefaultCMYK replaced it: it counts as DeviceCMYK.</param>
        /// <param name="image">An image: its pixels may carry their own process inks.</param>
        public static Overprint? For(IColorSpace space, double[]? components, int mode, bool current, byte[]? transfer,
            bool deviceCmyk = false, bool image = false)
        {
            var o = new Overprint { _transfer = transfer };
            if (space is DeviceCmyk || deviceCmyk && space.Components == 4)
            {
                // Mode 0 paints all four inks, so it is plain painting. Mode 1 leaves the zero ones alone.
                if (!current || mode != 1 || components is not { Length: >= 4 }) return null;
                for (int i = 0; i < 4; i++)
                {
                    double v = Unit(components[i]);
                    o._paints[i] = v != 0;
                    o._cmyk[i] = v;
                }

                o._anyProcess = o._paints.Any(p => p);
                return o._paints.All(p => p) ? null : o;
            }

            // An Indexed space over Separation or DeviceN picks colours of that space: it overprints as that space does.
            var indexed = space as IndexedSpace;
            if ((indexed?.BaseSpace ?? space) is not InkSpace ink || ink.PaintsNothing || ink.Colorants.Contains("All")) return null;
            if (indexed is not null && components is { Length: >= 1 })
            {
                var picked = new double[ink.Components];
                indexed.BaseComponents(components, picked);
                components = picked;
            }

            if (!current || components is null || components.Length < ink.Components)
            {
                if (image && ProcessInks(ink) is { } process)
                {
                    // Every process ink painted is plain painting. Fewer: each pixel replaces the ones it has.
                    if (process.Count == 4) return null;
                    o._pixelComponents = [.. process.Select(p => p.Component)];
                    o._pixelInks = [.. process.Select(p => p.Ink)];
                    foreach (int k in o._pixelInks) o._paints[k] = true;
                    o._anyProcess = true;
                    return o;
                }

                o._ink = true;
                return o;
            }

            // Process inks named in the space replace their component. The rest are spot inks.
            var spotTints = new double[ink.Components];
            bool anySpot = false;
            for (int i = 0; i < ink.Components; i++)
            {
                double v = Unit(components[i]);
                string name = i < ink.Colorants.Count ? ink.Colorants[i] : "";
                int process = name switch { "Cyan" => 0, "Magenta" => 1, "Yellow" => 2, "Black" => 3, _ => -1 };
                if (process >= 0)
                {
                    o._paints[process] = true;
                    o._cmyk[process] = v;
                    o._anyProcess = true;
                }
                else if (name != "None")
                {
                    spotTints[i] = v;
                    anySpot = true;
                }
            }

            if (anySpot)
            {
                var rgb = new double[3];
                ink.ToRgb(spotTints, rgb);
                int r = ToByte(rgb[0]), g = ToByte(rgb[1]), b = ToByte(rgb[2]);
                if (transfer is not null) ApplyTransfer(transfer, ref r, ref g, ref b, 255);
                o._spot = (r / 255.0, g / 255.0, b / 255.0);
            }

            return o;
        }

        /// <summary>
        /// The process inks of a space that has nothing else (besides None): for each, its component and its ink
        /// (0 cyan, 1 magenta, 2 yellow, 3 black). Null when it has a spot ink, or no process ink.
        /// </summary>
        private static List<(int Component, int Ink)>? ProcessInks(InkSpace ink)
        {
            var found = new List<(int, int)>();
            for (int i = 0; i < ink.Components; i++)
            {
                string name = i < ink.Colorants.Count ? ink.Colorants[i] : "";
                int process = name switch { "Cyan" => 0, "Magenta" => 1, "Yellow" => 2, "Black" => 3, _ => -1 };
                if (process >= 0)
                {
                    if (!found.Exists(f => f.Item2 == process)) found.Add((i, process));
                }
                else if (name != "None") return null;
            }

            return found.Count > 0 ? found : null;
        }

        /// <summary>
        /// The image's space seen through its process inks: the red, green and blue it gives are the values of those
        /// inks, so that sampling and masks work on them as on colours and <see cref="TakePixel"/> reads them back.
        /// </summary>
        public IColorSpace View(IColorSpace space) => new InkView(space, _pixelComponents!);

        /// <summary>Reads the inks of one image pixel, premultiplied by <paramref name="a"/>, as <see cref="View"/> gave them.</summary>
        public void TakePixel(int r, int g, int b, int a)
        {
            var inks = _pixelInks!;
            for (int s = 0; s < inks.Length; s++)
            {
                int v = s == 0 ? r : s == 1 ? g : b;
                _cmyk[inks[s]] = Math.Clamp(v / (double)a, 0, 1);
            }
        }

        /// <summary>
        /// The colour to paint over the backdrop pixel at <paramref name="offset"/>, premultiplied by <paramref name="a"/>.
        /// (r, g, b) is the source colour, premultiplied, already through the transfer functions.
        /// </summary>
        public (int R, int G, int B) Apply(byte[] px, int offset, int r, int g, int b, int a)
        {
            // Where nothing is painted yet the paper shows: white, no ink.
            int ba = px[offset + 3];
            double br = 1, bg = 1, bb = 1;
            if (ba > 0)
            {
                br = Math.Min(1, px[offset] / (double)ba);
                bg = Math.Min(1, px[offset + 1] / (double)ba);
                bb = Math.Min(1, px[offset + 2] / (double)ba);
            }

            double cr, cg, cb;
            if (_ink)
            {
                // A pixel of an ink image or shading lies over what is below, as inks do.
                cr = br * r / a;
                cg = bg * g / a;
                cb = bb * b / a;
            }
            else
            {
                (cr, cg, cb) = (br, bg, bb);
                if (_anyProcess)
                {
                    Span<double> cmyk = stackalloc double[4];
                    BackdropInks(br, bg, bb, cmyk);
                    for (int i = 0; i < 4; i++) if (_paints[i]) cmyk[i] = _cmyk[i];

                    Span<double> rgb = stackalloc double[3];
                    DeviceCmyk.Instance.ToRgb(cmyk, rgb);
                    int pr = ToByte(rgb[0]), pg = ToByte(rgb[1]), pb = ToByte(rgb[2]);
                    if (_transfer is { } t) ApplyTransfer(t, ref pr, ref pg, ref pb, 255);
                    (cr, cg, cb) = (pr / 255.0, pg / 255.0, pb / 255.0);
                }

                cr *= _spot.R;
                cg *= _spot.G;
                cb *= _spot.B;
            }

            return ((int)Math.Round(cr * a), (int)Math.Round(cg * a), (int)Math.Round(cb * a));
        }

        // The last backdrop turned into inks: areas of one colour ask for the same one again and again.
        private int _lastBackdrop = -1;
        private readonly double[] _lastInks = new double[4];

        /// <summary>The CMYK inks that DeviceCMYK would turn into this backdrop colour (see FitInks).</summary>
        private void BackdropInks(double br, double bg, double bb, Span<double> cmyk)
        {
            int key = ToByte(br) << 16 | ToByte(bg) << 8 | ToByte(bb);
            if (key == _lastBackdrop)
            {
                _lastInks.CopyTo(cmyk);
                return;
            }

            FitInks(DeviceCmyk.Instance, br, bg, bb, cmyk);
            _lastBackdrop = key;
            cmyk.CopyTo(_lastInks);
        }

        private static double Unit(double v) => double.IsFinite(v) ? Math.Clamp(v, 0, 1) : 0;

        /// <summary>Gives the values of up to three components of an ink space, or of the colour an Indexed one picks, as red, green and blue.</summary>
        internal sealed class InkView(IColorSpace space, int[] components) : ColorSpaceBase(space.Name, space.Components, new double[space.Components])
        {
            public override ReadOnlySpan<double> DefaultDecode(int bitsPerComponent) => space.DefaultDecode(bitsPerComponent);

            public override void ToRgb(ReadOnlySpan<double> c, Span<double> rgb)
            {
                var indexed = space as IndexedSpace;
                Span<double> comps = stackalloc double[Math.Max(1, (indexed?.BaseSpace ?? space).Components)];
                if (indexed is not null) indexed.BaseComponents(c, comps);
                else c[..Math.Min(c.Length, comps.Length)].CopyTo(comps);
                for (int s = 0; s < 3; s++) rgb[s] = s < components.Length ? Unit(comps, components[s]) : 0;
            }
        }

        private static int ToByte(double v) => double.IsFinite(v) ? (int)Math.Round(Math.Clamp(v, 0, 1) * 255) : 0;
    }
}
