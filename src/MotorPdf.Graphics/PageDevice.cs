using System.Runtime.CompilerServices;
using MotorPdf.Graphics.Patterns;
using MotorPdf.Graphics.Raster;
using MotorPdf.Graphics.Shadings;

namespace MotorPdf.Graphics;

/// <summary>
/// The page bitmap. Pixels are kept as premultiplied RGBA, 8 bits per channel, top row first.
/// Pixel (x, y) is the square from (x, y) to (x + 1, y + 1) in device coordinates.
/// </summary>
internal sealed partial class PageDevice : IPageDevice
{
    /// <summary>Flattening tolerance for strokes, in device pixels.</summary>
    private const double StrokeTolerance = CoverageRasterizer.Tolerance;

    /// <summary>The bitmap being painted: the page itself, or the innermost open transparency group.</summary>
    private byte[] _pixels;
    private readonly CoverageRasterizer _raster = new();
    private readonly SolidPainter _painter;
    private readonly Stack<ClipMask> _saved = new();

    /// <summary>Each tiling pattern is drawn once per page, however many shapes it fills. Null: it cannot show.</summary>
    private readonly ConditionalWeakTable<TilingPaint, StrongBox<PatternTile?>> _tiles = new();
    private ClipMask _clip;
    private readonly ClipCache _clips = new();

    public PageDevice(int width, int height, bool transparentBackground)
    {
        if (width <= 0 || height <= 0) throw new PdfFormatException($"Bad page size {width} x {height}.");
        Width = width;
        Height = height;
        _pixels = new byte[checked(width * height * 4)];
        if (!transparentBackground) Array.Fill(_pixels, (byte)255);
        _clip = ClipMask.Rectangle(new PixelBox(0, 0, width, height));
        _painter = new SolidPainter(this);
    }

    public int Width { get; }
    public int Height { get; }

    /// <summary>False paints whole pixels or nothing (see <see cref="CoverageRasterizer.Antialiasing"/>). On by default.</summary>
    public bool Antialiasing
    {
        get => _raster.Antialiasing;
        init => _raster.Antialiasing = value;
    }

    private PixelBox Page => new(0, 0, Width, Height);

    /// <summary>The bitmap itself, for the pattern tiles drawn on a device of their own.</summary>
    internal byte[] Pixels
    {
        get
        {
            CloseGroups();
            return _pixels;
        }
    }

    // ---- State ----

    public void SaveState() => _saved.Push(_clip);

    /// <summary>An unbalanced Q (more Q than q) is ignored, as viewers do.</summary>
    public void RestoreState()
    {
        if (_saved.Count > 0) _clip = _saved.Pop();
    }

    public void Clip(PdfPath devicePath, FillRule rule)
    {
        if (_clip.IsEmpty) return;
        if (TryPixelRectangle(devicePath, out var box))
        {
            _clip = _clip.Intersect(box);
            return;
        }

        _raster.Reset();
        devicePath.WriteTo(_raster, Matrix.Identity);
        if (_raster.IsEmpty)
        {
            _clip = _clip.Intersect(_raster, rule);
            return;
        }

        if (_clips.TryGet(_clip, rule, _raster.Edges, out var known))
        {
            _clip = known;
            return;
        }

        var previous = _clip;
        _clip = _clip.Intersect(_raster, rule);
        _clips.Add(previous, rule, _raster.Edges, _clip);
    }

    // ---- Painting ----

    public void FillPath(PdfPath devicePath, FillRule rule, Paint paint, Compositing compositing, SoftMask? mask)
    {
        if (_clip.IsEmpty || !Prepare(compositing, mask)) return;
        PrepareColour(compositing, paint);
        _raster.Reset();
        devicePath.WriteTo(_raster, Matrix.Identity);
        if (PainterFor(paint, compositing) is { } painter) _raster.Render(rule, _clip.Bounds, painter);
    }

    public void StrokePath(PdfPath userPath, Matrix ctm, StrokeStyle style, Paint paint, Compositing compositing, SoftMask? mask)
    {
        if (_clip.IsEmpty || !Prepare(compositing, mask)) return;
        PrepareColour(compositing, paint);
        _raster.Reset();
        BuildStroke(_raster, userPath, ctm, style);
        if (PainterFor(paint, compositing) is { } painter) _raster.Render(FillRule.NonZero, _clip.Bounds, painter);
    }

    /// <summary>
    /// The painter for the shape now held by the rasterizer, or null when nothing would show.
    /// A shading pattern paints its /Background where the shading itself does not reach.
    /// </summary>
    private ICoverageSink? PainterFor(Paint paint, Compositing compositing)
    {
        int alpha = ConstantAlpha(compositing);
        if (alpha == 0 && !KnocksOut) return null;
        switch (paint)
        {
            case SolidPaint:
                return _painter.Prepare(paint, compositing) ? _painter : null;
            case ShadingPaint { Shading: ShadingBase shading } sp:
            {
                var area = _raster.Bounds(_clip.Bounds);
                var view = _spotPaint is { PixelTints: true } tints ? tints.View(shading.ColorSpace) : null;
                if (area.IsEmpty || shading.CreateSampler(sp.PatternMatrix, area, view) is not { } sampler) return null;
                return new ShadingPainter(this, sampler, BackgroundOf(shading, view), alpha);
            }

            case TilingPaint tiling:
            {
                var tile = _tiles.GetValue(tiling, t => new StrongBox<PatternTile?>(PatternTile.Build(t, Antialiasing))).Value;
                if (tile is null) return null;

                // A cell that painted something not fully opaque makes the whole object not fully opaque.
                if (tile.NonOpaqueCell)
                {
                    _transfer = null;
                    PaintedNonOpaque = true;
                }

                return new TilePainter(this, tile, alpha);
            }

            default:
                return null;
        }
    }

