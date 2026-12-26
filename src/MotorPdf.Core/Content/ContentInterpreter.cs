namespace MotorPdf.Core.Content;

/// <summary>
/// Runs content streams (ISO 32000-1, 8 and 9) and draws on an <see cref="IPageDevice"/>.
/// It keeps the graphics state and gives the device fully resolved paths and paints in device pixels.
/// A broken operator is skipped and the rest of the page is still drawn. Forms run in this same interpreter;
/// patterns, soft masks and anything drawn on another device run in a nested one sharing the <see cref="RenderContext"/>.
/// </summary>
internal sealed partial class ContentInterpreter
{
    /// <summary>q without Q nested deeper than this is ignored: no real file needs it, a hostile one could.</summary>
    private const int MaxSavedStates = 4096;

    private readonly RenderContext _ctx;
    private readonly IPageDevice _device;
    private readonly Stack<GraphicsState> _stack = new();
    private GraphicsState _gs;

    // Current path, in user space (the CTM cannot change while a path is being built).
    private PdfPath _path = new();
    private bool _hasCurrentPoint;
    private double _cx, _cy, _startX, _startY;
    private FillRule? _pendingClip;

    private PdfDictionary? _resources;

    /// <summary>
    /// Inside the glyphs of a Type3 font without /Resources: the resources in force where the glyph is shown, read
    /// when a name is not in the page's (see DrawType3Glyph). Null elsewhere.
    /// </summary>
    private PdfDictionary? _fallbackResources;
    // Type3 glyph procedures being run: their images are not put on whole pixels (see PageDevice.GridFit).
    private int _glyphDepth;

    /// <summary>The CTM at the start of the current content stream: pattern space for the patterns it uses.</summary>
    private Matrix _baseMatrix;

    /// <summary>
    /// The graphics state at the start of the current form, where the cells of the tiling patterns it uses start from
    /// (8.7.3.1). Null at the top level and inside a Type3 glyph, whose pattern cells start from the default state.
    /// </summary>
    private GraphicsState? _startState;

    /// <summary>Colour operators are ignored inside uncoloured tiling patterns and d1 Type3 glyphs.</summary>
    private bool _ignoreColor;

    // Marked content (BMC, BDC, EMC): one entry per open sequence (14.6). A sequence belongs to the content stream that
    // opens it: an EMC never closes one opened outside its stream, and the end of a stream closes what it left open.
    private const int MaxMarkedDepth = 4096;
    private readonly Stack<MarkedLevel> _marked = new();
    private int _hiddenLevels, _markedOverflow, _markedFloor, _artifactLevels;

    /// <summary>
    /// One open marked-content sequence: whether it hides its content (8.11.3.2), whether it is an artifact
    /// (14.8.2.2), whether it opened an ActualText, and the MCID around it and the form's own MCID around it, which
    /// come back at its EMC.
    /// </summary>
    private readonly record struct MarkedLevel(bool Hides, bool Artifact, bool ActualText, int OuterMcid, PdfStream? OuterFormStream, int OuterFormMcid);

    /// <summary>Inside a sequence tagged /Artifact, at any depth: what it shows is not part of the real content.</summary>
    private bool InArtifact => _artifactLevels > 0;

    /// <summary>Inside optional content that is switched off: paint nothing, but keep the state up to date.</summary>
    private bool Hidden => _hiddenLevels > 0;

    public ContentInterpreter(RenderContext context, IPageDevice device, Matrix ctm, PdfDictionary? resources)
    {
        _ctx = context;
        _device = device;
        var gray = context.DeviceSpace("DeviceGray");
        _gs = new GraphicsState { Ctm = ctm, Fill = new ColorState(gray), Stroke = new ColorState(gray) };
        _resources = resources;
        _baseMatrix = ctm;
    }

    /// <summary>Errors that only cost the operator that raised them. Cancellation and memory exhaustion stop the page.</summary>
    public static bool IsRecoverable(Exception ex) => ex is not (OperationCanceledException or OutOfMemoryException);

    private PdfFile File => _ctx.File;

    // ---------------------------------------------------------------- running

    /// <summary>Runs a whole content stream at the top level of this interpreter.</summary>
    public void Run(ReadOnlyMemory<byte> content)
    {
        if (_ctx.Stopped) return;
        var parser = new ContentParser(content, _ctx.Limits.MaxNestingDepth);
        int stackBase = _stack.Count;
        var (markedFloor, markedOverflow) = (_markedFloor, _markedOverflow);
        (_markedFloor, _markedOverflow) = (_marked.Count, 0);
        var cancellation = _ctx.Limits.Cancellation;
        while (!_ctx.Stopped && parser.Next(out var op))
        {
            if (++_ctx.Operators > _ctx.Limits.MaxOperatorsPerPage)
            {
                _ctx.Stopped = true; // the page keeps what was drawn so far
                break;
            }
            if ((_ctx.Operators & 1023) == 0) cancellation.ThrowIfCancellationRequested();
            try
            {
                Execute(op, parser.Operands);
            }
            catch (Exception ex) when (IsRecoverable(ex))
            {
                _ctx.Errors++;
            }
        }
        // BT without ET: close its knockout group before the saved states.
        EndTextGroup();
        // q without Q: give the device back its saved states.
        while (_stack.Count > stackBase) RestoreState();
        // BMC or BDC without EMC: the sequence ends with its stream.
        _markedOverflow = 0;
        while (_marked.Count > _markedFloor) EndMarked();
        (_markedFloor, _markedOverflow) = (markedFloor, markedOverflow);
    }

