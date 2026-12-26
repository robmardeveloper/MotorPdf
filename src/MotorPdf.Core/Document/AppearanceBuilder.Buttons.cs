using MotorPdf.Core.Content;

namespace MotorPdf.Core;

// Appearances of button fields without an /AP: check boxes, radio buttons and pushbuttons (ISO 32000-1, 12.7.4.2).
// The standard gives each state of a check box or radio button its own appearance stream and says nothing of how a
// viewer should draw one that is missing. The look here is an own decision (see docs/COVERAGE.md): the frame from MK, and
// when the button is on its caption MK /CA, a character of ZapfDingbats as the programs that make forms write it.
internal static partial class AppearanceBuilder
{
    // Field flags of buttons (table 226), counted from bit 1.
    private const long FlagRadio = 1L << 15, FlagPushbutton = 1L << 16;

    /// <summary>The part of the box a mark takes when DA gives no size (own decision).</summary>
    private const double MarkFactor = 0.8;

    /// <summary>The ZapfDingbats characters for an on check box (a check, a20) and radio button (a dot, a71).</summary>
    private const char CheckMark = '4', RadioMark = 'l';

    /// <summary>The name the mark's font goes under when DA does not name one.</summary>
    private const string DingbatsName = "ZaDb";

    private static readonly PdfDictionary DingbatsFont = new(new Dictionary<PdfName, PdfObject>
    {
        [PdfName.Get("Type")] = PdfName.Get("Font"),
        [PdfName.Get("Subtype")] = PdfName.Get("Type1"),
        [PdfName.Get("BaseFont")] = PdfName.Get("ZapfDingbats"),
    });

    /// <summary>True for the widget of a button field.</summary>
    public static bool IsButtonField(PdfFile file, PdfDictionary annot) =>
        annot.GetName(file, "Subtype") == "Widget" && Inherited(file, annot, "FT") is PdfName { Value: "Btn" };

    /// <summary>
    /// The state of a check box or radio button whose widget has no /AS: the field's V, which names the appearance
    /// state (12.7.4.2.3). Null for anything else.
    /// </summary>
    public static string? FieldState(PdfFile file, PdfDictionary annot)
    {
        if (!IsButtonField(file, annot) || (ButtonFlags(file, annot) & FlagPushbutton) != 0) return null;
        return file.Resolve(Inherited(file, annot, "V")) is PdfName v ? v.Value : null;
    }

    private static long ButtonFlags(PdfFile file, PdfDictionary annot) =>
        file.Resolve(Inherited(file, annot, "Ff")) is PdfInteger i ? i.Value : 0;

    /// <summary>A new appearance for a button field with no /AP. Null when there is nothing to draw.</summary>
    public static PdfStream? BuildButton(RenderContext ctx, PdfFile file, PdfDictionary annot, Rect rect)
    {
        int rotation = Rotation(file, annot);
        var box = RotatedBox(rect, rotation);
        if (box.Width <= 0 || box.Height <= 0) return null;
        long flags = ButtonFlags(file, annot);
        bool push = (flags & FlagPushbutton) != 0, radio = !push && (flags & FlagRadio) != 0;

        var acroForm = file.Root?.GetDictionary(file, "AcroForm");
        var resources = acroForm?.GetDictionary(file, "DR");
        var da = Parse(TextOf(file, Inherited(file, annot, "DA") ?? acroForm?.GetRaw("DA")));
        // A mark is a ZapfDingbats character unless DA names another font: a text font would draw a "4".
        if (!push && !da.HasFont) da = da with { Font = DingbatsName };
        var fontDict = resources?.GetDictionary(file, "Font")?.GetDictionary(file, da.Font);
        if (fontDict is null)
        {
            fontDict = push ? FallbackFont : DingbatsFont;
            resources = WithFont(file, resources, da.Font, fontDict);
        }
        var font = new FieldFont(ctx, fontDict);
        var layout = new FieldLayout(file, annot, box, da, font);

        string? caption = TextOf(file, annot.GetDictionary(file, "MK")?.GetRaw("CA"));
        byte[] codes;
        if (push) codes = caption is null ? [] : font.Encode(caption);
        else
        {
            string? state = annot.GetName(file, "AS") ?? FieldState(file, annot);
            bool on = state is not null && state != "Off";
            // The mark is a code of the font, not text: its first character, as a byte.
            char mark = string.IsNullOrEmpty(caption) ? radio ? RadioMark : CheckMark : caption[0];
            // A composite font has no one byte codes to go by: its mark is the code for that character.
            codes = !on ? [] : font.IsComposite ? font.Encode(mark.ToString()) : mark < 256 ? [(byte)mark] : [];
        }

        var w = new ContentWriter();
        layout.WriteFrame(w, round: radio);
        if (push && Icon(file, annot) is { } icon)
        {
            resources = WithXObject(file, resources, IconName, icon.Reference);
            PushbuttonWithIcon(w, file, annot, layout, box, da, font, codes, icon.Bounds);
        }
        else layout.WriteCaption(w, codes, mark: !push);
        if (w.IsEmpty) return null;

        var entries = new Dictionary<PdfName, PdfObject>
        {
            [PdfName.Get("Type")] = PdfName.Get("XObject"),
            [PdfName.Get("Subtype")] = PdfName.Get("Form"),
            [PdfName.Get("BBox")] = new PdfArray([new PdfReal(0), new PdfReal(0), new PdfReal(box.Width), new PdfReal(box.Height)]),
        };
        if (resources is not null) entries[PdfName.Get("Resources")] = resources;
        AddRotation(entries, rotation);
        return new PdfStream(new PdfDictionary(entries), w.ToBytes());
    }

