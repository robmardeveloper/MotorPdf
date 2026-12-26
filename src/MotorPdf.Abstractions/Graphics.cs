namespace MotorPdf;

// Contracts implemented by Graphics: colour spaces, functions, shadings and the rasterizer.
// Core's interpreter keeps the graphics state and calls the page device with fully resolved arguments.

/// <summary>Type 0, 2, 3 and 4 functions. Also used by Core for transfer functions in soft masks.</summary>
internal interface IPdfFunction
{
    int Inputs { get; }
    int Outputs { get; }

    /// <summary>Evaluates with clipping to Domain and Range. Never throws: bad input gives zeros.</summary>
    void Evaluate(ReadOnlySpan<double> input, Span<double> output);
}

internal interface IColorSpace
{
    /// <summary>Name for logs: DeviceRGB, ICCBased, Separation...</summary>
    string Name { get; }

    int Components { get; }

    /// <summary>Initial colour when the space is selected (cs/CS), for example black or tint 1.</summary>
    ReadOnlySpan<double> InitialColor { get; }

    /// <summary>Default /Decode range for images, two values per component.</summary>
    ReadOnlySpan<double> DefaultDecode(int bitsPerComponent);

    /// <summary>Converts one colour to sRGB, each channel 0..1.</summary>
    void ToRgb(ReadOnlySpan<double> components, Span<double> rgb);

    /// <summary>
    /// The underlying space: the base of Indexed, the base of an uncoloured Pattern ([/Pattern /DeviceRGB]),
    /// and the alternate space of Separation and DeviceN. Null for the rest.
    /// For a Pattern, Core builds <see cref="TilingPaint.UncolouredPaint"/> with this space.
    /// </summary>
    IColorSpace? BaseSpace { get; }

    /// <summary>Pattern only: true. Then the colour is a <see cref="Paint"/> chosen by Core with scn.</summary>
    bool IsPattern { get; }

    /// <summary>
    /// The same space converting with the given rendering intent (8.6.5.8). Only ICC profiles with a table per intent
    /// make a difference, and spaces built on them (Indexed, Separation, DeviceN, Pattern). The rest return themselves.
    /// The same intent always gives the same instance, so caches keyed by space keep working.
    /// </summary>
    IColorSpace ForIntent(RenderingIntent intent) => this;

    /// <summary>
    /// The same space converting with black point compensation on or off, for /UseBlackPtComp in an ExtGState
    /// (8.6.5.9). Only ICC profiles make a difference, and spaces built on them. The rest return themselves, and so
    /// does a space already converting that way. The same choice always gives the same instance.
    /// </summary>
    IColorSpace ForBlackPoint(bool on) => this;
}

/// <summary>Rendering intents (8.6.5.8), numbered as in ICC profiles. PDF uses RelativeColorimetric by default.</summary>
internal enum RenderingIntent : byte { Perceptual, RelativeColorimetric, Saturation, AbsoluteColorimetric }

internal interface IShading
{
    /// <summary>ShadingType 1 to 7.</summary>
    int Type { get; }

    IColorSpace ColorSpace { get; }

    /// <summary>/BBox in shading space, if any.</summary>
    Rect? BoundingBox { get; }

    /// <summary>/Background, used only when painted as a pattern fill, not with sh.</summary>
    double[]? Background { get; }
}

/// <summary>
/// What DeviceGray, DeviceRGB and DeviceCMYK stand for where they are nested in another space. Null keeps the plain
/// device space. Compared by value, so the spaces given must be the cached ones Core already uses.
/// </summary>
internal sealed record DeviceSpaces(IColorSpace? Gray, IColorSpace? Rgb, IColorSpace? Cmyk)
{
    public bool IsPlain => Gray is null && Rgb is null && Cmyk is null;
}

internal interface IGraphicsFactory
{
    /// <summary>From a name (/DeviceRGB) or an array ([/ICCBased 5 0 R]). Unknown spaces fall back by component count.</summary>
    IColorSpace CreateColorSpace(PdfObject spaceObject, IPdfResolver resolver);

    /// <summary>
    /// As <see cref="CreateColorSpace(PdfObject, IPdfResolver)"/>, but a device space nested in the one built (the
    /// base of Indexed, the alternate of Separation and DeviceN, the space under a Pattern) is replaced by
    /// <paramref name="devices"/>: the page's Default spaces (8.6.5.6) or the DeviceCMYK of the output intent (14.11.5).
    /// A space named alone is not replaced: Core does that itself.
    /// </summary>
    IColorSpace CreateColorSpace(PdfObject spaceObject, IPdfResolver resolver, DeviceSpaces devices) => CreateColorSpace(spaceObject, resolver);