    private static int ConstantAlpha(Compositing compositing)
    {
        double alpha = double.IsFinite(compositing.Alpha) ? Math.Clamp(compositing.Alpha, 0, 1) : 1;
        return (int)Math.Round(alpha * 255);
    }

    private static (byte R, byte G, byte B)? BackgroundOf(ShadingBase shading, IColorSpace? view)
    {
        if (shading.Background is not { } bg) return null;
        var rgb = new double[3];
        (view ?? shading.ColorSpace).ToRgb(bg, rgb);
        static byte B(double v) => double.IsFinite(v) ? (byte)Math.Round(Math.Clamp(v, 0, 1) * 255) : (byte)0;
        return (B(rgb[0]), B(rgb[1]), B(rgb[2]));
    }

    /// <summary>
    /// Writes the outline of the stroke into <paramref name="raster"/>, in device pixels.
    /// Width, dashes and joins are worked out in user space and then mapped by the CTM, so a skewed or stretched CTM
    /// gives the right shape. A line width that would be thinner than a hair (0 included) is drawn one pixel wide,
    /// which is what PDF asks for width 0.
    /// </summary>
    internal static void BuildStroke(CoverageRasterizer raster, PdfPath userPath, in Matrix ctm, StrokeStyle style)
    {
        double expansion = Math.Sqrt(Math.Abs(ctm.Determinant));
        double maxScale = Bezier.MaxScale(ctm);
        if (!double.IsFinite(expansion) || !double.IsFinite(maxScale)) return;

        double width = double.IsFinite(style.LineWidth) ? Math.Abs(style.LineWidth) : 1;
        bool hairline = width * expansion < 1e-3 || expansion == 0;

        // Curves are flattened in user space, finely enough that the error stays under the tolerance on the device.
        double userTolerance = maxScale > 0 ? StrokeTolerance / maxScale : StrokeTolerance;
        var lines = PolylineBuilder.Build(userPath, Matrix.Identity, userTolerance);
        if (style.DashArray is { Length: > 0 }) lines = Dasher.Apply(lines, style.DashArray, style.DashPhase);

        // With SA the stroke is drawn on the device, so it can be fitted to the pixels. That needs a CTM that keeps
        // circles round and lines along the axes: anything else is stroked as usual. A line thinner than one pixel is
        // not adjusted either (see AdjustsWidth).
        double deviceWidth = hairline ? 1 : width * expansion;
        bool adjust = style.Adjust && KeepsAxes(ctm) && AdjustsWidth(deviceWidth);
        if (adjust) deviceWidth = Math.Round(deviceWidth);

        if (adjust && !hairline && lines.Exists(IsDot))
        {
            // A dot (a subpath of zero length, like the dashes of a dotted rule) has no side to fit to the pixels, so
            // it keeps its real size instead of taking the rounded width.
            var real = new Stroker(raster, ctm, width, style.Cap, style.Join, style.MiterLimit, userTolerance);
            foreach (var dot in lines.FindAll(IsDot)) real.Stroke(dot);
            lines = lines.FindAll(l => !IsDot(l));
        }

        if (hairline || adjust)
        {
            // One device pixel wide for a hairline, whatever the CTM: map the polylines first and stroke on the device.
            foreach (var line in lines)
            {
                for (int i = 0; i < line.Points.Count; i++) line.Points[i] = ctm.Transform(line.Points[i].X, line.Points[i].Y);
                var (dx, dy) = (ctm.A * line.Direction.X + ctm.C * line.Direction.Y, ctm.B * line.Direction.X + ctm.D * line.Direction.Y);
                double len = Math.Sqrt(dx * dx + dy * dy);
                if (len > 0) line.Direction = (dx / len, dy / len);
                if (style.Adjust) SnapToPixels(line, deviceWidth);
            }

            var device = new Stroker(raster, Matrix.Identity, deviceWidth, style.Cap, style.Join, style.MiterLimit, StrokeTolerance);
            foreach (var line in lines) device.Stroke(line);
            return;
        }

        var stroker = new Stroker(raster, ctm, width, style.Cap, style.Join, style.MiterLimit, userTolerance);
        foreach (var line in lines) stroker.Stroke(line);
    }

    /// <summary>
    /// Whether SA fits a stroke this many device pixels wide to the pixels. From one pixel up the width is rounded to
    /// whole pixels (1.5 gives 2, as rounding to even always did here). A thinner line keeps its real width and stays
    /// antialiased, so SA never makes a line darker or wider than it is. A hairline (width 0) counts as one pixel.
    /// This is a choice of ours, because the references differ: MuPDF does not read /SA and never fits strokes, and
    /// Poppler (pdftoppm 24.08, measured on test files, its code not read) ignores /SA and fits every stroke of the
    /// page, a 0.2 pixel line becoming one whole pixel, but left the 0.25 point table rules of the Ghent X4 test page
    /// thin, perhaps because they sit in a transparency group (not confirmed). Lines between half a pixel and one
    /// pixel, like the 0.5 point rules of Ghent X4 page 3 and pdf.js issue14297 at scale 1, are left as MuPDF paints
    /// them: fitting them as Poppler does would make them a whole dark pixel.
    /// </summary>
    internal static bool AdjustsWidth(double deviceWidth) => deviceWidth >= 1;

    /// <summary>True for a subpath of zero length: all its points are the same, so stroking it only paints its caps.</summary>
    internal static bool IsDot(Polyline line) => line.Points.TrueForAll(p => p == line.Points[0]);

