using MotorPdf.Graphics.Color;
using MotorPdf.Graphics.Raster;

namespace MotorPdf.Graphics;

// Groups that blend in CMYK (ISO 32000-2, 11.3.4): a group whose /CS is DeviceCMYK or an ICC space with four
// components keeps, next to its RGB bitmap, a plane with the four inks of every pixel. Colours are composited there
// and the RGB bitmap is always the plane seen through the group's space, so everything that reads the bitmap still
// works. A colour given in CMYK enters the plane as it is. Any other colour is first turned into the inks that the
// group's space would show as that colour. As 11.3.5 asks for subtractive spaces, the plane holds the complements of
// the inks (1 − C, 1 − M, 1 − Y, 1 − K), premultiplied by alpha, so the blend formulas are the same as in RGB.
internal sealed partial class PageDevice
{
    /// <summary>The straight CMYK of the colour being painted, when it is known exactly. Null: fit it from RGB.</summary>
    private double[]? _sourceCmyk;

    private readonly Stack<byte[]> _freeInkPlanes = new();

    /// <summary>A group space that blends in CMYK: DeviceCMYK or ICCBased with four components.</summary>
    private static bool IsCmyk(TransparencyGroup group) =>
        group.ColorSpace is DeviceCmyk or IccBasedSpace { Components: 4 };

    /// <summary>
    /// Notes the inks of a solid colour for a CMYK group. When the group's press profile has BToA tables, a colour
    /// that says exactly which colour it is (the same inks, its own ICC profile, Lab, CalRGB or CalGray) takes its inks from
    /// <see cref="PressInks"/>. A device gray enters as black ink only and a colour in the same inks enters as it
    /// is. Any other one is fitted exactly once through RGB.
    /// </summary>
    private void NoteSourceCmyk(IColorSpace? space, double[]? components)
    {
        _sourceCmyk = null;
        if (_layer is not { Inks: not null, Fit: { } fit } || _overprint is not null || _transfer is not null) return;
        if (space is null || components is null || components.Length < space.Components) return;
        var inks = new double[4];
        // A device gray is black ink only: C = M = Y = 0 and K = 1 - gray (10.4.2). As a process colour it paints
        // the four process inks and, when it overprints, keeps the spot inks (11.7.4.5, table 148).
        if (space is DeviceGray or GrayAsBlack)
        {
            _sourceCmyk = [0, 0, 0, 1 - Unit(components[0])];
            return;
        }

        if (fit.Press is { } press && press.Solid(space, components, inks))
        {
            _sourceCmyk = inks;
            return;
        }

        if (PressInks.SameInks(space, fit.Space))
        {
            _sourceCmyk = [Unit(components[0]), Unit(components[1]), Unit(components[2]), Unit(components[3])];
            return;
        }

        var rgb = new double[3];
        space.ToRgb(components, rgb);
        fit.Exact(ToByte(rgb[0]), ToByte(rgb[1]), ToByte(rgb[2]), inks);
        _sourceCmyk = inks;
    }

    private static double Unit(double v) => double.IsFinite(v) ? Math.Clamp(v, 0, 1) : 0;

    private byte[] RentInkPlane() => _freeInkPlanes.Count > 0 ? _freeInkPlanes.Pop() : new byte[Width * Height * 4];

    /// <summary>
    /// The ink plane a new CMYK group starts from: empty when isolated, else the backdrop's inks (copied from a CMYK
    /// parent, or fitted from its RGB).
    /// </summary>
    private byte[] StartInks(TransparencyGroup group, PixelBox box, Layer? parentLayer, InkFit fit)
    {
        var plane = RentInkPlane();
        Span<double> cmyk = stackalloc double[4];
        for (int y = box.Y0; y < box.Y1; y++)
        {
            int from = (y * Width + box.X0) * 4, length = box.Width * 4;
            if (group.Isolated)
            {
                Array.Clear(plane, from, length);
                continue;
            }

            if (parentLayer?.Inks is { } parentInks)
            {
                Array.Copy(parentInks, from, plane, from, length);
                continue;
            }

            for (int o = from, end = from + length; o < end; o += 4)
            {
                int a = _pixels[o + 3];
                if (a == 0)
                {
                    plane[o] = plane[o + 1] = plane[o + 2] = plane[o + 3] = 0;
                    continue;
                }

                fit.Fit(Straight(_pixels[o], a), Straight(_pixels[o + 1], a), Straight(_pixels[o + 2], a), cmyk);
                for (int k = 0; k < 4; k++) plane[o + k] = ToByte((1 - cmyk[k]) * a / 255.0);
            }
        }

        return plane;
    }