    /// <summary>
    /// DeviceCMYK for a document or page with an output intent (14.11.5): it is DeviceCMYK in every way (overprint,
    /// CMYK groups) but goes to RGB through <paramref name="profile"/>, the intent's /DestOutputProfile. When the
    /// profile cannot be read or is not a CMYK one, plain DeviceCMYK. Core asks for it only when no DefaultCMYK applies.
    /// </summary>
    IColorSpace CreateDeviceCmyk(PdfStream profile, IPdfResolver resolver) => CreateColorSpace(PdfName.Get("DeviceCMYK"), resolver);

    /// <summary>
    /// DeviceGray for a PDF/X document: the gray is the black ink of <paramref name="outputCmyk"/>, the DeviceCMYK that
    /// <see cref="CreateDeviceCmyk"/> gave. Null when the graphics part does not do it: Core then keeps plain DeviceGray.
    /// </summary>
    IColorSpace? CreateGrayAsBlack(IColorSpace outputCmyk) => null;

    IPdfFunction CreateFunction(PdfObject functionObject, IPdfResolver resolver);

    /// <summary>
    /// <paramref name="colorSpace"/>, when given, is used instead of the shading's own /ColorSpace. Core passes the
    /// page's DefaultGray, DefaultRGB or DefaultCMYK when the shading names a device space (8.6.5.6), already checked
    /// to have the same number of components, or the DeviceCMYK of the output intent (see <see cref="CreateDeviceCmyk"/>).
    /// </summary>
    IShading CreateShading(PdfObject shadingObject, IPdfResolver resolver, IColorSpace? colorSpace = null);

    /// <summary>A new page bitmap, white or transparent, <paramref name="width"/> x <paramref name="height"/> pixels.</summary>
    IPageDevice CreatePage(int width, int height, bool transparentBackground);
}

internal enum FillRule : byte { NonZero, EvenOdd }

internal enum LineCap : byte { Butt, Round, Square }

internal enum LineJoin : byte { Miter, Round, Bevel }

internal enum BlendMode : byte
{
    Normal, Multiply, Screen, Overlay, Darken, Lighten, ColorDodge, ColorBurn,
    HardLight, SoftLight, Difference, Exclusion, Hue, Saturation, Color, Luminosity,
}

/// <summary>How to stroke a path. <c>Adjust</c> is SA: strokes are fitted to the pixel grid so that thin lines keep an even width (10.7.5).</summary>
internal sealed record StrokeStyle(
    double LineWidth,
    LineCap Cap,
    LineJoin Join,
    double MiterLimit,
    double[] DashArray,
    double DashPhase,
    bool Adjust = false);

/// <summary>What to paint with.</summary>
internal abstract record Paint;

/// <summary>A colour in the given space. Core keeps components unconverted so overprint and Separation can be added later.</summary>
internal sealed record SolidPaint(IColorSpace Space, double[] Components) : Paint;

/// <summary>Shading pattern (PatternType 2). <see cref="PatternMatrix"/> maps pattern space to device space.</summary>
internal sealed record ShadingPaint(IShading Shading, Matrix PatternMatrix) : Paint;

/// <summary>
/// Tiling pattern (PatternType 1). The device draws one cell by calling <see cref="DrawCell"/> on a device it creates,
/// then repeats it. For uncoloured patterns (PaintType 2) <see cref="UncolouredPaint"/> is the colour to use.
/// </summary>
internal sealed record TilingPaint(
    Rect CellBox,
    double XStep,
    double YStep,
    Matrix PatternMatrix,
    Action<IPageDevice, Matrix> DrawCell,
    SolidPaint? UncolouredPaint) : Paint;

/// <summary>
/// Device colour controls from the ExtGState for one painting operation (ISO 32000-2, 8.6.7 and 10.5).
/// <paramref name="Overprint"/> is OP for strokes and op for fills, <paramref name="OverprintMode"/> is OPM, and
/// <paramref name="Transfer"/> holds 1 or 4 functions from TR2 or TR, or null for Identity or Default.
/// <paramref name="DeviceCmyk"/> is true when the current colour was chosen as DeviceCMYK (k, K, cs), also when the
/// page's DefaultCMYK replaced it: overprint mode 1 still applies then (8.6.7, and NOTE 4 of 8.6.5.7 in PDF 2.0).
/// An ICCBased CMYK colour chosen as such is not DeviceCMYK and mode 1 does not apply to it.
/// </summary>
internal sealed record DeviceColour(bool Overprint, int OverprintMode, IPdfFunction[]? Transfer, bool DeviceCmyk = false);

