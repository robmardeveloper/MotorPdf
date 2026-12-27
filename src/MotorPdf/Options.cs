using System.Security.Cryptography.X509Certificates;

namespace MotorPdf;

/// <summary>How to open a document.</summary>
public sealed record PdfOpenOptions
{
    /// <summary>
    /// The user or the owner password of an encrypted file, or null. Without it the empty password is tried, which opens
    /// most encrypted files. A wrong password still falls back to the empty one. It is the password of the PDF: the
    /// password of a private key file goes in <see cref="PrivateKeyPassword"/>.
    /// </summary>
    public string? Password { get; init; }

    /// <summary>
    /// For files encrypted for certificates (ISO 32000-2, 7.6.5): a certificate the file was encrypted for, with its
    /// private key, or null. RSA keys, elliptic curve keys on P-256, P-384 and P-521, and X25519 and X448 keys, whose
    /// private key goes in <see cref="PrivateKeyPem"/> or <see cref="PrivateKeyPkcs8"/>. The engine does not dispose it.
    /// </summary>
    public X509Certificate2? Certificate { get; init; }

    /// <summary>
    /// The private key of <see cref="Certificate"/> in unencrypted PKCS#8 (DER), or null to use the key inside the
    /// certificate. Needed for X25519 and X448 keys, which .NET cannot keep in a certificate. It must be the key of
    /// that certificate, or the file does not open. The engine only reads the array and clears its own copies of the
    /// key once the file is open. A key in a PEM file goes in <see cref="PrivateKeyPem"/>.
    /// </summary>
    public byte[]? PrivateKeyPkcs8 { get; init; }

    /// <summary>
    /// The private key of <see cref="Certificate"/> as the text of a PEM file, or null. It takes PRIVATE KEY (PKCS#8),
    /// ENCRYPTED PRIVATE KEY (PKCS#8 encrypted with <see cref="PrivateKeyPassword"/>), RSA PRIVATE KEY and
    /// EC PRIVATE KEY. Give it or <see cref="PrivateKeyPkcs8"/>, not both. It is read when the document is opened, only
    /// if <see cref="Certificate"/> is set, and a key that cannot be read throws <see cref="PdfEncryptionException"/>.
    /// The engine clears its copies of the key once the file is open.
    /// <code>
    /// var options = new PdfOpenOptions
    /// {
    ///     Certificate = certificate,
    ///     PrivateKeyPem = File.ReadAllText("key.pem"),
    ///     PrivateKeyPassword = "the password of the key file",
    /// };
    /// </code>
    /// </summary>
    public string? PrivateKeyPem { get; init; }

    /// <summary>
    /// The password of an ENCRYPTED PRIVATE KEY in <see cref="PrivateKeyPem"/>, or null. It only decrypts the key file:
    /// the password of the PDF goes in <see cref="Password"/>. RSA and elliptic curve keys open with every scheme .NET
    /// knows. X25519 and X448 keys open with PBES2, PBKDF2 (HMAC-SHA-1, SHA-256, SHA-384 or SHA-512) and AES-CBC,
    /// which is what OpenSSL writes by default.
    /// </summary>
    public string? PrivateKeyPassword { get; init; }

    /// <summary>Limits against files that would use too much memory or time, or null for <see cref="DecodeLimits.Default"/>.</summary>
    public DecodeLimits? Limits { get; init; }

    /// <summary>
    /// A font to draw the Chinese, Japanese and Korean fonts a file leaves out, or null. Without it those fonts stay
    /// undrawn, and their text can still be extracted. It is the path of Noto Sans CJK (SIL Open Font License), as the
    /// collection NotoSansCJK.ttc or a folder of its single faces (NotoSansCJKjp-Regular.otf and so on). The font is not
    /// part of the engine: it is a download of about 95 MB. Each face read is kept for the life of the process.
    /// </summary>
    public string? CjkFontPath { get; init; }
}

/// <summary>How to draw a page: its size in pixels and its background.</summary>
/// <summary>What a page is drawn for: the screen or paper. See <see cref="RenderOptions.Usage"/>.</summary>
public enum RenderUsage
{
    /// <summary>As a viewer shows it on screen.</summary>
    View,

    /// <summary>As it prints.</summary>
    Print,
}

/// <summary>When to show overprint as a printer would. See <see cref="RenderOptions.SimulateOverprint"/>.</summary>
public enum OverprintSimulation
{
    /// <summary>
    /// On when the document is meant for print: its catalog has an output intent of subtype GTS_PDFX (14.11.5), as
    /// PDF/X asks. Off otherwise. Neither the document information nor the XMP metadata are looked at.
    /// </summary>
    Auto,

    /// <summary>Always on: a colour painted with overprint leaves the inks it does not paint as they were.</summary>
    On,

    /// <summary>Always off: a colour painted with overprint covers what is under it, as most viewers show it.</summary>
    Off,
}

/// <summary>How to draw a page.</summary>
public sealed record RenderOptions
{
    /// <summary>The options used when none are given: 72 pixels per inch on a white background.</summary>
    public static RenderOptions Default { get; } = new();

    /// <summary>
    /// Pixels per point. 1 gives 72 pixels per inch, 2 gives 144, and so on. Ignored when <see cref="LongSide"/> is set.
    /// The default is 1.
    /// </summary>
    public double Scale { get; init; } = 1;

