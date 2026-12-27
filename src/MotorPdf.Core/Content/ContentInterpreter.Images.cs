namespace MotorPdf.Core.Content;

// Images (8.9), shadings (8.7.4.3) and patterns (8.7.3).
internal sealed partial class ContentInterpreter
{
    // ---------------------------------------------------------------- images

    private void DrawImage(PdfStream stream, bool inline)
    {
        var d = stream.Dictionary;
        bool isStencil = d.GetBoolean(File, "ImageMask", false);

        IColorSpace? space = isStencil ? null : DeclaredSpace(d);
        var image = DecodeImage(stream, isStencil, space?.Components, inline);
        if (image is null) return;

        if (!isStencil)
        {
            space = ImageSpace(image, space);
            if (space is null) return;
        }

        double[]? decode = ImageDecode(d, isStencil);

        SolidPaint? stencilPaint = null;
        Paint? stencilPattern = null;
        if (isStencil && !StencilPaint(out stencilPaint, out stencilPattern)) return;

        var masks = inline ? default : ReadMasks(d);

        // An image can ask for its own intent with /Intent. Otherwise the one of the graphics state applies.
        var intent = File.Resolve(d.GetRaw("Intent")) is PdfName imageIntent ? ReadIntent(imageIntent.Value) : _gs.Intent;
        space = space is null ? null : _gs.Converted(space, intent);
        var toDraw = new ImageToDraw(image, space, decode, d.GetBoolean(File, "Interpolate", false), stencilPaint, masks.SoftMask,
            masks.StencilMask, masks.ColorKey, masks.SoftMaskDecode, masks.StencilMaskDecode, masks.Matte, stencilPattern,
            InGlyph: _glyphDepth > 0);
        // An image with its own mask (/SMask, or /Mask as a stream or a colour key) is drawn without the soft mask of
        // the graphics state (11.6.4.3). A JPX with /SMaskInData keeps it, as in pdf.js and MuPDF.
        bool ownMask = masks.SoftMask is not null || masks.StencilMask is not null || masks.ColorKey is not null;
        _device.DrawImage(toDraw, _gs.Ctm, _gs.FillCompositing, ownMask ? null : _gs.SoftMask);
    }

    /// <summary>The space the image dictionary names, by resource name or written in place. Null if none fits.</summary>
    private IColorSpace? DeclaredSpace(PdfDictionary d)
    {
        var csObj = File.Resolve(d.GetRaw("ColorSpace"));
        return csObj switch
        {
            PdfName n => ResolveSpace(n.Value) ?? CreateSpace(n),
            PdfArray => CreateSpace(csObj),
            _ => null,
        };
    }

    /// <summary>The space to draw the decoded samples in: the codec's hint first, then the declared one.</summary>
    private IColorSpace? ImageSpace(DecodedImage image, IColorSpace? declared)
    {
        var space = image.ColorHint switch
        {
            ImageColorHint.Gray => _ctx.DeviceSpace("DeviceGray"),
            ImageColorHint.Rgb => _ctx.DeviceSpace("DeviceRGB"),
            ImageColorHint.Cmyk => _ctx.DeviceSpace("DeviceCMYK"),
            ImageColorHint.Lab => CreateSpace(LabArray(image)),
            _ => declared,
        };
        // No usable /ColorSpace (JPX, or a broken file): go by the number of components.
        if (space is null || space.Components != image.Components && image.ColorHint is not null)
        {
            space = image.Components switch
            {
                1 => _ctx.DeviceSpace("DeviceGray"),
                3 => _ctx.DeviceSpace("DeviceRGB"),
                4 => _ctx.DeviceSpace("DeviceCMYK"),
                _ => space,
            };
        }
        return space;
    }

    /// <summary>The /Decode array, or null when there is none or the image ignores it.</summary>
    private double[]? ImageDecode(PdfDictionary d, bool isStencil)
    {
        // JPX images ignore /Decode, except an image mask (PDF 8.9.5.3 and the JPXDecode notes in 7.4.9).
        var chain = File.GetFilterChain(d);
        bool jpx = chain.Count > 0 && chain[^1].Name == "JPXDecode";
        if ((jpx && !isStencil) || File.Resolve(d.GetRaw("Decode")) is not PdfArray decodeArray) return null;
        var decode = new double[decodeArray.Count];
        for (int i = 0; i < decode.Length; i++) decode[i] = ToNumber(File.Resolve(decodeArray[i])) ?? 0;
        return decode;
    }

