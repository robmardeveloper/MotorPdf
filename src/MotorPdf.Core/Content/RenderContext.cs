namespace MotorPdf.Core.Content;

/// <summary>
/// What every interpreter drawing one page shares: the file, the parts, the operator budget, the nesting depth
/// and the caches. Forms, patterns, soft masks and Type3 glyphs run in nested interpreters with the same context.
/// A context belongs to one page and one thread. Only <see cref="Caches"/> is shared with other pages.
/// </summary>
internal sealed class RenderContext(PdfFile file, EngineParts parts, DocumentCaches? caches = null)
{
    public PdfFile File { get; } = file;
    public EngineParts Parts { get; } = parts;

    /// <summary>Fonts and decoded images of the document, kept between pages. A page drawn alone gets its own.</summary>
    public DocumentCaches Caches { get; } = caches ?? new DocumentCaches();
    public DecodeLimits Limits => File.Limits;

    /// <summary>Operators run so far on this page, against <see cref="DecodeLimits.MaxOperatorsPerPage"/>.</summary>
    public long Operators;

    /// <summary>Content streams running inside one another (forms, patterns, masks, Type3 glyphs).</summary>
    public int Depth;

    /// <summary>Operators skipped because they failed, for diagnostics.</summary>
    public int Errors;

    /// <summary>Set when the operator budget runs out: the page keeps what was drawn so far.</summary>
    public bool Stopped;

    /// <summary>
    /// Set when the page is read for its text instead of drawn. Text shows its glyphs here and draws nothing,
    /// and images and shadings are skipped.
    /// </summary>
    public TextCollector? Text { get; init; }

    /// <summary>Form streams being run now. A form that draws itself is skipped.</summary>
    public HashSet<PdfStream> ActiveStreams { get; } = new(ReferenceEqualityComparer.Instance);

    /// <summary>The page's /Resources: where a Type3 font without its own /Resources looks first (9.6.4).</summary>
    public PdfDictionary? PageResources { get; init; }

    /// <summary>True when the page is drawn as it prints, false for the screen. Text is always read as on screen.</summary>
    public bool Print { get; init; }

    /// <summary>Layer visibility of the document's default configuration for screen or print, read on first use.</summary>
    public OptionalContent OptionalContent => _optionalContent ??= OptionalContent.Read(File, Print);
    private OptionalContent? _optionalContent;

    private readonly Dictionary<string, IColorSpace> _deviceSpaces = [];

    public int MaxDepth => Math.Min(Limits.MaxNestingDepth, 32);

    /// <summary>A font from its dictionary, built once per document. Null when the font factory fails: its text is skipped.</summary>
    public IPdfFont? GetFont(PdfDictionary fontDictionary)
    {
        if (Caches.TryGetFont(fontDictionary, out var cached)) return cached;
        IPdfFont? font;
        try
        {
            font = Parts.Fonts.Create(fontDictionary, File);
        }
        catch (Exception ex) when (ContentInterpreter.IsRecoverable(ex))
        {
            Errors++;
            font = null;
        }
        return Caches.AddFont(fontDictionary, font);
    }

    /// <summary>The dictionary of the page being drawn, for its own /OutputIntents. Null when unknown.</summary>
    public PdfDictionary? Page { get; init; }

    /// <summary>Soft masks being drawn now. Their gray stays plain DeviceGray (see <see cref="DeviceSpace"/>).</summary>
    public int SoftMasks;

    private IColorSpace? _grayAsBlack;

    /// <summary>
    /// DeviceGray, DeviceRGB, DeviceCMYK or Pattern by name, built once. When the page is drawn and the page or the
    /// document has an output intent with a CMYK profile, DeviceCMYK goes to RGB through that profile (14.11.5).
    /// In a PDF/X document DeviceGray is then the black ink of that profile (ISO 15930), except inside soft masks,
    /// whose gray is a mask value and not a colour to print.
    /// </summary>
    public IColorSpace DeviceSpace(string name)
    {
        if (name == "DeviceGray" && Text is null && SoftMasks == 0)
            return _grayAsBlack ??= (Caches.IsPdfX(File) ? Parts.Graphics.CreateGrayAsBlack(DeviceSpace("DeviceCMYK")) : null)
                ?? PlainDeviceSpace(name);
        if (!_deviceSpaces.TryGetValue(name, out var space))
        {
            space = PlainDeviceSpace(name);
            if (name == "DeviceCMYK" && Text is null) space = OutputCmyk(space);
            _deviceSpaces[name] = space;
        }
        return space;
    }

    /// <summary>The device space by name without an output intent.</summary>
    public IColorSpace PlainDeviceSpace(string name) => Parts.Graphics.CreateColorSpace(PdfName.Get(name), File);

    /// <summary>The page's output intent if it has a usable one, else the document's, else <paramref name="plain"/>.</summary>
    private IColorSpace OutputCmyk(IColorSpace plain)
    {
        foreach (var profile in (ReadOnlySpan<PdfStream?>)[OutputIntent.Profile(File, Page), Caches.OutputProfile(File)])
        {
            if (profile is null) continue;
            var space = Parts.Graphics.CreateDeviceCmyk(profile, File);
            if (!ReferenceEquals(space, plain)) return space;
        }
        return plain;
    }
}
