using System.Globalization;
using System.Text;
using MotorPdf.Core.Content;

namespace MotorPdf.Core;

/// <summary>
/// Builds an appearance stream for an annotation that has no usable /AP, from the entries that describe it
/// (ISO 32000-1, 12.5.6). The result is an in-memory form whose BBox is the annotation's Rect, so the usual
/// fitting of algorithm 8.1 leaves it where it is. Types whose look the standard does not define get nothing.
/// Nothing is cached: each call builds a new form, so pages can be drawn in parallel.
/// </summary>
internal static partial class AppearanceBuilder
{
    /// <summary>Coordinates read from Vertices, InkList or QuadPoints. Past this the rest is ignored.</summary>
    private const int MaxCoordinates = 200_000;

    /// <summary>The Bezier handle length that best approximates a quarter of a circle: 4(sqrt 2 - 1) / 3.</summary>
    private const double Kappa = 0.5522847498;

    private const string AlphaState = "A";

    /// <summary>The generated appearance, or null if this annotation type has no look of its own or nothing would show.</summary>
    public static PdfStream? Build(RenderContext ctx, PdfFile file, PdfDictionary annot, Rect rect)
    {
        if (annot.GetName(file, "Subtype") == "FreeText") return BuildFreeText(ctx, file, annot, rect);
        var w = new ContentWriter();
        var shape = new Shape(file, annot, rect);
        bool multiply = false;
        var captionFont = annot.GetName(file, "Subtype") == "Line" ? CaptionFont(ctx, file, annot) : null;
        var captionRich = annot.GetName(file, "Subtype") == "Line" ? shape.RichCaption(ctx) : null;
        bool drawn = annot.GetName(file, "Subtype") switch
        {
            "Square" => shape.Square(w),
            "Circle" => shape.Circle(w),
            "Line" => shape.Line(w, captionFont, captionRich),
            "PolyLine" => shape.Poly(w, closed: false),
            "Polygon" => shape.Poly(w, closed: true),
            "Ink" => shape.Ink(w),
            "Highlight" => multiply = shape.Highlight(w),
            "Underline" => shape.Markup(w, MarkupLine.Underline),
            "StrikeOut" => shape.Markup(w, MarkupLine.StrikeOut),
            "Squiggly" => shape.Markup(w, MarkupLine.Squiggly),
            "Link" => shape.Link(w),
            _ => false,
        };
        if (!drawn) return null;
        var resources = captionRich is not null ? captionRich.Fonts.Resources()
            : captionFont is null ? null : CaptionResources(file);
        return Form(rect, w, Opacity(file, annot), multiply, resources);
    }

    /// <summary>CA, the constant opacity of the whole annotation (12.5.2). 1 if missing or broken.</summary>
    private static double Opacity(PdfFile file, PdfDictionary annot) =>
        annot.GetNumber(file, "CA") is double ca && double.IsFinite(ca) ? Math.Clamp(ca, 0, 1) : 1;

    /// <summary>
    /// A rectangle with corners rounded by the radii <paramref name="rx"/> and <paramref name="ry"/>, each kept to half
    /// its side. With a radius of 0 it is a plain rectangle.
    /// </summary>
    private static void RoundedRect(ContentWriter w, double x0, double y0, double x1, double y1, double rx, double ry)
    {
        rx = Math.Clamp(rx, 0, (x1 - x0) / 2);
        ry = Math.Clamp(ry, 0, (y1 - y0) / 2);
        if (rx <= 0 || ry <= 0)
        {
            w.Op("re", x0, y0, x1 - x0, y1 - y0);
            return;
        }
        double kx = rx * Kappa, ky = ry * Kappa;
        w.Op("m", x0 + rx, y0);
        w.Op("l", x1 - rx, y0);
        w.Op("c", x1 - rx + kx, y0, x1, y0 + ry - ky, x1, y0 + ry);
        w.Op("l", x1, y1 - ry);
        w.Op("c", x1, y1 - ry + ky, x1 - rx + kx, y1, x1 - rx, y1);
        w.Op("l", x0 + rx, y1);
        w.Op("c", x0 + rx - kx, y1, x0, y1 - ry + ky, x0, y1 - ry);
        w.Op("l", x0, y0 + ry);
        w.Op("c", x0, y0 + ry - ky, x0 + rx - kx, y0, x0 + rx, y0);
        w.Line("h");
    }

