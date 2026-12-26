using MotorPdf.Core.Content;

namespace MotorPdf.Core;

/// <summary>Draws a whole page on a device: page contents first, then the annotation appearances.</summary>
internal static class PageRenderer
{
    /// <summary>
    /// Draws <paramref name="page"/>, its crop box rotated by /Rotate, from the top left corner of the device. With
    /// <paramref name="pixelsPerPoint"/> the page keeps that exact scale, and without it the page fills the whole device.
    /// Broken operators are skipped. Only cancellation and memory exhaustion escape. <paramref name="parts"/> replaces
    /// the document's parts for this page, for options that change how colours are read. With <paramref name="print"/>
    /// the page is drawn as it prints: annotations by their Print flag, layers by their print state, and watermarks
    /// placed by /FixedPrint.
    /// </summary>
    public static RenderStats Render(ParsedDocument document, PdfPage page, IPageDevice device, EngineParts? parts = null,
        bool print = false, double? pixelsPerPoint = null)
    {
        var file = document.File;
        var resources = file.Resolve(page.Resources) as PdfDictionary;
        var ctx = new RenderContext(file, parts ?? document.Parts, document.Caches) { Print = print, PageResources = resources, Page = page.Dictionary };
        var baseMatrix = PageMatrix(page, device.Width, device.Height, pixelsPerPoint);

        var interpreter = new ContentInterpreter(ctx, device, baseMatrix, resources);
        var group = interpreter.PageGroup(page);
        if (group is not null) device.BeginGroup(group);
        try
        {
            // A clip the contents leave set outside q ... Q must not cut the annotations, which start from the
            // initial graphics state (12.5.5), so the contents run inside a saved state.
            device.SaveState();
            try
            {
                interpreter.Run(ReadContents(file, page.Dictionary, ref ctx.Errors));
            }
            finally
            {
                device.RestoreState();
            }
            DrawAnnotations(ctx, device, file, page, baseMatrix);
        }
        finally
        {
            if (group is not null) device.EndGroup();
        }
        return new RenderStats(ctx.Operators, ctx.Errors, ctx.Stopped);
    }

    /// <summary>
    /// Reads the text of <paramref name="page"/>: its contents run as for drawing, with every glyph going to
    /// <paramref name="text"/> in points of the page as it is shown, origin at the top left. With
    /// <paramref name="annotations"/>, the appearances of the visible annotations follow, the same ones Render draws.
    /// </summary>
    public static RenderStats ExtractText(ParsedDocument document, PdfPage page, TextCollector text, bool annotations = true)
    {
        var resources = document.File.Resolve(page.Resources) as PdfDictionary;
        var ctx = new RenderContext(document.File, document.Parts, document.Caches) { Text = text, PageResources = resources };
        var (width, height) = page.SizeInPoints;
        // Points of the visible page. /UserUnit is already in the page size, so user space scales to it.
        var baseMatrix = PageMatrix(page, width, height);
        var device = new NullPageDevice(Math.Max(1, (int)Math.Ceiling(width)), Math.Max(1, (int)Math.Ceiling(height)));
        new ContentInterpreter(ctx, device, baseMatrix, resources).Run(ReadContents(document.File, page.Dictionary, ref ctx.Errors));
        if (annotations) DrawAnnotations(ctx, device, document.File, page, baseMatrix);
        text.Annotation = -1;
        text.Comb = false;
        return new RenderStats(ctx.Operators, ctx.Errors, ctx.Stopped);
    }

