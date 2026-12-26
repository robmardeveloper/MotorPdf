namespace MotorPdf.Core;

/// <summary>A page with its inherited attributes resolved.</summary>
internal sealed class PdfPage
{
    /// <summary>US Letter, used when /MediaBox is missing or unusable (as Acrobat does).</summary>
    public static readonly Rect DefaultMediaBox = new(0, 0, 612, 792);

    // The spec limit is 14 400 units. Larger values are allowed up to this bound, beyond it the box is ignored.
    private const double MaxSide = 1_440_000;

    private PdfPage(PdfDictionary dictionary, PdfObject? resources, Rect mediaBox, Rect cropBox, int rotate, double userUnit)
    {
        UserUnit = userUnit;
        Dictionary = dictionary;
        Resources = resources;
        MediaBox = mediaBox;
        CropBox = cropBox;
        Rotate = rotate;
    }

    public PdfDictionary Dictionary { get; }

    /// <summary>The /Resources object (inherited if needed), still unresolved. Null if there is none.</summary>
    public PdfObject? Resources { get; }

    public Rect MediaBox { get; }

    /// <summary>The visible area: /CropBox clipped to /MediaBox, or the media box.</summary>
    public Rect CropBox { get; }

    /// <summary>Clockwise rotation in degrees: 0, 90, 180 or 270.</summary>
    public int Rotate { get; }

    /// <summary>Size of a user space unit in points (/UserUnit, PDF 1.6). 1 when missing or unusable.</summary>
    public double UserUnit { get; }

    /// <summary>Visible width and height in points, after rotation and /UserUnit.</summary>
    public (double Width, double Height) SizeInPoints =>
        Rotate is 90 or 270 ? (CropBox.Height * UserUnit, CropBox.Width * UserUnit) : (CropBox.Width * UserUnit, CropBox.Height * UserUnit);

    /// <summary>
    /// Pixel size with the longer side equal to <paramref name="longSide"/> and the other one in proportion, rounded up
    /// as <see cref="PixelsFor"/> does.
    /// </summary>
    public (int Width, int Height) PixelSize(int longSide)
    {
        var (w, h) = SizeInPoints;
        if (w >= h) return (longSide, PixelsFor(longSide * h / w));
        return (PixelsFor(longSide * w / h), longSide);
    }

    /// <summary>
    /// How much a size may go over a whole number of pixels and still round down, the same margin MuPDF uses. It absorbs
    /// floating point error, so that 132.0000001 pixels give 132 and not 133.
    /// </summary>
    internal const double PixelMargin = 0.001;

    /// <summary>
    /// Whole pixels that hold <paramref name="pixels"/>: rounded up, so that the last column or row is in the image even
    /// if it is only partly covered, as Poppler and MuPDF do. A size up to <see cref="PixelMargin"/> over a whole number
    /// rounds down. At least 1, and clamped so that a huge size reaches the pixel limit instead of overflowing.
    /// </summary>
    internal static int PixelsFor(double pixels) =>
        double.IsNaN(pixels) ? 1 : (int)Math.Clamp(Math.Ceiling(pixels - PixelMargin), 1, int.MaxValue);

    internal static PdfPage Create(PdfFile file, PdfDictionary page, PageTree.Inherited inherited)
    {
        var here = inherited.With(page);
        var media = ReadBox(file, here.MediaBox) ?? DefaultMediaBox;
        var crop = ReadBox(file, here.CropBox) is { } c ? Intersect(c, media) ?? media : media;
        double unit = page.GetNumber(file, "UserUnit") is double u && double.IsFinite(u) && u > 0 && u <= 75_000 ? u : 1;
        return new PdfPage(page, here.Resources, media, crop, NormalizeRotation(file.Resolve(here.Rotate)), unit);
    }

    /// <summary>A rectangle array, normalized. Null if it is missing, has bad numbers or no area.</summary>
    internal static Rect? ReadBox(PdfFile file, PdfObject? raw)
    {
        if (file.Resolve(raw) is not PdfArray a || a.Count < 4) return null;
        Span<double> v = stackalloc double[4];
        for (int i = 0; i < 4; i++)
        {
            double? n = file.Resolve(a[i]) switch { PdfInteger x => x.Value, PdfReal x => x.Value, _ => null };
            if (n is not double d || !double.IsFinite(d) || Math.Abs(d) > MaxSide) return null;
            v[i] = d;
        }
        var r = Rect.Normalized(v[0], v[1], v[2], v[3]);
        return r.Width > 0 && r.Height > 0 ? r : null;
    }

    private static Rect? Intersect(Rect a, Rect b)
    {
        var r = new Rect(Math.Max(a.X0, b.X0), Math.Max(a.Y0, b.Y0), Math.Min(a.X1, b.X1), Math.Min(a.Y1, b.Y1));
        return r.Width > 0 && r.Height > 0 ? r : null;
    }

    /// <summary>Multiples of 90, negative ones included. Anything else counts as 0, like pdf.js.</summary>
    internal static int NormalizeRotation(PdfObject rotate)
    {
        long value = rotate switch
        {
            PdfInteger i => i.Value,
            PdfReal x when double.IsFinite(x.Value) && x.Value == Math.Floor(x.Value) && Math.Abs(x.Value) < 1e9 => (long)x.Value,
            _ => 0,
        };
        if (value % 90 != 0) return 0;
        return (int)(((value % 360) + 360) % 360);
    }
}
