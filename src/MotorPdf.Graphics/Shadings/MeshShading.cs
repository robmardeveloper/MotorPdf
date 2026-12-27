using MotorPdf.Graphics.Color;
using MotorPdf.Graphics.Raster;

namespace MotorPdf.Graphics.Shadings;

/// <summary>
/// Types 4 to 7: meshes of triangles (4 free-form, 5 lattice) and of patches (6 Coons, 7 tensor-product).
/// Patches are cut into small triangles when drawn, finely enough for their size on the device. Every triangle is
/// filled by interpolating the values at its corners (Gouraud shading) and converting each pixel, so a function or
/// a non-linear colour space is applied per pixel, as the specification asks. Later triangles cover earlier ones.
/// Without /AntiAlias a pixel is painted when its centre falls inside a triangle. With it, each pixel is tested at
/// 4 × 4 sample points and the union of samples hit by any triangle gives its coverage: the outer edge of the mesh
/// is smoothed, and an edge shared by two triangles stays seamless because their samples add up to the whole pixel.
/// </summary>
internal sealed class MeshShading : ShadingBase
{
    /// <summary>Cells per side when cutting a patch: enough for a smooth curve, bounded so a huge patch stays cheap.</summary>
    private const int MinCells = 2, MaxCells = 64;

    /// <summary>Device pixels per cell side when cutting a patch.</summary>
    private const double CellPixels = 4;

    private readonly MeshData _mesh;

    public MeshShading(int type, IColorSpace space, Rect? bbox, double[]? background, IPdfFunction? function, MeshData mesh,
        bool antiAlias = false)
        : base(type, space, bbox, background, function)
    {
        _mesh = mesh;
        AntiAlias = antiAlias;
    }

    /// <summary>The shading's /AntiAlias flag: smooth the outer edge of the mesh.</summary>
    public bool AntiAlias { get; }

    protected override IShadingSampler? CreateInner(in Matrix toDevice, in Matrix toShading, PixelBox area)
    {
        if (area.IsEmpty) return null;
        var target = new MeshTarget(area, Converter(), _mesh.ValueCount, AntiAlias);
        var m = toDevice;
        int n = _mesh.ValueCount;

        foreach (var (i0, i1, i2) in _mesh.Triangles)
        {
            target.Triangle(
                m.Transform(_mesh.Points[2 * i0], _mesh.Points[2 * i0 + 1]), _mesh.Values.AsSpan(i0 * n, n),
                m.Transform(_mesh.Points[2 * i1], _mesh.Points[2 * i1 + 1]), _mesh.Values.AsSpan(i1 * n, n),
                m.Transform(_mesh.Points[2 * i2], _mesh.Points[2 * i2 + 1]), _mesh.Values.AsSpan(i2 * n, n));
        }

        foreach (var patch in _mesh.Patches) DrawPatch(target, patch, m, n);
        return target;
    }

