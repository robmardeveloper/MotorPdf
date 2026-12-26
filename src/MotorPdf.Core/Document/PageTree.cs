namespace MotorPdf.Core;

/// <summary>
/// Walks the page tree depth first with an explicit stack (no recursion), so a degenerate tree tens of thousands
/// of levels deep cannot overflow the stack.
/// Cycles are broken by looking only at the ancestors on the current path: a kid that is already one of its own
/// ancestors is skipped. A leaf repeated in /Kids therefore counts every time it appears, as in other readers.
/// Two caps guard against bombs built from shared nodes: a total page count and a total node visit count.
/// </summary>
internal static class PageTree
{
    internal const int DefaultMaxPages = 1_000_000;
    internal const long DefaultMaxVisits = 4_000_000;
    internal const int MaxParentDepth = 10_000;

    /// <summary>Attributes a page inherits from its ancestors (ISO 32000-1, 7.7.3.4).</summary>
    internal sealed record Inherited(PdfObject? Resources, PdfObject? MediaBox, PdfObject? CropBox, PdfObject? Rotate)
    {
        public static readonly Inherited None = new(null, null, null, null);

        public Inherited With(PdfDictionary node) => new(
            node.GetRaw("Resources") ?? Resources,
            node.GetRaw("MediaBox") ?? MediaBox,
            node.GetRaw("CropBox") ?? CropBox,
            node.GetRaw("Rotate") ?? Rotate);

        /// <summary>
        /// What a page found outside the tree inherits, going up its /Parent chain (7.7.3.4). Only /Pages nodes count,
        /// the walk stops at the first link that is missing, not a /Pages node or already seen, and after
        /// <see cref="MaxParentDepth"/> levels.
        /// </summary>
        public static Inherited FromParents(PdfFile file, PdfDictionary page)
        {
            var chain = new List<PdfDictionary>();
            var seen = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance) { page };
            for (var node = page; chain.Count < MaxParentDepth;)
            {
                if (file.Resolve(node.GetRaw("Parent")) is not PdfDictionary parent || !seen.Add(parent)
                    || file.Resolve(parent.GetRaw("Type")) is not PdfName { Value: "Pages" }) break;
                chain.Add(parent);
                node = parent;
            }
            var inherited = None;
            for (int i = chain.Count - 1; i >= 0; i--) inherited = inherited.With(chain[i]);
            return inherited;
        }
    }

    /// <summary>A pages node being walked: its kids and the index of the next kid to visit.</summary>
    private sealed class Frame(PdfDictionary node, PdfArray kids, Inherited attributes)
    {
        public PdfDictionary Node { get; } = node;
        public PdfArray Kids { get; } = kids;
        public Inherited Attributes { get; } = attributes;
        public int Next { get; set; }
    }

    public static List<PdfPage> Flatten(PdfFile file, int maxPages = DefaultMaxPages, long maxVisits = DefaultMaxVisits)
    {
        var pages = new List<PdfPage>();
        if (file.Root?.GetRaw("Pages") is not { } rootRef) return pages;

        // Resolved objects are cached per object number, so the same node always comes back as the same instance
        // and reference identity is enough to recognise an ancestor.
        var path = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        var stack = new Stack<Frame>();
        long visits = 0;

        Visit(rootRef, Inherited.None);
        while (stack.Count > 0 && pages.Count < maxPages && visits < maxVisits)
        {
            var frame = stack.Peek();
            if (frame.Next >= frame.Kids.Count)
            {
                stack.Pop();
                path.Remove(frame.Node);
                continue;
            }
            Visit(frame.Kids[frame.Next++], frame.Attributes);
        }
        return pages;

        void Visit(PdfObject nodeObj, Inherited inherited)
        {
            if ((++visits & 1023) == 0) file.Limits.Cancellation.ThrowIfCancellationRequested();
            if (file.Resolve(nodeObj) is not PdfDictionary node) return;
            if (path.Contains(node)) return; // a true cycle: this node is one of its own ancestors

            var kids = KidsOf(node);
            string? type = file.Resolve(node.GetRaw("Type")) is PdfName t ? t.Value : null;
            bool isPagesNode = type == "Pages" || (type != "Page" && kids is not null);
            var here = inherited.With(node);

            if (!isPagesNode)
            {
                pages.Add(PdfPage.Create(file, node, here));
                return;
            }
            if (kids is null || kids.Count == 0) return;
            path.Add(node);
            stack.Push(new Frame(node, kids, here));
        }

        // /Kids is an array. A damaged file may hold a single reference there instead: it is read as a one-kid array,
        // but only if it leads to a page or a pages node (its /Type says so, it has /Kids, or its /Parent is this
        // node). Anything else is ignored, as before.
        PdfArray? KidsOf(PdfDictionary node)
        {
            var raw = node.GetRaw("Kids");
            var kids = file.Resolve(raw);
            if (kids is PdfArray array) return array;
            if (raw is not PdfReference || kids is not PdfDictionary kid) return null;
            string? type = file.Resolve(kid.GetRaw("Type")) is PdfName t ? t.Value : null;
            bool isNode = type is "Page" or "Pages" || kid.GetRaw("Kids") is not null
                || ReferenceEquals(file.Resolve(kid.GetRaw("Parent")), node);
            return isNode ? new PdfArray([raw]) : null;
        }
    }
}