    /// <summary>
    /// Runs a content stream inside the current one (a form, a Type3 glyph): its own resources and pattern space,
    /// and the current path and text objects untouched. <paramref name="glyph"/> leaves the start state for pattern
    /// cells at the default, because a glyph's text state (render mode, stroke) has no clear meaning for a cell.
    /// </summary>
    private void RunNested(PdfStream stream, PdfDictionary? resources, Action? prepare = null, Action? finish = null,
        bool glyph = false)
    {
        if (_ctx.Depth >= _ctx.MaxDepth || !_ctx.ActiveStreams.Add(stream)) return;
        byte[] data;
        try
        {
            data = File.DecodeStream(stream);
        }
        catch (Exception ex) when (IsRecoverable(ex))
        {
            _ctx.ActiveStreams.Remove(stream);
            _ctx.Errors++;
            return;
        }

        var (path, hasPoint, cx, cy, sx, sy, clip) = (_path, _hasCurrentPoint, _cx, _cy, _startX, _startY, _pendingClip);
        var (oldResources, oldBase, oldIgnore, oldStream, oldStart) = (_resources, _baseMatrix, _ignoreColor, _stream, _startState);
        var oldFallback = _fallbackResources;
        var text = SaveTextObject();
        _textGroup = false; // the outer text object's group stays open around the nested stream
        _ctx.Depth++;
        SaveState();
        try
        {
            _fallbackResources = null;
            prepare?.Invoke();
            _stream = stream;
            _resources = resources ?? _resources;
            _baseMatrix = _gs.Ctm;
            _startState = glyph ? null : _gs.Clone();
            _path = new PdfPath();
            _hasCurrentPoint = false;
            _pendingClip = null;
            Run(data);
            finish?.Invoke();
        }
        finally
        {
            RestoreState();
            _ctx.Depth--;
            _ctx.ActiveStreams.Remove(stream);
            (_path, _hasCurrentPoint, _cx, _cy, _startX, _startY, _pendingClip) = (path, hasPoint, cx, cy, sx, sy, clip);
            (_resources, _baseMatrix, _ignoreColor, _stream, _startState) = (oldResources, oldBase, oldIgnore, oldStream, oldStart);
            _fallbackResources = oldFallback;
            RestoreTextObject(text);
        }
    }

