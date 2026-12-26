namespace MotorPdf.Core.Content;

/// <summary>The colour side of the state: a space, its components and, for patterns, the chosen paint.</summary>
internal sealed class ColorState(IColorSpace space)
{
    public IColorSpace Space { get; set; } = space;
    public double[] Components { get; set; } = space.InitialColor.ToArray();

    /// <summary>A pattern chosen with scn, when <see cref="Space"/> is a Pattern space.</summary>
    public Paint? PatternPaint { get; set; }

    private SolidPaint? _solid;
    private RenderingIntent _intent = RenderingIntent.RelativeColorimetric;

    /// <summary>The rendering intent (ri, RI) the solid colour is converted with.</summary>
    public RenderingIntent Intent
    {
        get => _intent;
        set
        {
            if (value == _intent) return;
            _intent = value;
            _solid = null;
        }
    }

    private bool? _blackPoint;

    /// <summary>/UseBlackPtComp of the ExtGState: on, off, or null for the choice of the page (/Default).</summary>
    public bool? BlackPoint
    {
        get => _blackPoint;
        set
        {
            if (value == _blackPoint) return;
            _blackPoint = value;
            _solid = null;
        }
    }

    /// <summary>What to paint with now. Null when a Pattern space has no usable pattern.</summary>
    public Paint? Paint => Space.IsPattern ? PatternPaint : _solid ??= new SolidPaint(Converted(Space, _intent, _blackPoint), Components);

    /// <summary><paramref name="space"/> converting with that intent and, unless null, that black point choice.</summary>
    public static IColorSpace Converted(IColorSpace space, RenderingIntent intent, bool? blackPoint)
    {
        var withIntent = space.ForIntent(intent);
        return blackPoint is { } on ? withIntent.ForBlackPoint(on) : withIntent;
    }

    /// <summary>
    /// True when the colour was chosen as DeviceCMYK, with k, K or cs, whatever <see cref="Space"/> stands for it now
    /// (DefaultCMYK). Overprint mode 1 goes by this (8.6.7).
    /// </summary>
    public bool ChosenAsDeviceCmyk { get; private set; }

    public void Set(IColorSpace space, bool chosenAsDeviceCmyk = false)
    {
        Space = space;
        ChosenAsDeviceCmyk = chosenAsDeviceCmyk;
        Components = space.InitialColor.ToArray();
        PatternPaint = null;
        _solid = null;
    }

    public void SetComponents(double[] components)
    {
        Components = components;
        _solid = null;
    }

    public ColorState Clone() => new(Space) { Components = Components, PatternPaint = PatternPaint, _solid = _solid, _intent = _intent, _blackPoint = _blackPoint, ChosenAsDeviceCmyk = ChosenAsDeviceCmyk };
}

/// <summary>
/// The graphics state saved by q and restored by Q (ISO 32000-1, 8.4). The clip and the soft mask live in the
/// device too, which saves and restores them on the same calls.
/// </summary>
internal sealed class GraphicsState
{
    public Matrix Ctm;

    public required ColorState Fill;
    public required ColorState Stroke;

    public double LineWidth = 1;
    public LineCap Cap = LineCap.Butt;
    public LineJoin Join = LineJoin.Miter;
    public double MiterLimit = 10;
    public double[] DashArray = [];
    public double DashPhase;
    /// <summary>SA: automatic stroke adjustment (10.7.5).</summary>
    public bool StrokeAdjust;

    public double FillAlpha = 1;
    public double StrokeAlpha = 1;
    public BlendMode Blend = BlendMode.Normal;
    public SoftMask? SoftMask;
    /// <summary>AIS: the constant alpha and the soft mask are shape, not opacity (11.6.4.3).</summary>
    public bool AlphaIsShape;
    /// <summary>OP and op: overprint for strokes and for fills (8.6.7).</summary>
    public bool StrokeOverprint;
    public bool FillOverprint;
    /// <summary>OPM: 1 lets zero DeviceCMYK components leave what is below alone.</summary>
    public int OverprintMode;
    /// <summary>TR2 or TR: 1 or 4 transfer functions, or null for the identity (10.5).</summary>
    public IPdfFunction[]? Transfer;
    /// <summary>TK: glyphs of one text object knock each other out instead of piling up (9.3.8).</summary>
    public bool TextKnockout = true;

    /// <summary>ri and RI (8.6.5.8). Kept in the colour states, which build the paints.</summary>
    public RenderingIntent Intent
    {
        get => Fill.Intent;
        set
        {
            Fill.Intent = value;
            Stroke.Intent = value;
        }
    }

    /// <summary>/UseBlackPtComp (8.6.5.9), kept in the colour states like the intent. Null is /Default.</summary>
    public bool? BlackPoint
    {
        get => Fill.BlackPoint;
        set
        {
            Fill.BlackPoint = value;
            Stroke.BlackPoint = value;
        }
    }

    /// <summary><paramref name="space"/> converting with <paramref name="intent"/> and the black point choice of this state.</summary>
    public IColorSpace Converted(IColorSpace space, RenderingIntent intent) => ColorState.Converted(space, intent, BlackPoint);

    // Text state (ISO 32000-1, 9.3): it belongs to the graphics state, so q and Q save it too.
    public IPdfFont? Font;
    public double FontSize;
    public double CharSpacing;
    public double WordSpacing;
    public double HorizontalScaling = 1;
    public double Leading;
    public double Rise;
    public int RenderMode;

    public StrokeStyle StrokeStyle => new(LineWidth, Cap, Join, MiterLimit, DashArray, DashPhase, StrokeAdjust);

    public Compositing FillCompositing => new(FillAlpha, Blend, AlphaIsShape, Colour(FillOverprint, Fill));
    public Compositing StrokeCompositing => new(StrokeAlpha, Blend, AlphaIsShape, Colour(StrokeOverprint, Stroke));

    /// <summary>Null when nothing device dependent applies, which is the usual case.</summary>
    private DeviceColour? Colour(bool overprint, ColorState colour) =>
        overprint || Transfer is not null
            ? new DeviceColour(overprint, OverprintMode, Transfer, colour.ChosenAsDeviceCmyk && colour.Space.Components == 4)
            : null;

    public GraphicsState Clone()
    {
        var copy = (GraphicsState)MemberwiseClone();
        copy.Fill = Fill.Clone();
        copy.Stroke = Stroke.Clone();
        return copy;
    }
}
