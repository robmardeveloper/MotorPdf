using System.Runtime.CompilerServices;
using MotorPdf.Graphics.Raster;

namespace MotorPdf.Graphics;

// Transparency (ISO 32000-2, chapter 11): blend modes, soft masks, alpha is shape, and isolated and knockout groups.
// The common case, normal blending with no mask and no knockout, stays on the fast integer paths of the painters.
// Everything else goes through Put, which follows the general compositing formula of 11.3.6.
internal sealed partial class PageDevice
{
    /// <summary>Groups nested deeper than this are painted straight onto their parent, so memory stays bounded.</summary>
    private const int MaxLayers = 16;

    /// <summary>A soft mask whose group uses another soft mask: past this depth the mask lets everything through.</summary>
    private const int MaxMaskDepth = 8;

    [ThreadStatic] private static int _maskDepth;

    /// <summary>An open transparency group.</summary>
    private sealed class Layer
    {
        public required TransparencyGroup Group { get; init; }

        /// <summary>The bitmap the group is composited onto when it ends.</summary>
        public required byte[] Parent { get; init; }

        /// <summary>The group's own bitmap. Null when the group paints straight onto its parent.</summary>
        public byte[]? Pixels { get; init; }

        /// <summary>Non-isolated groups start from a copy of the backdrop, so the alpha of their own elements is kept apart.</summary>
        public byte[]? GroupAlpha { get; init; }

        public bool Isolated { get; init; }
        public bool Knockout { get; init; }

        /// <summary>The group blends in a gray space: every colour that reaches it turns gray first.</summary>
        public bool Gray { get; init; }

        /// <summary>The group blends in CMYK: its inks, as complements premultiplied by alpha. See PageDevice.CmykGroups.</summary>
        public byte[]? Inks { get; init; }

        /// <summary>The inks the group started from, kept for knockout and to take the backdrop out at the end.</summary>
        public byte[]? InkBackdrop { get; init; }

        public InkFit? Fit { get; init; }

        /// <summary>
        /// Spot ink planes, one per spot ink of the page, while overprint is simulated in a CMYK group: tints
        /// premultiplied by alpha, one byte per pixel. A null plane has no ink. See PageDevice.SpotInks.
        /// </summary>
        public byte[]?[]? Spots { get; init; }

        /// <summary>The spot planes the group started from (non-isolated groups only).</summary>
        public byte[]?[]? SpotBackdrop { get; init; }

        public PixelBox Box { get; init; }
        public byte[]? Mask { get; init; }
    }

    private readonly Stack<Layer> _layers = new();
    private readonly Stack<byte[]> _freeBitmaps = new(), _freePlanes = new();
    private readonly ConditionalWeakTable<SoftMask, byte[]> _masks = new();

    /// <summary>The innermost group that has a bitmap of its own, or null on the page itself.</summary>
    private Layer? _layer;

    // Per painting operation, set by Prepare.
    private BlendMode _blend;
    private byte[]? _opMask;
    private bool _alphaIsShape;
    private bool _simple = true;

    /// <summary>
    /// True inside a knockout group. There a fully transparent element still shows: where it has shape it puts back
    /// the group's initial backdrop, taking out what earlier elements painted (11.4.6.4).
    /// </summary>
    private bool KnocksOut => _layer is { Knockout: true };

    /// <summary>Sets up one painting operation. False when nothing would show.</summary>
    private bool Prepare(Compositing compositing, SoftMask? mask)
    {
        if (ConstantAlpha(compositing) == 0 && !KnocksOut) return false;
        _blend = Enum.IsDefined(compositing.Blend) ? compositing.Blend : BlendMode.Normal;
        _alphaIsShape = compositing.AlphaIsShape;
        _opMask = mask is null ? null : MaskPlane(mask);
        _simple = _blend == BlendMode.Normal && _opMask is null && _layer is not { Knockout: true } && _layer?.GroupAlpha is null
            && _layer is not { Gray: true } && _layer?.Inks is null;
        return true;
    }