    /// <summary>What paints an image mask. False when the fill paint cannot, and the mask is skipped.</summary>
    private bool StencilPaint(out SolidPaint? solid, out Paint? pattern)
    {
        solid = null;
        pattern = null;
        // An uncoloured tiling pattern paints with its colour. Any other pattern fills the mask's shape itself.
        switch (_gs.Fill.Paint)
        {
            case SolidPaint s: solid = s; return true;
            case TilingPaint { UncolouredPaint: { } u }: solid = u; return true;
            case ShadingPaint or TilingPaint: pattern = _gs.Fill.Paint; return true;
            default: return false;
        }
    }

    /// <summary>The masks an image stream carries in /SMask and /Mask. Inline images have none.</summary>
    private readonly record struct ImageMasks(DecodedImage? SoftMask, double[]? SoftMaskDecode, double[]? Matte,
        DecodedImage? StencilMask, double[]? StencilMaskDecode, int[]? ColorKey);

    private ImageMasks ReadMasks(PdfDictionary d)
    {
        DecodedImage? softMask = null;
        DecodedImage? stencilMask = null;
        double[]? softMaskDecode = null, stencilMaskDecode = null, matte = null;
        int[]? colorKey = null;
        if (File.Resolve(d.GetRaw("SMask")) is PdfStream smask)
        {
            softMask = DecodeImage(smask, stencil: false, components: 1);
            softMaskDecode = NumberArray(smask.Dictionary, "Decode", 2);
            matte = NumberArray(smask.Dictionary, "Matte", 1);
        }
        switch (File.Resolve(d.GetRaw("Mask")))
        {
            // A /Mask stream must be an image mask (8.9.6.3). Some files give a gray image instead, without
            // /ImageMask. Other readers then take its samples as opacity, 1 opaque, like a soft mask.
            case PdfStream maskStream when softMask is null && !maskStream.Dictionary.GetBoolean(File, "ImageMask", false)
                                           && maskStream.Dictionary.GetRaw("ColorSpace") is not null:
                softMask = DecodeImage(maskStream, stencil: false, components: 1);
                softMaskDecode = NumberArray(maskStream.Dictionary, "Decode", 2);
                break;
            case PdfStream maskStream:
                stencilMask = DecodeImage(maskStream, stencil: true, components: 1);
                stencilMaskDecode = NumberArray(maskStream.Dictionary, "Decode", 2);
                break;
            case PdfArray ranges:
                colorKey = new int[ranges.Count];
                for (int i = 0; i < ranges.Count; i++) colorKey[i] = (int)Math.Clamp(ToNumber(File.Resolve(ranges[i])) ?? 0, 0, 65535);
                break;
        }
        return new ImageMasks(softMask, softMaskDecode, matte, stencilMask, stencilMaskDecode, colorKey);
    }

    /// <summary>
    /// Samples of an image stream, decoded once per document while they fit in the cache.
    /// Null when the image cannot be decoded (bad size, unknown codec): it is skipped.
    /// </summary>
    private DecodedImage? DecodeImage(PdfStream stream, bool stencil, int? components, bool inline = false)
    {
        if (inline) return DecodeSamples(stream, stencil, components);
        if (_ctx.Caches.TryGetImage(stream, stencil, components, out var kept)) return kept;
        return DecodeSamples(stream, stencil, components) is { } image ? _ctx.Caches.AddImage(stream, stencil, components, image) : null;
    }

    /// <summary>Byte filters first, then the image codec if the chain ends with one.</summary>
    private DecodedImage? DecodeSamples(PdfStream stream, bool stencil, int? components)
    {
        var d = stream.Dictionary;
        var chain = File.GetFilterChain(d);
        bool hasCodec = chain.Count > 0 && PdfFile.IsImageCodec(chain[^1].Name);

        long width = d.GetInteger(File, "Width") ?? 0;
        long height = d.GetInteger(File, "Height") ?? 0;
        if (!hasCodec && (width <= 0 || height <= 0)) return null;
        // Divided, not multiplied: a huge Width times Height can wrap around and pass the limit.
        if (width > 0 && height > 0 && width > _ctx.Limits.MaxImagePixels / height)
            throw new PdfLimitException($"image of {width}x{height} pixels is over the limit");

        var bytes = File.DecodeStream(stream);
        if (hasCodec)
        {
            var (name, parms) = chain[^1];
            var codec = _ctx.Parts.ImageCodecs.FirstOrDefault(c => c.Name == name);
            if (codec is null) return null;
            var decoded = codec.Decode(bytes, parms, d, File);
            if ((long)decoded.Width * decoded.Height > _ctx.Limits.MaxImagePixels) return null;
            return decoded;
        }

        int bpc = stencil ? 1 : (int)(d.GetInteger(File, "BitsPerComponent") ?? 8);
        if (bpc is not (1 or 2 or 4 or 8 or 16)) bpc = 8;
        int comps = stencil ? 1 : components ?? 1;
        long rowBytes = (width * comps * bpc + 7) / 8;
        long expected = rowBytes * height;
        // Short data is copied into a full buffer, so for a moment both are alive.
        long alive = bytes.LongLength < expected ? bytes.LongLength + expected : expected;
        if (alive > _ctx.Limits.MaxDecodedStreamBytes || expected > Array.MaxLength)
            throw new PdfLimitException("image samples over the limit, counting the copies alive while decoding");
        if (bytes.LongLength < expected)
        {
            // Truncated data: the missing rows stay at zero, as other readers do.
            Array.Resize(ref bytes, (int)expected);
        }
        return new DecodedImage
        {
            Width = (int)width,
            Height = (int)height,
            Components = comps,
            BitsPerComponent = bpc,
            Samples = bytes,
        };
    }

