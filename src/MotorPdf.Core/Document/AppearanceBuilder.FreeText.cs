using System.Globalization;
using System.Text;
using MotorPdf.Core.Content;

namespace MotorPdf.Core;

/// <summary>
/// The look of a free text annotation with no /AP (12.5.6.6): its Contents laid out in the box inside RD, in the font,
/// size and colour of DA, on IC, inside a border, with a callout line when it has one. When RC has rich text that
/// can be read, it is shown instead of Contents.
/// </summary>
internal static partial class AppearanceBuilder
{
    /// <summary>Size of the text when neither DA nor DS gives one.</summary>
    private const double FreeTextSize = 12;

    /// <summary>
    /// The standard 14 fonts DS can ask for by family, weight and style, with WinAnsi codes. Shared: nobody changes them.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, PdfDictionary> StandardFonts = MakeStandardFonts();

    private static Dictionary<string, PdfDictionary> MakeStandardFonts()
    {
        var fonts = new Dictionary<string, PdfDictionary>();
        foreach (var name in new[]
        {
            "Helvetica", "Helvetica-Bold", "Helvetica-Oblique", "Helvetica-BoldOblique",
            "Times-Roman", "Times-Bold", "Times-Italic", "Times-BoldItalic",
            "Courier", "Courier-Bold", "Courier-Oblique", "Courier-BoldOblique",
        })
            fonts[name] = new PdfDictionary(new Dictionary<PdfName, PdfObject>
            {
                [PdfName.Get("Type")] = PdfName.Get("Font"),
                [PdfName.Get("Subtype")] = PdfName.Get("Type1"),
                [PdfName.Get("BaseFont")] = PdfName.Get(name),
                [PdfName.Get("Encoding")] = PdfName.Get("WinAnsiEncoding"),
            });
        return fonts;
    }

    /// <summary>The free text look, or null when there is nothing to draw.</summary>
    public static PdfStream? BuildFreeText(RenderContext ctx, PdfFile file, PdfDictionary annot, Rect rect)
    {
        var acroForm = file.Root?.GetDictionary(file, "AcroForm");
        var dr = acroForm?.GetDictionary(file, "DR");
        var da = Parse(TextOf(file, annot.GetRaw("DA") ?? acroForm?.GetRaw("DA")));
        var ds = DefaultStyle.Parse(TextOf(file, annot.GetRaw("DS")));

        // DA's font when DR has it. Else the standard font DS names, else Helvetica, under DA's font name.
        var resources = dr;
        var fontDict = da.HasFont ? dr?.GetDictionary(file, "Font")?.GetDictionary(file, da.Font) : null;
        if (fontDict is null)
        {
            fontDict = StandardFonts[ds.StandardFont];
            resources = WithFont(file, resources, da.Font, fontDict);
        }
        var font = new FieldFont(ctx, fontDict);
        double size = da.Size > 0 ? da.Size : ds.Size ?? FreeTextSize;

        var rich = RichFreeText(ctx, file, annot, dr, da);
        var w = new ContentWriter();
        var shape = new Shape(file, annot, rect);
        if (!shape.FreeText(w, da, ds, font, size, rich)) return null;
        return Form(rect, w, Opacity(file, annot), multiply: false, rich?.Fonts.Resources() ?? resources);
    }

    /// <summary>
    /// The rich text of RC, or null when there is none, it is not well formed or it has nothing to show: then Contents
    /// is shown.
    /// </summary>
    private static RichBlock? RichFreeText(RenderContext ctx, PdfFile file, PdfDictionary annot, PdfDictionary? dr, DefaultAppearance da)
    {
        var daFont = da.HasFont ? dr?.GetDictionary(file, "Font")?.GetDictionary(file, da.Font) : null;
        return Rich(ctx, file, TextOf(file, annot.GetRaw("RC")), TextOf(file, annot.GetRaw("DS")), da, dr, daFont, MaxText);
    }

