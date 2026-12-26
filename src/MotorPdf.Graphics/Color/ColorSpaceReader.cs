using MotorPdf.Graphics.Functions;

namespace MotorPdf.Graphics.Color;

/// <summary>
/// Builds a colour space from its PDF object. Tolerant like the rest of the engine: a broken or unknown space falls back
/// to a device space with the right number of components when that number can be known, and to DeviceGray otherwise.
/// It never throws for bad input.
/// </summary>
internal static class ColorSpaceReader
{
    /// <summary>Indexed, Pattern and ICC alternates nest. Real files need two or three levels, cycles need a stop.</summary>
    private const int MaxDepth = 8;

    /// <param name="devices">What the device spaces nested in this one stand for (see <see cref="Nested"/>). Null for plain.</param>
    public static IColorSpace Read(PdfObject? obj, IPdfResolver r, int depth = 0, bool blackPoint = false, DeviceSpaces? devices = null)
    {
        if (depth > MaxDepth) return DeviceGray.Instance;
        obj = r.Resolve(obj);
        return obj switch
        {
            PdfName name => FromName(name.Value) ?? DeviceGray.Instance,
            PdfArray array => FromArray(array, r, depth, blackPoint, devices),
            _ => DeviceGray.Instance,
        };
    }

    /// <summary>
    /// A space nested in another: the base of Indexed, the alternate of Separation and DeviceN, the space under a
    /// Pattern. When it is a device space, <paramref name="devices"/> gives what it stands for: the page's Default
    /// space (8.6.5.6) or the DeviceCMYK of the output intent (14.11.5), as for a device space selected alone.
    /// </summary>
    private static IColorSpace Nested(PdfObject? obj, IPdfResolver r, int depth, bool blackPoint, DeviceSpaces? devices)
    {
        var space = Read(obj, r, depth + 1, blackPoint, devices);
        if (devices is null) return space;
        var resolved = r.Resolve(obj);
        if (resolved is PdfArray { Count: 1 } single) resolved = r.Resolve(single[0]);
        IColorSpace? replacement = resolved is PdfName name ? name.Value switch
        {
            "DeviceGray" or "G" => devices.Gray,
            "DeviceRGB" or "RGB" => devices.Rgb,
            "DeviceCMYK" or "CMYK" => devices.Cmyk,
            _ => null,
        } : null;
        return replacement is { IsPattern: false } && replacement.Components == space.Components ? replacement : space;
    }

    /// <summary>The spaces that are named alone. Abbreviations are those of inline images.</summary>
    public static IColorSpace? FromName(string name) => name switch
    {
        "DeviceGray" or "G" or "CalGray" => DeviceGray.Instance,
        "DeviceRGB" or "RGB" or "CalRGB" => DeviceRgb.Instance,
        "DeviceCMYK" or "CMYK" => DeviceCmyk.Instance,
        "Pattern" => new PatternSpace(null),
        _ => null,
    };

    /// <summary>Device space by component count, or null when the count is not 1, 3 or 4.</summary>
    public static IColorSpace? ByComponents(long n) => n switch
    {
        1 => DeviceGray.Instance,
        3 => DeviceRgb.Instance,
        4 => DeviceCmyk.Instance,
        _ => null,
    };

    private static IColorSpace FromArray(PdfArray a, IPdfResolver r, int depth, bool blackPoint, DeviceSpaces? devices)
    {
        if (a.Count == 0 || r.Resolve(a[0]) is not PdfName head) return DeviceGray.Instance;
        PdfObject? Arg(int i) => i < a.Count ? a[i] : null;

        switch (head.Value)
        {
            case "DeviceGray" or "G": return DeviceGray.Instance;
            case "DeviceRGB" or "RGB": return DeviceRgb.Instance;
            case "CalGray": return Cal(Arg(1), r, 1);
            case "CalRGB": return Cal(Arg(1), r, 3);
            case "DeviceCMYK" or "CMYK": return DeviceCmyk.Instance;
            case "Indexed" or "I": return Indexed(Arg(1), Arg(2), Arg(3), r, depth, blackPoint, devices);
            case "ICCBased": return IccBased(Arg(1), r, depth, blackPoint);
            case "Lab": return Lab(Arg(1), r);
            case "Pattern": return new PatternSpace(a.Count > 1 ? Nested(Arg(1), r, depth, blackPoint, devices) : null);
            case "Separation":
            {
                string colorant = r.Resolve(Arg(1)) is PdfName n ? n.Value : "";
                return new InkSpace("Separation", 1, Alternate(Arg(2), r, depth, blackPoint, devices), TintTransform(Arg(3), r), [colorant]);
            }

            case "DeviceN":
            {
                var colorants = new List<string>();
                if (r.Resolve(Arg(1)) is PdfArray names)
                    for (int i = 0; i < names.Count && i < 32; i++) colorants.Add(r.Resolve(names[i]) is PdfName n ? n.Value : "");
                int count = Math.Max(1, colorants.Count);
                return new InkSpace("DeviceN", count, Alternate(Arg(2), r, depth, blackPoint, devices), TintTransform(Arg(3), r), colorants);
            }

            default: return DeviceGray.Instance;
        }
    }