    /// <summary>
    /// Composites one source pixel in the general case. <paramref name="shape"/> is coverage times clip and
    /// <paramref name="opacity"/> the constant alpha, both 0..255. The source (r, g, b, a) is premultiplied.
    /// </summary>
    private void Put(int offset, int pixel, int shape, int opacity, int r, int g, int b, int a)
    {
        if (a == 0 || shape == 0) return;
        double fs = shape / 255.0, op = opacity / 255.0;
        if (_opMask is { } mask)
        {
            double m = mask[pixel] / 255.0;
            if (_alphaIsShape) fs *= m;
            else op *= m;
        }

        if (_alphaIsShape)
        {
            fs *= op;
            op = 1;
        }

        double sa = a / 255.0 * op;
        if (fs <= 0 || (sa <= 0 && !KnocksOut)) return;
        if (_spotPaint is { } spotPaint && _layer is { Inks: { } spotInks, Spots: not null } spotLayer)
        {
            if (spotPaint.PixelTints) spotPaint.TakePixel(r, g, b, a);
            PutInks(spotLayer, spotInks, offset, pixel, fs, sa, r, g, b, a, spots: spotPaint);
            return;
        }

        if (_overprint is { } overprint)
        {
            if (overprint.PixelInks) overprint.TakePixel(r, g, b, a);

            // A CMYK group knows the inks of its backdrop exactly, so overprint works on them there.
            if (_layer is { Inks: { } exact } exactLayer && _transfer is null && overprint.ProcessOnly)
            {
                PutInks(exactLayer, exact, offset, pixel, fs, sa, r, g, b, a, overprint);
                return;
            }

            (r, g, b) = overprint.Apply(_pixels, offset, r, g, b, a);
        }

        if (_layer is { Gray: true }) r = g = b = GrayOf(r, g, b);
        if (_layer is { Inks: { } inks } inkLayer)
        {
            // Overprint worked out on the colour below already shows the spot inks there: they are not kept twice.
            PutInks(inkLayer, inks, offset, pixel, fs, sa, r, g, b, a, keepSpots: _overprint is null && _overprintsSpots);
            return;
        }

        double inv = 1.0 / a;
        var cs = (r * inv, g * inv, b * inv);

        var px = _pixels;
        var layer = _layer;
        bool knockout = layer is { Knockout: true };

        // Knockout: each element is composited with the group's initial backdrop, and its shape decides how much of
        // that result replaces what earlier elements left (11.4.6.4).
        double br, bgr, bb, ba;
        if (knockout && layer!.Isolated) br = bgr = bb = ba = 0;
        else
        {
            var from = knockout ? layer!.Parent : px;
            ba = from[offset + 3] / 255.0;
            br = from[offset] / 255.0;
            bgr = from[offset + 1] / 255.0;
            bb = from[offset + 2] / 255.0;
        }

        double alpha = knockout ? sa : sa * fs;
        var (or, og, ob, oa) = Composite(br, bgr, bb, ba, cs, alpha, _blend);
        if (knockout)
        {
            or = px[offset] / 255.0 * (1 - fs) + or * fs;
            og = px[offset + 1] / 255.0 * (1 - fs) + og * fs;
            ob = px[offset + 2] / 255.0 * (1 - fs) + ob * fs;
            oa = px[offset + 3] / 255.0 * (1 - fs) + oa * fs;
        }

        px[offset] = ToByte(or);
        px[offset + 1] = ToByte(og);
        px[offset + 2] = ToByte(ob);
        px[offset + 3] = ToByte(oa);

        if (layer?.GroupAlpha is { } groupAlpha)
        {
            double g0 = groupAlpha[pixel] / 255.0;
            double gn = knockout ? g0 * (1 - fs) + sa * fs : g0 + alpha - g0 * alpha;
            groupAlpha[pixel] = ToByte(gn);
        }
    }

