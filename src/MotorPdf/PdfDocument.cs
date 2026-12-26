using MotorPdf.Codecs.Filters;
using MotorPdf.Codecs.Fonts;
using MotorPdf.Codecs.Images.Ccitt;
using MotorPdf.Codecs.Images.Dct;
using MotorPdf.Codecs.Images.Jbig2;
using MotorPdf.Codecs.Images.Jpx;
using MotorPdf.Core;
using MotorPdf.Core.Content;
using MotorPdf.Core.Security;
using MotorPdf.Graphics;
using System.Security.Cryptography;

namespace MotorPdf;

/// <summary>
/// An open PDF document: how many pages it has, how big each one is, and each page drawn as RGBA pixels.
/// </summary>
/// <remarks>
/// <para>
/// Page numbers start at 0. Damaged files are repaired when they are opened, and broken drawing operators are skipped,
/// so most damaged files still give pages. A file with nothing usable opens with no pages.
/// </para>
/// <para>
/// Threads: every member can be called from several threads at the same time, and pages of one document can be drawn in
/// parallel. Fonts and decoded images are read once and shared by every page of the document.
/// </para>
/// </remarks>
/// <example>
/// <code>
/// var document = PdfDocument.Open("file.pdf");
/// var page = document.RenderPage(0, new RenderOptions { Scale = 2 });
/// // page.Rgba holds page.Width * page.Height pixels, 4 bytes each
/// </code>
/// </example>
public sealed class PdfDocument
{
    private readonly ParsedDocument _document;
    private readonly DecodeLimits _limits;

    // Read on the first text extraction that needs it. A cancelled read is not kept, so the next call tries again.
    // The second one also reads /E, and is read only when a call asks for the expansions.
    private readonly Lazy<StructureTree> _structure;
    private readonly Lazy<StructureTree> _expandedStructure;

    // Whether the catalog has a PDF/X output intent, which turns overprint simulation on under OverprintSimulation.Auto.
    private readonly Lazy<bool> _pdfX;

    /// <summary>Below this share of a page's glyphs in the structure tree, <see cref="TextOrder.Auto"/> keeps the content order.</summary>
    private const double TrustedCoverage = 0.5;

    private PdfDocument(ParsedDocument document, DecodeLimits limits)
    {
        _document = document;
        _limits = limits;
        _pdfX = new Lazy<bool>(() => OutputIntent.IsPdfX(document.File), LazyThreadSafetyMode.PublicationOnly);
        _structure = new Lazy<StructureTree>(
            () => StructureTree.Read(document.File, limits.MaxStructureElements, bytes => Encodings.DecodeTextString(bytes.Span),
                limits.Cancellation),
            LazyThreadSafetyMode.PublicationOnly);
        _expandedStructure = new Lazy<StructureTree>(
            () => StructureTree.Read(document.File, limits.MaxStructureElements, bytes => Encodings.DecodeTextString(bytes.Span),
                limits.Cancellation, expandAbbreviations: true),
            LazyThreadSafetyMode.PublicationOnly);
    }

    /// <summary>Opens a PDF file from disk.</summary>
    /// <param name="path">The path of the file.</param>
    /// <param name="options">The password and the limits, or null for no password and the default limits.</param>
    /// <param name="cancellationToken">Stops opening a very large or very damaged file.</param>
    /// <exception cref="PdfEncryptionException">The file is encrypted and the password, or the certificate and its key, do not open it, or the key in PrivateKeyPem cannot be read.</exception>
    /// <exception cref="ArgumentException">The options give both PrivateKeyPem and PrivateKeyPkcs8.</exception>
    /// <exception cref="PdfLimitException">The file goes beyond one of the limits.</exception>
    /// <exception cref="PdfFormatException">The file does not have a PDF structure that can be read.</exception>
    /// <exception cref="OperationCanceledException">The token was cancelled.</exception>
    /// <exception cref="IOException">The file cannot be read.</exception>
    public static PdfDocument Open(string path, PdfOpenOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(path);
        return Open(File.ReadAllBytes(path), options, cancellationToken);
    }

    /// <summary>Opens a PDF read from a stream. The whole stream is read into memory first, from its current position.</summary>
    /// <param name="stream">The stream. It is read to the end and left open.</param>
    /// <param name="options">The password and the limits, or null for no password and the default limits.</param>
    /// <param name="cancellationToken">Stops reading or opening.</param>
    /// <exception cref="PdfEncryptionException">The file is encrypted and the password, or the certificate and its key, do not open it, or the key in PrivateKeyPem cannot be read.</exception>
    /// <exception cref="ArgumentException">The options give both PrivateKeyPem and PrivateKeyPkcs8.</exception>
    /// <exception cref="PdfLimitException">The file goes beyond one of the limits.</exception>
    /// <exception cref="PdfFormatException">The file does not have a PDF structure that can be read.</exception>
    /// <exception cref="OperationCanceledException">The token was cancelled.</exception>
    public static PdfDocument Open(Stream stream, PdfOpenOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var copy = new MemoryStream();
        stream.CopyTo(copy);
        cancellationToken.ThrowIfCancellationRequested();
        return Open(new ReadOnlyMemory<byte>(copy.GetBuffer(), 0, (int)copy.Length), options, cancellationToken);
    }