    /// <summary>The alternate space of Separation and DeviceN. It cannot be Pattern, Indexed or another ink space.</summary>
    private static IColorSpace? Alternate(PdfObject? obj, IPdfResolver r, int depth, bool blackPoint, DeviceSpaces? devices)
    {
        if (obj is null) return null;
        var alt = Nested(obj, r, depth, blackPoint, devices);
        return alt.IsPattern || alt is IndexedSpace or InkSpace ? null : alt;
    }

    /// <summary>The tint transform, or null when it cannot be read: then the space falls back to plain inks.</summary>
    private static IPdfFunction? TintTransform(PdfObject? obj, IPdfResolver r)
    {
        if (obj is null) return null;
        try
        {
            return FunctionReader.Read(obj, r);
        }
        catch (Exception e) when (e is PdfFormatException or PdfLimitException)
        {
            return null;
        }
    }

    private static IColorSpace Indexed(PdfObject? baseObj, PdfObject? hivalObj, PdfObject? lookupObj, IPdfResolver r, int depth, bool blackPoint, DeviceSpaces? devices)
    {
        var baseSpace = Nested(baseObj, r, depth, blackPoint, devices);
        // The base cannot be Indexed or Pattern. Use what is underneath, or RGB, the usual palette space.
        if (baseSpace is IndexedSpace { BaseSpace: { } inner }) baseSpace = inner;
        if (baseSpace.IsPattern) baseSpace = DeviceRgb.Instance;

        int hival = r.Resolve(hivalObj) switch
        {
            PdfInteger i => (int)Math.Clamp(i.Value, 0, 255),
            PdfReal x when double.IsFinite(x.Value) => (int)Math.Clamp(x.Value, 0, 255),
            _ => 255,
        };

        byte[] lookup = r.Resolve(lookupObj) switch
        {
            PdfString s => s.Bytes.ToArray(),
            PdfStream st => TryDecode(st, r),
            _ => [],
        };

        return new IndexedSpace(baseSpace, hival, lookup);
    }

    private static IColorSpace IccBased(PdfObject? streamObj, IPdfResolver r, int depth, bool blackPoint)
    {
        if (r.Resolve(streamObj) is not PdfStream stream) return DeviceRgb.Instance;
        var dict = stream.Dictionary;

        long? n = dict.GetInteger(r, "N");
        IColorSpace? alternate = null;
        if (dict.GetRaw("Alternate") is { } altObj)
        {
            var alt = Read(altObj, r, depth + 1, blackPoint);
            if (!alt.IsPattern && alt is not IndexedSpace && (n is null || alt.Components == n)) alternate = alt;
        }

        // No usable /N: the profile header says what kind of data it describes.
        if (ByComponents(n ?? 0) is null && alternate is null)
        {
            alternate = FromProfileHeader(stream, r);
            if (alternate is null) return DeviceRgb.Instance;
        }

        alternate ??= ByComponents(n!.Value)!;
        // An ICC profile in Lab is rare but legal. Its alternate is the Lab space with the D50 white of ICC.
        int count = alternate.Components;
        double[] range = ReadRange(dict.GetArray(r, "Range"), r, count, alternate);
        var profile = alternate is LabSpace ? null : Profile(stream, r, count);
        return new IccBasedSpace(alternate, range, profile, blackPoint);
    }

    // Many images share one profile stream, each through its own [/ICCBased ...] array. The profile is read once.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<PdfStream, ProfileEntry> Profiles = new();

    private sealed record ProfileEntry(int Components, IccProfile? Profile);

    private static IccProfile? Profile(PdfStream stream, IPdfResolver r, int components)
    {
        if (Profiles.TryGetValue(stream, out var entry) && entry.Components == components) return entry.Profile;
        var profile = IccProfile.Parse(TryDecode(stream, r), components);
        Profiles.AddOrUpdate(stream, new ProfileEntry(components, profile));
        return profile;
    }

    /// <summary>
    /// The CMYK profile of an output intent (/DestOutputProfile), read as for an ICCBased space. Null when /N is not 4,
    /// or when there is no /N and the header is not CMYK, or when the profile cannot be read.
    /// </summary>
    internal static IccProfile? CmykOutputProfile(PdfStream stream, IPdfResolver r)
    {
        long? n = stream.Dictionary.GetInteger(r, "N");
        if (n is null ? FromProfileHeader(stream, r) is not DeviceCmyk : n != 4) return null;
        return Profile(stream, r, 4);
    }