    /// <summary>
    /// 11.3.6 in premultiplied form: the backdrop (br, bg, bb) with alpha ba, the source colour cs with alpha sa.
    /// Result = (1 − ab)·as·Cs + (1 − as)·ab·Cb + as·ab·B(Cb, Cs).
    /// </summary>
    private static (double R, double G, double B, double A) Composite(
        double br, double bg, double bb, double ba, (double R, double G, double B) cs, double sa, BlendMode mode)
    {
        double ra = sa + ba - sa * ba;
        if (mode == BlendMode.Normal || ba <= 0)
            return (cs.R * sa + br * (1 - sa), cs.G * sa + bg * (1 - sa), cs.B * sa + bb * (1 - sa), ra);

        var cb = (Math.Min(1, br / ba), Math.Min(1, bg / ba), Math.Min(1, bb / ba));
        (double R, double G, double B) mixed = Blending.IsSeparable(mode)
            ? (Blending.Separable(mode, cb.Item1, cs.R), Blending.Separable(mode, cb.Item2, cs.G), Blending.Separable(mode, cb.Item3, cs.B))
            : Blending.NonSeparable(mode, cb, cs);
        double both = sa * ba, onlySource = sa * (1 - ba), onlyBackdrop = 1 - sa;
        return (
            onlySource * cs.R + onlyBackdrop * br + both * mixed.R,
            onlySource * cs.G + onlyBackdrop * bg + both * mixed.G,
            onlySource * cs.B + onlyBackdrop * bb + both * mixed.B,
            ra);
    }

    private static byte ToByte(double v) => double.IsFinite(v) ? (byte)Math.Clamp((int)Math.Round(v * 255), 0, 255) : (byte)0;

    // ---- Groups ----

    public void BeginGroup(TransparencyGroup group)
    {
        var box = _clip.Bounds;
        var c = group.Compositing;
        bool plain = !group.Isolated && !group.Knockout && ConstantAlpha(c) == 255 && c.Blend == BlendMode.Normal
            && group.Mask is null && _layer is not { Knockout: true } && !IsGray(group) && !IsCmyk(group);
        if (plain || box.IsEmpty || _layers.Count(l => l.Pixels is not null) >= MaxLayers)
        {
            // Painting straight onto the parent gives the same result when the group changes nothing as a whole.
            _layers.Push(new Layer { Group = group, Parent = _pixels, Box = box });
            return;
        }

        var mask = group.Mask is null ? null : MaskPlane(group.Mask);
        var pixels = RentBitmap();
        byte[]? groupAlpha = null;
        for (int y = box.Y0; y < box.Y1; y++)
        {
            int from = (y * Width + box.X0) * 4, length = box.Width * 4;
            if (group.Isolated) Array.Clear(pixels, from, length);
            else Array.Copy(_pixels, from, pixels, from, length);
        }

        bool gray = IsGray(group);
        if (gray && !group.Isolated)
        {
            // The backdrop a non-isolated group starts from is in the group's space too.
            for (int y = box.Y0; y < box.Y1; y++)
            for (int o = (y * Width + box.X0) * 4, end = o + box.Width * 4; o < end; o += 4)
                pixels[o] = pixels[o + 1] = pixels[o + 2] = GrayOf(pixels[o], pixels[o + 1], pixels[o + 2]);
        }

        if (!group.Isolated)
        {
            groupAlpha = RentPlane();
            for (int y = box.Y0; y < box.Y1; y++) Array.Clear(groupAlpha, y * Width + box.X0, box.Width);
        }

        InkFit? fit = null;
        byte[]? inks = null, inkBackdrop = null;
        byte[]?[]? spots = null, spotBackdrop = null;
        if (IsCmyk(group))
        {
            if (SimulateOverprint) (spots, spotBackdrop) = StartSpots(group, _layer);
            fit = new InkFit(group.ColorSpace!);
            inks = StartInks(group, box, _layer, fit);
            if (!group.Isolated)
            {
                inkBackdrop = RentInkPlane();
                for (int y = box.Y0; y < box.Y1; y++)
                    Array.Copy(inks, (y * Width + box.X0) * 4, inkBackdrop, (y * Width + box.X0) * 4, box.Width * 4);
            }
        }

        var layer = new Layer
        {
            Group = group, Parent = _pixels, Pixels = pixels, GroupAlpha = groupAlpha,
            Isolated = group.Isolated, Knockout = group.Knockout, Box = box, Mask = mask, Gray = gray,
            Inks = inks, InkBackdrop = inkBackdrop, Fit = fit, Spots = spots, SpotBackdrop = spotBackdrop,
        };
        _layers.Push(layer);
        _layer = layer;
        _pixels = pixels;
    }