    /// <summary>True when the matrix only scales the same in both directions, flips and turns by right angles.</summary>
    internal static bool KeepsAxes(in Matrix m)
    {
        double sx, sy;
        if (Math.Abs(m.B) <= 1e-9 * Math.Abs(m.A) && Math.Abs(m.C) <= 1e-9 * Math.Abs(m.D)) (sx, sy) = (Math.Abs(m.A), Math.Abs(m.D));
        else if (Math.Abs(m.A) <= 1e-9 * Math.Abs(m.B) && Math.Abs(m.D) <= 1e-9 * Math.Abs(m.C)) (sx, sy) = (Math.Abs(m.B), Math.Abs(m.C));
        else return false;
        return sx > 0 && Math.Abs(sx - sy) <= 1e-6 * Math.Max(sx, sy);
    }

    /// <summary>
    /// Stroke adjustment (10.7.5): every horizontal or vertical segment is moved, by less than half a pixel, so that
    /// its stroke covers whole rows or columns of pixels. An odd width is centred on a pixel and an even one on the
    /// line between two pixels. Without it a one pixel line at x = 10.0 would paint two half grey columns. Slanted
    /// segments and flattened curves are left where they are.
    /// </summary>
    internal static void SnapToPixels(Polyline line, double deviceWidth)
    {
        var points = line.Points;
        int n = points.Count;
        if (n < 2) return;
        bool odd = ((long)deviceWidth & 1) == 1;
        var snapX = new bool[n];
        var snapY = new bool[n];
        int segments = line.Closed ? n : n - 1;
        for (int i = 0; i < segments; i++)
        {
            int j = (i + 1) % n;
            double dx = Math.Abs(points[j].X - points[i].X), dy = Math.Abs(points[j].Y - points[i].Y);
            if (dy <= 1e-6 && dx > 1e-6) snapY[i] = snapY[j] = true;
            else if (dx <= 1e-6 && dy > 1e-6) snapX[i] = snapX[j] = true;
        }

        for (int i = 0; i < n; i++)
        {
            var (x, y) = points[i];
            if (snapX[i]) x = Snap(x, odd);
            if (snapY[i]) y = Snap(y, odd);
            points[i] = (x, y);
        }
    }

    private static double Snap(double v, bool odd) => odd ? Math.Floor(v) + 0.5 : Math.Round(v, MidpointRounding.AwayFromZero);

    // Shadings, groups and soft masks come with the next pieces of Graphics.

    /// <summary>
    /// Maps the image's unit square to the page with <paramref name="imageMatrix"/>. The square is rasterized like any
    /// path, so its edges are antialiased and the clip applies (an upright image is first put on whole pixels, see
    /// <see cref="GridFit"/>), and each covered pixel takes its colour from the image
    /// at its centre. An image drawn at less than half its size is first halved, averaging 2 by 2, until it is not.
    /// Where it is still drawn smaller, each device pixel takes the average of the image pixels it covers, each weighted
    /// by how much of it lies under the device pixel. Otherwise it is sampled with bilinear interpolation when it asks
    /// for /Interpolate, and with the nearest sample when it does not, so that enlarged images keep sharp pixels.
    /// </summary>
    public void DrawImage(ImageToDraw image, Matrix imageMatrix, Compositing compositing, SoftMask? mask)
    {
        double alpha = double.IsFinite(compositing.Alpha) ? Math.Clamp(compositing.Alpha, 0, 1) : 1;
        int constant = (int)Math.Round(alpha * 255);
        if (_clip.IsEmpty || (constant == 0 && !KnocksOut) || !Prepare(compositing, mask)) return;
        if (image.Space is null) PrepareColour(compositing, image.StencilPattern ?? image.StencilPaint);
        else PrepareColour(compositing, image.Space, null, current: false, image: true,
            ownAlpha: image.SoftMask is not null || image.Image.Alpha is not null);
        if (_overprint is { PixelInks: true } inks)
        {
            // The pixels carry their process inks. A codec that names its own colours (JPX) does not take the view.
            if (image.Image.ColorHint is null) image = image with { Space = inks.View(image.Space!) };
            else _overprint = null;
        }

        if (_spotPaint is { PixelTints: true } tints)
        {
            // The same for spot inks in a CMYK group (see PageDevice.SpotInks).
            if (image.Image.ColorHint is null) image = image with { Space = tints.View(image.Space!) };
            else _spotPaint = null;
        }

        var m = imageMatrix;
        if (!double.IsFinite(m.A + m.B + m.C + m.D + m.E + m.F)) return;
        // An image with a /Mask or with alpha from the codec and the images of a Type3 glyph keep their edges where they
        // fall (see GridFit). Stencils and images with a /SMask are put on whole pixels, the mask with the same box.
        bool ownShape = image.StencilMask is not null
            || image.ColorKeyMask is not null || image.Image.Alpha is not null;
        if (!ownShape && !image.InGlyph)
        {
            // Opaque only when nothing can show a pixel painted twice: no constant alpha, Normal, no soft mask from the
            // graphics state and no overprint, which would keep inks of the first painting under the second.
            bool opaque = constant == 255 && compositing.Blend == BlendMode.Normal && mask is null
                && compositing.Colour is not { Overprint: true };
            m = GridFit(m, opaque);
        }
        if (!m.TryInvert(out var inverse)) return;

        var unit = new PdfPath();
        unit.MoveTo(0, 0);
        unit.LineTo(1, 0);
        unit.LineTo(1, 1);
        unit.LineTo(0, 1);
        unit.Close();
        _raster.Reset();
        unit.WriteTo(_raster, m);
        if (_raster.Bounds(_clip.Bounds).IsEmpty) return;

        var source = ImageSource.Build(image);
        if (source is null) return;
        // In a CMYK group whose press profile has BToA tables, the image brings its own inks, made only now.
        if (image.Space is not null && _layer is { Inks: not null, Fit.Press: { } press } && _overprint is null && _spotPaint is null && _transfer is null)
            source = source.WithInks(press);
        // Device pixels per image pixel along each image axis.
        double xScale = Math.Sqrt(m.A * m.A + m.B * m.B) / source.Width;
        double yScale = Math.Sqrt(m.C * m.C + m.D * m.D) / source.Height;
        bool smooth = image.Interpolate || xScale < 0.999 || yScale < 0.999;
        source = source.Reduce(xScale, yScale);
        // Image pixels under one device pixel along each image axis, from 1 (drawn at its size or larger) to 2.
        var span = (Math.Clamp(source.Width / Math.Sqrt(m.A * m.A + m.B * m.B), 1, 2),
            Math.Clamp(source.Height / Math.Sqrt(m.C * m.C + m.D * m.D), 1, 2));
        // Without antialiasing the shape of an image is whole pixels too: a stencil mask, a /Mask image or a colour key
        // is on or off in each device pixel, however it is smoothed or reduced. A soft mask keeps its own alpha.
        bool whole = !Antialiasing && image.SoftMask is null;

        if (image.Space is null && image.StencilPattern is { } pattern)
        {
            // A stencil filled with a pattern: the pattern paints the square, thinned by the mask's alpha.
            if (PainterFor(pattern, compositing) is { } patternPainter)
                _raster.Render(FillRule.NonZero, _clip.Bounds, new MaskedCoverage(patternPainter, source, inverse, smooth, span, whole));
            return;
        }

        _raster.Render(FillRule.NonZero, _clip.Bounds, new ImagePainter(this, source, inverse, smooth, span, constant, whole));
        _sourceCmyk = null;
    }