    private static int Straight(int v, int a) => Math.Min(255, (v * 255 + a / 2) / a);

    /// <summary>
    /// Put for a CMYK group. <paramref name="fs"/> is the shape and <paramref name="sa"/> the source alpha, both 0..1,
    /// worked out by Put. (r, g, b, a) is the premultiplied RGB of the source, used when its CMYK is not known.
    /// With <paramref name="overprint"/>, the inks it paints are the source and the others keep the backdrop's, which
    /// the plane holds exactly: no ink is guessed from RGB (11.7.4.3, as the CompatibleOverprint blend mode does).
    /// With <paramref name="spots"/>, a colour with spot inks says which inks it sets and which it keeps. The spot
    /// planes go through the same compositing as the process inks: same alpha, shape, knockout and soft mask.
    /// </summary>
    private void PutInks(Layer layer, byte[] plane, int offset, int pixel, double fs, double sa, int r, int g, int b, int a,
        Overprint? overprint = null, SpotPaint? spots = null, bool keepSpots = false)
    {
        // Inks 0..3 are the process inks and 4 + s spot plane s. All values are complements, as the plane holds them.
        var spotPlanes = layer.Spots;
        int n = 4 + (spotPlanes is null ? 0 : _spotInks.Count);
        Span<double> src = stackalloc double[4 + MaxSpots];
        Span<bool> keep = stackalloc bool[4 + MaxSpots];
        keep.Clear();
        SourceInks(layer, n, r, g, b, a, overprint, spots, keepSpots, src, keep);

        var px = _pixels;
        bool knockout = layer.Knockout;
        double now = px[offset + 3] / 255.0;
        Span<double> back = stackalloc double[4 + MaxSpots];
        back.Clear();
        double ba = 0;
        if (!(knockout && layer.Isolated))
        {
            var fromInks = knockout ? layer.InkBackdrop! : plane;
            ba = (knockout ? layer.Parent : px)[offset + 3] / 255.0;
            for (int k = 0; k < 4; k++) back[k] = fromInks[offset + k] / 255.0;
            var fromSpots = knockout ? layer.SpotBackdrop : spotPlanes;
            for (int k = 4; k < n; k++) back[k] = ba - (fromSpots?[k - 4] is { } sp ? sp[pixel] / 255.0 : 0);
        }

        // Inks kept take the backdrop's. Where nothing is painted yet the paper shows: no ink.
        for (int k = 0; k < n; k++)
            if (keep[k]) src[k] = ba > 0 ? Math.Clamp(back[k] / ba, 0, 1) : 1;

        double alpha = knockout ? sa : sa * fs;
        double ra = alpha + ba - alpha * ba;
        Span<double> result = stackalloc double[4 + MaxSpots];
        BlendInks(n, alpha, ba, src, back, keep, result);

        if (knockout)
        {
            for (int k = 0; k < 4; k++) result[k] = plane[offset + k] / 255.0 * (1 - fs) + result[k] * fs;
            for (int k = 4; k < n; k++)
                result[k] = (now - (spotPlanes![k - 4] is { } sp ? sp[pixel] / 255.0 : 0)) * (1 - fs) + result[k] * fs;
            ra = now * (1 - fs) + ra * fs;
        }

        for (int k = 0; k < 4; k++) plane[offset + k] = ToByte(result[k]);
        for (int k = 4; k < n; k++)
        {
            // The planes hold the ink itself, so that a new one starts empty: ink = alpha − complement.
            byte ink = ToByte(ra - result[k]);
            if (spotPlanes![k - 4] is null)
            {
                if (ink == 0) continue;
                spotPlanes[k - 4] = RentSpotPlane();
            }

            spotPlanes[k - 4]![pixel] = ink;
        }

        px[offset + 3] = ToByte(ra);
        ShowInks(layer, plane, offset);

        if (layer.GroupAlpha is { } groupAlpha)
        {
            double g0 = groupAlpha[pixel] / 255.0;
            double gn = knockout ? g0 * (1 - fs) + sa * fs : g0 + alpha - g0 * alpha;
            groupAlpha[pixel] = ToByte(gn);
        }
    }