    /// <summary>A numeric array entry with at least <paramref name="min"/> finite values, or null.</summary>
    private double[]? NumberArray(PdfDictionary d, string key, int min)
    {
        if (d.GetArray(File, key) is not { } a || a.Count < min || a.Count > 64) return null;
        var values = new double[a.Count];
        for (int i = 0; i < a.Count; i++)
        {
            if (ToNumber(File.Resolve(a[i])) is not double v || !double.IsFinite(v)) return null;
            values[i] = v;
        }
        return values;
    }

    // ---------------------------------------------------------------- shadings

    private void PaintShading(string name)
    {
        if (Resource("Shading", name) is not { } obj) return;
        var shading = CreateShading(obj);
        if (shading is null) return;
        _device.FillShading(shading, _gs.Ctm, _gs.FillCompositing, _gs.SoftMask);
    }

    private IShading? CreateShading(PdfObject obj)
    {
        try
        {
            var space = ShadingDefaultSpace(obj) ?? ShadingNestedSpace(obj);
            if (_gs.Intent != RenderingIntent.RelativeColorimetric || _gs.BlackPoint is not null)
            {
                // Another intent or black point choice: the shading's own space is read here so it can convert that way.
                var own = space ?? (ShadingDict(obj)?.GetRaw("ColorSpace") is { } cs ? CreateSpace(File.Resolve(cs)) : null);
                var withIntent = own is null ? null : _gs.Converted(own, _gs.Intent);
                if (!ReferenceEquals(withIntent, own)) space = withIntent;
            }
            return _ctx.Parts.Graphics.CreateShading(obj, File, space);
        }
        catch (Exception ex) when (IsRecoverable(ex))
        {
            _ctx.Errors++;
            return null;
        }
    }

    /// <summary>
    /// The page's Default space for a shading whose /ColorSpace is a device space (8.6.5.6), or null to let it use
    /// its own. Only a Default that can replace it counts: one with another number of components is ignored. Without
    /// DefaultCMYK, the DeviceCMYK of the output intent is given the same way.
    /// </summary>
    private IColorSpace? ShadingDefaultSpace(PdfObject obj)
    {
        var dict = ShadingDict(obj);
        if (dict is null || File.Resolve(dict.GetRaw("ColorSpace")) is not PdfName { Value: var name }) return null;
        string? device = name switch
        {
            "DeviceGray" or "G" => "DeviceGray",
            "DeviceRGB" or "RGB" => "DeviceRGB",
            "DeviceCMYK" or "CMYK" => "DeviceCMYK",
            _ => null,
        };
        if (device is null) return null;
        var space = ResolveSpace(device);
        // The output intent's DeviceCMYK counts as a replacement too: the shading would otherwise read plain DeviceCMYK.
        return space is null || ReferenceEquals(space, _ctx.PlainDeviceSpace(device)) ? null : space;
    }

    /// <summary>
    /// The shading's own /ColorSpace built here when a device space nested in it (an Indexed base, a Separation or
    /// DeviceN alternate) stands for a Default space or the output intent's DeviceCMYK. Null otherwise.
    /// </summary>
    private IColorSpace? ShadingNestedSpace(PdfObject obj)
    {
        if (NestedDevices().IsPlain || ShadingDict(obj) is not { } dict) return null;
        return File.Resolve(dict.GetRaw("ColorSpace")) is PdfArray array ? CreateSpace(array) : null;
    }

    private PdfDictionary? ShadingDict(PdfObject obj) => File.Resolve(obj) switch
    {
        PdfStream s => s.Dictionary,
        PdfDictionary d => d,
        _ => null,
    };

    // ---------------------------------------------------------------- patterns

