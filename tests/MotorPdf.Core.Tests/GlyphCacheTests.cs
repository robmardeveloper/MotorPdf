namespace MotorPdf.Core.Tests;

public sealed class GlyphCacheTests
{
    private static PdfPath Box(double w)
    {
        var path = new PdfPath();
        path.MoveTo(0, 0);
        path.LineTo(w, 0);
        path.CubicTo(w, 1, w, 2, w, 3);
        path.Close();
        return path;
    }

    private sealed class Recorder : IPathSink
    {
        public List<double> Values { get; } = [];
        public void MoveTo(double x, double y) => Values.AddRange([-1, x, y]);
        public void LineTo(double x, double y) => Values.AddRange([-2, x, y]);
        public void CubicTo(double x1, double y1, double x2, double y2, double x3, double y3) => Values.AddRange([-3, x1, y1, x2, y2, x3, y3]);
        public void Close() => Values.Add(-4);
    }

    [Fact]
    public void A_kept_outline_replays_the_same_numbers_as_the_path_it_was_copied_from()
    {
        var path = Box(0.1 + 0.2); // not a round number
        var m = new Matrix(0.012, 0.001, -0.002, 0.012, 33.3, 71.7);
        Recorder fromPath = new(), fromCopy = new();
        path.WriteTo(fromPath, m);
        new GlyphOutline(path).WriteTo(fromCopy, m);
        Assert.Equal(
            fromPath.Values.Select(BitConverter.DoubleToInt64Bits),
            fromCopy.Values.Select(BitConverter.DoubleToInt64Bits));
    }

    [Fact]
    public void An_outline_is_found_by_its_glyph_id_and_the_first_one_kept_wins()
    {
        var cache = new GlyphCache();
        var a = new GlyphOutline(Box(1));
        Assert.Same(a, cache.Add(7, a));
        Assert.Same(a, cache.Add(7, new GlyphOutline(Box(2))));
        Assert.True(cache.TryGet(7, out var found));
        Assert.Same(a, found);
        Assert.False(cache.TryGet(8, out _));
    }

    [Fact]
    public void Once_the_budget_is_spent_new_outlines_are_not_kept()
    {
        var one = new GlyphOutline(Box(1));
        var cache = new GlyphCache(budget: one.Bytes * 2);
        cache.Add(1, one);
        cache.Add(2, new GlyphOutline(Box(1)));
        Assert.True(cache.IsFull);

        var third = new GlyphOutline(Box(1));
        Assert.Same(third, cache.Add(3, third));
        Assert.False(cache.TryGet(3, out _));
        Assert.Equal(one.Bytes * 2, cache.Bytes);
    }

    [Fact]
    public void Each_font_object_has_its_own_outlines()
    {
        var caches = new DocumentCaches();
        IPdfFont f = new InterpreterTests.BoxFont(500), g = new InterpreterTests.BoxFont(500);
        Assert.Same(caches.GlyphsOf(f), caches.GlyphsOf(f));
        Assert.NotSame(caches.GlyphsOf(f), caches.GlyphsOf(g));
    }
}
