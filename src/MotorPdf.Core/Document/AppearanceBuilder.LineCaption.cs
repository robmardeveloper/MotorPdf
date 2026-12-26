using MotorPdf.Core.Content;

namespace MotorPdf.Core;

/// <summary>
/// The caption of a line annotation (Cap, CP and CO, 12.5.6.7): the text of Contents written along the line, inside it
/// or on top of it. The standard names no font or size, so it is Helvetica at 9 points in the line colour. When RC has
/// rich text that can be read, it is shown instead of Contents, starting from that same style.
/// </summary>
internal static partial class AppearanceBuilder
{
    private const string CaptionFontName = "Helv";
    private const double CaptionSize = 9;

    /// <summary>How far below its middle a line of text has its baseline, and how deep its letters go below it, in ems.</summary>
    private const double CaptionMiddle = 0.35, CaptionDescent = 0.25;

    /// <summary>The caption font when Cap is true and Helvetica can be written, else null.</summary>
    private static FieldFont? CaptionFont(RenderContext ctx, PdfFile file, PdfDictionary annot)
    {
        if (file.Resolve(annot.GetRaw("Cap")) is not PdfBoolean { Value: true }) return null;
        var font = new FieldFont(ctx, StandardFonts["Helvetica"]);
        return font.CanWrite ? font : null;
    }

    private static PdfDictionary CaptionResources(PdfFile file) =>
        WithFont(file, null, CaptionFontName, StandardFonts["Helvetica"]);

    /// <summary>
    /// Where each line of the caption goes. (Tx, Ty) is the way the text reads. GapStart and GapEnd are the stretch of
    /// the line, measured from its start, that an inline caption covers. NaN when it covers none.
    /// </summary>
    private sealed record Caption(List<(byte[] Codes, double X, double Y)> Lines, double Tx, double Ty, double GapStart, double GapEnd)
    {
        /// <summary>Rich text instead of Lines: its lines placed around (Cx, Cy), in a frame that reads as (Tx, Ty).</summary>
        public (RichBlock Block, List<(RichLine Line, double X, double Baseline)> Placed, double Cx, double Cy)? Rich { get; init; }
    }

