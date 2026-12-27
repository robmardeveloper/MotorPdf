using MotorPdf.Core.Content;

namespace MotorPdf.Core;

/// <summary>
/// What text extraction takes from the structure tree of a tagged document (14.7): for each page, its marked-content
/// sequences (MCIDs) in the order the tree reads them, and the /ActualText of the elements that replace them. It is
/// read once per document and is safe to share between threads.
/// </summary>
internal sealed class StructureTree
{
    private readonly Dictionary<PdfDictionary, PageStructure> _pages;

    private StructureTree(bool tagged, Dictionary<PdfDictionary, PageStructure> pages)
    {
        Tagged = tagged;
        _pages = pages;
    }

    /// <summary>A document with no tree, or whose tree could not be read.</summary>
    public static StructureTree None { get; } = new(false, new Dictionary<PdfDictionary, PageStructure>());

    /// <summary>
    /// The document says it is tagged and means it: /MarkInfo has /Marked true and not /Suspects true (14.7.1), and
    /// there is a /StructTreeRoot.
    /// </summary>
    public bool Tagged { get; }

    /// <summary>What the tree says about one page, or null when it says nothing.</summary>
    public PageStructure? For(PdfDictionary page) => _pages.GetValueOrDefault(page);

    /// <summary>
    /// Reads the tree depth first, as its reading order goes. A tree that loops, points to the wrong things or is
    /// cut short by <paramref name="maxElements"/> gives what was read up to there. Any other failure gives no tree.
    /// </summary>
    /// <param name="file">The document.</param>
    /// <param name="maxElements">The most structure elements read.</param>
    /// <param name="decodeText">Decodes a PDF text string, for /ActualText.</param>
    /// <param name="cancellation">Stops reading.</param>
    /// <param name="expandAbbreviations">Whether a non-empty /E (14.9.5) replaces like an /ActualText when the element has none.</param>
    public static StructureTree Read(PdfFile file, int maxElements, Func<ReadOnlyMemory<byte>, string> decodeText,
        CancellationToken cancellation, bool expandAbbreviations = false)
    {
        try
        {
            return ReadTree(file, maxElements, decodeText, expandAbbreviations, cancellation);
        }
        catch (Exception ex) when (ContentInterpreter.IsRecoverable(ex))
        {
            return None;
        }
    }

    private static StructureTree ReadTree(PdfFile file, int maxElements, Func<ReadOnlyMemory<byte>, string> decodeText,
        bool expandAbbreviations, CancellationToken cancellation)
    {
        if (file.Root is not { } catalog || catalog.GetDictionary(file, "StructTreeRoot") is not { } root) return None;
        var markInfo = catalog.GetDictionary(file, "MarkInfo");
        bool tagged = markInfo is not null && markInfo.GetBoolean(file, "Marked", false) && !markInfo.GetBoolean(file, "Suspects", false);

        var pages = new Dictionary<PdfDictionary, PageStructure>(ReferenceEqualityComparer.Instance);
        var owners = new List<Owner>();
        var visited = new HashSet<PdfObject>(ReferenceEqualityComparer.Instance) { root };
        int elements = 0;
        var roleMap = root.GetDictionary(file, "RoleMap");

        // Depth first: the kids go on the stack last first, so the first kid is read next.
        var stack = new Stack<(PdfObject Item, PdfDictionary? Page, int Owner, bool Artifact)>();
        Push(stack, file, root.GetRaw("K"), null, -1, false);
        while (stack.Count > 0)
        {
            if ((elements & 1023) == 0) cancellation.ThrowIfCancellationRequested();
            var (item, page, owner, artifact) = stack.Pop();
            switch (file.Resolve(item))
            {
                case PdfInteger mcid:
                    // A marked-content sequence of the element's page.
                    Mark(pages, owners, page, mcid.Value, owner, artifact);
                    break;

                case PdfDictionary d when d.GetName(file, "Type") == "MCR":
                    // A sequence in a form (/Stm) has an MCID of the form's own content. One in another kind of
                    // stream is not text this reads.
                    if (d.GetInteger(file, "MCID") is not { } mcr) break;
                    if (d.GetRaw("Stm") is not { } stm)
                        Mark(pages, owners, d.GetDictionary(file, "Pg") ?? page, mcr, owner, artifact);
                    else if (file.Resolve(stm) is PdfStream form)
                        Mark(pages, owners, d.GetDictionary(file, "Pg") ?? page, mcr, owner, artifact, form);
                    break;

                case PdfDictionary d when d.GetName(file, "Type") == "OBJR":
                    // An annotation or other object: its text, if it has any, goes at this place of the order. One
                    // inside an artifact has no place, so it goes after the content like any annotation not in the tree.
                    if (!artifact && d.GetDictionary(file, "Obj") is { } obj && (d.GetDictionary(file, "Pg") ?? page) is { } objPage)
                        PageOf(pages, objPage).AddObject(obj);
                    break;

                case PdfDictionary element:
                    if (!visited.Add(element)) break; // a loop, or an element reached twice
                    if (++elements > maxElements) return new StructureTree(tagged, pages);
                    var elementPage = element.GetDictionary(file, "Pg") ?? page;
                    // PDF 2.0 has an Artifact element (14.8.2.2): everything below it is an artifact, as if marked so.
                    artifact = artifact || IsArtifactElement(file, element, roleMap);
                    // The outermost ActualText owns everything below it. An expansion (/E) does too when asked for,
                    // if it is not empty, and the ActualText of the same element wins.
                    if (!artifact && owner < 0 && ReplacementText(file, element, decodeText, expandAbbreviations) is { } text)
                    {
                        owner = owners.Count;
                        owners.Add(new Owner(text));
                    }

                    Push(stack, file, element.GetRaw("K"), elementPage, owner, artifact);
                    break;
            }
        }

        return new StructureTree(tagged, pages);
    }