    /// <summary>
    /// An upright image (no rotation or skew, flipped or not, or turned a quarter turn either way) is moved onto whole
    /// pixels, as Poppler and MuPDF do, and an
    /// image thinner than a pixel still covers one along each axis. An <paramref name="opaque"/> image grows to every
    /// pixel it touches, like MuPDF: where two of them meet, the shared pixel is painted twice, but the second covers the
    /// first. Any other image has each edge rounded to the nearest pixel border, like Poppler, so that two images that
    /// touch share the border and a mosaic with transparency has neither seams nor doubly painted pixels.
    /// A stencil mask follows the same rule, as both references paint it: an opaque one covers every pixel it touches,
    /// so a stencil drawn smaller than its pixels keeps the outline the references give it and a line thinner than a
    /// pixel is painted in full, not pale.
    /// An image with a /SMask follows the rule too, with its mask in the same box, as in MuPDF: its opacity is in the
    /// mask and is not known before painting, so it grows like an opaque image, and where two with a partial mask
    /// meet the shared pixel is painted twice. Images with a /Mask or with alpha from the codec are not moved: they
    /// keep antialiased edges and a mosaic of them shows its seams. Neither are the images of a Type3 glyph, which the
    /// references draw through their glyph caches, so that text keeps its weight.
    /// </summary>
    private static Matrix GridFit(Matrix m, bool opaque)
    {
        const double limit = 1 << 24;
        if (m.B == 0 && m.C == 0)
        {
            var (x0, x1) = Edges(m.E, m.E + m.A, opaque);
            var (y0, y1) = Edges(m.F, m.F + m.D, opaque);
            return double.IsNaN(x0) || double.IsNaN(y0) ? m : new Matrix(x1 - x0, 0, 0, y1 - y0, x0, y0);
        }

        if (m.A == 0 && m.D == 0)
        {
            // A quarter turn: the image's width runs along the page's y and its height along x.
            var (x0, x1) = Edges(m.E, m.E + m.C, opaque);
            var (y0, y1) = Edges(m.F, m.F + m.B, opaque);
            return double.IsNaN(x0) || double.IsNaN(y0) ? m : new Matrix(0, y1 - y0, x1 - x0, 0, x0, y0);
        }

        return m;

        // The edges where the unit square's 0 and 1 land, on pixel borders and in the same order, at least 1 apart.
        static (double Zero, double One) Edges(double zero, double one, bool grow)
        {
            if (Math.Abs(zero) > limit || Math.Abs(one) > limit || zero == one) return (double.NaN, double.NaN);
            // Growing leaves out a ten-thousandth of a pixel, so that rounding noise in the matrix does not add a pixel.
            const double slack = 1e-4;
            double a, b;
            if (!grow) (a, b) = (Math.Round(zero, MidpointRounding.AwayFromZero), Math.Round(one, MidpointRounding.AwayFromZero));
            else if (zero < one) (a, b) = (Math.Floor(zero + slack), Math.Ceiling(one - slack));
            else (a, b) = (Math.Ceiling(zero - slack), Math.Floor(one + slack));
            if (a == b)
            {
                // Thinner than a pixel and not across a border: the pixel its middle falls in.
                a = Math.Floor((zero + one) / 2);
                b = a + 1;
                if (one < zero) (a, b) = (b, a);
            }

            return (a, b);
        }
    }