    private static IColorSpace? FromProfileHeader(PdfStream stream, IPdfResolver r)
    {
        byte[] data = TryDecode(stream, r);
        if (data.Length < 20) return null;
        string signature = System.Text.Encoding.ASCII.GetString(data, 16, 4);
        return signature switch
        {
            "GRAY" => DeviceGray.Instance,
            "RGB " => DeviceRgb.Instance,
            "CMYK" => DeviceCmyk.Instance,
            "Lab " => new LabSpace([0.9642, 1, 0.8249], [-128, 127, -128, 127]),
            _ => null,
        };
    }

    private static double[] ReadRange(PdfArray? array, IPdfResolver r, int count, IColorSpace alternate)
    {
        var range = alternate.DefaultDecode(8).ToArray();
        if (range.Length != count * 2) range = Units(count);
        if (array is null || array.Count < count * 2) return range;
        for (int i = 0; i < count; i++)
        {
            double? lo = Number(array[2 * i], r), hi = Number(array[2 * i + 1], r);
            if (lo is double a && hi is double b && a <= b) { range[2 * i] = a; range[2 * i + 1] = b; }
        }

        return range;
    }

    /// <summary>
    /// CalGray (1 component) or CalRGB (3). Without a valid white point, which the specification requires, it falls
    /// back to the device space. A bad gamma counts as 1 and a bad matrix as the identity.
    /// </summary>
    private static IColorSpace Cal(PdfObject? dictObj, IPdfResolver r, int n)
    {
        IColorSpace device = n == 1 ? DeviceGray.Instance : DeviceRgb.Instance;
        if (r.Resolve(dictObj) is not PdfDictionary d || d.GetArray(r, "WhitePoint") is not { Count: >= 3 } wp) return device;
        double? x = Number(wp[0], r), y = Number(wp[1], r), z = Number(wp[2], r);
        if (!(x > 0 && y > 0 && z > 0) || !double.IsFinite(x!.Value + y!.Value + z!.Value)) return device;

        var gamma = new double[n];
        Array.Fill(gamma, 1.0);
        PdfObject g = d.Get(r, "Gamma");
        if (n == 1 && d.GetNumber(r, "Gamma") is double g1 && g1 > 0 && double.IsFinite(g1)) gamma[0] = g1;
        if (n == 3 && g is PdfArray { Count: >= 3 } ga)
        {
            for (int i = 0; i < 3; i++)
                if (Number(ga[i], r) is double gi && gi > 0 && double.IsFinite(gi)) gamma[i] = gi;
        }

        double[]? matrix = null;
        if (n == 3 && d.GetArray(r, "Matrix") is { Count: >= 9 } ma)
        {
            var m = new double[9];
            bool ok = true;
            for (int i = 0; i < 9 && ok; i++)
            {
                if (Number(ma[i], r) is double v && double.IsFinite(v)) m[i] = v;
                else ok = false;
            }

            if (ok) matrix = m;
        }

        return new CalSpace(n == 1 ? "CalGray" : "CalRGB", [x.Value, y.Value, z.Value], gamma, matrix);
    }

    private static IColorSpace Lab(PdfObject? dictObj, IPdfResolver r)
    {
        double[] white = [0.9505, 1, 1.089];
        double[] range = [-100, 100, -100, 100];
        if (r.Resolve(dictObj) is PdfDictionary d)
        {
            if (d.GetArray(r, "WhitePoint") is { Count: >= 3 } wp)
            {
                double? x = Number(wp[0], r), y = Number(wp[1], r), z = Number(wp[2], r);
                // The specification requires X and Z positive and Y = 1.
                if (x > 0 && z > 0 && y > 0) white = [x.Value, y.Value, z.Value];
            }

            if (d.GetArray(r, "Range") is { Count: >= 4 } rg)
            {
                for (int i = 0; i < 2; i++)
                {
                    double? lo = Number(rg[2 * i], r), hi = Number(rg[2 * i + 1], r);
                    if (lo is double a && hi is double b && a <= b) { range[2 * i] = a; range[2 * i + 1] = b; }
                }
            }
        }

        return new LabSpace(white, range);
    }

    private static byte[] TryDecode(PdfStream stream, IPdfResolver r)
    {
        try
        {
            return r.DecodeStream(stream);
        }
        catch (PdfFormatException)
        {
            return [];
        }
    }

    private static double? Number(PdfObject o, IPdfResolver r) => r.Resolve(o) switch
    {
        PdfInteger i => i.Value,
        PdfReal x when double.IsFinite(x.Value) => x.Value,
        _ => null,
    };

    private static double[] Units(int n)
    {
        var d = new double[n * 2];
        for (int i = 0; i < n; i++) d[2 * i + 1] = 1;
        return d;
    }
}