    /// <summary>Composites the group onto its parent with the group's alpha, blend mode and soft mask. Extra calls are ignored.</summary>
    public void EndGroup()
    {
        if (_layers.Count == 0) return;
        var layer = _layers.Pop();
        if (layer.Pixels is not { } pixels) return;

        _pixels = layer.Parent;
        _layer = _layers.FirstOrDefault(l => l.Pixels is not null);

        var c = layer.Group.Compositing;
        int opacity = ConstantAlpha(c);
        if (opacity > 0 || KnocksOut)
        {
            _blend = Enum.IsDefined(c.Blend) ? c.Blend : BlendMode.Normal;
            _alphaIsShape = c.AlphaIsShape;
            _opMask = layer.Mask;
            _overprint = null;
            _spotPaint = null;
            _overprintsSpots = false;
            _simple = false;
            if (layer.Inks is { } inks)
            {
                EndInkGroup(layer, pixels, inks, opacity);
                _freeBitmaps.Push(pixels);
                if (layer.GroupAlpha is { } inkAlpha) _freePlanes.Push(inkAlpha);
                return;
            }

            var box = layer.Box;
            var parent = layer.Parent;
            for (int y = box.Y0; y < box.Y1; y++)
            {
                int pixel = y * Width + box.X0;
                for (int x = box.X0; x < box.X1; x++, pixel++)
                {
                    int o = pixel * 4;
                    int a = pixels[o + 3];
                    int r = pixels[o], g = pixels[o + 1], b = pixels[o + 2];
                    if (layer.GroupAlpha is { } groupAlpha)
                    {
                        // Take the backdrop out again (11.4.8): C = Cn + (Cn − C0)·(α0/αg − α0).
                        int ag = groupAlpha[pixel];
                        if (ag == 0 || a == 0) continue;
                        double a0 = parent[o + 3] / 255.0, gAlpha = ag / 255.0, f = a0 / gAlpha - a0;
                        double Channel(int ch)
                        {
                            double cn = pixels[o + ch] / (double)a;
                            double c0 = a0 <= 0 ? 0 : (layer.Gray ? GrayOf(parent[o], parent[o + 1], parent[o + 2]) : parent[o + ch]) / 255.0 / a0;
                            return Math.Clamp(cn + (cn - c0) * f, 0, 1) * gAlpha;
                        }

                        (r, g, b, a) = (ToByte(Channel(0)), ToByte(Channel(1)), ToByte(Channel(2)), ag);
                    }

                    if (a == 0) continue;
                    Put(o, pixel, 255, opacity, r, g, b, a);
                }
            }
        }

        if (layer.Inks is { } unused) _freeInkPlanes.Push(unused);
        if (layer.InkBackdrop is { } unusedBackdrop) _freeInkPlanes.Push(unusedBackdrop);
        FreeSpots(layer);
        _freeBitmaps.Push(pixels);
        if (layer.GroupAlpha is { } plane) _freePlanes.Push(plane);
    }