    // The inks the source paints, as complements, and which inks it leaves to the backdrop.
    private void SourceInks(Layer layer, int n, int r, int g, int b, int a, Overprint? overprint, SpotPaint? spots, bool keepSpots,
        Span<double> src, Span<bool> keep)
    {
        if (spots is not null)
        {
            for (int k = 0; k < n; k++)
            {
                if (spots.Sets(k, out double v)) src[k] = 1 - v;
                else keep[k] = true;
            }
        }
        else
        {
            if (overprint is null)
            {
                if (_sourceCmyk is { } known) known.CopyTo(src);
                else layer.Fit!.Fit(Straight(r, a), Straight(g, a), Straight(b, a), src);
                for (int k = 0; k < 4; k++) src[k] = 1 - src[k];
            }
            else
            {
                for (int k = 0; k < 4; k++)
                {
                    keep[k] = !overprint.Paints(k);
                    src[k] = 1 - overprint.Ink(k);
                }
            }

            // A process colour takes the spot inks off where it paints, unless it overprints them.
            for (int k = 4; k < n; k++)
            {
                keep[k] = overprint is not null || keepSpots;
                src[k] = 1;
            }
        }
    }

    // Mixes the source inks with the backdrop through the blend mode (11.3.5, 11.7.4).
    private void BlendInks(int n, double alpha, double ba, ReadOnlySpan<double> src, ReadOnlySpan<double> back, ReadOnlySpan<bool> keep,
        Span<double> result)
    {
        if (_blend == BlendMode.Normal || ba <= 0)
        {
            for (int k = 0; k < n; k++) result[k] = src[k] * alpha + back[k] * (1 - alpha);
        }
        else
        {
            Span<double> cb = stackalloc double[4 + MaxSpots];
            for (int k = 0; k < n; k++) cb[k] = Math.Clamp(back[k] / ba, 0, 1);
            Span<double> mixed = stackalloc double[4 + MaxSpots];
            if (Blending.IsSeparable(_blend))
            {
                for (int k = 0; k < n; k++) mixed[k] = Blending.Separable(_blend, cb[k], src[k]);
            }
            else
            {
                // 11.3.5.3: cyan, magenta and yellow blend as red, green and blue. Black comes from the backdrop,
                // except with Luminosity, where it comes from the source. Spot inks blend as Normal (11.7.4.2).
                var m = Blending.NonSeparable(_blend, (cb[0], cb[1], cb[2]), (src[0], src[1], src[2]));
                (mixed[0], mixed[1], mixed[2]) = m;
                mixed[3] = _blend == BlendMode.Luminosity ? src[3] : cb[3];
                for (int k = 4; k < n; k++) mixed[k] = src[k];
            }

            for (int k = 0; k < n; k++) if (keep[k]) mixed[k] = cb[k];

            for (int k = 0; k < n; k++)
                result[k] = alpha * (1 - ba) * src[k] + (1 - alpha) * back[k] + alpha * ba * mixed[k];
        }
    }

    /// <summary>Writes the RGB of the bitmap pixel at <paramref name="offset"/> from its inks and its alpha.</summary>
    private void ShowInks(Layer layer, byte[] plane, int offset)
    {
        int a = _pixels[offset + 3];
        if (a == 0)
        {
            _pixels[offset] = _pixels[offset + 1] = _pixels[offset + 2] = 0;
            return;
        }

        Span<double> cmyk = stackalloc double[4];
        for (int k = 0; k < 4; k++) cmyk[k] = 1 - Math.Min(1, plane[offset + k] / (double)a);
        Span<double> spots = stackalloc double[layer.Spots is null ? 0 : _spotInks.Count];
        for (int s = 0; s < spots.Length; s++)
            spots[s] = layer.Spots![s] is { } sp ? Math.Min(1, sp[offset / 4] / (double)a) : 0;

        var (r, g, b) = Look(layer.Fit!, cmyk, spots);
        _pixels[offset] = (byte)((r * a + 127) / 255);
        _pixels[offset + 1] = (byte)((g * a + 127) / 255);
        _pixels[offset + 2] = (byte)((b * a + 127) / 255);
    }