    /// <summary>
    /// The corner radii of the Border array (table 164), or 0 when BS is present (then Border is ignored), the array is
    /// missing or short, or a radius is not a positive number.
    /// </summary>
    private static (double X, double Y) BorderRadii(PdfFile file, PdfDictionary annot)
    {
        if (annot.GetDictionary(file, "BS") is not null) return (0, 0);
        if (file.Resolve(annot.GetRaw("Border")) is not PdfArray b || b.Count < 3) return (0, 0);
        double rx = ContentWriter.Finite(file.Resolve(b[0])) is double x && x > 0 ? x : 0;
        double ry = ContentWriter.Finite(file.Resolve(b[1])) is double y && y > 0 ? y : 0;
        return (rx, ry);
    }

    /// <summary>An ellipse inscribed in the box, as four Bezier curves.</summary>
    private static void Ellipse(ContentWriter w, double x0, double y0, double x1, double y1)
    {
        double cx = (x0 + x1) / 2, cy = (y0 + y1) / 2, rx = (x1 - x0) / 2, ry = (y1 - y0) / 2;
        double kx = rx * Kappa, ky = ry * Kappa;
        w.Op("m", cx + rx, cy);
        w.Op("c", cx + rx, cy + ky, cx + kx, cy + ry, cx, cy + ry);
        w.Op("c", cx - kx, cy + ry, cx - rx, cy + ky, cx - rx, cy);
        w.Op("c", cx - rx, cy - ky, cx - kx, cy - ry, cx, cy - ry);
        w.Op("c", cx + kx, cy - ry, cx + rx, cy - ky, cx + rx, cy);
        w.Line("h");
    }

    /// <summary>
    /// The form: BBox = Rect, the given resources (fonts), and an ExtGState for opacity and blending when they are not
    /// the default. Our content uses no other ExtGState, so ours replaces any the resources bring.
    /// </summary>
    private static PdfStream Form(Rect rect, ContentWriter content, double opacity, bool multiply, PdfDictionary? resources = null)
    {
        var entries = new Dictionary<PdfName, PdfObject>
        {
            [PdfName.Get("Type")] = PdfName.Get("XObject"),
            [PdfName.Get("Subtype")] = PdfName.Get("Form"),
            [PdfName.Get("BBox")] = new PdfArray([new PdfReal(rect.X0), new PdfReal(rect.Y0), new PdfReal(rect.X1), new PdfReal(rect.Y1)]),
        };
        var own = new Dictionary<PdfName, PdfObject>();
        if (resources is not null) foreach (var (k, v) in resources.Entries) own[k] = v;
        byte[] bytes = content.ToBytes();
        if (opacity < 1 || multiply)
        {
            var state = new Dictionary<PdfName, PdfObject>();
            if (opacity < 1)
            {
                state[PdfName.Get("CA")] = new PdfReal(opacity);
                state[PdfName.Get("ca")] = new PdfReal(opacity);
            }
            if (multiply) state[PdfName.Get("BM")] = PdfName.Get("Multiply");
            var states = new Dictionary<PdfName, PdfObject> { [PdfName.Get(AlphaState)] = new PdfDictionary(state) };
            own[PdfName.Get("ExtGState")] = new PdfDictionary(states);
            bytes = [.. Encoding.ASCII.GetBytes($"/{AlphaState} gs\n"), .. bytes];
        }
        if (own.Count > 0) entries[PdfName.Get("Resources")] = new PdfDictionary(own);
        return new PdfStream(new PdfDictionary(entries), bytes);
    }

    private enum MarkupLine { Underline, StrikeOut, Squiggly }