/// <summary>
/// Constant alpha (CA/ca), blend mode (BM) and alpha source flag (AIS) that apply to one painting operation.
/// With <paramref name="AlphaIsShape"/> true, the constant alpha and the soft mask are shape, not opacity.
/// <paramref name="Colour"/> carries overprint and transfer functions, or null when none apply.
/// </summary>
internal readonly record struct Compositing(double Alpha, BlendMode Blend, bool AlphaIsShape = false, DeviceColour? Colour = null)
{
    public static readonly Compositing Normal = new(1, BlendMode.Normal);
}

internal enum SoftMaskKind : byte { Alpha, Luminosity }

/// <summary>
/// Soft mask from an ExtGState /SMask. The device renders the group with <see cref="DrawGroup"/>
/// into an offscreen buffer, builds the mask from it and applies it until the next <see cref="IPageDevice.RestoreState"/>.
/// </summary>
internal sealed record SoftMask(
    SoftMaskKind Kind,
    Rect GroupBox,
    Matrix GroupMatrix,
    IColorSpace? GroupColorSpace,
    double[]? Backdrop,
    IPdfFunction? Transfer,
    Action<IPageDevice> DrawGroup);

internal sealed record TransparencyGroup(
    Rect BoundingBox,
    Matrix Ctm,
    IColorSpace? ColorSpace,
    bool Isolated,
    bool Knockout,
    Compositing Compositing,
    SoftMask? Mask);

/// <summary>An image ready to draw: samples plus what is needed to turn them into colour.</summary>
internal sealed record ImageToDraw(
    DecodedImage Image,
    IColorSpace? Space,          // null for stencil masks (ImageMask true)
    double[]? Decode,            // /Decode, or null for the default
    bool Interpolate,
    SolidPaint? StencilPaint,    // stencil masks only: the current fill paint
    DecodedImage? SoftMask,      // /SMask image, 1 component
    DecodedImage? StencilMask,   // /Mask as an image (1 bit)
    int[]? ColorKeyMask,         // /Mask as an array of ranges
    double[]? SoftMaskDecode = null,    // the /SMask image's own /Decode, or null for [0 1]
    double[]? StencilMaskDecode = null, // the /Mask image's own /Decode, or null for [0 1]
    double[]? SoftMaskMatte = null,     // the /SMask image's /Matte, one value per component of Space, or null
    Paint? StencilPattern = null,       // stencil masks filled with a pattern (shading or coloured tiling): that paint
    bool InGlyph = false);              // drawn by a Type3 glyph procedure

/// <summary>
/// The page bitmap. Core calls it in drawing order. All coordinates are device pixels:
/// Core has already applied the CTM and the page-to-pixel matrix, except where a matrix is passed.
/// </summary>
internal interface IPageDevice
{
    int Width { get; }
    int Height { get; }

    /// <summary>q and Q. The device saves and restores its clip and soft mask.</summary>
    void SaveState();
    void RestoreState();

    void FillPath(PdfPath devicePath, FillRule rule, Paint paint, Compositing compositing, SoftMask? mask);

    /// <summary>The path is in user space and <paramref name="ctm"/> maps it to device pixels, so that line width and dashes are right.</summary>
    void StrokePath(PdfPath userPath, Matrix ctm, StrokeStyle style, Paint paint, Compositing compositing, SoftMask? mask);

    /// <summary>Intersects the current clip with the path (W and W*, and text clipping modes).</summary>
    void Clip(PdfPath devicePath, FillRule rule);

    /// <summary>The image unit square is mapped to device pixels by <paramref name="imageMatrix"/>.</summary>
    void DrawImage(ImageToDraw image, Matrix imageMatrix, Compositing compositing, SoftMask? mask);

    /// <summary>The sh operator: fills the current clip with the shading. <paramref name="ctm"/> maps shading space to device pixels.</summary>
    void FillShading(IShading shading, Matrix ctm, Compositing compositing, SoftMask? mask);

    void BeginGroup(TransparencyGroup group);
    void EndGroup();

    /// <summary>Final pixels, RGBA 8 bits, not premultiplied, top row first.</summary>
    byte[] GetRgba();
}