    /// <summary>
    /// Composites a finished CMYK group onto its parent. With a non-isolated group the backdrop is taken out in
    /// CMYK (11.4.8). The parent gets the group's colour as RGB and, when it blends in CMYK too, as inks, spot inks
    /// included when it keeps them.
    /// </summary>
    private void EndInkGroup(Layer layer, byte[] pixels, byte[] inks, int opacity)
    {
        var box = layer.Box;
        var parent = layer.Parent;
        var parentFit = _layer?.Inks is null ? null : _layer.Fit;
        int spotCount = layer.Spots is null ? 0 : _spotInks.Count;
        var toSpots = spotCount > 0 && KeepsSpots ? SpotPaint.Group() : null;
        var straight = new double[4];
        Span<double> spots = stackalloc double[spotCount];
        for (int y = box.Y0; y < box.Y1; y++)
        {
            int pixel = y * Width + box.X0;
            for (int x = box.X0; x < box.X1; x++, pixel++)
            {
                int o = pixel * 4;
                int a = pixels[o + 3];
                if (a == 0) continue;
                for (int k = 0; k < 4; k++) straight[k] = 1 - Math.Min(1, inks[o + k] / (double)a);
                for (int s = 0; s < spotCount; s++) spots[s] = layer.Spots![s] is { } sp ? Math.Min(1, sp[pixel] / (double)a) : 0;
                if (layer.GroupAlpha is { } groupAlpha)
                {
                    int ag = groupAlpha[pixel];
                    if (ag == 0) continue;
                    double a0 = parent[o + 3] / 255.0, gAlpha = ag / 255.0, f = a0 / gAlpha - a0;
                    // Worked on the premultiplied values the planes hold, C·αg = Cn·αn − C0·α0·(1 − αg), which is the
                    // same formula without dividing by the rounded alpha of the pixel, and rounded to the plane's
                    // steps as the RGB path does. A white group over a coloured backdrop comes back white, not
                    // with a trace of the backdrop that Hue would stretch to full saturation.
                    for (int k = 0; k < 4; k++)
                    {
                        double p0 = a0 <= 0 ? 0 : layer.InkBackdrop![o + k];
                        straight[k] = 1 - Math.Clamp(Math.Round(inks[o + k] - p0 * (1 - gAlpha)), 0, ag) / ag;
                    }

                    // The same for spot inks, worked on the tints: the formula is linear, so it holds for them too.
                    for (int s = 0; s < spotCount; s++)
                    {
                        double t0 = a0 <= 0 ? 0 : (layer.SpotBackdrop?[s] is { } sb ? sb[pixel] / 255.0 / a0 : 0);
                        spots[s] = Math.Clamp(spots[s] + (spots[s] - t0) * f, 0, 1);
                    }

                    a = ag;
                }

                if (toSpots is not null)
                {
                    for (int k = 0; k < 4; k++) toSpots.Value(k, straight[k]);
                    for (int s = 0; s < MaxSpots; s++) toSpots.Value(4 + s, s < spotCount ? spots[s] : 0);
                }

                Span<double> shown = [straight[0], straight[1], straight[2], straight[3]];
                var (r, g, b) = Look(layer.Fit!, shown, spots);
                _sourceCmyk = parentFit is null ? null : straight;
                _spotPaint = toSpots;
                Put(o, pixel, 255, opacity, (r * a + 127) / 255, (g * a + 127) / 255, (b * a + 127) / 255, a);
            }
        }

        _sourceCmyk = null;
        _spotPaint = null;
        _freeInkPlanes.Push(inks);
        if (layer.InkBackdrop is { } backdrop) _freeInkPlanes.Push(backdrop);
        FreeSpots(layer);
    }

    /// <summary>
    /// Turns inks into RGB through the group's space and finds the inks that space shows as a given RGB: exactly
    /// for solid colours, and from a table for images, shadings and backdrops, where every pixel may differ.
    /// </summary>
    private sealed class InkFit(IColorSpace space)
    {
        /// <summary>The group's space.</summary>
        public IColorSpace Space => space;

        /// <summary>The inks of the group's press profile through its BToA tables. Null when it has none.</summary>
        public PressInks? Press { get; } = PressInks.For(space);

        private const int MaxRemembered = 1 << 16;

        /// <summary>Grid points per RGB axis of the table.</summary>
        private const int Points = 33;

        /// <summary>One table per colour space, built the first time a group of that space needs it.</summary>
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<IColorSpace, float[]> Tables = new();

