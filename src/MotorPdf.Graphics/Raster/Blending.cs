namespace MotorPdf.Graphics.Raster;

/// <summary>
/// The 16 blend modes of ISO 32000-2, 11.3.5. Colours are 0..1, not premultiplied: cb is the backdrop, cs the source.
/// Blending happens in sRGB, the colour space of the page bitmap.
/// </summary>
internal static class Blending
{
    public static bool IsSeparable(BlendMode mode) => mode < BlendMode.Hue;

    /// <summary>B(cb, cs) for one channel of a separable mode.</summary>
    public static double Separable(BlendMode mode, double cb, double cs) => mode switch
    {
        BlendMode.Multiply => cb * cs,
        BlendMode.Screen => cb + cs - cb * cs,
        BlendMode.Overlay => HardLight(cs, cb),
        BlendMode.Darken => Math.Min(cb, cs),
        BlendMode.Lighten => Math.Max(cb, cs),
        BlendMode.ColorDodge => cb <= 0 ? 0 : cb >= 1 - cs ? 1 : cb / (1 - cs),
        BlendMode.ColorBurn => cb >= 1 ? 1 : 1 - cb >= cs ? 0 : 1 - (1 - cb) / cs,
        BlendMode.HardLight => HardLight(cb, cs),
        BlendMode.SoftLight => SoftLight(cb, cs),
        BlendMode.Difference => Math.Abs(cb - cs),
        BlendMode.Exclusion => cb + cs - 2 * cb * cs,
        _ => cs,
    };

    private static double HardLight(double cb, double cs) =>
        cs <= 0.5 ? cb * 2 * cs : Screen(cb, 2 * cs - 1);

    private static double Screen(double cb, double cs) => cb + cs - cb * cs;

    private static double SoftLight(double cb, double cs)
    {
        if (cs <= 0.5) return cb - (1 - 2 * cs) * cb * (1 - cb);
        double d = cb <= 0.25 ? ((16 * cb - 12) * cb + 4) * cb : Math.Sqrt(cb);
        return cb + (2 * cs - 1) * (d - cb);
    }

    /// <summary>B(Cb, Cs) for the four non-separable modes, which work on the whole colour at once.</summary>
    public static (double R, double G, double B) NonSeparable(BlendMode mode, (double R, double G, double B) cb, (double R, double G, double B) cs) =>
        mode switch
        {
            BlendMode.Hue => SetLum(SetSat(cs, Sat(cb)), Lum(cb)),
            BlendMode.Saturation => SetLum(SetSat(cb, Sat(cs)), Lum(cb)),
            BlendMode.Color => SetLum(cs, Lum(cb)),
            BlendMode.Luminosity => SetLum(cb, Lum(cs)),
            _ => cs,
        };

    public static double Lum((double R, double G, double B) c) => 0.3 * c.R + 0.59 * c.G + 0.11 * c.B;

    private static (double, double, double) SetLum((double R, double G, double B) c, double l)
    {
        double d = l - Lum(c);
        return ClipColor((c.R + d, c.G + d, c.B + d));
    }

    private static (double, double, double) ClipColor((double R, double G, double B) c)
    {
        double l = Lum(c);
        double n = Math.Min(c.R, Math.Min(c.G, c.B));
        double x = Math.Max(c.R, Math.Max(c.G, c.B));
        if (n < 0 && l - n != 0) c = (l + (c.R - l) * l / (l - n), l + (c.G - l) * l / (l - n), l + (c.B - l) * l / (l - n));
        if (x > 1 && x - l != 0) c = (l + (c.R - l) * (1 - l) / (x - l), l + (c.G - l) * (1 - l) / (x - l), l + (c.B - l) * (1 - l) / (x - l));
        return c;
    }

    private static double Sat((double R, double G, double B) c) =>
        Math.Max(c.R, Math.Max(c.G, c.B)) - Math.Min(c.R, Math.Min(c.G, c.B));

    /// <summary>Keeps the order of the channels, stretches max − min to <paramref name="s"/> and puts the minimum at 0.</summary>
    private static (double, double, double) SetSat((double R, double G, double B) c, double s)
    {
        double max = Math.Max(c.R, Math.Max(c.G, c.B)), min = Math.Min(c.R, Math.Min(c.G, c.B));
        if (max <= min) return (0, 0, 0);
        double Scale(double v) => v == max ? s : v == min ? 0 : (v - min) * s / (max - min);
        // When two channels tie at the maximum both take s, and at the minimum both take 0, as the definition does.
        return (Scale(c.R), Scale(c.G), Scale(c.B));
    }
}
