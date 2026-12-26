using MotorPdf.Core.Content;

namespace MotorPdf.Core;

/// <summary>
/// Applies what the structure tree says to the glyphs of one page: the /ActualText of its elements, and its reading
/// order.
/// </summary>
internal static class StructureText
{
    /// <summary>
    /// The share of the page's glyphs and images that the tree reaches, from 0 to 1: how far its order can be trusted.
    /// A page with nothing on it gives 0. Only the page content counts: annotations do not, and artifacts do not
    /// either, because the tree never has them (14.8.2.2).
    /// </summary>
    public static double Coverage(IReadOnlyList<TextGlyph> glyphs, IReadOnlyList<(int Mcid, int At, TextQuad Box)> areas, PageStructure page)
    {
        int total = areas.Count, tagged = 0;
        foreach (var g in glyphs)
        {
            if (g.Annotation >= 0 || page.IsArtifact(g)) continue;
            total++;
            if (page.MarkOf(g) is not null) tagged++;
        }

        foreach (var a in areas)
            if (page.Contains(a.Mcid)) tagged++;
        return total == 0 ? 0 : (double)tagged / total;
    }

    /// <summary>
    /// Replaces the glyphs and images of each element with an /ActualText by one glyph with its text, where its first
    /// glyph or image was. The element's text goes only on the first page it covers, and an empty one leaves nothing.
    /// </summary>
    public static List<TextGlyph> ReplaceActualText(IReadOnlyList<TextGlyph> glyphs, IReadOnlyList<(int Mcid, int At, TextQuad Box)> areas,
        PageStructure page)
    {
        var output = new List<TextGlyph>(glyphs.Count);
        // Where each replacement goes in the output, and what it covers so far.
        var open = new Dictionary<Replacement, (int Slot, TextSpan Span)>(ReferenceEqualityComparer.Instance);
        int area = 0;
        for (int i = 0; ; i++)
        {
            for (; area < areas.Count && areas[area].At <= i; area++)
            {
                var (mcid, _, box) = areas[area];
                if (page.ReplacementOf(mcid) is { Emit: true } r) SpanOf(r).AddArea(box);
            }

            if (i == glyphs.Count) break;
            var g = glyphs[i];
            // The MCIDs inside an annotation's appearance are not the page's.
            if (g.Annotation < 0 && page.MarkOf(g) is { } mark && page.ReplacementOf(mark) is { } replacement)
            {
                if (replacement.Emit) SpanOf(replacement).Add(g);
                continue;
            }

            output.Add(g);
        }

        if (open.Count == 0) return output;

        // Fill the slots from the back, so the slots in front keep their places.
        var slots = new List<(int Slot, TextGlyph? Glyph)>(open.Count);
        foreach (var (r, (slot, span)) in open)
            slots.Add((slot, r.Text.Length == 0 ? null : Anchored(span.ToGlyph(r.Text, r.Anchor.Form is null ? r.Anchor.Mcid : -1), r.Anchor)));
        slots.Sort((a, b) => b.Slot.CompareTo(a.Slot));
        foreach (var (slot, glyph) in slots)
        {
            if (glyph is { } kept) output[slot] = kept;
            else output.RemoveAt(slot);
        }

        return output;

        // A replacement anchored in a form's own sequence keeps it, so the order finds its place.
        static TextGlyph? Anchored(TextGlyph? glyph, MarkedContent anchor) =>
            glyph is { } g && anchor.Form is { } form ? g with { Stream = form, StreamMcid = anchor.Mcid } : glyph;

        TextSpan SpanOf(Replacement r)
        {
            if (open.TryGetValue(r, out var entry)) return entry.Span;
            entry = (output.Count, new TextSpan());
            output.Add(default); // filled at the end
            open[r] = entry;
            return entry.Span;
        }
    }

    /// <summary>
    /// The glyphs in the order of the tree. Untagged content that is not an artifact stays right after the glyph that
    /// came before it in the content, and what comes before any tagged glyph stays first. The text of an annotation
    /// goes where its object reference (OBJR) is in the tree. Annotations the tree does not have go after the page
    /// content, in the order of /Annots. Artifacts (14.8.2.2) go last of all, in the order they were shown, so running
    /// heads and page numbers do not end up between paragraphs.
    /// </summary>
    /// <param name="glyphs">The glyphs in content order.</param>
    /// <param name="page">What the tree says about the page.</param>
    /// <param name="annotationRanks">For each place in /Annots, the rank of its annotation in the tree or -1.</param>
    public static List<TextGlyph> Order(IReadOnlyList<TextGlyph> glyphs, PageStructure page, IReadOnlyList<int> annotationRanks)
    {
        var keys = new (bool Artifact, int Rank, int Index)[glyphs.Count];
        int rank = -1;
        for (int i = 0; i < glyphs.Count; i++)
        {
            if (page.IsArtifact(glyphs[i]))
            {
                keys[i] = (true, 0, i);
                continue;
            }

            if (glyphs[i].Annotation >= 0)
            {
                int a = glyphs[i].Annotation;
                keys[i] = (false, a < annotationRanks.Count && annotationRanks[a] >= 0 ? annotationRanks[a] : int.MaxValue, i);
                continue;
            }

            if (page.MarkOf(glyphs[i]) is { } mark) rank = page.RankOf(mark);
            keys[i] = (false, rank, i);
        }

        // The glyphs of an annotation come after all the content, so they go after the content of the same rank.
        Array.Sort(keys);
        var ordered = new List<TextGlyph>(glyphs.Count);
        foreach (var (_, _, index) in keys) ordered.Add(glyphs[index]);
        return ordered;
    }

    /// <summary>
    /// For each annotation in the page's /Annots, up to the most that are drawn, its rank in the tree, or -1.
    /// Empty when the tree has no object references on the page.
    /// </summary>
    public static int[] AnnotationRanks(PdfFile file, PdfPage pdfPage, PageStructure page)
    {
        if (!page.HasObjects || pdfPage.Dictionary.GetArray(file, "Annots") is not { } annots) return [];
        var ranks = new int[Math.Min(annots.Count, PageRenderer.MaxAnnotations)];
        for (int i = 0; i < ranks.Length; i++)
        {
            try
            {
                ranks[i] = file.Resolve(annots[i]) is PdfDictionary annot ? page.RankOf(annot) : -1;
            }
            catch (Exception ex) when (ContentInterpreter.IsRecoverable(ex))
            {
                ranks[i] = -1;
            }
        }

        return ranks;
    }
}