    /// <summary>Reads the entries that shape an annotation and writes the drawing.</summary>
    private readonly partial struct Shape(PdfFile file, PdfDictionary annot, Rect rect)
    {
        // ------------------------------------------------------------ Square and Circle (12.5.6.8)

        public bool Square(ContentWriter w) => Closed(w, ellipse: false);

        public bool Circle(ContentWriter w) => Closed(w, ellipse: true);

        private bool Closed(ContentWriter w, bool ellipse)
        {
            var border = Border();
            string? stroke = border.Width > 0 ? Colour("C", stroke: true) : null;
            string? fill = Colour("IC", stroke: false);
            if (stroke is null && fill is null) return false;
            if (CloudyClosed(w, ellipse, border, stroke, fill)) return true;

            // Inside RD, then half the line width in, so the whole stroke stays inside Rect.
            var box = Inner(rect, "RD");
            double half = stroke is null ? 0 : border.Width / 2;
            double x0 = box.X0 + half, y0 = box.Y0 + half, x1 = box.X1 - half, y1 = box.Y1 - half;
            if (x1 <= x0 || y1 <= y0) return false;

            w.Line("q");
            if (stroke is not null) border.Write(w, stroke);
            if (fill is not null) w.Line(fill);
            if (ellipse) Ellipse(w, x0, y0, x1, y1);
            else w.Op("re", x0, y0, x1 - x0, y1 - y0);
            w.Line(stroke is null ? "f" : fill is null ? "S" : "B");
            w.Line("Q");
            return true;
        }

        // ------------------------------------------------------------ Link (12.5.6.5)

        /// <summary>
        /// The border of a link, inside Rect, in the colour C (table 164). No C, an empty C or a width of 0 draws nothing.
        /// Width and dashes come from BS, else from Border with its corner radii. BS /U is one line along the bottom.
        /// Bevelled and inset styles are drawn as a plain line.
        /// </summary>
        public bool Link(ContentWriter w)
        {
            if (annot.GetRaw("C") is null || Colour("C", stroke: true) is not { } stroke) return false;
            var border = Border();
            if (border.Width <= 0) return false;
            double half = border.Width / 2;
            double x0 = rect.X0 + half, y0 = rect.Y0 + half, x1 = rect.X1 - half, y1 = rect.Y1 - half;
            if (x1 <= x0 || y1 <= y0) return false;
            w.Line("q");
            border.Write(w, stroke);
            if (annot.GetDictionary(file, "BS")?.GetName(file, "S") == "U")
            {
                w.Op("m", rect.X0, y0);
                w.Op("l", rect.X1, y0);
            }
            else
            {
                var (rx, ry) = BorderRadii(file, annot);
                RoundedRect(w, x0, y0, x1, y1, rx, ry);
            }
            w.Line("S");
            w.Line("Q");
            return true;
        }

        // ------------------------------------------------------------ Line (12.5.6.7)

        /// <summary>The line, its leader lines and endings, and its caption when <paramref name="captionFont"/> is given.</summary>
        public bool Line(ContentWriter w, FieldFont? captionFont = null, RichBlock? captionRich = null)
        {
            var l = Numbers("L", 4);
            if (l is null || l.Count < 4) return false;
            var border = Border();
            if (border.Width <= 0 || Colour("C", stroke: true) is not { } stroke) return false;
            string? fill = Colour("IC", stroke: false);

            var (x1, y1, x2, y2) = (l[0], l[1], l[2], l[3]);
            double dx = x2 - x1, dy = y2 - y1, length = Math.Sqrt(dx * dx + dy * dy);
            if (!(length > 0)) return false;
            double ux = dx / length, uy = dy / length;

            w.Line("q");
            border.Write(w, stroke);
            if (fill is not null) w.Line(fill);

            // Leader lines (LL, LLE, LLO): the line moves LL along the clockwise normal, and short lines join it
            // to its endpoints, starting LLO away from them and going LLE past the line.
            double ll = Number("LL") ?? 0, lle = Math.Max(0, Number("LLE") ?? 0), llo = Math.Max(0, Number("LLO") ?? 0);
            if (ll != 0)
            {
                double nx = uy, ny = -ux, sign = Math.Sign(ll);
                foreach (var (px, py) in new[] { (x1, y1), (x2, y2) })
                {
                    w.Op("m", px + nx * sign * llo, py + ny * sign * llo);
                    w.Op("l", px + nx * (ll + sign * lle), py + ny * (ll + sign * lle));
                    w.Line("S");
                }
                (x1, y1, x2, y2) = (x1 + nx * ll, y1 + ny * ll, x2 + nx * ll, y2 + ny * ll);
            }

            var caption = captionRich is not null ? LayCaption(captionRich, x1, y1, x2, y2, border.Width)
                : captionFont is null ? null : LayCaption(captionFont, x1, y1, x2, y2, border.Width);
            if (caption is { } c && c.GapEnd > c.GapStart)
            {
                // Broken where an inline caption sits.
                if (c.GapStart > 0) Segment(w, x1, y1, ux, uy, 0, c.GapStart);
                if (c.GapEnd < length) Segment(w, x1, y1, ux, uy, c.GapEnd, length);
            }
            else
            {
                w.Op("m", x1, y1);
                w.Op("l", x2, y2);
                w.Line("S");
            }
            var (start, end) = Endings();
            Ending(w, start, x1, y1, -ux, -uy, border.Width, fill is not null);
            Ending(w, end, x2, y2, ux, uy, border.Width, fill is not null);
            w.Line("Q");
            if (caption is not null) WriteCaption(w, caption);
            return true;
        }

        /// <summary>Strokes the stretch of the line from <paramref name="from"/> to <paramref name="to"/> along (ux, uy).</summary>
        private static void Segment(ContentWriter w, double x, double y, double ux, double uy, double from, double to)
        {
            w.Op("m", x + ux * from, y + uy * from);
            w.Op("l", x + ux * to, y + uy * to);
            w.Line("S");
        }

        // ------------------------------------------------------------ PolyLine and Polygon (12.5.6.9)

        public bool Poly(ContentWriter w, bool closed)
        {
            var v = Numbers("Vertices", MaxCoordinates);
            if (v is null || v.Count < 4) return false;
            var border = Border();
            string? stroke = border.Width > 0 ? Colour("C", stroke: true) : null;
            string? fill = closed ? Colour("IC", stroke: false) : null;
            if (stroke is null && fill is null) return false;
            if (closed && CloudyPolygon(w, border, stroke, fill)) return true;

            w.Line("q");
            if (stroke is not null) border.Write(w, stroke);
            if (fill is not null) w.Line(fill);
            int points = v.Count / 2;
            w.Op("m", v[0], v[1]);
            for (int i = 1; i < points; i++) w.Op("l", v[2 * i], v[2 * i + 1]);
            if (closed) w.Line(stroke is null ? "f" : fill is null ? "s" : "b");
            else w.Line("S");

            if (!closed && stroke is not null)
            {
                string? endingFill = Colour("IC", stroke: false);
                if (endingFill is not null) w.Line(endingFill);
                var (start, end) = Endings();
                if (Direction(v, 0, 1) is { } s) Ending(w, start, v[0], v[1], s.X, s.Y, border.Width, endingFill is not null);
                if (Direction(v, points - 1, points - 2) is { } e)
                    Ending(w, end, v[2 * points - 2], v[2 * points - 1], e.X, e.Y, border.Width, endingFill is not null);
            }
            w.Line("Q");
            return true;
        }

        /// <summary>Unit vector from vertex <paramref name="previous"/> to vertex <paramref name="at"/>: the way the line leaves at that end.</summary>
        private static (double X, double Y)? Direction(List<double> v, int at, int previous)
        {
            double dx = v[2 * at] - v[2 * previous], dy = v[2 * at + 1] - v[2 * previous + 1];
            double length = Math.Sqrt(dx * dx + dy * dy);
            return length > 0 ? (dx / length, dy / length) : null;
        }

        // ------------------------------------------------------------ Ink (12.5.6.13)

        public bool Ink(ContentWriter w)
        {
            if (file.Resolve(annot.GetRaw("InkList")) is not PdfArray list) return false;
            var border = Border();
            if (border.Width <= 0 || Colour("C", stroke: true) is not { } stroke) return false;

            var body = new ContentWriter();
            int budget = MaxCoordinates;
            foreach (var item in list.Items)
            {
                if (budget <= 0) break;
                var path = NumberList(file.Resolve(item), budget);
                if (path is null || path.Count < 2) continue;
                budget -= path.Count;
                body.Op("m", path[0], path[1]);
                // A single point still leaves a round dot.
                if (path.Count < 4) body.Op("l", path[0], path[1]);
                for (int i = 2; i + 1 < path.Count; i += 2) body.Op("l", path[i], path[i + 1]);
                body.Line("S");
            }
            if (body.IsEmpty) return false;

            w.Line("q");
            border.Write(w, stroke);
            w.Line("1 J 1 j");
            w.Append(body);
            w.Line("Q");
            return true;
        }

        // ------------------------------------------------------------ text markup (12.5.6.10)

        /// <summary>
        /// Each quadrilateral filled with C (yellow if C is missing), in Multiply so the text below stays readable.
        /// The standard gives the points counterclockwise but writers use other orders, so the four points are
        /// sorted by angle around their centre: any order gives the same shape, also on rotated text.
        /// </summary>
        public bool Highlight(ContentWriter w)
        {
            string? fill = annot.GetRaw("C") is null ? "1 1 0 rg" : Colour("C", stroke: false);
            if (fill is null) return false;
            var quads = Quads();
            if (quads.Count == 0) return false;
            w.Line(fill);
            Span<(double X, double Y)> p = stackalloc (double, double)[4];
            foreach (var q in quads)
            {
                p[0] = (q.X1, q.Y1); p[1] = (q.X2, q.Y2); p[2] = (q.X3, q.Y3); p[3] = (q.X4, q.Y4);
                double cx = (q.X1 + q.X2 + q.X3 + q.X4) / 4, cy = (q.Y1 + q.Y2 + q.Y3 + q.Y4) / 4;
                p.Sort((a, b) => Math.Atan2(a.Y - cy, a.X - cx).CompareTo(Math.Atan2(b.Y - cy, b.X - cx)));
                w.Op("m", p[0].X, p[0].Y);
                for (int i = 1; i < 4; i++) w.Op("l", p[i].X, p[i].Y);
                w.Line("h");
            }
            w.Line("f");
            return true;
        }

        public bool Markup(ContentWriter w, MarkupLine kind)
        {
            if (Colour("C", stroke: true) is not { } stroke) return false;
            var quads = Quads();
            if (quads.Count == 0) return false;
            w.Line(stroke);
            bool any = false;
            int teeth = MaxSquiggleSteps;
            foreach (var q in quads)
            {
                // The text runs along the edge (x1, y1)-(x2, y2) (table 179), in the order of the standard and in
                // the one Acrobat writes. Its up is that direction turned a quarter to the left, so the bottom is the
                // side of the points furthest against it, whatever order the other two come in. A first edge of
                // length 0 leaves the text level.
                double ux = q.X2 - q.X1, uy = q.Y2 - q.Y1, edge = Math.Sqrt(ux * ux + uy * uy);
                if (edge > 0 && double.IsFinite(edge)) { ux /= edge; uy /= edge; }
                else { ux = 1; uy = 0; }
                double nx = -uy, ny = ux;
                double s0 = double.MaxValue, s1 = double.MinValue, t0 = double.MaxValue, t1 = double.MinValue;
                foreach (var (px, py) in (ReadOnlySpan<(double, double)>)[(q.X1, q.Y1), (q.X2, q.Y2), (q.X3, q.Y3), (q.X4, q.Y4)])
                {
                    double along = px * ux + py * uy, across = px * nx + py * ny;
                    s0 = Math.Min(s0, along); s1 = Math.Max(s1, along);
                    t0 = Math.Min(t0, across); t1 = Math.Max(t1, across);
                }
                double height = t1 - t0;
                if (!(height > 0) || !(s1 > s0) || !double.IsFinite(height) || !double.IsFinite(s1 - s0)) continue;
                any = true;
                // The line runs along the text at a fraction of the height and its width grows with the text size.
                w.Op("w", height * MarkupWidth);
                double at = kind == MarkupLine.StrikeOut ? 0.5 : kind == MarkupLine.Underline ? UnderlineAt : SquiggleAt;
                double t = t0 + height * at;
                double ax = s0 * ux + t * nx, ay = s0 * uy + t * ny, bx = s1 * ux + t * nx, by = s1 * uy + t * ny;
                if (kind == MarkupLine.Squiggly) teeth -= Squiggle(w, ax, ay, bx, by, nx, ny, height, teeth);
                else
                {
                    w.Op("m", ax, ay);
                    w.Op("l", bx, by);
                    w.Line("S");
                }
            }
            return any;
        }

        /// <summary>
        /// A wavy line from a to b with its teeth towards n, at most <paramref name="budget"/> teeth: the steps it took.
        /// With the budget spent the rest of the annotation's squiggles are straight lines, so a file with many long
        /// quadrilaterals cannot make the appearance grow without end.
        /// </summary>
        private static int Squiggle(ContentWriter w, double ax, double ay, double bx, double by, double nx, double ny, double height, int budget)
        {
            double dx = bx - ax, dy = by - ay, length = Math.Sqrt(dx * dx + dy * dy);
            if (!(length > 0)) return 0;
            double period = Math.Max(height * SquigglePeriod, 0.5), amplitude = height * SquiggleAmplitude;
            int steps = (int)Math.Min(Math.Ceiling(length / (period / 2)), Math.Min(10_000, Math.Max(budget, 0)));
            if (steps <= 1)
            {
                w.Op("m", ax, ay);
                w.Op("l", bx, by);
                w.Line("S");
                return 0;
            }
            w.Op("m", ax, ay);
            for (int i = 1; i <= steps; i++)
            {
                double t = Math.Min(1, i * (period / 2) / length);
                double up = i % 2 == 1 ? amplitude : 0;
                w.Op("l", ax + dx * t + nx * up, ay + dy * t + ny * up);
            }
            // A wave cut short by the budget ends in a straight stretch to b.
            if (steps * (period / 2) < length) w.Op("l", bx, by);
            w.Line("S");
            return steps;
        }

        // ------------------------------------------------------------ line endings (table 176)

        private (string Start, string End) Endings()
        {
            if (file.Resolve(annot.GetRaw("LE")) is not PdfArray le) return ("None", "None");
            var f = file;
            string Name(int i) => i < le.Count && f.Resolve(le[i]) is PdfName n ? n.Value : "None";
            return (Name(0), Name(1));
        }

        /// <summary>
        /// Draws one line ending at (x, y). (ux, uy) is the unit vector pointing out of the line at that end.
        /// Sizes grow with the line width so the ending stays visible on thick lines.
        /// </summary>
        private static void Ending(ContentWriter w, string style, double x, double y, double ux, double uy, double width, bool filled)
        {
            double size = Math.Max(EndingMinimum, width * EndingFactor);
            double nx = -uy, ny = ux; // perpendicular
            string closedPaint = filled ? "b" : "s";
            switch (style)
            {
                case "Square":
                    {
                        double h = size / 2;
                        w.Op("m", x + (ux + nx) * h, y + (uy + ny) * h);
                        w.Op("l", x + (-ux + nx) * h, y + (-uy + ny) * h);
                        w.Op("l", x + (-ux - nx) * h, y + (-uy - ny) * h);
                        w.Op("l", x + (ux - nx) * h, y + (uy - ny) * h);
                        w.Line(closedPaint);
                        break;
                    }
                case "Circle":
                    Ellipse(w, x - size / 2, y - size / 2, x + size / 2, y + size / 2);
                    w.Line(closedPaint);
                    break;
                case "Diamond":
                    {
                        double h = size / 2;
                        w.Op("m", x + ux * h, y + uy * h);
                        w.Op("l", x + nx * h, y + ny * h);
                        w.Op("l", x - ux * h, y - uy * h);
                        w.Op("l", x - nx * h, y - ny * h);
                        w.Line(closedPaint);
                        break;
                    }
                case "OpenArrow":
                case "ClosedArrow":
                    Arrow(w, x, y, ux, uy, size, style == "ClosedArrow" ? closedPaint : null);
                    break;
                case "ROpenArrow":
                case "RClosedArrow":
                    // Pointing back along the line: the tip is one arrow length inside.
                    Arrow(w, x - ux * size, y - uy * size, -ux, -uy, size, style == "RClosedArrow" ? closedPaint : null);
                    break;
                case "Butt":
                    w.Op("m", x + nx * size / 2, y + ny * size / 2);
                    w.Op("l", x - nx * size / 2, y - ny * size / 2);
                    w.Line("S");
                    break;
                case "Slash":
                    {
                        // 30 degrees clockwise from the perpendicular.
                        double c = Math.Cos(Math.PI / 6), s = Math.Sin(Math.PI / 6);
                        double sx = nx * c + ny * s, sy = -nx * s + ny * c;
                        w.Op("m", x + sx * size / 2, y + sy * size / 2);
                        w.Op("l", x - sx * size / 2, y - sy * size / 2);
                        w.Line("S");
                        break;
                    }
            }
        }

        /// <summary>An arrowhead with its tip at (x, y) pointing along (ux, uy), 30 degrees each side.</summary>
        private static void Arrow(ContentWriter w, double x, double y, double ux, double uy, double size, string? closePaint)
        {
            double c = Math.Cos(Math.PI / 6), s = Math.Sin(Math.PI / 6);
            double ax = -ux * c + uy * s, ay = -uy * c - ux * s;   // back and to one side
            double bx = -ux * c - uy * s, by = -uy * c + ux * s;   // back and to the other side
            w.Op("m", x + ax * size, y + ay * size);
            w.Op("l", x, y);
            w.Op("l", x + bx * size, y + by * size);
            w.Line(closePaint ?? "S");
        }

        // ------------------------------------------------------------ reading entries

        private double? Number(string key) => annot.GetNumber(file, key) is double d && double.IsFinite(d) ? d : null;

        private List<double>? Numbers(string key, int max) => NumberList(file.Resolve(annot.GetRaw(key)), max);

        /// <summary>The numbers of an array, stopping at the first that is not a finite number, at most <paramref name="max"/>.</summary>
        private List<double>? NumberList(PdfObject value, int max)
        {
            if (value is not PdfArray a) return null;
            var list = new List<double>(Math.Min(a.Count, max));
            foreach (var item in a.Items)
            {
                if (list.Count >= max) break;
                if (ContentWriter.Finite(file.Resolve(item)) is not double d) break;
                list.Add(d);
            }
            return list;
        }

        private readonly record struct Quad(double X1, double Y1, double X2, double Y2, double X3, double Y3, double X4, double Y4);

        private List<Quad> Quads()
        {
            var v = Numbers("QuadPoints", MaxCoordinates) ?? [];
            var quads = new List<Quad>(v.Count / 8);
            for (int i = 0; i + 7 < v.Count; i += 8)
                quads.Add(new Quad(v[i], v[i + 1], v[i + 2], v[i + 3], v[i + 4], v[i + 5], v[i + 6], v[i + 7]));
            return quads;
        }

        /// <summary>
        /// The colour operator for C or IC: 1 number is gray, 3 RGB, 4 CMYK. An empty array means no colour (null).
        /// A missing C draws in black, as viewers do. A missing IC means no fill.
        /// </summary>
        private string? Colour(string key, bool stroke)
        {
            if (annot.GetRaw(key) is null) return key == "C" ? (stroke ? "0 G" : "0 g") : null;
            if (file.Resolve(annot.GetRaw(key)) is not PdfArray a) return null;
            var c = NumberList(a, 4);
            if (c is null || c.Count != a.Count) return null;
            var op = (c.Count, stroke) switch
            {
                (1, true) => "G", (1, false) => "g",
                (3, true) => "RG", (3, false) => "rg",
                (4, true) => "K", (4, false) => "k",
                _ => null,
            };
            if (op is null) return null;
            var sb = new StringBuilder();
            foreach (double v in c) sb.Append(ContentWriter.Format(Math.Clamp(v, 0, 1))).Append(' ');
            return sb.Append(op).ToString();
        }

        /// <summary>Rect made smaller by the four differences in <paramref name="key"/> (left, top, right, bottom), if they fit.</summary>
        private Rect Inner(Rect r, string key)
        {
            var d = Numbers(key, 4);
            if (d is null || d.Count < 4 || d.Exists(v => v < 0)) return r;
            if (d[0] + d[2] >= r.Width || d[1] + d[3] >= r.Height) return r;
            return new Rect(r.X0 + d[0], r.Y0 + d[3], r.X1 - d[2], r.Y1 - d[1]);
        }

        /// <summary>Line width and dashes from BS (12.5.4), or else from the older Border array (table 164).</summary>
        private BorderStyle Border()
        {
            if (annot.GetDictionary(file, "BS") is { } bs)
            {
                double width = Width(bs.GetNumber(file, "W"));
                // Style D without D dashes by [3]. A D that is not valid draws solid.
                double[]? dash = bs.GetName(file, "S") != "D" ? null
                    : bs.GetRaw("D") is { } d ? Dash(file.Resolve(d)) : [3];
                return new BorderStyle(width, dash);
            }
            if (file.Resolve(annot.GetRaw("Border")) is PdfArray b && b.Count >= 3)
                return new BorderStyle(Width(ContentWriter.Finite(file.Resolve(b[2]))), b.Count >= 4 ? Dash(file.Resolve(b[3])) : null);
            return new BorderStyle(1, null);
        }

        private static double Width(double? w) => w is double d ? Math.Clamp(d, 0, MaxWidth) : 1;

        /// <summary>A dash array of non-negative numbers, not all zero. Anything else draws solid.</summary>
        private double[]? Dash(PdfObject value)
        {
            var d = NumberList(value, 16);
            if (d is null || d.Count == 0 || d.Exists(v => v < 0) || d.TrueForAll(v => v == 0)) return null;
            return [.. d];
        }
    }