        private float[]? _table;

        private readonly Dictionary<int, (double C, double M, double Y, double K)> _fitted = [];
        private readonly double[] _cmyk = new double[4];
        private readonly double[] _rgb = new double[3];
        private int _lastShown = -1;
        private (byte R, byte G, byte B) _shown;

        /// <summary>The RGB, 0..255, that the group's space gives these inks (0..1).</summary>
        public (byte R, byte G, byte B) Show(double c, double m, double y, double k)
        {
            int key = ToByte(c) << 24 | ToByte(m) << 16 | ToByte(y) << 8 | ToByte(k);
            if (key == _lastShown) return _shown;
            (_cmyk[0], _cmyk[1], _cmyk[2], _cmyk[3]) = (c, m, y, k);
            space.ToRgb(_cmyk, _rgb);
            _lastShown = key;
            _shown = (ToByte(_rgb[0]), ToByte(_rgb[1]), ToByte(_rgb[2]));
            return _shown;
        }

        /// <summary>The inks the group's space shows as this straight RGB (0..255), interpolated in the table.</summary>
        public void Fit(int r, int g, int b, Span<double> cmyk)
        {
            var table = _table ??= Tables.GetValue(space, BuildTable);
            double fr = r * (Points - 1) / 255.0, fg = g * (Points - 1) / 255.0, fb = b * (Points - 1) / 255.0;
            int ir = Math.Min((int)fr, Points - 2), ig = Math.Min((int)fg, Points - 2), ib = Math.Min((int)fb, Points - 2);
            double tr = fr - ir, tg = fg - ig, tb = fb - ib;
            cmyk.Clear();
            for (int corner = 0; corner < 8; corner++)
            {
                int dr = corner & 1, dg = corner >> 1 & 1, db = corner >> 2;
                double w = (dr == 1 ? tr : 1 - tr) * (dg == 1 ? tg : 1 - tg) * (db == 1 ? tb : 1 - tb);
                if (w == 0) continue;
                int at = (((ir + dr) * Points + ig + dg) * Points + ib + db) * 4;
                for (int k = 0; k < 4; k++) cmyk[k] += w * table[at + k];
            }
        }

        private static float[] BuildTable(IColorSpace space)
        {
            var table = new float[Points * Points * Points * 4];
            Span<double> cmyk = stackalloc double[4];
            for (int r = 0; r < Points; r++)
            for (int g = 0; g < Points; g++)
            for (int b = 0; b < Points; b++)
            {
                FitInks(space, r / (Points - 1.0), g / (Points - 1.0), b / (Points - 1.0), cmyk);
                int at = ((r * Points + g) * Points + b) * 4;
                for (int k = 0; k < 4; k++) table[at + k] = (float)cmyk[k];
            }

            return table;
        }

        /// <summary>The inks the group's space shows as this straight RGB (0..255), fitted exactly.</summary>
        public void Exact(int r, int g, int b, Span<double> cmyk)
        {
            int key = r << 16 | g << 8 | b;
            if (_fitted.TryGetValue(key, out var known))
            {
                (cmyk[0], cmyk[1], cmyk[2], cmyk[3]) = known;
                return;
            }

            FitInks(space, r / 255.0, g / 255.0, b / 255.0, cmyk);
            if (_fitted.Count >= MaxRemembered) _fitted.Clear();
            _fitted[key] = (cmyk[0], cmyk[1], cmyk[2], cmyk[3]);
        }
    }

    /// <summary>
    /// The CMYK inks that <paramref name="space"/> turns into this RGB colour (0..1). Black starts from the simple
    /// formula and cyan, magenta and yellow are fitted to it. When that black is too much to reach the colour (a
    /// full ink like cyan does not show as pure RGB), less black is tried, down to none. The closest fit wins.
    /// </summary>
    private static void FitInks(IColorSpace space, double br, double bg, double bb, Span<double> cmyk)
    {
        double k0 = 1 - Math.Max(br, Math.Max(bg, bb));
        Span<double> best = stackalloc double[4];
        double bestError = double.MaxValue;
        for (int step = 4; step >= 0; step--)
        {
            double error = FitInks(space, br, bg, bb, k0 * step / 4, cmyk);
            if (error < bestError)
            {
                bestError = error;
                cmyk.CopyTo(best);
            }

            if (error < 2e-3) break;
        }

        best.CopyTo(cmyk);
    }

