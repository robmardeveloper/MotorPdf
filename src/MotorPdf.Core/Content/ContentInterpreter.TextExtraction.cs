namespace MotorPdf.Core.Content;

// Text extraction: when the page is read for its text, each glyph a string shows goes to the collector with its
// Unicode text and where it sits on the page, and nothing is drawn.
internal sealed partial class ContentInterpreter
{
    private void CollectText(IPdfFont font, ReadOnlySpan<byte> text, TextCollector collector)
    {
        var info = collector.InfoOf(font);
        int mode = _gs.RenderMode;
        bool invisible = mode is 3 or 7;
        bool vertical = font.IsVertical;
        var sizeMatrix = new Matrix(_gs.FontSize * _gs.HorizontalScaling, 0, 0, _gs.FontSize, 0, _gs.Rise);
        int position = 0;
        int guard = 0;
        bool full = false;
        while (position < text.Length)
        {
            int before = position;
            var run = font.ReadGlyph(text, ref position);
            if (position <= before) position = before + 1;
            if ((++guard & 1023) == 0) _ctx.Limits.Cancellation.ThrowIfCancellationRequested();

            // Hidden text (optional content switched off) is not text the reader can see: skip it, but keep moving.
            if (!Hidden && !full)
            {
                // Text space before the size: one unit is one em. Then the size, the text matrix and the CTM.
                var toDevice = Matrix.Multiply(Matrix.Multiply(sizeMatrix, _textMatrix), _gs.Ctm);
                if (_actualText is { } span)
                {
                    // Inside an ActualText the glyphs only say where its text goes.
                    span.Span.Add(Placed(Glyph("", run, toDevice, vertical, info, invisible, _mcid)));
                }
                else
                {
                    string unicode = font.ToUnicode(run.Code) ?? "\uFFFD";
                    if (unicode.Length > 0 && !collector.Add(Placed(Glyph(unicode, run, toDevice, vertical, info, invisible, _mcid))))
                        full = true;
                }
            }

            MovePastGlyph(font, run);
        }
    }

    // ---------------------------------------------------------------- ActualText (14.9.4) and MCID (14.7.5)

    /// <summary>The open ActualText, the outermost one: its text replaces whatever the sequence shows.</summary>
    private ActualTextSpan? _actualText;

    /// <summary>The MCID of the marked content being shown on the page, or -1: it ties the glyphs to the structure tree.</summary>
    private int _mcid = -1;

    /// <summary>The content stream of the form being run, or null for the page's own content.</summary>
    private PdfStream? _stream;

    /// <summary>
    /// The form whose own marked content is being shown, and its MCID there: an MCR with /Stm reaches it in the tree
    /// (14.7.5.2). Null when the content is not in a form's own marked content.
    /// </summary>
    private PdfStream? _formStream;

    private int _formMcid = -1;

    /// <summary>Adds to a glyph the form's own marked content it is in, and whether it is part of an artifact.</summary>
    private TextGlyph Placed(TextGlyph glyph)
    {
        if (_formStream is not null) glyph = glyph with { Stream = _formStream, StreamMcid = _formMcid };
        return InArtifact ? glyph with { Artifact = true } : glyph;
    }

    private sealed record ActualTextSpan(string Text, int Mcid, bool Artifact)
    {
        public TextSpan Span { get; } = new();
    }

    /// <summary>
    /// The MCID in the BDC properties, or -1. In the page's own content it is the page's. In a form it is the form's
    /// own, and its content also keeps the MCID of the page around it, for a tree with no MCR for the form.
    /// </summary>
    private int McidIn(PdfObject? properties) =>
        properties is PdfDictionary d && File.Resolve(d.GetRaw("MCID")) is PdfInteger
        {
            Value: >= 0 and <= int.MaxValue
        } i ? (int)i.Value : -1;

    /// <summary>
    /// Opens an ActualText when the BDC properties have one, or an expansion (/E, 14.9.5) when they ask for one and it
    /// is not empty. The ActualText wins. False when there is neither.
    /// </summary>
    private bool BeginActualText(PdfObject? properties)
    {
        if (properties is not PdfDictionary d) return false;
        var text = _ctx.Text!;
        string replacement;
        if (File.Resolve(d.GetRaw("ActualText")) is PdfString s) replacement = text.DecodeText(s.Bytes);
        else if (text.ExpandAbbreviations && File.Resolve(d.GetRaw("E")) is PdfString e && text.DecodeText(e.Bytes) is { Length: > 0 } expansion)
            replacement = expansion;
        else return false;

        _actualText = new ActualTextSpan(replacement, _mcid, InArtifact);
        return true;
    }