    private void Execute(string op, List<PdfObject> args)
    {
        switch (op)
        {
            // Graphics state
            case "q": SaveState(); break;
            case "Q": RestoreState(); break;
            case "cm":
                if (Numbers(args, 6) is { } m) _gs.Ctm = Matrix.Multiply(new Matrix(m[0], m[1], m[2], m[3], m[4], m[5]), _gs.Ctm);
                break;
            case "w": if (Number(args) is { } w) _gs.LineWidth = Math.Abs(w); break;
            case "J": if (Number(args) is { } cap) _gs.Cap = (LineCap)Math.Clamp((int)cap, 0, 2); break;
            case "j": if (Number(args) is { } join) _gs.Join = (LineJoin)Math.Clamp((int)join, 0, 2); break;
            case "M": if (Number(args) is { } ml) _gs.MiterLimit = Math.Max(1, ml); break;
            case "d":
                if (args.Count >= 2 && File.Resolve(args[^2]) is PdfArray dash && ToNumber(args[^1]) is { } phase)
                    SetDash(dash, phase);
                break;
            case "gs": if (Name(args) is { } gsName) ApplyExtGState(gsName); break;
            case "ri": if (Name(args) is { } intent) _gs.Intent = ReadIntent(intent); break;
            case "i": break;

            // Path construction
            case "m": if (Numbers(args, 2) is { } p) MoveTo(p[0], p[1]); break;
            case "l": if (Numbers(args, 2) is { } l) LineTo(l[0], l[1]); break;
            case "c": if (Numbers(args, 6) is { } c) CurveTo(c[0], c[1], c[2], c[3], c[4], c[5]); break;
            case "v": if (Numbers(args, 4) is { } v) CurveTo(_cx, _cy, v[0], v[1], v[2], v[3]); break;
            case "y": if (Numbers(args, 4) is { } y) CurveTo(y[0], y[1], y[2], y[3], y[2], y[3]); break;
            case "h": ClosePath(); break;
            case "re": if (Numbers(args, 4) is { } r) Rectangle(r[0], r[1], r[2], r[3]); break;

            // Path painting
            case "S": PaintPath(fill: null, stroke: true); break;
            case "s": ClosePath(); PaintPath(fill: null, stroke: true); break;
            case "f": case "F": PaintPath(FillRule.NonZero, stroke: false); break;
            case "f*": PaintPath(FillRule.EvenOdd, stroke: false); break;
            case "B": PaintPath(FillRule.NonZero, stroke: true); break;
            case "B*": PaintPath(FillRule.EvenOdd, stroke: true); break;
            case "b": ClosePath(); PaintPath(FillRule.NonZero, stroke: true); break;
            case "b*": ClosePath(); PaintPath(FillRule.EvenOdd, stroke: true); break;
            case "n": PaintPath(fill: null, stroke: false); break;
            case "W": _pendingClip = FillRule.NonZero; break;
            case "W*": _pendingClip = FillRule.EvenOdd; break;

            // Colour
            case "CS": if (!_ignoreColor && Name(args) is { } cs) SelectSpace(_gs.Stroke, cs); break;
            case "cs": if (!_ignoreColor && Name(args) is { } fcs) SelectSpace(_gs.Fill, fcs); break;
            case "SC": case "SCN": if (!_ignoreColor) SetColor(_gs.Stroke, args); break;
            case "sc": case "scn": if (!_ignoreColor) SetColor(_gs.Fill, args); break;
            case "G": SetDeviceColor(_gs.Stroke, "DeviceGray", args, 1); break;
            case "g": SetDeviceColor(_gs.Fill, "DeviceGray", args, 1); break;
            case "RG": SetDeviceColor(_gs.Stroke, "DeviceRGB", args, 3); break;
            case "rg": SetDeviceColor(_gs.Fill, "DeviceRGB", args, 3); break;
            case "K": SetDeviceColor(_gs.Stroke, "DeviceCMYK", args, 4); break;
            case "k": SetDeviceColor(_gs.Fill, "DeviceCMYK", args, 4); break;

            // External objects, images and shadings
            case "Do": if (Name(args) is { } xo) DrawXObject(xo); break;
            case "BI":
                if (Hidden || args.Count != 1 || args[0] is not PdfStream inline) break;
                if (_ctx.Text is null) DrawImage(inline, inline: true);
                else ImageForText();
                break;
            case "sh": if (!Hidden && _ctx.Text is null && Name(args) is { } sh) PaintShading(sh); break;

            // Marked content: only /OC matters for drawing, and /ActualText for the text
            case "BMC": BeginMarked(hides: false, properties: null, artifact: args.Count >= 1 && IsArtifactTag(args[^1])); break;
            case "BDC":
                if (args.Count >= 2)
                    BeginMarked(hides: args[^2] is PdfName { Value: "OC" } && !IsVisible(args[^1]), properties: args[^1],
                        artifact: IsArtifactTag(args[^2]));
                else
                    BeginMarked(hides: false, properties: null, artifact: false);
                break;
            case "EMC": EndMarked(); break;

            default:
                ExecuteText(op, args); // text operators, or nothing for marked content and unknown operators
                break;
        }
    }

    // ---------------------------------------------------------------- optional content

    private static bool IsArtifactTag(PdfObject tag) => tag is PdfName { Value: "Artifact" };

    private void BeginMarked(bool hides, PdfObject? properties, bool artifact)
    {
        if (_marked.Count >= MaxMarkedDepth) { _markedOverflow++; return; }
        artifact &= _ctx.Text is not null;
        var level = new MarkedLevel(hides, artifact, false, _mcid, _formStream, _formMcid);
        bool actualText = false;
        if (_ctx.Text is not null && properties is not null)
        {
            var resolved = MarkedProperties(properties);
            if (McidIn(resolved) is >= 0 and var mcid)
            {
                if (_ctx.Depth == 0) _mcid = mcid;
                else if (_stream is { } form) (_formStream, _formMcid) = (form, mcid);
            }

            // Only the outermost ActualText counts: inside one, the content is already replaced.
            actualText = !hides && !Hidden && _actualText is null && BeginActualText(resolved);
        }

        _marked.Push(level with { ActualText = actualText });
        if (hides) _hiddenLevels++;
        if (artifact) _artifactLevels++;
    }

    private void EndMarked()
    {
        if (_markedOverflow > 0) { _markedOverflow--; return; }
        if (_marked.Count <= _markedFloor) return; // an EMC with no BMC or BDC in its own stream
        var level = _marked.Pop();
        if (level.Hides) _hiddenLevels--;
        if (level.ActualText) EndActualText();
        if (level.Artifact) _artifactLevels--;
        _mcid = level.OuterMcid;
        (_formStream, _formMcid) = (level.OuterFormStream, level.OuterFormMcid);
    }

    /// <summary>The properties operand of BDC: a name in /Properties, or the dictionary itself.</summary>
    private PdfObject? MarkedProperties(PdfObject properties) =>
        properties is PdfName name ? Resource("Properties", name.Value) : File.Resolve(properties);

    private bool IsVisible(PdfObject properties) => _ctx.OptionalContent.IsVisible(MarkedProperties(properties));

    // ---------------------------------------------------------------- state

    private void SaveState()
    {
        if (_stack.Count >= MaxSavedStates) return;
        _stack.Push(_gs.Clone());
        _device.SaveState();
    }

    private void RestoreState()
    {
        if (_stack.Count == 0) return; // Q without q: ignore, as other readers do
        _gs = _stack.Pop();
        _device.RestoreState();
    }

