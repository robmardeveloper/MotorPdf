using System.Text;
using MotorPdf.Graphics.Color;

namespace MotorPdf.Graphics.Tests;

/// <summary>Helpers to draw small scenes and compare them with reference images written by hand.</summary>
internal static class TestKit
{
    public static readonly SolidPaint Black = new(DeviceGray.Instance, [0]);

    public static readonly StrokeStyle Thin = new(1, LineCap.Butt, LineJoin.Miter, 10, [], 0);

    /// <summary>A transparent page: painting opaque black leaves the coverage in the alpha channel.</summary>
    public static PageDevice Page(int w, int h) => new(w, h, transparentBackground: true);

    public static PdfPath Polygon(params double[] xy)
    {
        var p = new PdfPath();
        p.MoveTo(xy[0], xy[1]);
        for (int i = 2; i < xy.Length; i += 2) p.LineTo(xy[i], xy[i + 1]);
        p.Close();
        return p;
    }

    public static PdfPath Open(params double[] xy)
    {
        var p = new PdfPath();
        p.MoveTo(xy[0], xy[1]);
        for (int i = 2; i < xy.Length; i += 2) p.LineTo(xy[i], xy[i + 1]);
        return p;
    }

    public static PdfPath Rect(double x0, double y0, double x1, double y1) => Polygon(x0, y0, x1, y0, x1, y1, x0, y1);

    /// <summary>A circle made of four cubic Béziers, the way PDF producers write it.</summary>
    public static PdfPath Circle(double cx, double cy, double r)
    {
        const double k = 0.5522847498;
        var p = new PdfPath();
        p.MoveTo(cx + r, cy);
        p.CubicTo(cx + r, cy + k * r, cx + k * r, cy + r, cx, cy + r);
        p.CubicTo(cx - k * r, cy + r, cx - r, cy + k * r, cx - r, cy);
        p.CubicTo(cx - r, cy - k * r, cx - k * r, cy - r, cx, cy - r);
        p.CubicTo(cx + k * r, cy - r, cx + r, cy - k * r, cx + r, cy);
        p.Close();
        return p;
    }

    public static void Fill(PageDevice d, PdfPath path, FillRule rule = FillRule.NonZero) =>
        d.FillPath(path, rule, Black, Compositing.Normal, null);

    public static void Stroke(PageDevice d, PdfPath path, StrokeStyle style, Matrix? ctm = null) =>
        d.StrokePath(path, ctm ?? Matrix.Identity, style, Black, Compositing.Normal, null);

    public static StrokeStyle Style(double width, LineCap cap = LineCap.Butt, LineJoin join = LineJoin.Miter,
        double miterLimit = 10, double[]? dash = null, double phase = 0) => new(width, cap, join, miterLimit, dash ?? [], phase);

    public static byte[,] Alpha(PageDevice d)
    {
        var rgba = d.GetRgba();
        var a = new byte[d.Height, d.Width];
        for (int y = 0; y < d.Height; y++)
        for (int x = 0; x < d.Width; x++)
            a[y, x] = rgba[(y * d.Width + x) * 4 + 3];
        return a;
    }

    /// <summary>Total coverage in pixels (255 = one pixel).</summary>
    public static double Area(PageDevice d)
    {
        var rgba = d.GetRgba();
        double sum = 0;
        for (int i = 3; i < rgba.Length; i += 4) sum += rgba[i];
        return sum / 255;
    }

    /// <summary>
    /// Compares the coverage with a hand-made reference. One character per pixel:
    /// <c>.</c> empty, <c>#</c> full, <c>+</c> half covered, <c>1</c> to <c>9</c> that many tenths,
    /// <c>?</c> anything (pixels whose exact value the test does not care about).
    /// </summary>
    public static void AssertImage(PageDevice d, params string[] rows)
    {
        var a = Alpha(d);
        Assert.Equal(d.Height, rows.Length);
        var errors = new StringBuilder();
        for (int y = 0; y < d.Height; y++)
        {
            Assert.Equal(d.Width, rows[y].Length);
            for (int x = 0; x < d.Width; x++)
            {
                char c = rows[y][x];
                int v = a[y, x];
                bool ok = c switch
                {
                    '.' => v == 0,
                    '#' => v == 255,
                    '+' => Math.Abs(v - 127.5) <= 3,
                    >= '1' and <= '9' => Math.Abs(v - (c - '0') * 25.5) <= 10,
                    '?' => true,
                    _ => throw new ArgumentException($"Unknown character '{c}' in the reference image."),
                };
                if (!ok) errors.AppendLine($"pixel ({x},{y}): expected '{c}', got {v}");
            }
        }

        if (errors.Length > 0) Assert.Fail("The image differs from the reference:\n" + errors + "Actual:\n" + Render(a));
    }

    /// <summary>The coverage as text, in the same notation, for failure messages.</summary>
    public static string Render(byte[,] a)
    {
        var sb = new StringBuilder();
        for (int y = 0; y < a.GetLength(0); y++)
        {
            for (int x = 0; x < a.GetLength(1); x++)
            {
                int v = a[y, x];
                sb.Append(v == 0 ? '.' : v == 255 ? '#' : Math.Abs(v - 127.5) <= 3 ? '+' : (char)('0' + Math.Clamp((int)Math.Round(v / 25.5), 1, 9)));
            }

            sb.AppendLine();
        }

        return sb.ToString();
    }
}

/// <summary>A resolver over objects built in the test. References are looked up by number.</summary>
internal sealed class FakeResolver : IPdfResolver
{
    public Dictionary<int, PdfObject> Objects { get; } = [];

    public DecodeLimits Limits { get; init; } = DecodeLimits.Default;

    public PdfObject Resolve(PdfObject? obj)
    {
        for (int hops = 0; obj is PdfReference r; hops++)
        {
            if (hops > 32 || !Objects.TryGetValue(r.Number, out obj)) return PdfNull.Instance;
        }

        return obj ?? PdfNull.Instance;
    }

    public byte[] DecodeStream(PdfStream stream) => stream.Encoded.ToArray();
}

internal static class Pdf
{
    public static PdfName N(string s) => PdfName.Get(s);
    public static PdfInteger I(long v) => new(v);
    public static PdfReal R(double v) => new(v);
    public static PdfArray A(params PdfObject[] items) => new(items);
    public static PdfString S(params byte[] bytes) => new(bytes);

    public static PdfDictionary D(params (string Key, PdfObject Value)[] entries) =>
        new(entries.ToDictionary(e => PdfName.Get(e.Key), e => e.Value));

    public static PdfStream Stream(PdfDictionary dict, byte[] data) => new(dict, data);
}
