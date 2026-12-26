using MotorPdf.Core.Content;

namespace MotorPdf.Core;

/// <summary>
/// Rich text laid out in a box: runs of different fonts, sizes and colours share a line, lines break at spaces across
/// runs, and each line is as high as its largest text. Fonts come from DR when one has the family, weight and style
/// asked for, else from the standard 14.
/// </summary>
internal static partial class AppearanceBuilder
{
    /// <summary>
    /// The fonts rich text uses, chosen by family list, weight and style. Each belongs to one appearance: nothing
    /// shared between pages.
    /// </summary>
    private sealed class RichFonts(RenderContext ctx, PdfFile file, PdfDictionary? dr, string daName, PdfDictionary? daFont)
    {
        private readonly Dictionary<(string?, bool, bool), (string Name, FieldFont Font)> _chosen = [];
        private readonly Dictionary<string, (string Name, FieldFont Font)> _standard = [];
        private readonly Dictionary<string, PdfDictionary> _added = [];
        private PdfDictionary? DrFonts => dr?.GetDictionary(file, "Font");

        public (string Name, FieldFont Font) Get(RichStyle style)
        {
            var key = (style.Family, style.Bold, style.Italic);
            if (!_chosen.TryGetValue(key, out var chosen)) _chosen[key] = chosen = Choose(style);
            return chosen;
        }

        /// <summary>The resources the appearance needs: DR and the standard fonts we added.</summary>
        public PdfDictionary? Resources()
        {
            var resources = dr;
            foreach (var (name, font) in _added) resources = WithFont(file, resources, name, font);
            return resources;
        }

        private (string Name, FieldFont Font) Choose(RichStyle style)
        {
            string families;
            if (style.Family is null)
            {
                // No DS: DA's font, or its family in bold or italic.
                if (daFont is not null && !style.Bold && !style.Italic && new FieldFont(ctx, daFont) is { CanWrite: true } f)
                    return (daName, f);
                families = daFont?.GetName(file, "BaseFont") is { } baseFont ? RichText.FamilyOf(baseFont) : "Helvetica";
            }
            else families = style.Family;

            foreach (var item in families.Split(','))
            {
                string family = item.Trim().Trim('\'', '"').Trim();
                if (family.Length == 0) continue;
                if (FromDr(family, style.Bold, style.Italic) is { } found) return found;
                if (DefaultStyle.Family(family) is { } standard) return Standard(standard, style.Bold, style.Italic);
            }
            return Standard("Helvetica", style.Bold, style.Italic);
        }

        /// <summary>The first font of DR whose BaseFont has this family, weight and style, and that can write text.</summary>
        private (string, FieldFont)? FromDr(string family, bool bold, bool italic)
        {
            if (DrFonts is not { } fonts) return null;
            foreach (var (key, _) in fonts.Entries)
            {
                if (!IsPlainName(key.Value) || fonts.GetDictionary(file, key.Value) is not { } dict) continue;
                if (dict.GetName(file, "BaseFont") is not { } baseFont || !RichText.SameFont(baseFont, family, bold, italic)) continue;
                var font = new FieldFont(ctx, dict);
                if (font.CanWrite) return (key.Value, font);
            }
            return null;
        }

        /// <summary>A standard font, under a name of our own that DR does not use.</summary>
        private (string, FieldFont) Standard(string family, bool bold, bool italic)
        {
            string name = DefaultStyle.StandardName(family, bold, italic);
            if (_standard.TryGetValue(name, out var known)) return known;
            string key;
            int n = _standard.Count;
            do key = "RT" + n++; while (DrFonts?.GetRaw(key) is not null || key == daName);
            var dict = StandardFonts[name];
            _added[key] = dict;
            return _standard[name] = (key, new FieldFont(ctx, dict));
        }
    }

    /// <summary>One piece of a line: text in one font, size, colour and shift.</summary>
    private readonly record struct RichPiece(string Font, FieldFont Field, RichStyle Style, byte[] Codes, double Width);

    private sealed class RichLine(int align, double size)
    {
        public List<RichPiece> Pieces { get; } = [];
        public int Align { get; } = align;
        public double Width { get; set; }
        public double Size { get; set; } = size;