    private void SetDash(PdfArray dash, double phase)
    {
        var values = new double[Math.Min(dash.Count, 64)];
        bool allZero = true;
        for (int i = 0; i < values.Length; i++)
        {
            double v = ToNumber(File.Resolve(dash[i])) ?? 0;
            if (!double.IsFinite(v) || v < 0) { values = []; allZero = true; break; }
            values[i] = v;
            if (v > 0) allZero = false;
        }
        // An all-zero pattern would draw nothing forever: treat it as a solid line, as other readers do.
        _gs.DashArray = allZero ? [] : values;
        _gs.DashPhase = double.IsFinite(phase) ? phase : 0;
    }

    /// <summary>A rendering intent by name. A name this reader does not know means RelativeColorimetric (8.6.5.8).</summary>
    internal static RenderingIntent ReadIntent(string name) => name switch
    {
        "Perceptual" => RenderingIntent.Perceptual,
        "Saturation" => RenderingIntent.Saturation,
        "AbsoluteColorimetric" => RenderingIntent.AbsoluteColorimetric,
        _ => RenderingIntent.RelativeColorimetric,
    };

    private void ApplyExtGState(string name)
    {
        if (Resource("ExtGState", name) is not PdfDictionary d) return;
        bool? strokeOverprint = null, fillOverprint = null;
        PdfObject? tr = null, tr2 = null;
        foreach (var (key, raw) in d.Entries)
        {
            var value = File.Resolve(raw);
            switch (key.Value)
            {
                case "LW": if (ToNumber(value) is { } lw) _gs.LineWidth = Math.Abs(lw); break;
                case "LC": if (ToNumber(value) is { } lc) _gs.Cap = (LineCap)Math.Clamp((int)lc, 0, 2); break;
                case "LJ": if (ToNumber(value) is { } lj) _gs.Join = (LineJoin)Math.Clamp((int)lj, 0, 2); break;
                case "ML": if (ToNumber(value) is { } ml) _gs.MiterLimit = Math.Max(1, ml); break;
                case "D":
                    if (value is PdfArray { Count: 2 } da && File.Resolve(da[0]) is PdfArray pattern)
                        SetDash(pattern, ToNumber(File.Resolve(da[1])) ?? 0);
                    break;
                case "CA": if (ToNumber(value) is { } ca) _gs.StrokeAlpha = Alpha(ca); break;
                case "ca": if (ToNumber(value) is { } fa) _gs.FillAlpha = Alpha(fa); break;
                case "BM": _gs.Blend = ReadBlendMode(value); break;
                case "SMask": _gs.SoftMask = BuildSoftMask(value); break;
                case "RI": if (value is PdfName ri) _gs.Intent = ReadIntent(ri.Value); break;
                case "UseBlackPtComp":
                    if (value is PdfName bpc)
                        _gs.BlackPoint = bpc.Value switch { "ON" => true, "OFF" => false, _ => null };
                    break;
                case "SA": if (value is PdfBoolean sa) _gs.StrokeAdjust = sa.Value; break;
                case "AIS": if (value is PdfBoolean ais) _gs.AlphaIsShape = ais.Value; break;
                case "TK": if (value is PdfBoolean tk) _gs.TextKnockout = tk.Value; break;
                case "OP": if (value is PdfBoolean op) strokeOverprint = op.Value; break;
                case "op": if (value is PdfBoolean fop) fillOverprint = fop.Value; break;
                case "OPM": if (ToNumber(value) is { } opm) _gs.OverprintMode = opm == 1 ? 1 : 0; break;
                case "TR": tr = value; break;
                case "TR2": tr2 = value; break;
                // BG, BG2, UCR, UCR2 and HT only matter when turning RGB into CMYK or screening for a printer.
                // The page is RGB, so they are accepted and left out (10.3, 10.6).
                case "Font":
                    if (value is PdfArray { Count: 2 } fa2 && File.Resolve(fa2[0]) is PdfDictionary fontDict && ToNumber(File.Resolve(fa2[1])) is { } size)
                    {
                        _gs.Font = _ctx.GetFont(fontDict);
                        _gs.FontSize = size;
                    }
                    break;
            }
        }

        // op takes the value of OP when it is not given (8.6.7).
        if (strokeOverprint is { } so) _gs.StrokeOverprint = so;
        if ((fillOverprint ?? strokeOverprint) is { } fo) _gs.FillOverprint = fo;

        // TR2 wins over TR when both are given (10.5).
        if ((tr2 ?? tr) is { } transfer && ReadTransfer(transfer, out var functions)) _gs.Transfer = functions;
    }

    /// <summary>
    /// A transfer entry: Identity or Default, one function, or an array of four. False when it cannot be used,
    /// and then the current transfer stays.
    /// </summary>
    private bool ReadTransfer(PdfObject value, out IPdfFunction[]? functions)
    {
        functions = null;
        if (value is PdfName { Value: "Identity" or "Default" }) return true;
        try
        {
            if (value is PdfArray list)
            {
                if (list.Count != 4) { _ctx.Errors++; return false; }
                var four = new IPdfFunction[4];
                for (int i = 0; i < 4; i++)
                {
                    var item = File.Resolve(list[i]);
                    four[i] = item is PdfName { Value: "Identity" } ? IdentityTransfer.Instance : _ctx.Parts.Graphics.CreateFunction(item, File);
                }

                functions = four;
                return true;
            }

            if (value is PdfDictionary or PdfStream)
            {
                functions = [_ctx.Parts.Graphics.CreateFunction(value, File)];
                return true;
            }
        }
        catch (Exception ex) when (IsRecoverable(ex)) { }

        _ctx.Errors++;
        return false;
    }