    /// <summary>
    /// From default user space to device pixels: crop box origin, flip to y down, rotation, scale. With
    /// <paramref name="pixelsPerPoint"/> both axes take that scale (times /UserUnit), so a page whose size is not a whole
    /// number of pixels leaves its last column or row partly covered. Without it the page is stretched to
    /// <paramref name="pixelWidth"/> by <paramref name="pixelHeight"/>.
    /// </summary>
    public static Matrix PageMatrix(PdfPage page, double pixelWidth, double pixelHeight, double? pixelsPerPoint = null)
    {
        var box = page.CropBox;
        double x0 = box.X0, y0 = box.Y0, w = box.Width, h = box.Height;
        var (rotation, dispW, dispH) = page.Rotate switch
        {
            90 => (new Matrix(0, 1, 1, 0, -y0, -x0), h, w),
            180 => (new Matrix(-1, 0, 0, 1, w + x0, -y0), w, h),
            270 => (new Matrix(0, -1, -1, 0, h + y0, w + x0), h, w),
            _ => (new Matrix(1, 0, 0, -1, -x0, h + y0), w, h),
        };
        var scale = pixelsPerPoint is double s
            ? new Matrix(s * page.UserUnit, 0, 0, s * page.UserUnit, 0, 0)
            : new Matrix(pixelWidth / dispW, 0, 0, pixelHeight / dispH, 0, 0);
        return Matrix.Multiply(rotation, scale);
    }

    /// <summary>
    /// /Contents as one byte sequence: a stream, or an array of streams joined with a newline. The parts read so far
    /// count against the limit while the next one decodes, and so does the joined copy.
    /// </summary>
    internal static byte[] ReadContents(PdfFile file, PdfDictionary page, ref int errors)
    {
        var raw = file.Resolve(page.GetRaw("Contents"));
        if (raw is PdfStream single) return TryDecode(file, single, 0, ref errors) ?? [];
        if (raw is not PdfArray parts) return [];

        var decoded = new List<byte[]>();
        long total = 0;
        foreach (var item in parts.Items)
        {
            if (file.Resolve(item) is not PdfStream s) continue;
            if (TryDecode(file, s, total, ref errors) is not { } bytes) continue;
            decoded.Add(bytes);
            total += bytes.Length + 1;
        }
        if (decoded.Count == 1) return decoded[0];
        // The parts and the joined copy are alive at once.
        if (2 * total > file.Limits.MaxDecodedStreamBytes || total > Array.MaxLength)
            throw new PdfLimitException("page contents bigger than MaxDecodedStreamBytes, counting the joined copy");
        var joined = new byte[total];
        int at = 0;
        foreach (var bytes in decoded)
        {
            bytes.CopyTo(joined, at);
            at += bytes.Length;
            joined[at++] = (byte)'\n';
        }
        return joined;
    }

    private static byte[]? TryDecode(PdfFile file, PdfStream stream, long held, ref int errors)
    {
        try
        {
            return file.DecodeStream(stream, held);
        }
        catch (Exception ex) when (ContentInterpreter.IsRecoverable(ex) && ex is not PdfLimitException)
        {
            errors++;
            return null;
        }
    }

    // ---------------------------------------------------------------- annotations

    private const int FlagInvisible = 1 << 0;
    private const int FlagHidden = 1 << 1;
    private const int FlagPrint = 1 << 2;
    private const int FlagNoRotate = 1 << 4;
    private const int FlagNoView = 1 << 5;

    /// <summary>The annotation types of ISO 32000-1 and 32000-2 (12.5.6.1, table 169 and table 171).</summary>
    private static readonly HashSet<string> StandardTypes =
    [
        "Text", "Link", "FreeText", "Line", "Square", "Circle", "Polygon", "PolyLine", "Highlight", "Underline",
        "Squiggly", "StrikeOut", "Stamp", "Caret", "Ink", "Popup", "FileAttachment", "Sound", "Movie", "Widget",
        "Screen", "PrinterMark", "TrapNet", "Watermark", "3D", "Redact", "Projection", "RichMedia",
    ];
    internal const int MaxAnnotations = 10_000;