        public void Add(RichPiece piece)
        {
            if (Pieces.Count == 0) Size = 0;
            Pieces.Add(piece);
            Width += piece.Width;
            Size = Math.Max(Size, piece.Style.Size);
        }
    }

    /// <summary>Rich text ready to be written in a box: its paragraphs, its fonts and what DS and DA add.</summary>
    private sealed class RichBlock(List<RichParagraph> paragraphs, RichFonts fonts, int? dsAlign, string daState)
    {
        public RichFonts Fonts => fonts;

        /// <summary>
        /// Writes the text from the top of the box, clipped to it. Each paragraph takes the alignment its block asked
        /// for, else <paramref name="q"/>, else DS's. Lines that fall below the box are left out.
        /// </summary>
        public bool Write(ContentWriter w, double x0, double y0, double width, double height, int? q)
        {
            double inner = Math.Max(width - 2 * Padding, 0);
            var placed = new List<(RichLine Line, double X, double Baseline)>();
            double top = y0 + height - Padding;
            foreach (var line in Lay(inner, q, oneLine: false))
            {
                double baseline = top - line.Size * AscentFactor;
                if (baseline < y0 - line.Size) break;
                placed.Add((line, Left(line, x0 + Padding, inner), baseline));
                top -= line.Size * LineFactor;
            }
            Clipped(w, x0, y0, width, height, placed);
            return true;
        }

        /// <summary>
        /// Writes all the text as one line, centred up and down in the box and clipped to it, as a single line text
        /// field shows its value: paragraphs and line breaks become spaces and nothing wraps.
        /// </summary>
        public void WriteLine(ContentWriter w, double x0, double y0, double width, double height, int? q)
        {
            double inner = Math.Max(width - 2 * Padding, 0);
            var line = Lay(double.PositiveInfinity, q, oneLine: true)[0];
            double baseline = y0 + height / 2 - line.Size * CentreFactor;
            Clipped(w, x0, y0, width, height, [(line, Left(line, x0 + Padding, inner), baseline)]);
        }

        private void Clipped(ContentWriter w, double x0, double y0, double width, double height,
            List<(RichLine Line, double X, double Baseline)> placed)
        {
            w.Line("q");
            w.Op("re", x0, y0, width, height);
            w.Line("W n");
            Draw(w, placed);
            w.Line("Q");
        }

        private static double Left(RichLine line, double left, double inner) => line.Align switch
        {
            1 => left + (inner - line.Width) / 2,
            2 => left + inner - line.Width,
            _ => left,
        };

        /// <summary>
        /// The lines of the text, broken to fit <paramref name="width"/>. With <paramref name="oneLine"/> everything goes
        /// on one line: the start of each paragraph and each line break is a space.
        /// </summary>
        public List<RichLine> Lay(double width, int? q, bool oneLine)
        {
            var lines = new List<RichLine>();
            if (oneLine)
            {
                var runs = new List<RichRun>();
                foreach (var paragraph in paragraphs)
                {
                    if (runs.Count > 0) runs.Add(new RichRun(" ", paragraph.Style));
                    foreach (var run in paragraph.Runs) runs.Add(run.Text == "\n" ? run with { Text = " " } : run);
                }
                var first = paragraphs[0].Style;
                Wrap(runs, double.PositiveInfinity, new RichLine(first.Align ?? q ?? dsAlign ?? 0, first.Size), lines);
                return lines;
            }
            foreach (var paragraph in paragraphs)
            {
                int align = paragraph.Style.Align ?? q ?? dsAlign ?? 0;
                foreach (var segment in Segments(paragraph))
                {
                    if (lines.Count >= MaxLines) break;
                    Wrap(segment, width, new RichLine(align, paragraph.Style.Size), lines);
                }
            }
            return lines;
        }

