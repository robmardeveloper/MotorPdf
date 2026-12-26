namespace MotorPdf.Core.Content;

// Text objects and text showing (ISO 32000-1, 9.4 and 9.6), including Type3 glyphs (9.6.5).
internal sealed partial class ContentInterpreter
{
    private Matrix _textMatrix = Matrix.Identity;
    private Matrix _lineMatrix = Matrix.Identity;

    /// <summary>Glyph outlines collected for clipping (render modes 4 to 7), in device pixels, applied at ET.</summary>
    private PdfPath? _textClip;

    /// <summary>
    /// Paths ShowText can reuse, so the outlines of a string do not grow a new list every time. A stack, not one field,
    /// because a Type 3 glyph can show text again while the outer string is still being collected.
    /// </summary>
    private readonly Stack<PdfPath> _sparePaths = new();

    /// <summary>True while the current text object is wrapped in a knockout group (TK, 9.3.8).</summary>
    private bool _textGroup;

    private readonly record struct TextObject(Matrix Text, Matrix Line, PdfPath? Clip, bool Group);

    private TextObject SaveTextObject() => new(_textMatrix, _lineMatrix, _textClip, _textGroup);

    private void RestoreTextObject(TextObject t) => (_textMatrix, _lineMatrix, _textClip, _textGroup) = (t.Text, t.Line, t.Clip, t.Group);

    /// <summary>
    /// With TK on, glyphs that overlap inside one text object must not add up their alpha or blend with each other.
    /// When the text would be painted with alpha below 1 or a blend mode other than Normal, BT opens a non-isolated
    /// knockout group over the whole device and ET closes it. Opaque Normal text looks the same either way.
    /// </summary>
    private void BeginTextGroup()
    {
        EndTextGroup();
        if (Hidden || !_gs.TextKnockout) return;
        if (_gs.FillAlpha >= 1 && _gs.StrokeAlpha >= 1 && _gs.Blend == BlendMode.Normal) return;
        _device.BeginGroup(new TransparencyGroup(
            new Rect(0, 0, _device.Width, _device.Height), Matrix.Identity, null,
            Isolated: false, Knockout: true, Compositing.Normal, null));
        _textGroup = true;
    }

    private void EndTextGroup()
    {
        if (!_textGroup) return;
        _textGroup = false;
        _device.EndGroup();
    }

    private static Matrix Translation(double x, double y) => new(1, 0, 0, 1, x, y);

    private void ExecuteText(string op, List<PdfObject> args)
    {
        switch (op)
        {
            case "BT":
                _textMatrix = _lineMatrix = Matrix.Identity;
                _textClip = null;
                BeginTextGroup();
                break;
            case "ET":
                EndTextGroup();
                if (_textClip is not null) _device.Clip(_textClip, FillRule.NonZero);
                _textClip = null;
                break;

            case "Tc": if (Number(args) is { } tc) _gs.CharSpacing = tc; break;
            case "Tw": if (Number(args) is { } tw) _gs.WordSpacing = tw; break;
            case "Tz": if (Number(args) is { } tz) _gs.HorizontalScaling = tz / 100; break;
            case "TL": if (Number(args) is { } tl) _gs.Leading = tl; break;
            case "Ts": if (Number(args) is { } ts) _gs.Rise = ts; break;
            case "Tr": if (Number(args) is { } tr) _gs.RenderMode = Math.Clamp((int)tr, 0, 7); break;
            case "Tf":
                if (args.Count >= 2 && args[^2] is PdfName fontName && ToNumber(args[^1]) is { } size)
                {
                    _gs.FontSize = size;
                    _gs.Font = Resource("Font", fontName.Value) is PdfDictionary fontDict ? _ctx.GetFont(fontDict) : null;
                    if (_ctx.Text is { } text && _gs.Font is { } selected) text.Remember(selected, (PdfDictionary)Resource("Font", fontName.Value)!, File);
                }
                break;

            case "Td": if (Numbers(args, 2) is { } td) MoveLine(td[0], td[1]); break;
            case "TD":
                if (Numbers(args, 2) is { } tD)
                {
                    _gs.Leading = -tD[1];
                    MoveLine(tD[0], tD[1]);
                }
                break;
            case "Tm":
                if (Numbers(args, 6) is { } m) _textMatrix = _lineMatrix = new Matrix(m[0], m[1], m[2], m[3], m[4], m[5]);
                break;
            case "T*": MoveLine(0, -_gs.Leading); break;

            case "Tj":
                if (args.Count >= 1 && args[^1] is PdfString s) ShowText(s.Bytes.Span);
                break;
            case "'":
                MoveLine(0, -_gs.Leading);
                if (args.Count >= 1 && args[^1] is PdfString s1) ShowText(s1.Bytes.Span);
                break;
            case "\"":
                if (args.Count >= 3 && ToNumber(args[^3]) is { } aw && ToNumber(args[^2]) is { } ac)
                {
                    _gs.WordSpacing = aw;
                    _gs.CharSpacing = ac;
                }
                MoveLine(0, -_gs.Leading);
                if (args.Count >= 1 && args[^1] is PdfString s2) ShowText(s2.Bytes.Span);
                break;
            case "TJ":
                if (args.Count >= 1 && File.Resolve(args[^1]) is PdfArray items) ShowTextArray(items);
                break;

            // Type3 glyph metrics. d1 means the glyph has no colour of its own: it is painted with the current colour.
            case "d0": break;
            case "d1": _ignoreColor = true; break;
        }
    }