    /// <summary>
    /// The sh operator: paints the shading over the whole current clip, limited to its /BBox when it has one.
    /// /Background is not used here, as the specification says.
    /// </summary>
    public void FillShading(IShading shading, Matrix ctm, Compositing compositing, SoftMask? mask)
    {
        int alpha = ConstantAlpha(compositing);
        if (_clip.IsEmpty || (alpha == 0 && !KnocksOut) || shading is not ShadingBase s || !Prepare(compositing, mask)) return;
        PrepareColour(compositing, shading.ColorSpace, null, current: false);
        if (!double.IsFinite(ctm.A + ctm.B + ctm.C + ctm.D + ctm.E + ctm.F)) return;

        _raster.Reset();
        var region = new PdfPath();
        if (s.BoundingBox is { } b)
        {
            region.MoveTo(b.X0, b.Y0);
            region.LineTo(b.X1, b.Y0);
            region.LineTo(b.X1, b.Y1);
            region.LineTo(b.X0, b.Y1);
            region.Close();
            region.WriteTo(_raster, ctm);
        }
        else
        {
            var c = _clip.Bounds;
            region.MoveTo(c.X0, c.Y0);
            region.LineTo(c.X1, c.Y0);
            region.LineTo(c.X1, c.Y1);
            region.LineTo(c.X0, c.Y1);
            region.Close();
            region.WriteTo(_raster, Matrix.Identity);
        }

        var area = _raster.Bounds(_clip.Bounds);
        var view = _spotPaint is { PixelTints: true } tints ? tints.View(s.ColorSpace) : null;
        if (area.IsEmpty || s.CreateSampler(ctm, area, view) is not { } sampler) return;
        _raster.Render(FillRule.NonZero, _clip.Bounds, new ShadingPainter(this, sampler, null, alpha));
    }

    public byte[] GetRgba()
    {
        CloseGroups();
        var result = new byte[_pixels.Length];
        for (int i = 0; i < _pixels.Length; i += 4)
        {
            int a = _pixels[i + 3];
            result[i + 3] = (byte)a;
            if (a == 255)
            {
                result[i] = _pixels[i];
                result[i + 1] = _pixels[i + 1];
                result[i + 2] = _pixels[i + 2];
            }
            else if (a > 0)
            {
                for (int c = 0; c < 3; c++) result[i + c] = (byte)Math.Min(255, (_pixels[i + c] * 255 + a / 2) / a);
            }
        }

        return result;
    }

    // Subpixel grid of the rectangle test, the one MuPDF rasterizes with at 8 bits of antialiasing.
    private const int SubX = 17, SubY = 15;

    /// <summary>
    /// A clip path that is an upright rectangle clips to whole pixels, without rasterizing and without a coverage
    /// buffer. This is MuPDF's rule: the corners are floored to a grid of 1/17 px across and 1/15 px down, the path
    /// counts as a rectangle if its sides are then horizontal or vertical, and the box takes every pixel that the
    /// floored rectangle touches (low edges floored, high edges ceiled). So an edge at x.98 lets that column in whole
    /// and an edge less than 1/17 px past a pixel border is dropped. Poppler instead lets a quarter pixel through
    /// before it takes a column. Only clips do this: a rectangle that is filled keeps its smoothed edges.
    /// </summary>
    private static bool TryPixelRectangle(PdfPath path, out PixelBox box)
    {
        box = PixelBox.Empty;
        var verbs = path.Verbs;
        var pts = path.Points;
        int lines = 0;
        for (int i = 0; i < verbs.Count; i++)
        {
            var v = verbs[i];
            if (i == 0 ? v != PathVerb.MoveTo : v == PathVerb.MoveTo || v == PathVerb.CubicTo) return false;
            if (v == PathVerb.LineTo) lines++;
            if (v == PathVerb.Close && i != verbs.Count - 1) return false;
        }

        if (pts.Count / 2 is < 4 or > 5 || lines != pts.Count / 2 - 1) return false;
        int n = pts.Count / 2;
        Span<double> sx = stackalloc double[5], sy = stackalloc double[5];
        for (int i = 0; i < n; i++)
        {
            if (!double.IsFinite(pts[2 * i]) || !double.IsFinite(pts[2 * i + 1])) return false;
            sx[i] = SubPixel(pts[2 * i], SubX);
            sy[i] = SubPixel(pts[2 * i + 1], SubY);
        }

        // A fifth point must land on the first.
        if (n == 5 && (sx[4] != sx[0] || sy[4] != sy[0])) return false;

        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        for (int i = 0; i < 4; i++)
        {
            int j = (i + 1) % 4;
            if (sx[i] != sx[j] && sy[i] != sy[j]) return false; // every side must be horizontal or vertical
            minX = Math.Min(minX, sx[i]); maxX = Math.Max(maxX, sx[i]);
            minY = Math.Min(minY, sy[i]); maxY = Math.Max(maxY, sy[i]);
        }

        box = new PixelBox(ToPixel(Math.Floor(minX / SubX)), ToPixel(Math.Floor(minY / SubY)),
            ToPixel(Math.Ceiling(maxX / SubX)), ToPixel(Math.Ceiling(maxY / SubY)));
        return true;
    }

    private static double SubPixel(double v, int scale)
    {
        const double limit = (double)(1 << 30) * 32;
        return Math.Floor(Math.Clamp(v, -limit, limit) * scale);
    }

    private static int ToPixel(double v) => (int)Math.Clamp(v, -(1 << 30), 1 << 30);