    private static string? ReplacementText(PdfFile file, PdfDictionary element, Func<ReadOnlyMemory<byte>, string> decodeText,
        bool expandAbbreviations)
    {
        if (file.Resolve(element.GetRaw("ActualText")) is PdfString actual) return decodeText(actual.Bytes);
        if (expandAbbreviations && file.Resolve(element.GetRaw("E")) is PdfString e && decodeText(e.Bytes) is { Length: > 0 } expansion)
            return expansion;
        return null;
    }

    /// <summary>
    /// Whether the element's type is Artifact, itself or through the /RoleMap of the tree root. The role map goes a few
    /// steps at most, so a map that loops ends.
    /// </summary>
    private static bool IsArtifactElement(PdfFile file, PdfDictionary element, PdfDictionary? roleMap)
    {
        string? type = element.GetName(file, "S");
        for (int step = 0; type is not null && step < 8; step++)
        {
            if (type == "Artifact") return true;
            type = roleMap?.GetName(file, type);
        }

        return false;
    }

    private static void Push(Stack<(PdfObject, PdfDictionary?, int, bool)> stack, PdfFile file, PdfObject? kids, PdfDictionary? page,
        int owner, bool artifact)
    {
        if (kids is null) return;
        if (file.Resolve(kids) is PdfArray array)
        {
            for (int i = array.Count - 1; i >= 0; i--)
            {
                // An array inside the array is not in the spec: read as one level, but not deeper.
                if (array[i] is PdfArray) continue;
                stack.Push((array[i], page, owner, artifact));
            }
        }
        else
        {
            stack.Push((kids, page, owner, artifact));
        }
    }

    private static void Mark(Dictionary<PdfDictionary, PageStructure> pages, List<Owner> owners, PdfDictionary? page, long mcid, int owner,
        bool artifact, PdfStream? form = null)
    {
        if (page is null || mcid is < 0 or > int.MaxValue) return;
        var structure = PageOf(pages, page);
        var mark = new MarkedContent(form, (int)mcid);
        if (artifact)
        {
            structure.AddArtifact(mark);
            return;
        }

        if (!structure.Add(mark)) return; // the tree reads the same sequence twice: the first place counts
        if (owner < 0) return;

        var o = owners[owner];
        // The text of the element goes once, on the page of its first sequence. On other pages its content just goes.
        o.Home ??= page;
        structure.Own(mark, o, o.Text, ReferenceEquals(o.Home, page));
    }

    private static PageStructure PageOf(Dictionary<PdfDictionary, PageStructure> pages, PdfDictionary page)
    {
        if (!pages.TryGetValue(page, out var structure)) pages[page] = structure = new PageStructure();
        return structure;
    }

    private sealed class Owner(string text)
    {
        public string Text { get; } = text;
        public PdfDictionary? Home { get; set; }
    }
}

/// <summary>
/// The marked-content sequences and the objects (annotations) of one page in the order of the structure tree, and who
/// replaces the sequences.
/// </summary>
internal sealed class PageStructure
{
    private readonly Dictionary<MarkedContent, int> _rank = [];
    private readonly HashSet<MarkedContent> _artifacts = [];
    private readonly Dictionary<PdfDictionary, int> _objects = new(ReferenceEqualityComparer.Instance);
    private int _next;
    private readonly Dictionary<MarkedContent, Replacement> _owner = [];
    private readonly Dictionary<object, Replacement> _replacements = new(ReferenceEqualityComparer.Instance);