    /// <summary>Opens a PDF that is already in memory. The bytes are not copied: do not change them while the document is in use.</summary>
    /// <param name="data">The bytes of the file.</param>
    /// <param name="options">The password and the limits, or null for no password and the default limits.</param>
    /// <param name="cancellationToken">Stops opening a very large or very damaged file.</param>
    /// <exception cref="PdfEncryptionException">The file is encrypted and the password, or the certificate and its key, do not open it, or the key in PrivateKeyPem cannot be read.</exception>
    /// <exception cref="ArgumentException">The options give both PrivateKeyPem and PrivateKeyPkcs8.</exception>
    /// <exception cref="PdfLimitException">The file goes beyond one of the limits.</exception>
    /// <exception cref="PdfFormatException">The file does not have a PDF structure that can be read.</exception>
    /// <exception cref="OperationCanceledException">The token was cancelled.</exception>
    public static PdfDocument Open(ReadOnlyMemory<byte> data, PdfOpenOptions? options = null, CancellationToken cancellationToken = default)
    {
        var limits = options?.Limits ?? DecodeLimits.Default;
        var parts = new EngineParts
        {
            Filters = StandardFilters.All,
            ImageCodecs = [new DctCodec(), new CcittFaxCodec(), new JpxCodec(), new Jbig2Codec()],
            Fonts = new PdfFontFactory(),
            Graphics = new GraphicsFactory(limits) { BlackPointCompensation = true },
            Limits = limits,
            CjkFontPath = options?.CjkFontPath,
        };
        byte[]? fromPem = null;
        if (options is { Certificate: not null, PrivateKeyPem: { } pem })
        {
            if (options.PrivateKeyPkcs8 is not null)
                throw new ArgumentException("give PrivateKeyPem or PrivateKeyPkcs8, not both", nameof(options));
            fromPem = PrivateKeyPem.ToPkcs8(pem, options.PrivateKeyPassword);
        }
        try
        {
            return new PdfDocument(ParsedDocument.Open(data, parts, options?.Password, cancellationToken, options?.Certificate,
                fromPem ?? options?.PrivateKeyPkcs8), limits);
        }
        finally
        {
            if (fromPem is not null) CryptographicOperations.ZeroMemory(fromPem);
        }
    }

    /// <summary>The number of pages. Zero when the file has no usable page.</summary>
    public int PageCount => _document.Pages.Count;

    /// <summary>The visible size of a page in points (1/72 inch), as it is shown: after /Rotate and /UserUnit.</summary>
    /// <param name="pageIndex">The page, from 0 to <see cref="PageCount"/> - 1.</param>
    /// <exception cref="ArgumentOutOfRangeException">There is no such page.</exception>
    public PageSize GetPageSize(int pageIndex)
    {
        var (width, height) = Page(pageIndex).SizeInPoints;
        return new PageSize(width, height);
    }

    /// <summary>
    /// The size in pixels that <see cref="RenderPage(int, RenderOptions?, CancellationToken)"/> gives for these options,
    /// and with it the bytes a buffer needs (<see cref="PixelSize.ByteCount"/>). A side that is not a whole number of
    /// pixels is rounded up, with a margin of a thousandth of a pixel (see <see cref="RenderOptions.LongSide"/>).
    /// </summary>
    /// <param name="pageIndex">The page, from 0 to <see cref="PageCount"/> - 1.</param>
    /// <param name="options">The size options, or null for 72 pixels per inch.</param>
    /// <exception cref="ArgumentOutOfRangeException">There is no such page, or the options are out of range.</exception>
    public PixelSize GetPixelSize(int pageIndex, RenderOptions? options = null) =>
        (options ?? RenderOptions.Default).PixelSizeFor(GetPageSize(pageIndex));