    /// <summary>/Identity inside an array of four transfer functions.</summary>
    private sealed class IdentityTransfer : IPdfFunction
    {
        public static readonly IdentityTransfer Instance = new();
        public int Inputs => 1;
        public int Outputs => 1;
        public void Evaluate(ReadOnlySpan<double> input, Span<double> output) => output[0] = input.Length > 0 ? input[0] : 0;
    }

    private static double Alpha(double a) => double.IsFinite(a) ? Math.Clamp(a, 0, 1) : 1;

    private BlendMode ReadBlendMode(PdfObject value)
    {
        // An array lists modes in order of preference: take the first one we know.
        if (value is PdfArray list)
        {
            for (int i = 0; i < list.Count; i++)
                if (File.Resolve(list[i]) is PdfName n && ParseBlend(n.Value) is { } known) return known;
            return BlendMode.Normal;
        }
        return value is PdfName name ? ParseBlend(name.Value) ?? BlendMode.Normal : BlendMode.Normal;
    }

    private static BlendMode? ParseBlend(string name) => name switch
    {
        "Normal" or "Compatible" => BlendMode.Normal,
        "Multiply" => BlendMode.Multiply,
        "Screen" => BlendMode.Screen,
        "Overlay" => BlendMode.Overlay,
        "Darken" => BlendMode.Darken,
        "Lighten" => BlendMode.Lighten,
        "ColorDodge" => BlendMode.ColorDodge,
        "ColorBurn" => BlendMode.ColorBurn,
        "HardLight" => BlendMode.HardLight,
        "SoftLight" => BlendMode.SoftLight,
        "Difference" => BlendMode.Difference,
        "Exclusion" => BlendMode.Exclusion,
        "Hue" => BlendMode.Hue,
        "Saturation" => BlendMode.Saturation,
        "Color" => BlendMode.Color,
        "Luminosity" => BlendMode.Luminosity,
        _ => null,
    };

    // ---------------------------------------------------------------- paths

    private void MoveTo(double x, double y)
    {
        _path.MoveTo(x, y);
        (_cx, _cy, _startX, _startY, _hasCurrentPoint) = (x, y, x, y, true);
    }

    private void LineTo(double x, double y)
    {
        if (!_hasCurrentPoint) { MoveTo(x, y); return; } // no current point: start one there, as other readers do
        _path.LineTo(x, y);
        (_cx, _cy) = (x, y);
    }

    private void CurveTo(double x1, double y1, double x2, double y2, double x3, double y3)
    {
        if (!_hasCurrentPoint) { MoveTo(x3, y3); return; }
        _path.CubicTo(x1, y1, x2, y2, x3, y3);
        (_cx, _cy) = (x3, y3);
    }

    private void ClosePath()
    {
        if (!_hasCurrentPoint) return;
        _path.Close();
        (_cx, _cy) = (_startX, _startY);
    }

    private void Rectangle(double x, double y, double w, double h)
    {
        MoveTo(x, y);
        _path.LineTo(x + w, y);
        _path.LineTo(x + w, y + h);
        _path.LineTo(x, y + h);
        _path.Close();
        (_cx, _cy) = (x, y);
    }

    /// <summary>Fills and/or strokes the current path, then applies a pending clip (W, W*) and starts a new path.</summary>
    private void PaintPath(FillRule? fill, bool stroke)
    {
        var path = _path;
        _path = new PdfPath();
        _hasCurrentPoint = false;
        var clip = _pendingClip;
        _pendingClip = null;
        if (path.IsEmpty)
        {
            if (clip is { } emptyRule) _device.Clip(path, emptyRule); // clipping to nothing hides everything after it
            return;
        }

        if (Hidden) (fill, stroke) = (null, false);
        PdfPath? devicePath = null;
        if (fill is { } rule && _gs.Fill.Paint is { } fillPaint)
        {
            devicePath = ToDevice(path);
            _device.FillPath(devicePath, rule, fillPaint, _gs.FillCompositing, _gs.SoftMask);
        }
        if (stroke && _gs.Stroke.Paint is { } strokePaint)
            _device.StrokePath(path, _gs.Ctm, _gs.StrokeStyle, strokePaint, _gs.StrokeCompositing, _gs.SoftMask);
        if (clip is { } clipRule) _device.Clip(devicePath ?? ToDevice(path), clipRule);
    }

    private PdfPath ToDevice(PdfPath userPath) => ToDevice(userPath, new PdfPath());

    /// <summary>Writes the path, in device pixels, into <paramref name="result"/> (empty) and returns it.</summary>
    private PdfPath ToDevice(PdfPath userPath, PdfPath result)
    {
        userPath.WriteTo(result, _gs.Ctm);
        return result;
    }