    // ---------------------------------------------------------------- pushbutton icons (12.7.3, table 189 and 247)

    /// <summary>The name the icon goes under in the appearance's resources.</summary>
    private const string IconName = "MotorPdfIcon";

    /// <summary>
    /// MK /I, the pushbutton's normal icon, if it is a form XObject with a usable BBox: the object as the file has it
    /// (a reference, so the icon is read once) and the box it covers once its Matrix is applied.
    /// </summary>
    private static (PdfObject Reference, Rect Bounds)? Icon(PdfFile file, PdfDictionary annot)
    {
        if (annot.GetDictionary(file, "MK") is not { } mk || mk.GetRaw("I") is not { } raw) return null;
        if (file.Resolve(raw) is not PdfStream icon || icon.Dictionary.GetName(file, "Subtype") != "Form") return null;
        if (PdfPage.ReadBox(file, icon.Dictionary.GetRaw("BBox")) is not { } b || b.Width <= 0 || b.Height <= 0) return null;
        var m = Matrix.Identity;
        if (file.Resolve(icon.Dictionary.GetRaw("Matrix")) is PdfArray a && a.Count == 6)
        {
            var n = new double[6];
            for (int i = 0; i < 6; i++)
                if (ContentWriter.Finite(file.Resolve(a[i])) is double d) n[i] = d;
                else return null;
            m = new Matrix(n[0], n[1], n[2], n[3], n[4], n[5]);
        }
        double x0 = double.MaxValue, y0 = double.MaxValue, x1 = double.MinValue, y1 = double.MinValue;
        foreach (var (px, py) in new[] { (b.X0, b.Y0), (b.X1, b.Y0), (b.X0, b.Y1), (b.X1, b.Y1) })
        {
            var (x, y) = m.Transform(px, py);
            x0 = Math.Min(x0, x); y0 = Math.Min(y0, y); x1 = Math.Max(x1, x); y1 = Math.Max(y1, y);
        }
        var bounds = new Rect(x0, y0, x1, y1);
        if (!(bounds.Width > 0 && bounds.Height > 0 && double.IsFinite(bounds.Width) && double.IsFinite(bounds.Height))) return null;
        return (raw, bounds);
    }