    /// <summary>Paints coverage rows with the colours of an image, through the clip and the constant alpha.</summary>
    private sealed class ImagePainter(PageDevice device, ImageSource image, Matrix toImage, bool smooth, (double X, double Y) span,
        int constant, bool whole) : ICoverageSink
    {
        private readonly int _w = image.Width, _h = image.Height;
        private readonly AreaFilter? _area = span.X > 1 || span.Y > 1 ? new(image.Width, image.Height, span) : null;
        private readonly double[] _inks = new double[4];

        public void Row(int y, int x, ReadOnlySpan<byte> coverage)
        {
            var clip = device._clip;
            var px = device._pixels;
            var src = image.Pixels;
            int offset = (y * device.Width + x) * 4;
            for (int i = 0; i < coverage.Length; i++, offset += 4)
            {
                int c = coverage[i];
                if (c == 0) continue;
                int shape = c * clip.At(x + i, y);
                int k = shape * constant; // 0 .. 255³
                if (k == 0 && !device.KnocksOut) continue;

                // Unit square: u to the right, v upwards. Image row 0 is the top, at v = 1.
                var (u, v) = toImage.Transform(x + i + 0.5, y + 0.5);
                double sx = u * _w, sy = (1 - v) * _h;
                int r, g, b, a, o = 0;
                if (smooth) (r, g, b, a) = Smooth(src, sx, sy);
                else
                {
                    o = (Clamp((int)Math.Floor(sx), _w) + Clamp((int)Math.Floor(sy), _h) * _w) * 4;
                    (r, g, b, a) = (src[o], src[o + 1], src[o + 2], src[o + 3]);
                }

                if (a == 0) continue;
                if (image.Inks is { } inks && device._spotPaint is null)
                {
                    // The image's own inks, sampled the same way as its colour and divided by the same alpha.
                    var (ic, im, iy, ik) = smooth ? Smooth(inks, sx, sy) : (inks[o], inks[o + 1], inks[o + 2], inks[o + 3]);
                    (_inks[0], _inks[1], _inks[2], _inks[3]) =
                        (Math.Min(1, ic / (double)a), Math.Min(1, im / (double)a), Math.Min(1, iy / (double)a), Math.Min(1, ik / (double)a));
                    device._sourceCmyk = _inks;
                }

                if (whole && a < 255)
                {
                    // Half covered or more is the whole pixel, with the colour taken out of the premultiplied sample.
                    if (a < 128) continue;
                    (r, g, b, a) = (Math.Min(255, (r * 255 + a / 2) / a), Math.Min(255, (g * 255 + a / 2) / a), Math.Min(255, (b * 255 + a / 2) / a), 255);
                }

                // Pixels that carry inks go through the transfer after overprint has turned them into a colour.
                if (device._transfer is { } table && device._overprint is not { PixelInks: true }) ApplyTransfer(table, ref r, ref g, ref b, a);
                if (!device._simple)
                {
                    device.Put(offset, y * device.Width + x + i, (shape + 127) / 255, constant, r, g, b, a);
                    continue;
                }

                // Source over, premultiplied: dst = src * k + dst * (1 - srcAlpha * k).
                const int full = 255 * 255 * 255;
                if (k == full && a == 255)
                {
                    (px[offset], px[offset + 1], px[offset + 2], px[offset + 3]) = ((byte)r, (byte)g, (byte)b, 255);
                    continue;
                }

                long keep = (long)full * 255 - (long)a * k; // scaled by 255⁴
                px[offset] = Mix(r, k, px[offset], keep);
                px[offset + 1] = Mix(g, k, px[offset + 1], keep);
                px[offset + 2] = Mix(b, k, px[offset + 2], keep);
                px[offset + 3] = Mix(a, k, px[offset + 3], keep);
            }
        }

        private static byte Mix(int src, int k, int dst, long keep)
        {
            const long scale = 255L * 255 * 255 * 255;
            long v = ((long)src * k * 255 + dst * keep + scale / 2) / scale;
            return (byte)Math.Min(255, v);
        }

        private (int R, int G, int B, int A) Smooth(byte[] src, double sx, double sy) =>
            _area is { } area ? area.Sample(src, sx, sy) : Bilinear(src, sx - 0.5, sy - 0.5);

        private (int R, int G, int B, int A) Bilinear(byte[] src, double fx, double fy)
        {
            int x0 = (int)Math.Floor(fx), y0 = (int)Math.Floor(fy);
            double tx = fx - x0, ty = fy - y0;
            int xa = Clamp(x0, _w), xb = Clamp(x0 + 1, _w), ya = Clamp(y0, _h), yb = Clamp(y0 + 1, _h);
            int p00 = (ya * _w + xa) * 4, p10 = (ya * _w + xb) * 4, p01 = (yb * _w + xa) * 4, p11 = (yb * _w + xb) * 4;
            double w00 = (1 - tx) * (1 - ty), w10 = tx * (1 - ty), w01 = (1 - tx) * ty, w11 = tx * ty;
            int Channel(int ch) => (int)Math.Round(src[p00 + ch] * w00 + src[p10 + ch] * w10 + src[p01 + ch] * w01 + src[p11 + ch] * w11);
            return (Channel(0), Channel(1), Channel(2), Channel(3));
        }

        private static int Clamp(int v, int size) => v < 0 ? 0 : v >= size ? size - 1 : v;
    }

