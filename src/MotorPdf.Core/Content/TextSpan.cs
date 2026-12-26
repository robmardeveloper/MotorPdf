namespace MotorPdf.Core.Content;

/// <summary>
/// What a replacement text (an ActualText) stands for: the glyphs and images it replaces, kept only for where they
/// are. It gives the one glyph that carries the replacement text in their place.
/// </summary>
internal sealed class TextSpan
{
    /// <summary>Two writing directions closer than this (the cosine of 10 degrees) are the same.</summary>
    private const double SameDirection = 0.985;

    /// <summary>A baseline more than this many ems away from the first glyph's is another line.</summary>
    private const double LineShift = 0.5;

    private TextGlyph? _first, _last;
    private bool _allInvisible = true, _oneLine = true, _hasArea;
    private double _left = double.PositiveInfinity, _top = double.PositiveInfinity;
    private double _right = double.NegativeInfinity, _bottom = double.NegativeInfinity;

    /// <summary>Nothing added yet.</summary>
    public bool IsEmpty => !_hasArea;

    /// <summary>The MCID of the first glyph, or -1.</summary>
    public int FirstMcid => _first?.Mcid ?? -1;

    public void Add(in TextGlyph g)
    {
        if (_first is { } first)
        {
            double across = first.DirX * (g.OriginY - first.OriginY) - first.DirY * (g.OriginX - first.OriginX);
            if (first.DirX * g.DirX + first.DirY * g.DirY < SameDirection || Math.Abs(across) > LineShift * Math.Max(first.Size, g.Size))
                _oneLine = false;
        }
        else
        {
            _first = g;
        }

        _last = g;
        if (!g.Invisible) _allInvisible = false;
        Extend(g.Box);
    }

    /// <summary>An image, or anything else that is not a glyph, over this box.</summary>
    public void AddArea(in TextQuad box)
    {
        _oneLine = false;
        Extend(box);
    }

    /// <summary>
    /// The glyph that carries <paramref name="text"/>: from the first glyph to the last when they are on one line, so
    /// spaces around it still work, or else the box around all of it, read left to right. Null when the span is empty.
    /// </summary>
    public TextGlyph? ToGlyph(string text, int mcid)
    {
        if (_oneLine && _first is { } first && _last is { } last)
        {
            var box = new TextQuad(first.Box.X0, first.Box.Y0, last.Box.X1, last.Box.Y1, last.Box.X2, last.Box.Y2,
                first.Box.X3, first.Box.Y3);
            return new TextGlyph(text, first.OriginX, first.OriginY, last.EndX, last.EndY, first.DirX, first.DirY,
                first.Size, box, first.Font, _allInvisible, mcid);
        }

        if (!_hasArea) return null;
        var (l, t, r, b) = (_left, _top, _right, _bottom);
        double size = _first?.Size ?? b - t;
        return new TextGlyph(text, l, b, r, b, 1, 0, size, new TextQuad(l, b, r, b, r, t, l, t), _first?.Font ?? "",
            _first is not null && _allInvisible, mcid);
    }

    private void Extend(in TextQuad box)
    {
        _hasArea = true;
        _left = Math.Min(_left, box.Left);
        _top = Math.Min(_top, box.Top);
        _right = Math.Max(_right, box.Right);
        _bottom = Math.Max(_bottom, box.Bottom);
    }
}