    private void MoveLine(double tx, double ty)
    {
        _lineMatrix = Matrix.Multiply(Translation(tx, ty), _lineMatrix);
        _textMatrix = _lineMatrix;
    }

    private void ShowTextArray(PdfArray items)
    {
        for (int i = 0; i < items.Count; i++)
        {
            var item = File.Resolve(items[i]);
            if (item is PdfString str)
            {
                ShowText(str.Bytes.Span);
            }
            else if (ToNumber(item) is { } adjust)
            {
                // A number moves the next glyph back by adjust/1000 of the font size.
                double shift = -adjust / 1000 * _gs.FontSize;
                bool vertical = _gs.Font?.IsVertical ?? false;
                _textMatrix = vertical
                    ? Matrix.Multiply(Translation(0, shift), _textMatrix)
                    : Matrix.Multiply(Translation(shift * _gs.HorizontalScaling, 0), _textMatrix);
            }
        }
    }

    private void ShowText(ReadOnlySpan<byte> text)
    {
        var font = _gs.Font;
        if (font is null || text.IsEmpty) return;
        if (_ctx.Text is { } collector)
        {
            CollectText(font, text, collector);
            return;
        }

        int mode = _gs.RenderMode;
        bool fill = !Hidden && mode is 0 or 2 or 4 or 6;
        bool stroke = !Hidden && mode is 1 or 2 or 5 or 6;
        bool clip = mode >= 4;
        double size = _gs.FontSize;
        double scale = _gs.HorizontalScaling;
        var sizeMatrix = new Matrix(size * scale, 0, 0, size, 0, _gs.Rise);

        var outlines = RentPath(); // user space
        var glyph = RentPath();
        PdfPath? devicePath = null;
        try
        {
            CollectOutlines(font, text, sizeMatrix, mode, outlines, glyph);
            if (outlines.IsEmpty) return;
            if (fill && _gs.Fill.Paint is { } fillPaint)
            {
                devicePath = ToDevice(outlines, RentPath());
                _device.FillPath(devicePath, FillRule.NonZero, fillPaint, _gs.FillCompositing, _gs.SoftMask);
            }
            if (stroke && _gs.Stroke.Paint is { } strokePaint)
                _device.StrokePath(outlines, _gs.Ctm, _gs.StrokeStyle, strokePaint, _gs.StrokeCompositing, _gs.SoftMask);
            if (clip)
            {
                _textClip ??= new PdfPath();
                devicePath ??= ToDevice(outlines, RentPath());
                devicePath.WriteTo(_textClip, Matrix.Identity);
            }
        }
        finally
        {
            ReturnPath(outlines);
            ReturnPath(glyph);
            if (devicePath is not null) ReturnPath(devicePath);
        }
    }