    /// <summary>The place of the page's sequence <paramref name="mcid"/> in the reading order, or -1 when the tree does not have it.</summary>
    public int RankOf(int mcid) => _rank.GetValueOrDefault(new MarkedContent(null, mcid), -1);

    public bool Contains(int mcid) => _rank.ContainsKey(new MarkedContent(null, mcid));

    /// <summary>
    /// The sequence of the tree a glyph belongs to: the form's own one when the tree has it (an MCR with /Stm), or
    /// else the page's one around it. Null when the tree has neither.
    /// </summary>
    public MarkedContent? MarkOf(in TextGlyph glyph)
    {
        if (IsArtifact(glyph)) return null;
        if (glyph.Stream is { } form && new MarkedContent(form, glyph.StreamMcid) is var own && _rank.ContainsKey(own)) return own;
        if (glyph.Mcid >= 0 && new MarkedContent(null, glyph.Mcid) is var onPage && _rank.ContainsKey(onPage)) return onPage;
        return null;
    }

    /// <summary>
    /// Whether a glyph is an artifact (14.8.2.2): marked so in the content, or in a sequence that the tree puts under
    /// an Artifact element. The form's own sequence decides when the tree has it, as in <see cref="MarkOf"/>.
    /// </summary>
    public bool IsArtifact(in TextGlyph glyph)
    {
        if (glyph.Artifact) return true;
        if (_artifacts.Count == 0) return false;
        if (glyph.Stream is { } form && new MarkedContent(form, glyph.StreamMcid) is var own && (_rank.ContainsKey(own) || _artifacts.Contains(own)))
            return _artifacts.Contains(own);
        return glyph.Mcid >= 0 && _artifacts.Contains(new MarkedContent(null, glyph.Mcid));
    }

    /// <summary>The place of a sequence in the reading order, or -1.</summary>
    public int RankOf(MarkedContent mark) => _rank.GetValueOrDefault(mark, -1);

    /// <summary>The ActualText that replaces a sequence, or null.</summary>
    public Replacement? ReplacementOf(MarkedContent mark) => _owner.GetValueOrDefault(mark);

    /// <summary>Whether the tree has any object reference (OBJR) on this page.</summary>
    public bool HasObjects => _objects.Count > 0;

    /// <summary>The place of an annotation or other object in the reading order, or -1 when the tree does not have it.</summary>
    public int RankOf(PdfDictionary obj) => _objects.GetValueOrDefault(obj, -1);

    /// <summary>The ActualText that replaces the page's sequence <paramref name="mcid"/>, or null.</summary>
    public Replacement? ReplacementOf(int mcid) => _owner.GetValueOrDefault(new MarkedContent(null, mcid));

    internal bool Add(MarkedContent mark)
    {
        if (_artifacts.Contains(mark) || !_rank.TryAdd(mark, _next)) return false;
        _next++;
        return true;
    }

    /// <summary>Notes a sequence that an Artifact element has. One the tree already reached as content stays content.</summary>
    internal void AddArtifact(MarkedContent mark)
    {
        if (!_rank.ContainsKey(mark)) _artifacts.Add(mark);
    }

    /// <summary>Puts an object in the order. One reached twice keeps its first place.</summary>
    internal void AddObject(PdfDictionary obj)
    {
        if (_objects.TryAdd(obj, _next)) _next++;
    }

    /// <summary>Gives a sequence to the element <paramref name="owner"/>: all its sequences share one replacement.</summary>
    internal void Own(MarkedContent mark, object owner, string text, bool emit)
    {
        if (!_replacements.TryGetValue(owner, out var replacement))
            _replacements[owner] = replacement = new Replacement(text, emit, mark);
        _owner[mark] = replacement;
    }
}

/// <summary>
/// A marked-content sequence the tree points to: an MCID of the page's content, or of a form's own content (14.7.5.2).
/// Forms compare by identity, which is safe because the file hands out one object per number.
/// </summary>
internal readonly record struct MarkedContent(PdfStream? Form, int Mcid)
{
    public bool Equals(MarkedContent other) => ReferenceEquals(Form, other.Form) && Mcid == other.Mcid;

    public override int GetHashCode() => HashCode.Combine(Form is null ? 0 : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(Form), Mcid);
}

/// <summary>The /ActualText of a structure element. Emit is false on pages after the first one it covers.</summary>
/// <param name="Text">The replacement text.</param>
/// <param name="Emit">Whether its text goes on this page, or only its content goes.</param>
/// <param name="Anchor">Its first sequence on the page: where it goes in the reading order.</param>
internal sealed record Replacement(string Text, bool Emit, MarkedContent Anchor);