    /// <summary>
    /// Rich text ready to lay out, or null when there is none, it is not well formed or it has nothing to show. Its
    /// style is DA's font, size and colour with DS on top: what DS does not say comes from DA, and only when DA does
    /// not say it either, Helvetica 12 in black. Fonts are looked for in <paramref name="resources"/>.
    /// </summary>
    private static RichBlock? Rich(RenderContext ctx, PdfFile file, string? rc, string? ds, DefaultAppearance da,
        PdfDictionary? resources, PdfDictionary? daFont, int maxText)
    {
        if (rc is null || rc.Trim().Length == 0) return null;
        var (daFill, _, daState) = SplitColours(da.Other);
        string colour = daFill.Length > 0 ? daFill.TrimEnd('\n') : "0 g";
        var style = new RichStyle(null, false, false, da.Size > 0 ? da.Size : FreeTextSize, colour, 0, false, false, null);
        int? dsAlign = null;
        if (ds is not null && ds.Trim().Length > 0)
        {
            style = Css.Apply(style, ds);
            dsAlign = style.Align;
            style = style with { Align = null };
        }
        var paragraphs = RichText.Parse(rc, style, maxText);
        if (paragraphs is null || !RichText.HasText(paragraphs)) return null;
        return new RichBlock(paragraphs, new RichFonts(ctx, file, resources, da.Font, daFont), dsAlign, daState);
    }

    /// <summary>
    /// The parts of DS (12.7.3.4) we read: font family, weight and style, size, colour and alignment. Families are
    /// mapped to Helvetica, Times or Courier, the standard fonts every reader has.
    /// </summary>
    private readonly record struct DefaultStyle(string StandardFont, double? Size, string? Colour, int? Align)
    {
        public static DefaultStyle Parse(string? ds)
        {
            string family = "Helvetica";
            bool bold = false, italic = false;
            double? size = null;
            string? colour = null;
            int? align = null;
            foreach (var declaration in (ds ?? "").Split(';'))
            {
                int colon = declaration.IndexOf(':');
                if (colon < 0) continue;
                string property = declaration[..colon].Trim().ToLowerInvariant();
                string value = declaration[(colon + 1)..].Trim();
                switch (property)
                {
                    case "font-family": family = Family(value) ?? family; break;
                    case "font-size": size = SizeOf(value) ?? size; break;
                    case "font-weight": bold = IsBold(value); break;
                    case "font-style": italic = value.Trim().ToLowerInvariant() is "italic" or "oblique"; break;
                    case "color": colour = ColourOf(value) ?? colour; break;
                    case "text-align":
                        align = value.Trim().ToLowerInvariant() switch { "center" => 1, "right" => 2, "left" => 0, _ => align };
                        break;
                    case "font":
                        // The shorthand: style and weight words, a size, then the family list. Acrobat also writes the
                        // family first ("Helvetica,sans-serif 12.0pt"), so the size is looked for anywhere.
                        var rest = new List<string>();
                        foreach (var word in value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                        {
                            string lower = word.ToLowerInvariant();
                            if (lower is "italic" or "oblique") italic = true;
                            else if (IsBold(lower)) bold = true;
                            else if (lower is "normal") { }
                            else if (SizeOf(word.Split('/')[0]) is double s) size = s;
                            else rest.Add(word);
                        }
                        family = Family(string.Join(' ', rest)) ?? family;
                        break;
                }
            }
            return new DefaultStyle(StandardName(family, bold, italic), size, colour, align);
        }

        /// <summary>The standard 14 font of a family (Helvetica, Times or Courier) in a weight and style.</summary>
        internal static string StandardName(string family, bool bold, bool italic) => (family, bold, italic) switch
        {
            ("Times", false, false) => "Times-Roman",
            ("Times", true, false) => "Times-Bold",
            ("Times", false, true) => "Times-Italic",
            ("Times", true, true) => "Times-BoldItalic",
            (_, false, false) => family,
            (_, true, false) => family + "-Bold",
            (_, false, true) => family + "-Oblique",
            _ => family + "-BoldOblique",
        };

        private static bool IsBold(string value) =>
            value.Trim().ToLowerInvariant() is "bold" or "bolder" or "600" or "700" or "800" or "900";

        /// <summary>The first family in the list we can map, or null.</summary>
        internal static string? Family(string value)
        {
            foreach (var item in value.Split(','))
            {
                string f = item.Trim().Trim('\'', '"').ToLowerInvariant();
                if (f.Length == 0) continue;
                if (f.Contains("courier") || f is "monospace" or "consolas") return "Courier";
                if (f.Contains("times") || f is "serif" or "georgia") return "Times";
                if (f.Contains("helvetica") || f.Contains("arial") || f is "sans-serif") return "Helvetica";
            }
            return null;
        }

        /// <summary>A size in pt, px (taken as pt) or without unit, between 0 and 1000.</summary>
        private static double? SizeOf(string value)
        {
            string v = value.Trim().ToLowerInvariant();
            if (v.EndsWith("pt") || v.EndsWith("px")) v = v[..^2];
            return double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out double s)
                && double.IsFinite(s) && s > 0 ? Math.Min(s, 1000) : null;
        }

        /// <summary>#rgb, #rrggbb or rgb(r, g, b) as an rg operator.</summary>
        internal static string? ColourOf(string value)
        {
            string v = value.Trim().ToLowerInvariant();
            double[]? c = null;
            if (v.StartsWith('#') && v.Length is 4 or 7 && v[1..].All(char.IsAsciiHexDigit))
            {
                int step = v.Length == 4 ? 1 : 2;
                c = new double[3];
                for (int i = 0; i < 3; i++)
                {
                    string hex = v.Substring(1 + i * step, step);
                    if (step == 1) hex += hex;
                    c[i] = Convert.ToInt32(hex, 16) / 255.0;
                }
            }
            else if (v.StartsWith("rgb(") && v.EndsWith(')'))
            {
                var parts = v[4..^1].Split(',');
                if (parts.Length != 3) return null;
                c = new double[3];
                for (int i = 0; i < 3; i++)
                {
                    string p = parts[i].Trim();
                    bool percent = p.EndsWith('%');
                    if (!double.TryParse(percent ? p[..^1] : p, NumberStyles.Float, CultureInfo.InvariantCulture, out double n) || !double.IsFinite(n))
                        return null;
                    c[i] = Math.Clamp(percent ? n / 100 : n / 255, 0, 1);
                }
            }
            if (c is null) return null;
            return $"{ContentWriter.Format(c[0])} {ContentWriter.Format(c[1])} {ContentWriter.Format(c[2])} rg";
        }
    }