    /// <summary>Adds the outlines of every glyph of the string to <paramref name="outlines"/>, in user space, and moves the text matrix on.</summary>
    private void CollectOutlines(IPdfFont font, ReadOnlySpan<byte> text, Matrix sizeMatrix, int mode, PdfPath outlines, PdfPath glyph)
    {
        var glyphs = _ctx.Caches.GlyphsOf(font);
        int position = 0;
        int guard = 0;
        while (position < text.Length)
        {
            int before = position;
            var run = font.ReadGlyph(text, ref position);
            if (position <= before) position = before + 1; // the contract says it always advances: never trust it
            if ((++guard & 1023) == 0) _ctx.Limits.Cancellation.ThrowIfCancellationRequested();

            // Glyph space -> text space (font matrix, vertical origin) -> scaled text space -> user space (Tm).
            var glyphToText = Matrix.Multiply(font.FontMatrix, Translation(-run.OriginX, -run.OriginY));
            var glyphToUser = Matrix.Multiply(Matrix.Multiply(glyphToText, sizeMatrix), _textMatrix);

            var procedure = font.GetType3Procedure(run.Code);
            if (procedure is not null)
            {
                if (!Hidden && mode != 3 && mode != 7) DrawType3Glyph(font, procedure, glyphToUser);
            }
            else if (run.GlyphId >= 0)
            {
                if (glyphs.TryGet(run.GlyphId, out var known))
                {
                    known.WriteTo(outlines, glyphToUser);
                }
                else
                {
                    glyph.Clear();
                    font.WriteOutline(run.GlyphId, glyph);
                    glyph.WriteTo(outlines, glyphToUser);
                    if (!glyphs.IsFull) glyphs.Add(run.GlyphId, new GlyphOutline(glyph));
                }
            }

            MovePastGlyph(font, run);
        }
    }

    /// <summary>Moves the text matrix past one glyph: its advance, then character and word spacing (9.4.4).</summary>
    private void MovePastGlyph(IPdfFont font, in GlyphRun run)
    {
        double size = _gs.FontSize;
        double spacing = _gs.CharSpacing + (run.IsSingleByteSpace ? _gs.WordSpacing : 0);
        _textMatrix = font.IsVertical
            ? Matrix.Multiply(Translation(0, run.VerticalAdvance * size + spacing), _textMatrix)
            : Matrix.Multiply(Translation((run.Advance * size + spacing) * _gs.HorizontalScaling, 0), _textMatrix);
    }

    private PdfPath RentPath() => _sparePaths.TryPop(out var path) ? path : new PdfPath();

    private void ReturnPath(PdfPath path)
    {
        path.Clear();
        if (_sparePaths.Count < 8) _sparePaths.Push(path);
    }

    /// <summary>
    /// Runs a Type3 glyph procedure with the glyph matrix on top of the CTM (9.6.5). Its resources are those of the
    /// glyph stream, else the font's, as the corrections to ISO 32000-2 set out in 7.8.3. With neither, the page's,
    /// as ISO 32000-1 says in 9.6.5, then the ones in force where the glyph is shown (inside a form, the form's),
    /// which is what files made for viewers that read only those expect.
    /// </summary>
    private void DrawType3Glyph(IPdfFont font, PdfStream procedure, Matrix glyphToUser)
    {
        var own = procedure.Dictionary.GetDictionary(File, "Resources") ?? font.Type3Resources;
        var inForce = _resources;
        var resources = own ?? _ctx.PageResources ?? inForce;
        _glyphDepth++;
        try
        {
            RunNested(procedure, resources, prepare: () =>
            {
                if (own is null && !ReferenceEquals(resources, inForce)) _fallbackResources = inForce;
                _gs.Ctm = Matrix.Multiply(glyphToUser, _gs.Ctm);
                // Inside the glyph a new text object may start: the outer one is saved by RunNested.
            }, glyph: true);
        }
        finally
        {
            _glyphDepth--;
        }
    }
}