    /// <summary>Clips to a rectangle given in the current user space (form /BBox, pattern cells, the page).</summary>
    private void ClipToRect(Rect box)
    {
        var p = new PdfPath();
        var m = _gs.Ctm;
        var (x0, y0) = m.Transform(box.X0, box.Y0);
        var (x1, y1) = m.Transform(box.X1, box.Y0);
        var (x2, y2) = m.Transform(box.X1, box.Y1);
        var (x3, y3) = m.Transform(box.X0, box.Y1);
        p.MoveTo(x0, y0);
        p.LineTo(x1, y1);
        p.LineTo(x2, y2);
        p.LineTo(x3, y3);
        p.Close();
        _device.Clip(p, FillRule.NonZero);
    }

    // ---------------------------------------------------------------- colour

    private void SelectSpace(ColorState target, string name)
    {
        var space = ResolveSpace(name);
        if (space is not null) target.Set(space, DeviceName(name) == "DeviceCMYK");
    }

    /// <summary>A colour space by name: the device spaces (with /DefaultGray, /DefaultRGB, /DefaultCMYK), Pattern, or a resource.</summary>
    private IColorSpace? ResolveSpace(string name)
    {
        switch (DeviceName(name))
        {
            case "DeviceGray": return DefaultOr("DefaultGray", "DeviceGray");
            case "DeviceRGB": return DefaultOr("DefaultRGB", "DeviceRGB");
            case "DeviceCMYK": return DefaultOr("DefaultCMYK", "DeviceCMYK");
        }
        if (name == "Pattern") return _ctx.DeviceSpace("Pattern");
        if (Resource("ColorSpace", name) is { } obj and not PdfNull) return CreateSpace(obj);
        return null;
    }

    /// <summary>
    /// The device space a name selects, or null. The abbreviations G, RGB and CMYK are defined only for inline images
    /// (8.9.7), and the parser already expands them there. Elsewhere they are names like any other, so a ColorSpace
    /// resource with that name wins (8.6.8), and the abbreviation only counts when there is none, because some files
    /// use them there.
    /// </summary>
    private string? DeviceName(string name)
    {
        if (name is "DeviceGray" or "DeviceRGB" or "DeviceCMYK") return name;
        string? device = name switch
        {
            "G" => "DeviceGray",
            "RGB" => "DeviceRGB",
            "CMYK" => "DeviceCMYK",
            _ => null,
        };
        if (device is null) return null;
        return Resource("ColorSpace", name) is { } obj and not PdfNull ? null : device;
    }

    private IColorSpace DefaultOr(string defaultName, string deviceName)
    {
        if (Resource("ColorSpace", defaultName) is { } obj and not PdfNull && CreatePlainSpace(obj) is { } space)
        {
            // A Default space must have as many components as the device space it replaces. Otherwise ignore it.
            var device = _ctx.DeviceSpace(deviceName);
            if (space.Components == device.Components && !space.IsPattern) return space;
            return device;
        }
        return _ctx.DeviceSpace(deviceName);
    }

    /// <summary>
    /// The /CS of a transparency group. A device space is the device's own: the Default spaces do not apply to it
    /// (they remap colours, not blending spaces), but DeviceCMYK still shows through the output intent, as every
    /// other DeviceCMYK colour does. Otherwise the images and colours of the group would be turned into inks by one
    /// conversion and shown by another.
    /// </summary>
    private IColorSpace? GroupSpace(PdfObject cs) => File.Resolve(cs) switch
    {
        PdfName { Value: "DeviceCMYK" or "CMYK" } => _ctx.DeviceSpace("DeviceCMYK"),
        var other => CreateSpace(other),
    };

    /// <summary>
    /// A space from its object. The device spaces nested in it (the base of Indexed, the alternate of Separation and
    /// DeviceN, the space under a Pattern) stand for the same as when selected alone: the page's Default space or the
    /// DeviceCMYK of the output intent.
    /// </summary>
    private IColorSpace? CreateSpace(PdfObject obj)
    {
        try
        {
            return _ctx.Parts.Graphics.CreateColorSpace(obj, File, NestedDevices());
        }
        catch (Exception ex) when (IsRecoverable(ex))
        {
            _ctx.Errors++;
            return null;
        }
    }

    private PdfDictionary? _devicesResources;
    private DeviceSpaces? _devices;

    /// <summary>What the device spaces stand for with the current resources. Null members where nothing replaces them.</summary>
    private DeviceSpaces NestedDevices()
    {
        if (_devices is null || !ReferenceEquals(_devicesResources, _resources))
        {
            IColorSpace? Replaced(string defaultName, string device)
            {
                var space = DefaultOr(defaultName, device);
                return ReferenceEquals(space, _ctx.PlainDeviceSpace(device)) ? null : space;
            }

            _devices = new DeviceSpaces(Replaced("DefaultGray", "DeviceGray"), Replaced("DefaultRGB", "DeviceRGB"), Replaced("DefaultCMYK", "DeviceCMYK"));
            _devicesResources = _resources;
        }
        return _devices;
    }