    /// <summary>
    /// The group's colour space, when it has one, is where its colours blend (11.3.4). A gray group blends in gray,
    /// a CMYK group in CMYK (see PageDevice.CmykGroups) and every other group in sRGB, the space of the page.
    /// </summary>
    private static bool IsGray(TransparencyGroup group) => group.ColorSpace is { Components: 1, IsPattern: false };

    /// <summary>RGB to gray as in 10.4.2.1. Linear, so it works on premultiplied values too.</summary>
    private static byte GrayOf(int r, int g, int b) => (byte)Math.Clamp((int)Math.Round(0.3 * r + 0.59 * g + 0.11 * b), 0, 255);

    /// <summary>Groups left open at the end of the page are closed, so their content is not lost.</summary>
    private void CloseGroups()
    {
        while (_layers.Count > 0) EndGroup();
    }

    private byte[] RentBitmap() => _freeBitmaps.Count > 0 ? _freeBitmaps.Pop() : new byte[Width * Height * 4];

    private byte[] RentPlane() => _freePlanes.Count > 0 ? _freePlanes.Pop() : new byte[Width * Height];

    // ---- Soft masks ----

    /// <summary>The mask values for every page pixel, 0..255. Each mask is drawn once per device.</summary>
    private byte[] MaskPlane(SoftMask mask) => _masks.GetValue(mask, BuildMask);

    private byte[] BuildMask(SoftMask mask)
    {
        var plane = new byte[Width * Height];
        if (_maskDepth >= MaxMaskDepth)
        {
            Array.Fill(plane, (byte)255);
            return plane;
        }

        bool luminosity = mask.Kind == SoftMaskKind.Luminosity;
        var device = new PageDevice(Width, Height, transparentBackground: true) { Antialiasing = Antialiasing };
        if (luminosity)
        {
            // The group is drawn over an opaque backdrop of colour BC (black by default). Outside the group's box
            // the mask takes the luminosity of BC.
            var (r, g, b) = BackdropColor(mask);
            var px = device._pixels;
            for (int i = 0; i < px.Length; i += 4) (px[i], px[i + 1], px[i + 2], px[i + 3]) = (r, g, b, 255);
        }

        _maskDepth++;
        try
        {
            mask.DrawGroup(device);
        }
        finally
        {
            _maskDepth--;
        }

        device.CloseGroups();
        var transfer = TransferTable(mask.Transfer);
        var src = device._pixels;
        for (int p = 0, o = 0; p < plane.Length; p++, o += 4)
        {
            int v = luminosity
                ? (int)Math.Round(0.3 * src[o] + 0.59 * src[o + 1] + 0.11 * src[o + 2])
                : src[o + 3];
            plane[p] = transfer[Math.Clamp(v, 0, 255)];
        }

        return plane;
    }

    private static (byte R, byte G, byte B) BackdropColor(SoftMask mask)
    {
        if (mask.Backdrop is not { } bc || mask.GroupColorSpace is not { } space || bc.Length != space.Components) return (0, 0, 0);
        var rgb = new double[3];
        space.ToRgb(bc, rgb);
        return (ToByte(rgb[0]), ToByte(rgb[1]), ToByte(rgb[2]));
    }

    /// <summary>TR as a table over the 256 mask values. Missing or unusable: the identity.</summary>
    private static byte[] TransferTable(IPdfFunction? transfer)
    {
        var table = new byte[256];
        Span<double> input = stackalloc double[1];
        Span<double> output = stackalloc double[Math.Max(1, transfer?.Outputs ?? 1)];
        for (int i = 0; i < 256; i++)
        {
            if (transfer is null || transfer.Inputs != 1 || transfer.Outputs < 1)
            {
                table[i] = (byte)i;
                continue;
            }

            input[0] = i / 255.0;
            output.Clear();
            transfer.Evaluate(input, output);
            table[i] = ToByte(output[0]);
        }

        return table;
    }
}