    /// <summary>Draws a page into a new pixel buffer.</summary>
    /// <param name="pageIndex">The page, from 0 to <see cref="PageCount"/> - 1.</param>
    /// <param name="options">Size and background, or null for 72 pixels per inch on white.</param>
    /// <param name="cancellationToken">Stops drawing. The drawing loops check it every few thousand steps.</param>
    /// <returns>
    /// The pixels of the crop box of the page, from the top left corner, at the exact scale of the options. When a side
    /// is not a whole number of pixels it is rounded up (see <see cref="GetPixelSize"/>), so the last column or row is
    /// only partly covered by the page and the rest of it shows the background.
    /// </returns>
    /// <exception cref="ArgumentOutOfRangeException">There is no such page, or the options are out of range.</exception>
    /// <exception cref="PdfLimitException">The image would have more pixels than <see cref="DecodeLimits.MaxImagePixels"/>.</exception>
    /// <exception cref="OperationCanceledException">The token was cancelled.</exception>
    public RenderedPage RenderPage(int pageIndex, RenderOptions? options = null, CancellationToken cancellationToken = default)
    {
        var size = GetPixelSize(pageIndex, options);
        var rgba = Render(pageIndex, size, options ?? RenderOptions.Default, cancellationToken);
        return new RenderedPage(size.Width, size.Height, rgba);
    }

    /// <summary>
    /// Draws a page into a buffer the caller owns, for callers that reuse one buffer for many pages.
    /// Use <see cref="GetPixelSize"/> first to know how many bytes it needs.
    /// </summary>
    /// <param name="pageIndex">The page, from 0 to <see cref="PageCount"/> - 1.</param>
    /// <param name="options">Size and background, or null for 72 pixels per inch on white.</param>
    /// <param name="destination">
    /// Receives the pixels in the same layout as <see cref="RenderedPage.Rgba"/>. Bytes after the image are not touched.
    /// </param>
    /// <param name="cancellationToken">Stops drawing. The drawing loops check it every few thousand steps.</param>
    /// <returns>The size of the image written.</returns>
    /// <exception cref="ArgumentException"><paramref name="destination"/> is smaller than <see cref="PixelSize.ByteCount"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">There is no such page, or the options are out of range.</exception>
    /// <exception cref="PdfLimitException">The image would have more pixels than <see cref="DecodeLimits.MaxImagePixels"/>.</exception>
    /// <exception cref="OperationCanceledException">The token was cancelled.</exception>
    public PixelSize RenderPage(int pageIndex, RenderOptions? options, Span<byte> destination, CancellationToken cancellationToken = default)
    {
        var size = GetPixelSize(pageIndex, options);
        if (destination.Length < size.ByteCount)
            throw new ArgumentException($"the page needs {size.ByteCount} bytes and the buffer has {destination.Length}", nameof(destination));
        Render(pageIndex, size, options ?? RenderOptions.Default, cancellationToken).CopyTo(destination);
        return size;
    }

    /// <summary>Reads the text of a page, with where each character sits on it, in the order <see cref="TextOrder.Auto"/> chooses.</summary>
    /// <param name="pageIndex">The page, from 0 to <see cref="PageCount"/> - 1.</param>
    /// <param name="cancellationToken">Stops reading. The loops check it every few thousand steps.</param>
    /// <returns>The same as <see cref="ExtractText(int, TextExtractionOptions, CancellationToken)"/> with the default options.</returns>
    /// <exception cref="ArgumentOutOfRangeException">There is no such page.</exception>
    /// <exception cref="PdfLimitException">The page contents are bigger than <see cref="DecodeLimits.MaxDecodedStreamBytes"/>.</exception>
    /// <exception cref="OperationCanceledException">The token was cancelled.</exception>
    public PageText ExtractText(int pageIndex, CancellationToken cancellationToken = default) =>
        ExtractText(pageIndex, TextExtractionOptions.Default, cancellationToken);