    /// <summary>Fits cyan, magenta and yellow with black fixed at <paramref name="k"/>. Gives the error left.</summary>
    private static double FitInks(IColorSpace space, double br, double bg, double bb, double k, Span<double> cmyk)
    {
        double rest = 1 - k;
        cmyk[0] = rest > 0 ? (rest - br) / rest : 0;
        cmyk[1] = rest > 0 ? (rest - bg) / rest : 0;
        cmyk[2] = rest > 0 ? (rest - bb) / rest : 0;
        cmyk[3] = k;

        Span<double> target = [br, bg, bb];
        Span<double> rgb = stackalloc double[3];
        Span<double> moved = stackalloc double[3];
        Span<double> jacobian = stackalloc double[9];
        Span<double> normal = stackalloc double[9];
        const double step = 1e-4;
        double error = double.MaxValue;
        for (int iteration = 0; iteration < 12; iteration++)
        {
            space.ToRgb(cmyk, rgb);
            error = Math.Abs(rgb[0] - target[0]) + Math.Abs(rgb[1] - target[1]) + Math.Abs(rgb[2] - target[2]);
            if (error < 1e-4) return error;
            for (int j = 0; j < 3; j++)
            {
                double keep = cmyk[j];
                cmyk[j] = keep + step;
                space.ToRgb(cmyk, moved);
                cmyk[j] = keep;
                for (int i = 0; i < 3; i++) jacobian[i * 3 + j] = (moved[i] - rgb[i]) / step;
            }

            // Least squares with a little damping: a channel that the conversion clips gives no slope, and the
            // other two still lead the way.
            double e0 = target[0] - rgb[0], e1 = target[1] - rgb[1], e2 = target[2] - rgb[2];
            for (int a = 0; a < 3; a++)
                for (int b = 0; b < 3; b++)
                    normal[a * 3 + b] = jacobian[a] * jacobian[b] + jacobian[3 + a] * jacobian[3 + b] + jacobian[6 + a] * jacobian[6 + b]
                        + (a == b ? 1e-6 : 0);
            double g0 = jacobian[0] * e0 + jacobian[3] * e1 + jacobian[6] * e2;
            double g1 = jacobian[1] * e0 + jacobian[4] * e1 + jacobian[7] * e2;
            double g2 = jacobian[2] * e0 + jacobian[5] * e1 + jacobian[8] * e2;
            if (!Solve3(normal, g0, g1, g2, out var dc, out var dm, out var dy)) break;
            cmyk[0] = Math.Clamp(cmyk[0] + dc, 0, 1);
            cmyk[1] = Math.Clamp(cmyk[1] + dm, 0, 1);
            cmyk[2] = Math.Clamp(cmyk[2] + dy, 0, 1);
        }

        space.ToRgb(cmyk, rgb);
        return Math.Abs(rgb[0] - target[0]) + Math.Abs(rgb[1] - target[1]) + Math.Abs(rgb[2] - target[2]);
    }

    /// <summary>Solves the 3 × 3 system j · d = (e0, e1, e2) by Cramer's rule. False when it is singular.</summary>
    private static bool Solve3(ReadOnlySpan<double> j, double e0, double e1, double e2, out double d0, out double d1, out double d2)
    {
        double det = j[0] * (j[4] * j[8] - j[5] * j[7]) - j[1] * (j[3] * j[8] - j[5] * j[6]) + j[2] * (j[3] * j[7] - j[4] * j[6]);
        d0 = d1 = d2 = 0;
        if (!double.IsFinite(det) || Math.Abs(det) < 1e-18) return false;
        d0 = (e0 * (j[4] * j[8] - j[5] * j[7]) - j[1] * (e1 * j[8] - j[5] * e2) + j[2] * (e1 * j[7] - j[4] * e2)) / det;
        d1 = (j[0] * (e1 * j[8] - j[5] * e2) - e0 * (j[3] * j[8] - j[5] * j[6]) + j[2] * (j[3] * e2 - e1 * j[6])) / det;
        d2 = (j[0] * (j[4] * e2 - e1 * j[7]) - j[1] * (j[3] * e2 - e1 * j[6]) + e0 * (j[3] * j[7] - j[4] * j[6])) / det;
        return true;
    }
}