    /// <summary>The paint for a pattern chosen with scn. Null if it is missing or broken: then nothing is painted.</summary>
    private Paint? BuildPattern(string name, IColorSpace? underlying, double[]? components)
    {
        var obj = Resource("Pattern", name);
        var d = obj switch
        {
            PdfStream s => s.Dictionary,
            PdfDictionary dict => dict,
            _ => null,
        };
        if (d is null) return null;
        var matrix = Matrix.Multiply(ReadMatrix(File.Resolve(d.GetRaw("Matrix"))) ?? Matrix.Identity, _baseMatrix);

        switch (d.GetInteger(File, "PatternType"))
        {
            case 2:
                var shadingObj = File.Resolve(d.GetRaw("Shading"));
                if (shadingObj is PdfNull) return null;
                return CreateShading(shadingObj) is { } shading ? new ShadingPaint(shading, matrix) : null;

            case 1 when obj is PdfStream cell:
                if (ReadRect(File.Resolve(d.GetRaw("BBox"))) is not { } bbox || bbox.Width <= 0 || bbox.Height <= 0) return null;
                double xStep = d.GetNumber(File, "XStep") ?? bbox.Width;
                double yStep = d.GetNumber(File, "YStep") ?? bbox.Height;
                if (xStep == 0 || !double.IsFinite(xStep)) xStep = bbox.Width;
                if (yStep == 0 || !double.IsFinite(yStep)) yStep = bbox.Height;
                bool uncoloured = d.GetInteger(File, "PaintType") == 2;
                SolidPaint? paint = uncoloured && underlying is not null && components is not null
                    ? new SolidPaint(_gs.Converted(underlying, _gs.Intent), components)
                    : null;
                if (uncoloured && paint is null) return null;
                var resources = d.GetDictionary(File, "Resources") ?? _resources;
                var context = _ctx;
                var start = _startState?.Clone();
                return new TilingPaint(bbox, xStep, yStep, matrix, (device, cellMatrix) =>
                {
                    var nested = new ContentInterpreter(context, device, cellMatrix, resources);
                    if (start is not null) nested.StartCellFrom(start);
                    if (paint is not null) nested.UseOnlyColor(paint);
                    nested.RunForm(cell, bbox);
                }, paint);

            default:
                return null;
        }
    }

    /// <summary>
    /// A tiling pattern cell used in a form starts from the graphics state at the start of that form (8.7.3.1), but
    /// only with what does not composite: colours, line style and text state. Alpha, blend mode, soft mask and
    /// transfer stay at their defaults, because the tile is composited with those of the object painted with it, and
    /// taking them here too would apply them twice.
    /// </summary>
    private void StartCellFrom(GraphicsState start)
    {
        _gs.Fill = start.Fill.Clone();
        _gs.Stroke = start.Stroke.Clone();
        _gs.LineWidth = start.LineWidth;
        _gs.Cap = start.Cap;
        _gs.Join = start.Join;
        _gs.MiterLimit = start.MiterLimit;
        _gs.DashArray = start.DashArray;
        _gs.DashPhase = start.DashPhase;
        _gs.StrokeAdjust = start.StrokeAdjust;
        _gs.Font = start.Font;
        _gs.FontSize = start.FontSize;
        _gs.CharSpacing = start.CharSpacing;
        _gs.WordSpacing = start.WordSpacing;
        _gs.HorizontalScaling = start.HorizontalScaling;
        _gs.Leading = start.Leading;
        _gs.Rise = start.Rise;
        _gs.RenderMode = start.RenderMode;
    }

    /// <summary>For uncoloured patterns: everything is painted with this colour and colour operators are ignored.</summary>
    private void UseOnlyColor(SolidPaint paint)
    {
        _gs.Fill.Set(paint.Space);
        _gs.Fill.SetComponents(paint.Components);
        _gs.Stroke.Set(paint.Space);
        _gs.Stroke.SetComponents(paint.Components);
        _ignoreColor = true;
    }

    /// <summary>
    /// The [/Lab dict] for a codec's Lab samples (a JPX colour box with CIELab), so they get the same space as a
    /// /Lab in the file.
    /// </summary>
    private static PdfArray LabArray(DecodedImage image)
    {
        static PdfArray Numbers(double[] values) => new([.. values.Select(v => (PdfObject)new PdfReal(v))]);
        var entries = new Dictionary<PdfName, PdfObject>
        {
            [PdfName.Get("WhitePoint")] = Numbers(image.LabWhitePoint ?? [0.9642, 1, 0.8249]),
            [PdfName.Get("Range")] = Numbers(image.LabRange ?? [-128, 127, -128, 127]),
        };
        return new PdfArray([PdfName.Get("Lab"), new PdfDictionary(entries)]);
    }
}