    private const double MaxWidth = 1000;

    // Sizes of things the standard leaves to the viewer.
    private const double EndingMinimum = 3, EndingFactor = 3;
    private const int MaxSquiggleSteps = 100_000;
    private const double MarkupWidth = 1.0 / 14, UnderlineAt = 1.0 / 14, SquiggleAt = 0, SquigglePeriod = 0.25, SquiggleAmplitude = 1.0 / 7;

    private readonly record struct BorderStyle(double Width, double[]? Dash)
    {
        public void Write(ContentWriter w, string strokeColour)
        {
            w.Op("w", Width);
            if (Dash is not null)
            {
                var sb = new StringBuilder("[");
                foreach (double d in Dash) sb.Append(ContentWriter.Format(d)).Append(' ');
                w.Line(sb.Append("] 0 d").ToString());
            }
            w.Line(strokeColour);
        }
    }

    /// <summary>Writes content stream operators with numbers in a fixed, culture-free format.</summary>
    private sealed class ContentWriter
    {
        private readonly StringBuilder _sb = new();

        public bool IsEmpty => _sb.Length == 0;

        public void Line(string text) => _sb.Append(text).Append('\n');

        public void Append(ContentWriter other) => _sb.Append(other._sb);

        public void Op(string op, params ReadOnlySpan<double> operands)
        {
            foreach (double v in operands) _sb.Append(Format(v)).Append(' ');
            _sb.Append(op).Append('\n');
        }

        public byte[] ToBytes() => Encoding.ASCII.GetBytes(_sb.ToString());

        /// <summary>Up to 4 decimals, no exponent. Values too large for a content stream are clamped.</summary>
        public static string Format(double v)
        {
            if (!double.IsFinite(v)) v = 0;
            v = Math.Clamp(v, -1e9, 1e9);
            return v.ToString("0.####", CultureInfo.InvariantCulture);
        }

        public static double? Finite(PdfObject o) => o switch
        {
            PdfInteger i => i.Value,
            PdfReal r when double.IsFinite(r.Value) => r.Value,
            _ => null,
        };
    }
}