    /// <summary>
    /// Evaluates the tensor-product surface on a grid and fills two triangles per cell. Colours are interpolated
    /// bilinearly between the four corners in (u, v).
    /// </summary>
    private static void DrawPatch(MeshTarget target, Patch patch, in Matrix m, int n)
    {
        // Device size of the control points decides how finely to cut.
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        var device = new (double X, double Y)[16];
        for (int i = 0; i < 16; i++)
        {
            device[i] = m.Transform(patch.Points[2 * i], patch.Points[2 * i + 1]);
            minX = Math.Min(minX, device[i].X); maxX = Math.Max(maxX, device[i].X);
            minY = Math.Min(minY, device[i].Y); maxY = Math.Max(maxY, device[i].Y);
        }

        double extent = Math.Max(maxX - minX, maxY - minY);
        if (!double.IsFinite(extent)) return;
        int cells = (int)Math.Clamp(Math.Ceiling(extent / CellPixels), MinCells, MaxCells);

        int side = cells + 1;
        var grid = new (double X, double Y)[side * side];
        var values = new double[side * side * n];
        Span<double> bu = stackalloc double[4];
        Span<double> bv = stackalloc double[4];
        for (int j = 0; j < side; j++)
        {
            double v = (double)j / cells;
            Bernstein(v, bv);
            for (int i = 0; i < side; i++)
            {
                double u = (double)i / cells;
                Bernstein(u, bu);
                double x = 0, y = 0;
                for (int a = 0; a < 4; a++)
                for (int b = 0; b < 4; b++)
                {
                    double w = bu[a] * bv[b];
                    x += w * device[a * 4 + b].X;
                    y += w * device[a * 4 + b].Y;
                }

                grid[j * side + i] = (x, y);
                // Corner values: c00 at (0,0), c03 at (0,1), c33 at (1,1), c30 at (1,0).
                for (int k = 0; k < n; k++)
                {
                    values[(j * side + i) * n + k] =
                        (1 - u) * (1 - v) * patch.Values[k] + (1 - u) * v * patch.Values[n + k]
                        + u * v * patch.Values[2 * n + k] + u * (1 - v) * patch.Values[3 * n + k];
                }
            }
        }

        for (int j = 0; j < cells; j++)
        for (int i = 0; i < cells; i++)
        {
            int p00 = j * side + i, p10 = p00 + 1, p01 = p00 + side, p11 = p01 + 1;
            target.Triangle(grid[p00], values.AsSpan(p00 * n, n), grid[p10], values.AsSpan(p10 * n, n), grid[p11], values.AsSpan(p11 * n, n));
            target.Triangle(grid[p00], values.AsSpan(p00 * n, n), grid[p11], values.AsSpan(p11 * n, n), grid[p01], values.AsSpan(p01 * n, n));
        }
    }

    private static void Bernstein(double t, Span<double> b)
    {
        double s = 1 - t;
        b[0] = s * s * s;
        b[1] = 3 * t * s * s;
        b[2] = 3 * t * t * s;
        b[3] = t * t * t;
    }

    /// <summary>
    /// The mesh drawn into an RGB buffer the size of the area. Each pixel keeps a mask of the sample points covered:
    /// only the centre without antialiasing, 16 points with it.
    /// </summary>
    private sealed class MeshTarget(PixelBox area, ColorConverter convert, int n, bool antiAlias) : IShadingSampler
    {
        private const int Side = 4, Samples = Side * Side;
        private const ushort Full = ushort.MaxValue;

        private readonly byte[] _rgb = new byte[area.Width * area.Height * 3];
        private readonly ushort[] _mask = new ushort[area.Width * area.Height];

        /// <summary>True once the colour came from the pixel centre, which a sample off the centre must not replace.</summary>
        private readonly bool[] _centre = new bool[area.Width * area.Height];
        private readonly double[] _value = new double[n];

        public bool TryColor(int x, int y, out byte r, out byte g, out byte b)
        {
            r = g = b = 0;
            if (!area.Contains(x, y)) return false;
            int i = (y - area.Y0) * area.Width + (x - area.X0);
            if (_mask[i] == 0) return false;
            (r, g, b) = (_rgb[i * 3], _rgb[i * 3 + 1], _rgb[i * 3 + 2]);
            return true;
        }

        public int Coverage(int x, int y)
        {
            if (!area.Contains(x, y)) return 0;
            ushort mask = _mask[(y - area.Y0) * area.Width + (x - area.X0)];
            if (!antiAlias || mask == Full) return mask == 0 ? 0 : 255;
            return (System.Numerics.BitOperations.PopCount(mask) * 255 + Samples / 2) / Samples;
        }

