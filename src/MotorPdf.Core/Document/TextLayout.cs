using System.Text;
using MotorPdf.Core.Content;

namespace MotorPdf.Core;

/// <summary>One character of the extracted text: a glyph of the page, or a space or line break added between glyphs.</summary>
/// <param name="Text">The text, more than one letter for a ligature such as «fi».</param>
/// <param name="Index">Where <paramref name="Text"/> starts in the text of the page.</param>
/// <param name="Box">The cell of the glyph. For an added space, the gap it fills. For a line break, the end of the line.</param>
/// <param name="Size">The font size on the page.</param>
/// <param name="Font">The font name, or an empty string.</param>
/// <param name="Invisible">Shown with render mode 3 or 7.</param>
/// <param name="Added">A space or line break that is not on the page but follows from where the glyphs are.</param>
internal readonly record struct LaidChar(string Text, int Index, TextQuad Box, double Size, string Font, bool Invisible, bool Added);

/// <summary>The text of a page and its characters, in the same order.</summary>
internal sealed record LaidText(string Text, IReadOnlyList<LaidChar> Chars);

/// <summary>
/// Puts the glyphs of a page into text. The order is the order of the content, which for most files is the reading
/// order. Glyphs go on one line while they keep the writing direction and the baseline. A gap wider than a fraction
/// of the font size is a space, and the same glyph painted again on top of itself (fake bold) counts once.
/// </summary>
internal static class TextLayout
{
    /// <summary>A gap wider than this many ems between two glyphs is a space.</summary>
    internal const double SpaceGap = 0.15;

    /// <summary>A baseline that moves more than this many ems across the line starts a new line.</summary>
    private const double LineShift = 0.5;

    /// <summary>Going back more than this many ems along the line starts a new line.</summary>
    private const double BackStep = 1.0;

    /// <summary>The same glyph this close to one already on the line, in ems, is the same glyph painted twice.</summary>
    private const double Overdraw = 0.1;

    /// <summary>How many glyphs back on the line the overdraw check looks.</summary>
    private const int OverdrawWindow = 64;

    /// <summary>Two writing directions closer than this (the cosine of 10 degrees) are the same.</summary>
    private const double SameDirection = 0.985;

    public static LaidText Build(IReadOnlyList<TextGlyph> glyphs)
    {
        var text = new StringBuilder();
        var chars = new List<LaidChar>(glyphs.Count);
        int lineStart = 0; // first glyph of the current line in `kept`
        var kept = new List<TextGlyph>();
        TextGlyph line = default;

        foreach (var g in glyphs)
        {
            if (kept.Count > lineStart)
            {
                var previous = kept[^1];
                double em = Math.Max(Math.Max(g.Size, previous.Size), 1e-6);
                if (IsOverdraw(g, kept, lineStart, em)) continue;

                bool sameDirection = g.DirX * line.DirX + g.DirY * line.DirY > SameDirection;
                // How far the new glyph's baseline is from the line's, and how far along it starts after the last one.
                double across = Cross(line.DirX, line.DirY, g.OriginX - line.OriginX, g.OriginY - line.OriginY);
                double along = Dot(previous.DirX, previous.DirY, g.OriginX - previous.EndX, g.OriginY - previous.EndY);

                // The shift across is measured against the line's size too, so a run of small subscripts under a
                // line of larger text stays on it.
                double lineEm = Math.Max(em, line.Size);
                // Each annotation starts a line of its own, even where its text sits next to the content's.
                if (!sameDirection || Math.Abs(across) > LineShift * lineEm || along < -BackStep * em
                    || g.Annotation != previous.Annotation)
                {
                    // An ActualText can end the line itself: its line break is enough.
                    if (!EndsWithLineBreak(previous.Text))
                        Add(text, chars, new LaidChar("\n", text.Length, PointBox(previous.EndX, previous.EndY), previous.Size,
                            previous.Font, previous.Invisible, Added: true));
                    lineStart = kept.Count;
                }
                // In a comb field each character has a cell of its own: the gap between cells is not a space.
                else if (along > SpaceGap * em && !EndsWithSpace(previous.Text) && !StartsWithSpace(g.Text) && !(g.Comb && previous.Comb))
                {
                    var gap = new TextQuad(previous.Box.X1, previous.Box.Y1, g.Box.X0, g.Box.Y0, g.Box.X3, g.Box.Y3,
                        previous.Box.X2, previous.Box.Y2);
                    Add(text, chars, new LaidChar(" ", text.Length, gap, previous.Size, previous.Font, previous.Invisible, Added: true));
                }
            }

            if (kept.Count == lineStart) line = g;
            kept.Add(g);
            Add(text, chars, new LaidChar(g.Text, text.Length, g.Box, g.Size, g.Font, g.Invisible, Added: false));
        }

        return new LaidText(text.ToString(), chars);
    }

    private static void Add(StringBuilder text, List<LaidChar> chars, LaidChar c)
    {
        chars.Add(c);
        text.Append(c.Text);
    }

    /// <summary>The same text already on this line at nearly the same place: the glyph is painted twice.</summary>
    private static bool IsOverdraw(in TextGlyph g, List<TextGlyph> kept, int lineStart, double em)
    {
        double limit = Overdraw * em;
        for (int i = kept.Count - 1; i >= Math.Max(lineStart, kept.Count - OverdrawWindow); i--)
        {
            var k = kept[i];
            if (Math.Abs(k.OriginX - g.OriginX) <= limit && Math.Abs(k.OriginY - g.OriginY) <= limit && k.Text == g.Text
                && !string.IsNullOrWhiteSpace(g.Text))
                return true;
        }

        return false;
    }

    private static bool EndsWithLineBreak(string s) => s.Length > 0 && s[^1] is '\n' or '\r';
    private static bool EndsWithSpace(string s) => s.Length > 0 && char.IsWhiteSpace(s[^1]);
    private static bool StartsWithSpace(string s) => s.Length > 0 && char.IsWhiteSpace(s[0]);
    private static double Dot(double ax, double ay, double bx, double by) => ax * bx + ay * by;
    private static double Cross(double ax, double ay, double bx, double by) => ax * by - ay * bx;
    private static TextQuad PointBox(double x, double y) => new(x, y, x, y, x, y, x, y);
}