    /// <summary>Reads the text of a page, with where each character sits on it.</summary>
    /// <param name="pageIndex">The page, from 0 to <see cref="PageCount"/> - 1.</param>
    /// <param name="options">The order of the text. Null means the defaults.</param>
    /// <param name="cancellationToken">Stops reading. The loops check it every few thousand steps.</param>
    /// <returns>
    /// The text in the order of <see cref="TextExtractionOptions.Order"/>, and every character with its box, font and
    /// size. <see cref="PageText.Order"/> says which order it is. The text of the fonts comes from their ToUnicode map,
    /// then from known glyph names, then from the character collections of CJK fonts. An /ActualText in marked content
    /// or in the structure tree replaces the text of what it marks, and the outermost one wins. With
    /// <see cref="TextExtractionOptions.ExpandAbbreviations"/>, an /E does the same, so that "Dr." comes as "Doctor".
    /// Lines follow the writing direction, turned or vertical. Text hidden by optional content and annotations is not included. Layers are
    /// read as on screen, as <see cref="RenderUsage.View"/> draws them: there is no print version of the text.
    /// Artifacts such as running heads and page numbers stay where the content shows them in content order, and go at
    /// the end of the page in structure order: <see cref="TextExtractionOptions.Artifacts"/> leaves them out.
    /// </returns>
    /// <exception cref="ArgumentOutOfRangeException">There is no such page.</exception>
    /// <exception cref="PdfLimitException">The page contents are bigger than <see cref="DecodeLimits.MaxDecodedStreamBytes"/>.</exception>
    /// <exception cref="OperationCanceledException">The token was cancelled.</exception>
    public PageText ExtractText(int pageIndex, TextExtractionOptions? options, CancellationToken cancellationToken = default)
    {
        var settings = options ?? TextExtractionOptions.Default;
        var order = settings.Order;
        var page = Page(pageIndex);
        cancellationToken.ThrowIfCancellationRequested();
        using var scope = DecodeLimits.UseCancellation(cancellationToken);
        var collector = new TextCollector(_limits.MaxTextCharactersPerPage, bytes => Encodings.DecodeTextString(bytes.Span))
        {
            ExpandAbbreviations = settings.ExpandAbbreviations,
        };
        var stats = PageRenderer.ExtractText(_document, page, collector, settings.Annotations);

        IReadOnlyList<TextGlyph> glyphs = collector.Glyphs;
        var used = TextOrder.Content;
        // A tagged page says where it is in the tree with /StructParents (14.7.5.4). Content order needs no tree at all,
        // but the ActualText of the tree still applies to it.
        var tree = settings.ExpandAbbreviations ? _expandedStructure.Value : _structure.Value;
        var structure = tree.For(page.Dictionary);
        if (structure is not null)
        {
            bool useTree = order switch
            {
                TextOrder.Structure => true,
                TextOrder.Auto => tree.Tagged && page.Dictionary.GetRaw("StructParents") is not null
                    && StructureText.Coverage(glyphs, collector.Areas, structure) >= TrustedCoverage,
                _ => false,
            };
            glyphs = StructureText.ReplaceActualText(glyphs, collector.Areas, structure);
            if (useTree)
            {
                glyphs = StructureText.Order(glyphs, structure, StructureText.AnnotationRanks(_document.File, page, structure));
                used = TextOrder.Structure;
            }
        }

        if (!settings.Artifacts) glyphs = WithoutArtifacts(glyphs, structure);
        var laid = TextLayout.Build(glyphs);
        var chars = new TextChar[laid.Chars.Count];
        for (int i = 0; i < chars.Length; i++)
        {
            var c = laid.Chars[i];
            chars[i] = new TextChar(c.Text, c.Index, new TextBounds(c.Box.Left, c.Box.Top, c.Box.Right, c.Box.Bottom), c.Size,
                c.Font, c.Invisible, c.Added);
        }

        return new PageText(laid.Text, chars, isComplete: !collector.Truncated && !stats.Stopped, used);
    }

    /// <summary>The glyphs that are not artifacts, marked so in the content or in the structure tree.</summary>
    private static List<TextGlyph> WithoutArtifacts(IReadOnlyList<TextGlyph> glyphs, PageStructure? structure)
    {
        var kept = new List<TextGlyph>(glyphs.Count);
        foreach (var g in glyphs)
            if (!(structure?.IsArtifact(g) ?? g.Artifact)) kept.Add(g);
        return kept;
    }

    private byte[] Render(int pageIndex, PixelSize size, RenderOptions options, CancellationToken cancellationToken)
    {
        if (size.Width * (long)size.Height > _limits.MaxImagePixels)
            throw new PdfLimitException($"a page of {size.Width}x{size.Height} pixels is bigger than MaxImagePixels");
        cancellationToken.ThrowIfCancellationRequested();
        var page = Page(pageIndex);
        // The parsed document is safe to share between threads. The token reaches every loop of this call through the
        // limits, on this thread only.
        using var scope = DecodeLimits.UseCancellation(cancellationToken);

        // Overprint, black point compensation and antialiasing are chosen per call, so such a page comes from a factory
        // made for it.
        bool overprint = options.SimulateOverprint switch
        {
            OverprintSimulation.On => true,
            OverprintSimulation.Off => false,
            _ => _pdfX.Value,
        };
        var graphics = overprint || !options.BlackPointCompensation || !options.Antialiasing
            ? new GraphicsFactory(_limits)
            {
                SimulateOverprint = overprint, BlackPointCompensation = options.BlackPointCompensation, Antialiasing = options.Antialiasing,
            }
            : _document.Parts.Graphics;
        var device = graphics.CreatePage(size.Width, size.Height, options.TransparentBackground);
        var parts = _document.Parts;
        if (!options.BlackPointCompensation)
        {
            parts = new EngineParts
            {
                Filters = parts.Filters, ImageCodecs = parts.ImageCodecs, Fonts = parts.Fonts, Graphics = graphics, Limits = parts.Limits,
            };
        }

        PageRenderer.Render(_document, page, device, parts, print: options.Usage == RenderUsage.Print,
            pixelsPerPoint: options.PixelsPerPoint(GetPageSize(pageIndex)));
        return device.GetRgba();
    }

    private PdfPage Page(int pageIndex)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(pageIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(pageIndex, PageCount);
        return _document.Pages[pageIndex];
    }
}