    /// <summary>
    /// DA's operators split into the fill colour, the stroke colour and the rest (text state). Each colour part keeps
    /// its colour space line, if any.
    /// </summary>
    private static (string Fill, string Stroke, string State) SplitColours(string other)
    {
        var fill = new StringBuilder();
        var stroke = new StringBuilder();
        var rest = new StringBuilder();
        foreach (var line in other.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            string op = line[(line.LastIndexOf(' ') + 1)..];
            var target = op switch
            {
                "g" or "rg" or "k" or "cs" or "sc" or "scn" => fill,
                "G" or "RG" or "K" or "CS" or "SC" or "SCN" => stroke,
                _ => rest,
            };
            target.Append(line).Append('\n');
        }
        return (fill.ToString(), stroke.ToString(), rest.ToString());
    }

    /// <summary>The same colour as a stroke colour: g becomes G, cs becomes CS and so on.</summary>
    private static string ToStroke(string fill)
    {
        var sb = new StringBuilder();
        foreach (var line in fill.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            int space = line.LastIndexOf(' ');
            sb.Append(line[..(space + 1)]).Append(line[(space + 1)..].ToUpperInvariant()).Append('\n');
        }
        return sb.ToString();
    }

    private readonly partial struct Shape
    {
        /// <summary>
        /// Writes the free text: IC behind, the border, the callout, then the text from the top of the box. The border
        /// and callout take the text colour, as Acrobat does, unless DA has its own stroke colour.
        /// </summary>
        public bool FreeText(ContentWriter w, DefaultAppearance da, DefaultStyle ds, FieldFont font, double size, RichBlock? rich)
        {
            var (daFill, daStroke, daState) = SplitColours(da.Other);
            string textColour = daFill.Length > 0 ? daFill : (ds.Colour ?? "0 g") + "\n";
            string lineColour = daStroke.Length > 0 ? daStroke : ToStroke(textColour);

            // With no text there is nothing to show: not even the border or IC.
            string text = TextOf(file, annot.GetRaw("Contents")) ?? "";
            if (text.Length > MaxText) text = text[..MaxText];
            if (rich is null && text.Trim().Length == 0) return false;

            var box = Inner(rect, "RD");
            // A typewriter annotation is plain text on the page: no border.
            bool typewriter = annot.GetName(file, "IT") == "FreeTextTypeWriter";
            var border = typewriter ? new BorderStyle(0, null) : Border();
            // A cloudy border replaces the plain one, and the text goes inside the cloud's base box.
            var cloudy = typewriter ? null : CloudyFreeText(border, border.Width > 0);
            if (cloudy is { } cb) box = cb.Box;
            double bw = cloudy is null ? Math.Min(border.Width, Math.Min(box.Width, box.Height) / 2) : 0;
            string? fill = Colour("IC", stroke: false);
            bool drawn = false;

            w.Line("q");
            if (cloudy is { } c)
            {
                WriteCloud(w, c.Cloud, border, border.Width > 0 ? lineColour.TrimEnd('\n') : null, fill);
                drawn = true;
            }
            else if (fill is not null && box.Width > 0 && box.Height > 0)
            {
                w.Line(fill);
                w.Op("re", box.X0, box.Y0, box.Width, box.Height);
                w.Line("f");
                drawn = true;
            }
            if (bw > 0)
            {
                border.Write(w, lineColour.TrimEnd('\n'));
                w.Op("w", bw);
                if (annot.GetDictionary(file, "BS")?.GetName(file, "S") == "U")
                {
                    // Underline style: one line along the bottom of the box (12.5.4).
                    w.Op("m", box.X0, box.Y0 + bw / 2);
                    w.Op("l", box.X1, box.Y0 + bw / 2);
                }
                else w.Op("re", box.X0 + bw / 2, box.Y0 + bw / 2, box.Width - bw, box.Height - bw);
                w.Line("S");
                drawn = true;
            }
            if (Callout(w, border, bw, fill, lineColour)) drawn = true;
            w.Line("Q");

            double x0 = box.X0 + bw, y0 = box.Y0 + bw, width = box.Width - 2 * bw, height = box.Height - 2 * bw;
            int? q = Number("Q") is double n && n is 0 or 1 or 2 ? (int)n : null;
            if (rich is not null) return width > 0 && height > 0 ? rich.Write(w, x0, y0, width, height, q) : drawn;
            if (!font.CanWrite || width <= 0 || height <= 0 || size <= 0) return drawn;

            WriteText(w, da.Font, daState, textColour, font, size, text, (x0, y0, width, height), q ?? ds.Align ?? 0);
            return true;
        }

        /// <summary>The callout line, from its knee or the box to (x1, y1), where LE puts its ending. False if there is none.</summary>
        private bool Callout(ContentWriter w, BorderStyle border, double bw, string? fill, string lineColour)
        {
            if (annot.GetName(file, "IT") != "FreeTextCallout" || Numbers("CL", 6) is not { Count: 4 or 6 } cl) return false;
            double lw = border.Width > 0 ? border.Width : 1;
            if (bw <= 0) new BorderStyle(lw, border.Dash).Write(w, lineColour.TrimEnd('\n'));
            if (fill is not null) w.Line(fill);
            int points = cl.Count / 2;
            w.Op("m", cl[0], cl[1]);
            for (int i = 1; i < points; i++) w.Op("l", cl[2 * i], cl[2 * i + 1]);
            w.Line("S");
            if (Direction(cl, 0, 1) is { } d)
            {
                w.Line("[] 0 d");
                Ending(w, CalloutEnding(), cl[0], cl[1], d.X, d.Y, lw, fill is not null);
            }
            return true;
        }

        /// <summary>The plain text, wrapped to the box and clipped to it, from the top.</summary>
        private static void WriteText(ContentWriter w, string fontName, string daState, string textColour, FieldFont font,
            double size, string text, (double X0, double Y0, double Width, double Height) area, int align)
        {
            var (x0, y0, width, height) = area;
            double innerWidth = Math.Max(width - 2 * Padding, 0);
            var lines = FieldLayout.Wrap(font, text, size, innerWidth);

            w.Line("q");
            w.Op("re", x0, y0, width, height);
            w.Line("W n");
            w.Line("BT");
            if (daState.Length > 0) w.Line(daState.TrimEnd('\n'));
            w.Line(textColour.TrimEnd('\n'));
            w.Line($"/{fontName} {ContentWriter.Format(size)} Tf");
            double y = y0 + height - Padding - size * AscentFactor;
            int count = 0;
            foreach (var line in lines)
            {
                if (y < y0 - size || count++ >= MaxLines) break;
                if (line.Length > 0)
                {
                    double tw = font.Width(line) * size;
                    double x = align switch
                    {
                        1 => x0 + Padding + (innerWidth - tw) / 2,
                        2 => x0 + Padding + innerWidth - tw,
                        _ => x0 + Padding,
                    };
                    w.Op("Tm", 1, 0, 0, 1, x, y);
                    w.Line($"<{Convert.ToHexString(line)}> Tj");
                }
                y -= size * LineFactor;
            }
            w.Line("ET");
            w.Line("Q");
        }

        /// <summary>LE of a free text is a single name (table 174). Some writers put an array: then its first name.</summary>
        private string CalloutEnding() => file.Resolve(annot.GetRaw("LE")) switch
        {
            PdfName n => n.Value,
            PdfArray { Count: > 0 } a when file.Resolve(a[0]) is PdfName n => n.Value,
            _ => "None",
        };
    }
}