    /// <summary>An image while text is read: its replacement text, if it has one, goes where the image is.</summary>
    private void ImageForText()
    {
        // The image fills the unit square of user space.
        var m = _gs.Ctm;
        var (ax, ay) = m.Transform(0, 0);
        var (bx, by) = m.Transform(1, 0);
        var (cx, cy) = m.Transform(1, 1);
        var (dx, dy) = m.Transform(0, 1);
        var box = new TextQuad(ax, ay, bx, by, cx, cy, dx, dy);
        if (_actualText is { } open) open.Span.AddArea(box);
        else if (_mcid >= 0) _ctx.Text?.AddArea(_mcid, box);
    }

    /// <summary>Closes the ActualText and adds its text where the glyphs and images it replaced were.</summary>
    private void EndActualText()
    {
        var open = _actualText;
        _actualText = null;
        if (open is null || open.Text.Length == 0) return; // an empty ActualText says the content is not text

        // A sequence with an ActualText around tagged content belongs where its first glyph does.
        int mcid = open.Mcid >= 0 ? open.Mcid : open.Span.FirstMcid;
        if (open.Span.ToGlyph(open.Text, mcid) is not { } glyph)
        {
            // Nothing shown: the text goes where the text or the user space starts.
            var at = Matrix.Multiply(_textMatrix, _gs.Ctm);
            var (x, y) = at.Transform(0, 0);
            var (ux, uy) = at.Transform(1, 0);
            double dx = ux - x, dy = uy - y, length = Math.Sqrt(dx * dx + dy * dy);
            (dx, dy) = length > 0 ? (dx / length, dy / length) : (1, 0);
            glyph = new TextGlyph(open.Text, x, y, x, y, dx, dy, 0, new TextQuad(x, y, x, y, x, y, x, y), "", false, mcid);
        }

        _ctx.Text!.Add(open.Artifact ? glyph with { Artifact = true } : glyph);
    }

    /// <summary>Where one glyph sits on the device, worked out from its cell in unscaled text space.</summary>
    private static TextGlyph Glyph(string unicode, in GlyphRun run, Matrix toDevice, bool vertical, TextFontInfo info, bool invisible, int mcid)
    {
        // The cell, in unscaled text space: along the advance, and across from the descent to the ascent. In vertical
        // writing the glyph is centred on its vertical origin and goes down by its vertical advance (below zero).
        double half = Math.Abs(run.Advance) / 2;
        var (x0, y0, x1, y1) = vertical ? (-half, run.VerticalAdvance, half, 0.0) : (0, info.Descent, run.Advance, info.Ascent);
        var (endX, endY, dirX, dirY) = vertical ? (0.0, run.VerticalAdvance, 0.0, -1.0) : (run.Advance, 0.0, 1.0, 0.0);
        // Baseline side first: for vertical text that is the left side, from top to bottom.
        var (p0, p1, p2, p3) = vertical
            ? ((x0, y1), (x0, y0), (x1, y0), (x1, y1))
            : ((x0, y0), (x1, y0), (x1, y1), (x0, y1));
        var (ax, ay) = toDevice.Transform(p0.Item1, p0.Item2);
        var (bx, by) = toDevice.Transform(p1.Item1, p1.Item2);
        var (cx, cy) = toDevice.Transform(p2.Item1, p2.Item2);
        var (dx, dy) = toDevice.Transform(p3.Item1, p3.Item2);
        var box = new TextQuad(ax, ay, bx, by, cx, cy, dx, dy);

        var (ox, oy) = toDevice.Transform(0, 0);
        var (ex, ey) = toDevice.Transform(endX, endY);
        // The direction from the matrix, not from the advance, so a glyph with no width still has one.
        var (px, py) = toDevice.Transform(dirX, dirY);
        double ux = px - ox, uy = py - oy, length = Math.Sqrt(ux * ux + uy * uy);
        if (length > 0) (ux, uy) = (ux / length, uy / length);
        else (ux, uy) = (1, 0);

        // One em across the writing direction: the size the reader sees.
        var (sx, sy) = vertical ? toDevice.Transform(1, 0) : toDevice.Transform(0, 1);
        double size = Math.Sqrt((sx - ox) * (sx - ox) + (sy - oy) * (sy - oy));
        return new TextGlyph(unicode, ox, oy, ex, ey, ux, uy, size, box, info.Name, invisible, mcid);
    }
}
