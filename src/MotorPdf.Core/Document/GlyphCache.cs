using System.Diagnostics.CodeAnalysis;

namespace MotorPdf.Core;

/// <summary>
/// The glyph outlines of one font already built, in glyph space, so a glyph drawn a thousand times is decoded once.
/// Shared by every page of the document, from any thread.
/// </summary>
/// <remarks>
/// The key is the glyph id alone because the cache belongs to one font object: what a font draws for a glyph id
/// depends on nothing else (Type 3 glyphs are content streams and never come here, and fonts with variations are not
/// read). The memory is capped per font in bytes, and when the cap is reached new glyphs are drawn without keeping
/// them. Two threads that build the same glyph at once both keep the same outline, so either one is fine.
/// </remarks>
internal sealed class GlyphCache(long budget = GlyphCache.DefaultBudget)
{
    /// <summary>2 MiB per font: some thousands of glyphs.</summary>
    public const long DefaultBudget = 2L << 20;

    private readonly Lock _gate = new();
    private readonly Dictionary<int, GlyphOutline> _outlines = [];
    private long _bytes;

    public long Bytes
    {
        get
        {
            lock (_gate) return _bytes;
        }
    }

    /// <summary>True once the budget is spent: building an outline only to drop it is not worth it.</summary>
    public bool IsFull
    {
        get
        {
            lock (_gate) return _bytes >= budget;
        }
    }

    public bool TryGet(int glyphId, [NotNullWhen(true)] out GlyphOutline? outline)
    {
        lock (_gate) return _outlines.TryGetValue(glyphId, out outline);
    }

    /// <summary>Keeps the outline unless the font's budget is spent. Returns the one kept, or the one given.</summary>
    public GlyphOutline Add(int glyphId, GlyphOutline outline)
    {
        lock (_gate)
        {
            if (_outlines.TryGetValue(glyphId, out var kept)) return kept;
            if (_bytes + outline.Bytes > budget) return outline;
            _outlines.Add(glyphId, outline);
            _bytes += outline.Bytes;
            return outline;
        }
    }
}

/// <summary>A glyph outline that no longer changes: the verbs and points of a <see cref="PdfPath"/>, copied.</summary>
internal sealed class GlyphOutline
{
    private readonly PathVerb[] _verbs;
    private readonly double[] _points;

    public GlyphOutline(PdfPath path)
    {
        _verbs = [.. path.Verbs];
        _points = [.. path.Points];
    }

    /// <summary>Memory held, roughly: the two arrays and the objects around them.</summary>
    public long Bytes => _verbs.Length * sizeof(PathVerb) + _points.Length * sizeof(double) + 96;

    public bool IsEmpty => _verbs.Length == 0;

    /// <summary>Replays the outline into a sink, transformed: the same arithmetic as <see cref="PdfPath.WriteTo"/>.</summary>
    public void WriteTo(IPathSink sink, in Matrix m)
    {
        int p = 0;
        foreach (var v in _verbs)
        {
            switch (v)
            {
                case PathVerb.MoveTo: { var (x, y) = m.Transform(_points[p], _points[p + 1]); sink.MoveTo(x, y); p += 2; break; }
                case PathVerb.LineTo: { var (x, y) = m.Transform(_points[p], _points[p + 1]); sink.LineTo(x, y); p += 2; break; }
                case PathVerb.CubicTo:
                {
                    var (x1, y1) = m.Transform(_points[p], _points[p + 1]);
                    var (x2, y2) = m.Transform(_points[p + 2], _points[p + 3]);
                    var (x3, y3) = m.Transform(_points[p + 4], _points[p + 5]);
                    sink.CubicTo(x1, y1, x2, y2, x3, y3);
                    p += 6;
                    break;
                }
                default: sink.Close(); break;
            }
        }
    }
}