    /// <summary>
    /// Multiplies each row of coverage by the alpha of a stencil mask, read through the image matrix, and hands it on
    /// to the painter of the fill's pattern.
    /// </summary>
    private sealed class MaskedCoverage(ICoverageSink inner, ImageSource mask, Matrix toImage, bool smooth, (double X, double Y) span,
        bool whole) : ICoverageSink
    {
        private readonly int _w = mask.Width, _h = mask.Height;
        private readonly AreaFilter? _area = span.X > 1 || span.Y > 1 ? new(mask.Width, mask.Height, span) : null;
        private byte[] _row = [];

        public void Row(int y, int x, ReadOnlySpan<byte> coverage)
        {
            if (_row.Length < coverage.Length) _row = new byte[coverage.Length];
            var row = _row.AsSpan(0, coverage.Length);
            var src = mask.Pixels;
            for (int i = 0; i < coverage.Length; i++)
            {
                int c = coverage[i];
                if (c == 0) { row[i] = 0; continue; }
                var (u, v) = toImage.Transform(x + i + 0.5, y + 0.5);
                double sx = u * _w, sy = (1 - v) * _h;
                int a;
                if (smooth && _area is { } area) a = area.Sample(src, sx, sy).A;
                else if (smooth)
                {
                    double fx = sx - 0.5, fy = sy - 0.5;
                    int x0 = (int)Math.Floor(fx), y0 = (int)Math.Floor(fy);
                    double tx = fx - x0, ty = fy - y0;
                    int xa = Clamp(x0, _w), xb = Clamp(x0 + 1, _w), ya = Clamp(y0, _h), yb = Clamp(y0 + 1, _h);
                    a = (int)Math.Round(src[(ya * _w + xa) * 4 + 3] * (1 - tx) * (1 - ty) + src[(ya * _w + xb) * 4 + 3] * tx * (1 - ty)
                        + src[(yb * _w + xa) * 4 + 3] * (1 - tx) * ty + src[(yb * _w + xb) * 4 + 3] * tx * ty);
                }
                else a = src[(Clamp((int)Math.Floor(sx), _w) + Clamp((int)Math.Floor(sy), _h) * _w) * 4 + 3];

                if (whole) a = a < 128 ? 0 : 255;
                row[i] = (byte)((c * a + 127) / 255);
            }

            inner.Row(y, x, row);
        }

        private static int Clamp(int v, int size) => v < 0 ? 0 : v >= size ? size - 1 : v;
    }

    /// <summary>
    /// Averages an image (<paramref name="w"/> by <paramref name="h"/>, 4 bytes a pixel) over a box of
    /// <paramref name="span"/> image pixels centred on a point, each pixel weighted by how much of it lies inside. The
    /// span is 1 to 2, so the box touches at most 3 pixels along each axis. The weights are in 1/256 along each axis, and
    /// those of a row are kept while the rows that follow sample at the same height, as they do in an upright image.
    /// </summary>
    private sealed class AreaFilter(int w, int h, (double X, double Y) span)
    {
        private double _sy = double.NaN;
        private int _y0, _wy0, _wy1, _wy2;

        public (int R, int G, int B, int A) Sample(byte[] src, double sx, double sy)
        {
            if (sy != _sy)
            {
                _sy = sy;
                _y0 = Weights(sy, span.Y, out _wy0, out _wy1, out _wy2);
            }

            int x0 = Weights(sx, span.X, out int wx0, out int wx1, out int wx2);
            int c0 = Math.Clamp(x0, 0, w - 1) * 4, c1 = Math.Clamp(x0 + 1, 0, w - 1) * 4, c2 = Math.Clamp(x0 + 2, 0, w - 1) * 4;
            int r = 0, g = 0, b = 0, a = 0;
            for (int j = 0; j < 3; j++)
            {
                int wy = j == 0 ? _wy0 : j == 1 ? _wy1 : _wy2;
                if (wy == 0) continue;
                int row = Math.Clamp(_y0 + j, 0, h - 1) * w * 4;
                Add(src, row + c0, wy * wx0, ref r, ref g, ref b, ref a);
                Add(src, row + c1, wy * wx1, ref r, ref g, ref b, ref a);
                Add(src, row + c2, wy * wx2, ref r, ref g, ref b, ref a);
            }

            return ((r + 32768) >> 16, (g + 32768) >> 16, (b + 32768) >> 16, (a + 32768) >> 16);
        }

        private static void Add(byte[] src, int p, int k, ref int r, ref int g, ref int b, ref int a)
        {
            if (k == 0) return;
            r += src[p] * k;
            g += src[p + 1] * k;
            b += src[p + 2] * k;
            a += src[p + 3] * k;
        }

        /// <summary>
        /// The first pixel under a box <paramref name="width"/> pixels wide centred on <paramref name="s"/>, and the share
        /// of the box over it and the next two, in 1/256 that add up to 256.
        /// </summary>
        private static int Weights(double s, double width, out int w0, out int w1, out int w2)
        {
            double from = s - width / 2, to = s + width / 2;
            int first = (int)Math.Floor(from);
            // Rounded where each pixel ends, so the three are never negative and add up to 256.
            int end0 = (int)Math.Round((Math.Min(to, first + 1) - from) / width * 256);
            int end1 = (int)Math.Round((Math.Min(to, first + 2) - from) / width * 256);
            (w0, w1, w2) = (end0, end1 - end0, 256 - end1);
            return first;
        }
    }

    /// <summary>Paints coverage rows with the colours of a shading, through the clip and the constant alpha.</summary>
    private sealed class ShadingPainter(PageDevice device, IShadingSampler sampler, (byte R, byte G, byte B)? background, int constant)
        : ICoverageSink
    {
        public void Row(int y, int x, ReadOnlySpan<byte> coverage)
        {
            var clip = device._clip;
            var px = device._pixels;
            int offset = (y * device.Width + x) * 4;
            for (int i = 0; i < coverage.Length; i++, offset += 4)
            {
                int c = coverage[i];
                if (c == 0) continue;
                int shape = c * clip.At(x + i, y);
                int a = (shape * constant + 255 * 255 / 2) / (255 * 255);
                if (a == 0 && !device.KnocksOut) continue;
                if (!sampler.TryColor(x + i, y, out byte r, out byte g, out byte b))
                {
                    if (background is not { } bg || sampler.OutsideBox(x + i, y)) continue;
                    (r, g, b) = bg;
                }
                else if (sampler.Coverage(x + i, y) is var part and < 255)
                {
                    // A smoothed mesh edge: mixed with the background when there is one, else a thinner shape.
                    // Without antialiasing it is the whole pixel from half covered on, and outside the mesh below.
                    if (!device.Antialiasing)
                    {
                        if (part < 128)
                        {
                            if (background is not { } outside) continue;
                            (r, g, b) = outside;
                        }
                    }
                    else if (background is { } bg)
                    {
                        r = (byte)((r * part + bg.R * (255 - part) + 127) / 255);
                        g = (byte)((g * part + bg.G * (255 - part) + 127) / 255);
                        b = (byte)((b * part + bg.B * (255 - part) + 127) / 255);
                    }
                    else
                    {
                        shape = (shape * part + 127) / 255;
                        a = (shape * constant + 255 * 255 / 2) / (255 * 255);
                        if (a == 0 && !device.KnocksOut) continue;
                    }
                }

                device.ApplyTransfer(ref r, ref g, ref b, 255);
                if (device._simple) SourceOver(px, offset, r, g, b, a);
                else device.Put(offset, y * device.Width + x + i, (shape + 127) / 255, constant, r, g, b, 255);
            }
        }
    }