    private readonly partial struct Shape
    {
        /// <summary>
        /// Lays the caption out along the line from (x1, y1) to (x2, y2), already moved by its leader lines. The text
        /// always reads from left to right, or from bottom to top on a vertical line, so it is never upside down. CO
        /// moves it along the line and up from it, as the text reads. Line breaks in Contents start new lines.
        /// </summary>
        private Caption? LayCaption(FieldFont font, double x1, double y1, double x2, double y2, double lineWidth)
        {
            string text = TextOf(file, annot.GetRaw("Contents")) ?? "";
            if (text.Length > MaxText) text = text[..MaxText];
            if (text.Trim().Length == 0) return null;
            var lines = FieldLayout.Wrap(font, text, CaptionSize, double.PositiveInfinity);

            double dx = x2 - x1, dy = y2 - y1, length = Math.Sqrt(dx * dx + dy * dy);
            double ux = dx / length, uy = dy / length;
            bool flip = ux < -1e-9 || (Math.Abs(ux) <= 1e-9 && uy < 0);
            double tx = flip ? -ux : ux, ty = flip ? -uy : uy, nx = -ty, ny = tx;
            var co = Numbers("CO", 2);
            double h = co is { Count: 2 } ? co[0] : 0, v = co is { Count: 2 } ? co[1] : 0;
            bool top = annot.GetName(file, "CP") == "Top";

            double lead = CaptionSize * LineFactor;
            double cx = (x1 + x2) / 2 + tx * h + nx * v, cy = (y1 + y2) / 2 + ty * h + ny * v;
            int n = lines.Count;
            var placed = new List<(byte[] Codes, double X, double Y)>(n);
            double widest = 0;
            for (int i = 0; i < n; i++)
            {
                double tw = font.Width(lines[i]) * CaptionSize;
                widest = Math.Max(widest, tw);
                // Top: the last line just clears the stroke. Inline: the block is centred on the line.
                double up = top
                    ? lineWidth / 2 + CaptionDescent * CaptionSize + (n - 1 - i) * lead
                    : ((n - 1) / 2.0 - i) * lead - CaptionMiddle * CaptionSize;
                placed.Add((lines[i], cx - tx * tw / 2 + nx * up, cy - ty * tw / 2 + ny * up));
            }

            // An inline caption that still sits on the line breaks it, with a little room on each side.
            double gapStart = double.NaN, gapEnd = double.NaN;
            if (!top && Math.Abs(v) < n * lead / 2)
            {
                double along = length / 2 + (flip ? -h : h);
                gapStart = Math.Max(0, along - widest / 2 - Padding);
                gapEnd = Math.Min(length, along + widest / 2 + Padding);
            }
            return new Caption(placed, tx, ty, gapStart, gapEnd);
        }

        /// <summary>
        /// The rich text of RC for the caption, when Cap is true and RC can be read. Paragraphs and line breaks start
        /// new lines, and nothing wraps. Fonts not in DR are taken from the standard 14.
        /// </summary>
        public RichBlock? RichCaption(RenderContext ctx)
        {
            if (file.Resolve(annot.GetRaw("Cap")) is not PdfBoolean { Value: true }) return null;
            if (TextOf(file, annot.GetRaw("RC")) is not { } rc || rc.Trim().Length == 0) return null;
            var style = new RichStyle("Helvetica", false, false, CaptionSize, Colour("C", stroke: false) ?? "0 g", 0, false, false, null);
            var paragraphs = RichText.Parse(rc, style, MaxText);
            if (paragraphs is null || !RichText.HasText(paragraphs)) return null;
            var dr = file.Root?.GetDictionary(file, "AcroForm")?.GetDictionary(file, "DR");
            return new RichBlock(paragraphs, new RichFonts(ctx, file, dr, CaptionFontName, null), null, "");
        }

        /// <summary>
        /// Lays rich text out as <see cref="LayCaption(FieldFont, double, double, double, double, double)"/> lays out
        /// Contents, with each line as high as its largest text. Lines are centred unless their paragraph asks for
        /// another alignment, which then lines them up with the widest line.
        /// </summary>
        private Caption? LayCaption(RichBlock rich, double x1, double y1, double x2, double y2, double lineWidth)
        {
            var lines = rich.Lay(double.PositiveInfinity, 1, oneLine: false);
            if (lines.Count == 0) return null;

            double dx = x2 - x1, dy = y2 - y1, length = Math.Sqrt(dx * dx + dy * dy);
            double ux = dx / length, uy = dy / length;
            bool flip = ux < -1e-9 || (Math.Abs(ux) <= 1e-9 && uy < 0);
            double tx = flip ? -ux : ux, ty = flip ? -uy : uy, nx = -ty, ny = tx;
            var co = Numbers("CO", 2);
            double h = co is { Count: 2 } ? co[0] : 0, v = co is { Count: 2 } ? co[1] : 0;
            bool top = annot.GetName(file, "CP") == "Top";
            double cx = (x1 + x2) / 2 + tx * h + nx * v, cy = (y1 + y2) / 2 + ty * h + ny * v;

            // Baselines from the top of the block, then moved as Contents is: the middles of the first and last
            // lines either side of the line, or the last line just clearing the stroke.
            int n = lines.Count;
            var baselines = new double[n];
            double y = 0, widest = 0;
            for (int i = 0; i < n; i++)
            {
                baselines[i] = y - lines[i].Size * AscentFactor;
                y -= lines[i].Size * LineFactor;
                widest = Math.Max(widest, lines[i].Width);
            }
            double height = -y;
            double shift = top
                ? lineWidth / 2 + CaptionDescent * lines[^1].Size - baselines[^1]
                : -(baselines[0] + CaptionMiddle * lines[0].Size + baselines[^1] + CaptionMiddle * lines[^1].Size) / 2;
            var placed = new List<(RichLine Line, double X, double Baseline)>(n);
            for (int i = 0; i < n; i++)
            {
                double x = lines[i].Align switch
                {
                    0 => -widest / 2,
                    2 => widest / 2 - lines[i].Width,
                    _ => -lines[i].Width / 2,
                };
                placed.Add((lines[i], x, baselines[i] + shift));
            }

            double gapStart = double.NaN, gapEnd = double.NaN;
            if (!top && Math.Abs(v) < height / 2)
            {
                double along = length / 2 + (flip ? -h : h);
                gapStart = Math.Max(0, along - widest / 2 - Padding);
                gapEnd = Math.Min(length, along + widest / 2 + Padding);
            }
            return new Caption([], tx, ty, gapStart, gapEnd) { Rich = (rich, placed, cx, cy) };
        }

        /// <summary>The caption text, filled in the line colour C, or the rich text in its own colours.</summary>
        private void WriteCaption(ContentWriter w, Caption caption)
        {
            if (caption.Rich is { } rich)
            {
                w.Line("q");
                w.Op("cm", caption.Tx, caption.Ty, -caption.Ty, caption.Tx, rich.Cx, rich.Cy);
                rich.Block.Draw(w, rich.Placed);
                w.Line("Q");
                return;
            }
            w.Line("BT");
            w.Line(Colour("C", stroke: false) ?? "0 g");
            w.Line($"/{CaptionFontName} {ContentWriter.Format(CaptionSize)} Tf");
            foreach (var (codes, x, y) in caption.Lines)
            {
                if (codes.Length == 0) continue;
                w.Op("Tm", caption.Tx, caption.Ty, -caption.Ty, caption.Tx, x, y);
                w.Line($"<{Convert.ToHexString(codes)}> Tj");
            }
            w.Line("ET");
        }
    }
}