    /// <summary>
    /// Draws the normal appearance (/AP /N) of each visible annotation (ISO 32000-1, 12.5.5). When the context reads
    /// text, each glyph notes which annotation showed it.
    /// </summary>
    private static void DrawAnnotations(RenderContext ctx, IPageDevice device, PdfFile file, PdfPage page, Matrix baseMatrix)
    {
        if (page.Dictionary.GetArray(file, "Annots") is not { } annots) return;
        int count = 0;
        foreach (var item in annots.Items)
        {
            if (ctx.Stopped || ++count > MaxAnnotations) break;
            if (ctx.Text is { } text) (text.Annotation, text.Comb) = (count - 1, false);
            try
            {
                if (file.Resolve(item) is not PdfDictionary annot) continue;
                if (ctx.Text is { } reading) reading.Comb = AppearanceBuilder.IsCombField(file, annot);
                DrawAnnotation(ctx, device, file, page, annot, baseMatrix);
            }
            catch (Exception ex) when (ContentInterpreter.IsRecoverable(ex))
            {
                ctx.Errors++;
            }
        }
    }

    private static void DrawAnnotation(RenderContext ctx, IPageDevice device, PdfFile file, PdfPage page, PdfDictionary annot,
        Matrix baseMatrix)
    {
        long flags = annot.GetInteger(file, "F") ?? 0;
        // On screen Hidden and NoView hide it. On paper Hidden does, and only annotations with the Print flag print (12.5.3).
        if (ctx.Print ? (flags & FlagHidden) != 0 || (flags & FlagPrint) == 0 : (flags & (FlagHidden | FlagNoView)) != 0) return;
        var subtype = annot.GetName(file, "Subtype");
        if (subtype == "Popup") return;
        // Invisible: a type this engine has no handler for is not shown at all. Without the flag its /AP is drawn.
        if ((flags & FlagInvisible) != 0 && (subtype is null || !StandardTypes.Contains(subtype))) return;
        if (annot.GetRaw("OC") is { } oc && !ctx.OptionalContent.IsVisible(oc)) return;
        if (PdfPage.ReadBox(file, annot.GetRaw("Rect")) is not { } rect) return;
        // A usable /AP always wins. With no /AP, or a broken one, the look comes from the annotation's own entries.
        // A state dictionary whose /AS matches nothing draws nothing, as before.
        var form = Appearance(file, annot, out bool hasStates);
        if (AppearanceBuilder.IsVariableTextField(file, annot))
        {
            // Text and choice fields: a new look when there is none, or when NeedAppearances asks for it (12.7.2).
            if ((form is null && !hasStates) || AppearanceBuilder.NeedAppearances(file))
                form = AppearanceBuilder.BuildField(ctx, file, annot, rect, form) ?? form;
        }
        else if (AppearanceBuilder.IsButtonField(file, annot))
        {
            // Check boxes, radio buttons and pushbuttons: a new look only when there is no /AP. With states the file's
            // own appearances are kept even with NeedAppearances, since the value only picks one of them.
            if (form is null && !hasStates) form = AppearanceBuilder.BuildButton(ctx, file, annot, rect);
        }
        else if (form is null && !hasStates) form = AppearanceBuilder.Build(ctx, file, annot, rect);
        if (form is null) return;

        var interpreterHelper = new ContentInterpreter(ctx, device, baseMatrix, null);
        if (interpreterHelper.ReadRect(form.Dictionary.GetRaw("BBox")) is not { } bbox) return;
        var formMatrix = interpreterHelper.ReadMatrix(form.Dictionary.GetRaw("Matrix")) ?? Matrix.Identity;

        // Algorithm 8.1: the bbox through /Matrix, then the matrix that fits that box onto /Rect.
        var t = TransformedBounds(bbox, formMatrix);
        if (t.Width <= 0 || t.Height <= 0) return;
        double sx = rect.Width / t.Width, sy = rect.Height / t.Height;
        var fit = new Matrix(sx, 0, 0, sy, rect.X0 - sx * t.X0, rect.Y0 - sy * t.Y0);
        var placed = Matrix.Multiply(formMatrix, fit);
        // NoRotate, and Text always (12.5.6.4): turned back by the page's /Rotate about the top-left corner of /Rect,
        // so it stays upright and that corner stays put. NoZoom is not applied: the scale here is an output resolution,
        // not a zoom (see docs/COVERAGE.md).
        if (page.Rotate != 0 && ((flags & FlagNoRotate) != 0 || subtype == "Text"))
            placed = Matrix.Multiply(placed, Unrotate(page.Rotate, rect.X0, rect.Y1));
        if (ctx.Print && FixedPrint(file, annot, page, interpreterHelper) is { } fixedPrint) placed = Matrix.Multiply(placed, fixedPrint);
        var ctm = Matrix.Multiply(placed, baseMatrix);

        new ContentInterpreter(ctx, device, ctm, null).RunForm(form, bbox, asGroup: true);
    }