    /// <summary>A space from its object with its nested device spaces left plain. For the Default spaces themselves.</summary>
    private IColorSpace? CreatePlainSpace(PdfObject obj)
    {
        try
        {
            return _ctx.Parts.Graphics.CreateColorSpace(obj, File);
        }
        catch (Exception ex) when (IsRecoverable(ex))
        {
            _ctx.Errors++;
            return null;
        }
    }

    private void SetDeviceColor(ColorState target, string spaceName, List<PdfObject> args, int count)
    {
        if (_ignoreColor || Numbers(args, count) is not { } values) return;
        var space = spaceName switch
        {
            "DeviceGray" => DefaultOr("DefaultGray", spaceName),
            "DeviceRGB" => DefaultOr("DefaultRGB", spaceName),
            _ => DefaultOr("DefaultCMYK", spaceName),
        };
        target.Set(space, spaceName == "DeviceCMYK");
        target.SetComponents(Clamp01(values));
    }

    private void SetColor(ColorState target, List<PdfObject> args)
    {
        var space = target.Space;
        if (space.IsPattern)
        {
            if (args.Count == 0 || args[^1] is not PdfName patternName) return;
            var under = space.BaseSpace;
            double[]? components = null;
            if (under is not null)
            {
                components = new double[under.Components];
                for (int i = 0; i < components.Length; i++)
                {
                    int k = args.Count - 1 - under.Components + i;
                    components[i] = k >= 0 ? ToNumber(args[k]) ?? 0 : 0;
                }
            }
            target.PatternPaint = BuildPattern(patternName.Value, under, components);
            return;
        }

        int n = space.Components;
        var values = new double[n];
        int numbers = 0;
        for (int i = args.Count - 1; i >= 0 && numbers < n; i--)
        {
            if (ToNumber(args[i]) is null) break;
            numbers++;
        }
        if (numbers == 0) return;
        // Fewer numbers than components: keep the rest at 0, as other readers do.
        for (int i = 0; i < numbers; i++) values[i] = ToNumber(args[args.Count - numbers + i]) ?? 0;
        target.SetComponents(values);
    }

    private static double[] Clamp01(double[] values)
    {
        for (int i = 0; i < values.Length; i++) values[i] = double.IsFinite(values[i]) ? Math.Clamp(values[i], 0, 1) : 0;
        return values;
    }

    // ---------------------------------------------------------------- XObjects

    private void DrawXObject(string name)
    {
        if (Hidden || Resource("XObject", name) is not PdfStream stream) return;
        if (stream.Dictionary.GetRaw("OC") is { } oc && !_ctx.OptionalContent.IsVisible(oc)) return;
        switch (stream.Dictionary.GetName(File, "Subtype"))
        {
            case "Image":
                if (_ctx.Text is null) DrawImage(stream, inline: false);
                else ImageForText();
                break;
            case "Form": DrawForm(stream); break;
            case null when stream.Dictionary.GetRaw("BBox") is not null: DrawForm(stream); break; // Subtype missing
        }
    }

    /// <summary>
    /// The page group (/Group /S /Transparency on the page, 11.6.7): isolated, over the crop box,
    /// in its /CS if it has one. Contents and annotations are drawn inside it. Null when the page has none.
    /// </summary>
    internal TransparencyGroup? PageGroup(PdfPage page)
    {
        if (page.Dictionary.GetDictionary(File, "Group") is not { } g || g.GetName(File, "S") != "Transparency") return null;
        var space = g.GetRaw("CS") is { } cs ? GroupSpace(cs) : null;
        return new TransparencyGroup(page.CropBox, _gs.Ctm, space, Isolated: true,
            g.GetBoolean(File, "K", false), Compositing.Normal, null);
    }

    private void DrawForm(PdfStream form)
    {
        var d = form.Dictionary;
        var matrix = ReadMatrix(File.Resolve(d.GetRaw("Matrix"))) ?? Matrix.Identity;
        var bbox = ReadRect(File.Resolve(d.GetRaw("BBox")));
        var resources = d.GetDictionary(File, "Resources");
        bool grouped = false;

        // RunNested catches per operator, so finish always runs unless the page is cancelled.
        RunNested(form, resources,
            prepare: () =>
            {
                _gs.Ctm = Matrix.Multiply(matrix, _gs.Ctm);
                if (bbox is { } box) ClipToRect(box);
                grouped = BeginFormGroup(d, bbox);
            },
            finish: () =>
            {
                if (grouped) _device.EndGroup();
            });
    }

    /// <summary>
    /// Opens the transparency group of a form whose dictionary has /Group with /S /Transparency (8.10.3, 11.6.6).
    /// The group is composited with the current alpha, blend mode and mask, so its content starts without them.
    /// </summary>
    private bool BeginFormGroup(PdfDictionary form, Rect? bbox)
    {
        if (form.GetDictionary(File, "Group") is not { } g || g.GetName(File, "S") != "Transparency") return false;
        var group = new TransparencyGroup(
            bbox ?? new Rect(0, 0, 0, 0),
            _gs.Ctm,
            g.GetRaw("CS") is { } cs ? GroupSpace(cs) : null,
            g.GetBoolean(File, "I", false),
            g.GetBoolean(File, "K", false),
            _gs.FillCompositing,
            _gs.SoftMask);
        _device.BeginGroup(group);
        _gs.FillAlpha = _gs.StrokeAlpha = 1;
        _gs.Blend = BlendMode.Normal;
        _gs.SoftMask = null;
        return true;
    }

