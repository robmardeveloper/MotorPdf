using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;

namespace MotorPdf.Core;

/// <summary>
/// What every page of a document can reuse: its fonts with their glyph outlines and the codes form fields write with
/// them, and its images already decoded. Shared by all the pages drawn
/// from the document, from any thread.
/// </summary>
/// <remarks>
/// Fonts are kept for as long as the document: a document has few of them and they are slow to read. Images are kept
/// up to <see cref="ImageBudget"/> bytes of samples, dropping the one used longest ago, because a scanned document
/// would otherwise keep every page in memory. Inline images are not kept: they belong to one content stream.
/// Two threads that ask for the same new font or image at once may both build it. One of the two is kept and both
/// get that one.
/// </remarks>
internal sealed class DocumentCaches(long imageBudget = DocumentCaches.DefaultImageBudget)
{
    /// <summary>Bytes of image samples kept by default: 64 MiB.</summary>
    public const long DefaultImageBudget = 64L << 20;

    private readonly ConcurrentDictionary<PdfDictionary, IPdfFont?> _fonts = new(ReferenceEqualityComparer.Instance);
    private readonly ConcurrentDictionary<IPdfFont, GlyphCache> _glyphs = new(ReferenceEqualityComparer.Instance);
    private readonly ConcurrentDictionary<IPdfFont, IReadOnlyDictionary<string, byte[]>> _fieldCodes = new(ReferenceEqualityComparer.Instance);

    private readonly Lock _imageGate = new();
    private readonly Dictionary<ImageKey, LinkedListNode<KeptImage>> _images = [];
    private readonly LinkedList<KeptImage> _recent = new(); // the most recently used first
    private long _imageBytes;

    /// <summary>The most bytes of image samples kept at once.</summary>
    public long ImageBudget { get; } = imageBudget;

    /// <summary>Bytes of image samples kept now.</summary>
    public long ImageBytes
    {
        get
        {
            lock (_imageGate) return _imageBytes;
        }
    }

    private System.Runtime.CompilerServices.StrongBox<PdfStream?>? _outputProfile;

    /// <summary>The output intent profile of the catalog (see <see cref="OutputIntent"/>), read once.</summary>
    public PdfStream? OutputProfile(PdfFile file) => (_outputProfile ??= new(OutputIntent.Profile(file, file.Root))).Value;

    private System.Runtime.CompilerServices.StrongBox<bool>? _pdfX;

    /// <summary>True when the catalog has a /GTS_PDFX output intent (see <see cref="OutputIntent.IsPdfX"/>), read once.</summary>
    public bool IsPdfX(PdfFile file) => (_pdfX ??= new(OutputIntent.IsPdfX(file))).Value;

    /// <summary>The font built for this dictionary, or null for one that could not be built. False when not built yet.</summary>
    public bool TryGetFont(PdfDictionary dictionary, out IPdfFont? font) => _fonts.TryGetValue(dictionary, out font);

    /// <summary>Keeps a font, null when it could not be built. Returns the one kept, which another thread may have added first.</summary>
    public IPdfFont? AddFont(PdfDictionary dictionary, IPdfFont? font) => _fonts.GetOrAdd(dictionary, font);

    /// <summary>
    /// The codes a form field writes with this font, by the text each one shows, built once with
    /// <paramref name="build"/>: a composite font has to try every code to find them.
    /// </summary>
    public IReadOnlyDictionary<string, byte[]> FieldCodesOf(IPdfFont font, Func<IPdfFont, IReadOnlyDictionary<string, byte[]>> build) =>
        _fieldCodes.GetOrAdd(font, build);

    /// <summary>The outlines already built for this font object, capped per font (see <see cref="GlyphCache"/>).</summary>
    public GlyphCache GlyphsOf(IPdfFont font) => _glyphs.GetOrAdd(font, static _ => new GlyphCache());

    /// <summary>The samples of an image stream decoded before, read the same way.</summary>
    public bool TryGetImage(PdfStream stream, bool stencil, int? components, [NotNullWhen(true)] out DecodedImage? image)
    {
        lock (_imageGate)
        {
            if (_images.TryGetValue(new ImageKey(stream, stencil, components), out var node))
            {
                _recent.Remove(node);
                _recent.AddFirst(node);
                image = node.Value.Image;
                return true;
            }
        }
        image = null;
        return false;
    }

    /// <summary>
    /// Keeps the samples of an image stream if they fit in the budget, dropping the images used longest ago to make room.
    /// Returns the image kept, which another thread may have added first.
    /// </summary>
    public DecodedImage AddImage(PdfStream stream, bool stencil, int? components, DecodedImage image)
    {
        long bytes = image.Samples.LongLength + (image.Alpha?.LongLength ?? 0);
        if (bytes > ImageBudget) return image;
        var key = new ImageKey(stream, stencil, components);
        lock (_imageGate)
        {
            if (_images.TryGetValue(key, out var existing)) return existing.Value.Image;
            while (_imageBytes + bytes > ImageBudget && _recent.Last is { } oldest)
            {
                _recent.RemoveLast();
                _images.Remove(oldest.Value.Key);
                _imageBytes -= oldest.Value.Bytes;
            }
            _images[key] = _recent.AddFirst(new KeptImage(key, image, bytes));
            _imageBytes += bytes;
            return image;
        }
    }

    /// <summary>The same stream read as a stencil or with another number of components gives other samples.</summary>
    private readonly record struct ImageKey(PdfStream Stream, bool Stencil, int? Components)
    {
        public bool Equals(ImageKey other) =>
            ReferenceEquals(Stream, other.Stream) && Stencil == other.Stencil && Components == other.Components;

        public override int GetHashCode() =>
            HashCode.Combine(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(Stream), Stencil, Components);
    }

    private sealed record KeptImage(ImageKey Key, DecodedImage Image, long Bytes);
}