    /// <summary>
    /// Turns user space by <paramref name="rotate"/> degrees counterclockwise about (x, y), which undoes the clockwise
    /// /Rotate of the page (12.5.3, NoRotate).
    /// </summary>
    internal static Matrix Unrotate(int rotate, double x, double y)
    {
        var (cos, sin) = rotate switch { 90 => (0, 1), 180 => (-1, 0), 270 => (0, -1), _ => (1, 0) };
        // Move (x, y) to the origin, rotate, move it back.
        return new Matrix(cos, sin, -sin, cos, x - cos * x + sin * y, y - sin * x - cos * y);
    }

    /// <summary>
    /// For a Watermark annotation with /FixedPrint (12.5.6.22), what moves it on paper after it is placed on /Rect: its
    /// /Matrix, then /H and /V as fractions of the width and height of the page (the crop box). Missing entries are the
    /// identity and 0, so an empty /FixedPrint changes nothing. Null for other annotations.
    /// </summary>
    private static Matrix? FixedPrint(PdfFile file, PdfDictionary annot, PdfPage page, ContentInterpreter reader)
    {
        if (annot.GetName(file, "Subtype") != "Watermark" || annot.GetDictionary(file, "FixedPrint") is not { } fixedPrint) return null;
        var matrix = reader.ReadMatrix(fixedPrint.GetRaw("Matrix")) ?? Matrix.Identity;
        double h = fixedPrint.GetNumber(file, "H") ?? 0, v = fixedPrint.GetNumber(file, "V") ?? 0;
        if (!double.IsFinite(h) || !double.IsFinite(v)) return matrix;
        var box = page.CropBox;
        return Matrix.Multiply(matrix, new Matrix(1, 0, 0, 1, h * box.Width, v * box.Height));
    }

    /// <summary>
    /// The /N appearance: a stream, or the entry named by /AS in a state dictionary.
    /// <paramref name="hasStates"/> tells that /N is a state dictionary, even if /AS picks nothing from it.
    /// </summary>
    private static PdfStream? Appearance(PdfFile file, PdfDictionary annot, out bool hasStates)
    {
        hasStates = false;
        if (annot.GetDictionary(file, "AP") is not { } ap) return null;
        var normal = file.Resolve(ap.GetRaw("N"));
        if (normal is PdfStream s) return s;
        if (normal is not PdfDictionary states) return null;
        hasStates = true;
        // Without /AS a check box or radio button is in the state its field's V names (12.7.4.2.3).
        var state = annot.GetName(file, "AS") ?? AppearanceBuilder.FieldState(file, annot);
        return state is not null ? file.Resolve(states.GetRaw(state)) as PdfStream : null;
    }

    private static Rect TransformedBounds(Rect r, Matrix m)
    {
        var (ax, ay) = m.Transform(r.X0, r.Y0);
        var (bx, by) = m.Transform(r.X1, r.Y0);
        var (cx, cy) = m.Transform(r.X0, r.Y1);
        var (dx, dy) = m.Transform(r.X1, r.Y1);
        return new Rect(Math.Min(Math.Min(ax, bx), Math.Min(cx, dx)), Math.Min(Math.Min(ay, by), Math.Min(cy, dy)),
            Math.Max(Math.Max(ax, bx), Math.Max(cx, dx)), Math.Max(Math.Max(ay, by), Math.Max(cy, dy)));
    }
}

/// <summary>What happened while drawing a page: operators run, operators skipped, and whether a limit cut it short.</summary>
internal readonly record struct RenderStats(long Operators, int Errors, bool Stopped);