    // ---------------------------------------------------------------- soft masks

    private SoftMask? BuildSoftMask(PdfObject value)
    {
        if (value is not PdfDictionary d) return null; // /None or junk: no mask
        if (File.Resolve(d.GetRaw("G")) is not PdfStream form) return null;
        var kind = d.GetName(File, "S") == "Alpha" ? SoftMaskKind.Alpha : SoftMaskKind.Luminosity;
        var fd = form.Dictionary;
        var formMatrix = ReadMatrix(File.Resolve(fd.GetRaw("Matrix"))) ?? Matrix.Identity;
        var bbox = ReadRect(File.Resolve(fd.GetRaw("BBox"))) ?? new Rect(0, 0, 0, 0);
        var groupMatrix = Matrix.Multiply(formMatrix, _gs.Ctm);
        IColorSpace? groupSpace = null;
        if (fd.GetDictionary(File, "Group") is { } g && g.GetRaw("CS") is { } cs) groupSpace = GroupSpace(cs);
        double[]? backdrop = null;
        if (File.Resolve(d.GetRaw("BC")) is PdfArray bc)
        {
            backdrop = new double[bc.Count];
            for (int i = 0; i < bc.Count; i++) backdrop[i] = ToNumber(File.Resolve(bc[i])) ?? 0;
        }
        IPdfFunction? transfer = null;
        if (File.Resolve(d.GetRaw("TR")) is { } tr and not (PdfNull or PdfName))
        {
            try { transfer = _ctx.Parts.Graphics.CreateFunction(tr, File); }
            catch (Exception ex) when (IsRecoverable(ex)) { _ctx.Errors++; }
        }
        var resources = fd.GetDictionary(File, "Resources") ?? _resources;
        var context = _ctx;
        return new SoftMask(kind, bbox, groupMatrix, groupSpace, backdrop, transfer, device =>
        {
            context.SoftMasks++;
            try
            {
                var nested = new ContentInterpreter(context, device, groupMatrix, resources);
                nested.RunForm(form, bbox);
            }
            finally
            {
                context.SoftMasks--;
            }
        });
    }

    /// <summary>
    /// Runs a form on this interpreter's device from a fresh state (soft mask groups, annotation appearances).
    /// <paramref name="asGroup"/> opens the form's own transparency group, as an appearance needs. A soft mask leaves
    /// it off, because its group is the mask itself.
    /// </summary>
    public void RunForm(PdfStream form, Rect? clip, bool asGroup = false)
    {
        bool grouped = false;
        RunNested(form, form.Dictionary.GetDictionary(File, "Resources"),
            prepare: () =>
            {
                if (clip is { } box) ClipToRect(box);
                grouped = asGroup && BeginFormGroup(form.Dictionary, clip);
            },
            finish: () =>
            {
                if (grouped) _device.EndGroup();
            });
    }

    // ---------------------------------------------------------------- helpers

    private PdfObject? Resource(string category, string name) =>
        Resource(_resources, category, name) ?? Resource(_fallbackResources, category, name);

    private PdfObject? Resource(PdfDictionary? resources, string category, string name)
    {
        if (resources is null) return null;
        if (resources.GetDictionary(File, category) is not { } group) return null;
        var value = File.Resolve(group.GetRaw(name));
        return value is PdfNull ? null : value;
    }

    internal static double? ToNumber(PdfObject? o) => o switch
    {
        PdfInteger i => i.Value,
        PdfReal r when double.IsFinite(r.Value) => r.Value,
        _ => null,
    };

    private static double? Number(List<PdfObject> args) => args.Count >= 1 ? ToNumber(args[^1]) : null;

    private static string? Name(List<PdfObject> args) => args.Count >= 1 && args[^1] is PdfName n ? n.Value : null;

    /// <summary>The last <paramref name="count"/> operands as numbers, or null if there are too few or one is not a number.</summary>
    private static double[]? Numbers(List<PdfObject> args, int count)
    {
        if (args.Count < count) return null;
        var result = new double[count];
        for (int i = 0; i < count; i++)
        {
            if (ToNumber(args[args.Count - count + i]) is not { } v) return null;
            result[i] = v;
        }
        return result;
    }

    internal Matrix? ReadMatrix(PdfObject? o)
    {
        if (o is not PdfArray { Count: 6 } a) return null;
        Span<double> v = stackalloc double[6];
        for (int i = 0; i < 6; i++)
        {
            if (ToNumber(File.Resolve(a[i])) is not { } x) return null;
            v[i] = x;
        }
        return new Matrix(v[0], v[1], v[2], v[3], v[4], v[5]);
    }

    internal Rect? ReadRect(PdfObject? o)
    {
        if (o is not PdfArray { Count: 4 } a) return null;
        Span<double> v = stackalloc double[4];
        for (int i = 0; i < 4; i++)
        {
            if (ToNumber(File.Resolve(a[i])) is not { } x) return null;
            v[i] = x;
        }
        return Rect.Normalized(v[0], v[1], v[2], v[3]);
    }
}