        /// <summary>
        /// Writes the lines, each starting at its X on its baseline, then the lines under and through the text. Fonts,
        /// sizes, colours and shifts are written only when they change.
        /// </summary>
        public void Draw(ContentWriter w, List<(RichLine Line, double X, double Baseline)> placed)
        {
            var decorations = new List<(string Colour, double X, double Y, double Width, double Height)>();
            w.Line("BT");
            if (daState.Length > 0) w.Line(daState.TrimEnd('\n'));
            string? font = null, colour = null;
            double size = -1, rise = 0;
            foreach (var (line, left, baseline) in placed)
            {
                if (line.Pieces.Count == 0) continue;
                double x = left;
                w.Op("Tm", 1, 0, 0, 1, x, baseline);
                foreach (var piece in line.Pieces)
                {
                    var s = piece.Style;
                    if (piece.Font != font || s.Size != size)
                    {
                        font = piece.Font;
                        size = s.Size;
                        w.Line($"/{font} {ContentWriter.Format(size)} Tf");
                    }
                    if (s.Colour != colour) w.Line((colour = s.Colour).TrimEnd('\n'));
                    if (s.Rise != rise) w.Op("Ts", rise = s.Rise);
                    if (piece.Codes.Length > 0) w.Line($"<{Convert.ToHexString(piece.Codes)}> Tj");
                    // Lines under and through the text, as thick as a twentieth of its size.
                    double thickness = s.Size / 20;
                    if (s.Underline) decorations.Add((s.Colour, x, baseline + s.Rise - s.Size * 0.15, piece.Width, thickness));
                    if (s.Strike) decorations.Add((s.Colour, x, baseline + s.Rise + s.Size * 0.25, piece.Width, thickness));
                    x += piece.Width;
                }
            }
            w.Line("ET");
            foreach (var d in decorations)
            {
                w.Line(d.Colour.TrimEnd('\n'));
                w.Op("re", d.X, d.Y, d.Width, d.Height);
                w.Line("f");
            }
        }

        /// <summary>
        /// The paragraph cut at its line breaks. A break at the end of a paragraph with text makes no line of its
        /// own, as in HTML.
        /// </summary>
        private static List<List<RichRun>> Segments(RichParagraph paragraph)
        {
            var segments = new List<List<RichRun>> { new() };
            foreach (var run in paragraph.Runs)
            {
                if (run.Text == "\n") segments.Add([]);
                else segments[^1].Add(run);
            }
            if (segments.Count > 1 && segments[^1].Count == 0) segments.RemoveAt(segments.Count - 1);
            return segments;
        }

        /// <summary>Breaks the runs into lines at spaces, across runs, to fit <paramref name="width"/>.</summary>
        private void Wrap(List<RichRun> runs, double width, RichLine line, List<RichLine> lines)
        {
            // Words as pieces of text in one style each, with the style of the space before them.
            var words = new List<(RichStyle? Space, List<(string Text, RichStyle Style)> Parts)>();
            RichStyle? space = null;
            List<(string, RichStyle)>? word = null;
            foreach (var run in runs)
            {
                int start = 0;
                for (int i = 0; i <= run.Text.Length; i++)
                {
                    if (i < run.Text.Length && run.Text[i] != ' ') continue;
                    if (i > start)
                    {
                        if (word is null)
                        {
                            word = [];
                            words.Add((space, word));
                        }
                        word.Add((run.Text[start..i], run.Style));
                    }
                    if (i < run.Text.Length)
                    {
                        word = null;
                        space = run.Style;
                    }
                    start = i + 1;
                }
            }

            foreach (var (spaceStyle, parts) in words)
            {
                var pieces = parts.ConvertAll(p => Piece(p.Text, p.Style));
                double wordWidth = pieces.Sum(p => p.Width);
                if (line.Pieces.Count > 0)
                {
                    var gap = Piece(" ", spaceStyle ?? parts[0].Style);
                    if (line.Width + gap.Width + wordWidth <= width + 1e-9) line.Add(gap);
                    else
                    {
                        lines.Add(line);
                        if (lines.Count >= MaxLines) return;
                        line = new RichLine(line.Align, line.Size);
                    }
                }
                foreach (var piece in pieces) line.Add(piece);
            }
            lines.Add(line);
        }

        /// <summary>
        /// The codes and width of the text in its font. A non-breaking space is written as a space. A character the
        /// font has no code for goes out as with DA: as its "?", or left out.
        /// </summary>
        private RichPiece Piece(string text, RichStyle style)
        {
            var (name, font) = fonts.Get(style);
            var codes = font.Encode(text.Replace(' ', ' '));
            return new RichPiece(name, font, style, codes, font.Width(codes) * style.Size);
        }
    }
}