    /// <summary>Paints coverage rows with a repeated pattern tile, through the clip and the constant alpha.</summary>
    private sealed class TilePainter(PageDevice device, PatternTile tile, int constant) : ICoverageSink
    {
        public void Row(int y, int x, ReadOnlySpan<byte> coverage)
        {
            var clip = device._clip;
            var px = device._pixels;
            int offset = (y * device.Width + x) * 4;
            for (int i = 0; i < coverage.Length; i++, offset += 4)
            {
                int c = coverage[i];
                if (c == 0) continue;
                int shape = c * clip.At(x + i, y);
                int k = (shape * constant + 255 * 255 / 2) / (255 * 255);
                if (k == 0 && !device.KnocksOut) continue;
                tile.Sample(x + i, y, out byte r, out byte g, out byte b, out byte a);
                if (a == 0) continue;
                device.ApplyTransfer(ref r, ref g, ref b, a);
                if (!device._simple)
                {
                    device.Put(offset, y * device.Width + x + i, (shape + 127) / 255, constant, r, g, b, a);
                    continue;
                }

                // Premultiplied source over: dst = src·k + dst·(1 − alpha·k).
                int keep = 255 * 255 - a * k;
                px[offset] = (byte)((r * k * 255 + px[offset] * keep + 255 * 255 / 2) / (255 * 255));
                px[offset + 1] = (byte)((g * k * 255 + px[offset + 1] * keep + 255 * 255 / 2) / (255 * 255));
                px[offset + 2] = (byte)((b * k * 255 + px[offset + 2] * keep + 255 * 255 / 2) / (255 * 255));
                px[offset + 3] = (byte)((a * k * 255 + px[offset + 3] * keep + 255 * 255 / 2) / (255 * 255));
            }
        }
    }

    /// <summary>An opaque colour laid over the pixel with coverage <paramref name="a"/> (0..255). Pixels are premultiplied.</summary>
    private static void SourceOver(byte[] px, int offset, int r, int g, int b, int a)
    {
        if (a == 255)
        {
            px[offset] = (byte)r;
            px[offset + 1] = (byte)g;
            px[offset + 2] = (byte)b;
            px[offset + 3] = 255;
            return;
        }

        int keep = 255 - a;
        px[offset] = (byte)((r * a + px[offset] * keep + 127) / 255);
        px[offset + 1] = (byte)((g * a + px[offset + 1] * keep + 127) / 255);
        px[offset + 2] = (byte)((b * a + px[offset + 2] * keep + 127) / 255);
        px[offset + 3] = (byte)((255 * a + px[offset + 3] * keep + 127) / 255);
    }

    /// <summary>Paints coverage rows with one solid colour, through the clip and the constant alpha.</summary>
    private sealed class SolidPainter(PageDevice device) : ICoverageSink
    {
        private readonly double[] _rgb = new double[3];
        private int _r, _g, _b, _alpha;

        /// <summary>False when there is nothing to paint (fully transparent, or a paint not supported yet).</summary>
        public bool Prepare(Paint paint, Compositing compositing)
        {
            double alpha = double.IsFinite(compositing.Alpha) ? Math.Clamp(compositing.Alpha, 0, 1) : 1;
            _alpha = (int)Math.Round(alpha * 255);
            if (_alpha == 0 && !device.KnocksOut) return false;

            if (paint is not SolidPaint solid) return false;
            // A Separation or DeviceN made only of /None colorants leaves no mark.
            if (solid.Space is Color.InkSpace { PaintsNothing: true }) return false;
            _rgb[0] = _rgb[1] = _rgb[2] = 0;
            solid.Space.ToRgb(solid.Components, _rgb);
            _r = ToByte(_rgb[0]);
            _g = ToByte(_rgb[1]);
            _b = ToByte(_rgb[2]);
            if (device._transfer is { } table) ApplyTransfer(table, ref _r, ref _g, ref _b, 255);
            return true;
        }

        public void Row(int y, int x, ReadOnlySpan<byte> coverage)
        {
            var clip = device._clip;
            var px = device._pixels;
            int offset = (y * device.Width + x) * 4;
            for (int i = 0; i < coverage.Length; i++, offset += 4)
            {
                int c = coverage[i];
                if (c == 0) continue;
                int shape = c * clip.At(x + i, y);
                int a = (shape * _alpha + 255 * 255 / 2) / (255 * 255);
                if (a == 0 && !device.KnocksOut) continue;
                if (device._simple) SourceOver(px, offset, _r, _g, _b, a);
                else device.Put(offset, y * device.Width + x + i, (shape + 127) / 255, _alpha, _r, _g, _b, 255);
            }
        }

        private static int ToByte(double v) => double.IsFinite(v) ? (int)Math.Round(Math.Clamp(v, 0, 1) * 255) : 0;
    }
}