    /// <summary>
    /// When set, the longer side of the image has this many pixels and the other side keeps the page proportions.
    /// </summary>
    /// <remarks>
    /// With <see cref="Scale"/> or with this, a side that does not come out a whole number of pixels is rounded up, so
    /// that the edge of the page is in the image: 132.4 pixels give 133. A size up to a thousandth of a pixel over a
    /// whole number rounds down, which absorbs floating point error: 132.001 gives 132 and 132.0011 gives 133. MuPDF uses
    /// the same margin.
    /// </remarks>
    public int? LongSide { get; init; }

    /// <summary>
    /// False (the default) draws the page on white. True starts from transparent pixels, so that the parts of the page
    /// that nothing draws on stay transparent.
    /// </summary>
    public bool TransparentBackground { get; init; }

    /// <summary>
    /// Whether to show overprint as a printer would (ISO 32000-1, 8.6.7), as the overprint preview of other viewers
    /// does. The default, <see cref="OverprintSimulation.Auto"/>, shows it for PDF/X files only.
    /// </summary>
    public OverprintSimulation SimulateOverprint { get; init; }

    /// <summary>
    /// Converts colours with an ICC profile (embedded, or the output intent of a PDF/X file) using black point
    /// compensation, as Ghostscript and MuPDF do by default: the darkest colour a printing profile makes shows as black
    /// instead of dark gray. On by default. An ExtGState with /UseBlackPtComp /ON or /OFF overrides it for what it
    /// paints (8.6.5.9).
    /// </summary>
    public bool BlackPointCompensation { get; init; } = true;

    /// <summary>
    /// True (the default) smooths the edges of what is painted. With false each pixel is painted whole or not at all, as
    /// a RIP does, which is useful to compare with print test suites such as Ghent: shapes that meet edge to edge show
    /// no hairline seam between them. Reaches fills, strokes, text, clips, soft masks and the edges of images.
    /// </summary>
    public bool Antialiasing { get; init; } = true;

    /// <summary>
    /// Whether the page is drawn as a viewer shows it on screen (<see cref="RenderUsage.View"/>, the default) or as it
    /// prints (<see cref="RenderUsage.Print"/>). With Print, annotations are drawn only if they have the Print flag
    /// (and are not Hidden, while NoView no longer hides them), layers follow the /AS entries of the Print event, which
    /// set each listed layer by its /Usage /Print /PrintState, instead of those of the View event, which use /Usage
    /// /View /ViewState, and a Watermark annotation is moved by its /FixedPrint matrix and offsets. Text extraction
    /// always follows View.
    /// </summary>
    public RenderUsage Usage { get; init; } = RenderUsage.View;

    internal PixelSize PixelSizeFor(PageSize points)
    {
        double w = points.Width, h = points.Height;
        if (LongSide is int longSide)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(longSide, 1, nameof(LongSide));
            return w >= h
                ? new PixelSize(longSide, Proportional(longSide * h / w))
                : new PixelSize(Proportional(longSide * w / h), longSide);
        }
        if (!double.IsFinite(Scale) || Scale <= 0)
#pragma warning disable CA2208 // the wrong value is the Scale option, so that is the name to report, and callers catch this type
            throw new ArgumentOutOfRangeException(nameof(Scale), Scale, "the scale must be a positive number");
#pragma warning restore CA2208
        return new PixelSize(Proportional(w * Scale), Proportional(h * Scale));
    }

    /// <summary>
    /// The scale the page is drawn at: <see cref="Scale"/>, or with <see cref="LongSide"/> the one that makes the longer
    /// side exactly that many pixels. Both sides take it, so a side rounded up by <see cref="PixelSizeFor"/> ends in a
    /// partly covered column or row instead of stretching the page. Call it after PixelSizeFor, which checks the options.
    /// </summary>
    internal double PixelsPerPoint(PageSize points) =>
        LongSide is int longSide ? longSide / Math.Max(points.Width, points.Height) : Scale;

    /// <summary>Rounded up with a margin of a thousandth of a pixel, at least 1, and clamped (see PdfPage.PixelsFor).</summary>
    private static int Proportional(double pixels) => Core.PdfPage.PixelsFor(pixels);
}

/// <summary>The size of a page in points (1/72 inch), as it is shown.</summary>
/// <param name="Width">The width in points.</param>
/// <param name="Height">The height in points.</param>
public readonly record struct PageSize(double Width, double Height);

/// <summary>The size of a rendered image in pixels.</summary>
/// <param name="Width">The width in pixels.</param>
/// <param name="Height">The height in pixels.</param>
public readonly record struct PixelSize(int Width, int Height)
{
    /// <summary>The bytes the RGBA pixels take: 4 per pixel.</summary>
    public long ByteCount => 4L * Width * Height;
}

/// <summary>A page drawn as pixels.</summary>
public sealed class RenderedPage
{
    internal RenderedPage(int width, int height, byte[] rgba)
    {
        Width = width;
        Height = height;
        Rgba = rgba;
    }

    /// <summary>The width in pixels.</summary>
    public int Width { get; }

    /// <summary>The height in pixels.</summary>
    public int Height { get; }

    /// <summary>
    /// The pixels, row by row from the top, 4 bytes each: red, green, blue and alpha, from 0 to 255.
    /// The colour is not multiplied by alpha. The length is <see cref="Width"/> * <see cref="Height"/> * 4.
    /// </summary>
    public byte[] Rgba { get; }
}