        /// <summary>Fills the pixels whose centre (or, with antialiasing, any sample) is inside the triangle, edges included.</summary>
        public void Triangle((double X, double Y) p0, ReadOnlySpan<double> v0, (double X, double Y) p1, ReadOnlySpan<double> v1,
            (double X, double Y) p2, ReadOnlySpan<double> v2)
        {
            double area2 = (p1.X - p0.X) * (p2.Y - p0.Y) - (p2.X - p0.X) * (p1.Y - p0.Y);
            if (!double.IsFinite(area2) || Math.Abs(area2) < 1e-12) return;

            double reach = antiAlias ? 0.5 : 0;
            int x0 = Math.Max(area.X0, (int)Math.Floor(Math.Min(p0.X, Math.Min(p1.X, p2.X)) - 0.5 - reach));
            int x1 = Math.Min(area.X1 - 1, (int)Math.Ceiling(Math.Max(p0.X, Math.Max(p1.X, p2.X)) - 0.5 + reach));
            int y0 = Math.Max(area.Y0, (int)Math.Floor(Math.Min(p0.Y, Math.Min(p1.Y, p2.Y)) - 0.5 - reach));
            int y1 = Math.Min(area.Y1 - 1, (int)Math.Ceiling(Math.Max(p0.Y, Math.Max(p1.Y, p2.Y)) - 0.5 + reach));

            for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
            {
                int i = (y - area.Y0) * area.Width + (x - area.X0);
                if (Inside(p0, p1, p2, area2, x + 0.5, y + 0.5, out double w0, out double w1))
                {
                    Paint(i, v0, v1, v2, w0, w1);
                    _mask[i] = antiAlias ? (ushort)(_mask[i] | Hits(p0, p1, p2, area2, x, y)) : Full;
                    _centre[i] = true;
                    continue;
                }

                if (!antiAlias) continue;
                ushort hits = Hits(p0, p1, p2, area2, x, y);
                if (hits == 0) continue;
                if (!_centre[i])
                {
                    // Colour at the first sample hit: the centre is outside this triangle.
                    int s = System.Numerics.BitOperations.TrailingZeroCount(hits);
                    Inside(p0, p1, p2, area2, x + (s % Side + 0.5) / Side, y + (s / Side + 0.5) / Side, out w0, out w1);
                    Paint(i, v0, v1, v2, w0, w1);
                }

                _mask[i] |= hits;
            }
        }

        private static ushort Hits((double X, double Y) p0, (double X, double Y) p1, (double X, double Y) p2, double area2, int x, int y)
        {
            int hits = 0;
            for (int s = 0; s < Samples; s++)
            {
                if (Inside(p0, p1, p2, area2, x + (s % Side + 0.5) / Side, y + (s / Side + 0.5) / Side, out _, out _)) hits |= 1 << s;
            }

            return (ushort)hits;
        }

        /// <summary>Barycentric weights: each is the share of the opposite sub-triangle.</summary>
        private static bool Inside((double X, double Y) p0, (double X, double Y) p1, (double X, double Y) p2, double area2,
            double cx, double cy, out double w0, out double w1)
        {
            const double eps = 1e-9;
            w0 = ((p1.X - cx) * (p2.Y - cy) - (p2.X - cx) * (p1.Y - cy)) / area2;
            w1 = ((p2.X - cx) * (p0.Y - cy) - (p0.X - cx) * (p2.Y - cy)) / area2;
            return w0 >= -eps && w1 >= -eps && 1 - w0 - w1 >= -eps;
        }

        private void Paint(int i, ReadOnlySpan<double> v0, ReadOnlySpan<double> v1, ReadOnlySpan<double> v2, double w0, double w1)
        {
            double w2 = 1 - w0 - w1;
            for (int k = 0; k < n; k++) _value[k] = w0 * v0[k] + w1 * v1[k] + w2 * v2[k];
            convert.Convert(_value, out _rgb[i * 3], out _rgb[i * 3 + 1], out _rgb[i * 3 + 2]);
        }
    }
}

/// <summary>16 control points (x, y), in the order P00 P01 P02 P03 P10 ... P33 (Pij: i along u, j along v), and the corner values c00, c03, c33, c30.</summary>
internal sealed record Patch(double[] Points, double[] Values);

/// <summary>A mesh read from its stream, in shading space.</summary>
internal sealed class MeshData
{
    /// <summary>Values per vertex: 1 (the parameter t) with a function, else the colour components.</summary>
    public required int ValueCount { get; init; }

    public List<double> PointsList { get; } = [];
    public List<double> ValuesList { get; } = [];
    public List<(int, int, int)> Triangles { get; } = [];
    public List<Patch> Patches { get; } = [];

    public double[] Points { get; private set; } = [];
    public double[] Values { get; private set; } = [];

    public void Seal()
    {
        Points = [.. PointsList];
        Values = [.. ValuesList];
    }
}