    /// <summary>
    /// The icon and the caption laid out by MK /TP (table 189): 0 caption only, 1 icon only, 2 caption below the icon,
    /// 3 above, 4 to its right, 5 to its left, 6 over it. The caption takes one line, the icon the rest.
    /// </summary>
    private static void PushbuttonWithIcon(ContentWriter w, PdfFile file, PdfDictionary annot, FieldLayout layout, Rect box,
        DefaultAppearance da, FieldFont font, byte[] codes, Rect icon)
    {
        var mk = annot.GetDictionary(file, "MK");
        int tp = mk?.GetInteger(file, "TP") is long t && t is >= 0 and <= 6 ? (int)t : 0;
        if (tp == 0) { layout.WriteCaption(w, codes, mark: false); return; }
        bool caption = codes.Length > 0 && font.CanWrite && tp != 1;

        var fit = mk?.GetDictionary(file, "IF");
        var inside = layout.Inside;
        // FB: the icon fits the whole box, border included.
        var area = fit is not null && fit.GetBoolean(file, "FB", false) ? box : inside;
        Rect? band = null;
        if (caption && tp is >= 2 and <= 5)
        {
            double unit = font.Width(codes);
            if (tp is 2 or 3)
            {
                double size = da.Size > 0 ? da.Size
                    : Math.Clamp(unit > 0 ? (inside.Width - 2 * Padding) / unit : AutoMaximum, AutoMinimum, AutoMaximum);
                double h = Math.Min(size * LineFactor + 2 * Padding, inside.Height);
                band = tp == 2 ? inside with { Y1 = inside.Y0 + h } : inside with { Y0 = inside.Y1 - h };
                area = tp == 2 ? area with { Y0 = band.Value.Y1 } : area with { Y1 = band.Value.Y0 };
            }
            else
            {
                double size = da.Size > 0 ? da.Size
                    : Math.Clamp((inside.Height - 2 * Padding) / LineFactor, AutoMinimum, AutoMaximum);
                double wd = Math.Min(unit * size + 2 * Padding, inside.Width);
                band = tp == 4 ? inside with { X0 = inside.X1 - wd } : inside with { X1 = inside.X0 + wd };
                area = tp == 4 ? area with { X1 = band.Value.X0 } : area with { X0 = band.Value.X1 };
            }
        }
        if (area.Width > 0 && area.Height > 0) DrawIcon(w, file, fit, area, icon);
        if (caption) layout.WriteCaption(w, codes, mark: false, band ?? inside);
    }

    /// <summary>
    /// The icon scaled into the area by IF (table 247): SW says when to scale (A always, B when the icon is bigger,
    /// S when smaller, N never), S how (A to fill both ways, P keeping its shape), and A where the space left goes.
    /// </summary>
    private static void DrawIcon(ContentWriter w, PdfFile file, PdfDictionary? fit, Rect area, Rect icon)
    {
        string when = fit?.GetName(file, "SW") ?? "A";
        bool anamorphic = fit?.GetName(file, "S") == "A";
        double ax = 0.5, ay = 0.5;
        if (fit is not null && file.Resolve(fit.GetRaw("A")) is PdfArray a && a.Count == 2
            && ContentWriter.Finite(file.Resolve(a[0])) is double fx && ContentWriter.Finite(file.Resolve(a[1])) is double fy)
            (ax, ay) = (Math.Clamp(fx, 0, 1), Math.Clamp(fy, 0, 1));

        double sx = area.Width / icon.Width, sy = area.Height / icon.Height;
        bool bigger = icon.Width > area.Width || icon.Height > area.Height;
        bool scale = when switch { "B" => bigger, "S" => !bigger, "N" => false, _ => true };
        if (!scale) sx = sy = 1;
        else if (!anamorphic) sx = sy = Math.Min(sx, sy);
        double x = area.X0 + (area.Width - icon.Width * sx) * ax - icon.X0 * sx;
        double y = area.Y0 + (area.Height - icon.Height * sy) * ay - icon.Y0 * sy;

        w.Line("q");
        w.Op("re", area.X0, area.Y0, area.Width, area.Height);
        w.Line("W n");
        w.Op("cm", sx, 0, 0, sy, x, y);
        w.Line($"/{IconName} Do");
        w.Line("Q");
    }

    /// <summary><paramref name="resources"/> with one more form XObject under <paramref name="name"/>.</summary>
    private static PdfDictionary WithXObject(PdfFile file, PdfDictionary? resources, string name, PdfObject form)
    {
        var result = new Dictionary<PdfName, PdfObject>();
        if (resources is not null) foreach (var (k, v) in resources.Entries) result[k] = v;
        var forms = new Dictionary<PdfName, PdfObject>();
        if (resources?.GetDictionary(file, "XObject") is { } old) foreach (var (k, v) in old.Entries) forms[k] = v;
        forms[PdfName.Get(name)] = form;
        result[PdfName.Get("XObject")] = new PdfDictionary(forms);
        return new PdfDictionary(result);
    }
}
