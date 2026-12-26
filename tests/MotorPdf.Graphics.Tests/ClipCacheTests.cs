using MotorPdf.Graphics.Raster;
using static MotorPdf.Graphics.Tests.TestKit;

namespace MotorPdf.Graphics.Tests;

public sealed class ClipCacheTests
{
    private static readonly ClipMask Page = ClipMask.Rectangle(new PixelBox(0, 0, 8, 8));

    private static double[] EdgesOf(PdfPath path)
    {
        var raster = new CoverageRasterizer();
        path.WriteTo(raster, Matrix.Identity);
        return raster.Edges.ToArray();
    }

    private static (double[] Edges, ClipMask Mask) Clip(ClipMask previous, PdfPath path)
    {
        var raster = new CoverageRasterizer();
        path.WriteTo(raster, Matrix.Identity);
        var edges = raster.Edges.ToArray();
        return (edges, previous.Intersect(raster, FillRule.NonZero));
    }

    [Fact]
    public void A_clip_seen_before_gives_back_the_same_mask()
    {
        var cache = new ClipCache();
        var (edges, mask) = Clip(Page, Rect(0.3, 0.3, 5.7, 5.7));
        cache.Add(Page, FillRule.NonZero, edges, mask);

        Assert.True(cache.TryGet(Page, FillRule.NonZero, EdgesOf(Rect(0.3, 0.3, 5.7, 5.7)), out var found));
        Assert.Same(mask, found);
    }

    [Fact]
    public void Two_paths_that_differ_only_in_the_last_bit_of_one_coordinate_do_not_share_a_mask()
    {
        var cache = new ClipCache();
        var (edges, mask) = Clip(Page, Rect(0.3, 0.3, 5.7, 5.7));
        cache.Add(Page, FillRule.NonZero, edges, mask);

        var nudged = Rect(0.3, 0.3, Math.BitIncrement(5.7), 5.7);
        Assert.False(cache.TryGet(Page, FillRule.NonZero, EdgesOf(nudged), out _));
    }

    [Fact]
    public void Minus_zero_and_zero_are_different_keys()
    {
        // Drawing turns -0 into 0 on the way to the edges (-0 + 0 is 0), but the key itself must not mix them up.
        var cache = new ClipCache();
        var (edges, mask) = Clip(Page, Rect(0.3, 0.3, 5.7, 5.7));
        var zero = (double[])edges.Clone();
        zero[0] = 0.0;
        var minusZero = (double[])edges.Clone();
        minusZero[0] = -0.0;
        cache.Add(Page, FillRule.NonZero, zero, mask);
        Assert.True(cache.TryGet(Page, FillRule.NonZero, zero, out _));
        Assert.False(cache.TryGet(Page, FillRule.NonZero, minusZero, out _));
    }

    [Fact]
    public void Another_fill_rule_or_another_clip_underneath_is_a_miss()
    {
        var cache = new ClipCache();
        var (edges, mask) = Clip(Page, Rect(0.3, 0.3, 5.7, 5.7));
        cache.Add(Page, FillRule.NonZero, edges, mask);

        Assert.False(cache.TryGet(Page, FillRule.EvenOdd, edges, out _));
        var otherPage = ClipMask.Rectangle(new PixelBox(0, 0, 8, 8)); // equal, but not the same clip
        Assert.False(cache.TryGet(otherPage, FillRule.NonZero, edges, out _));
    }

    [Fact]
    public void The_budget_is_in_bytes_and_the_clips_used_longest_ago_go_first()
    {
        var (e1, m1) = Clip(Page, Rect(0.3, 0.3, 5.7, 5.7));
        var (e2, m2) = Clip(Page, Rect(0.4, 0.4, 5.6, 5.6));
        var (e3, m3) = Clip(Page, Rect(0.5, 0.5, 5.5, 5.5));
        long one = m1.Alpha!.LongLength + (long)e1.Length * sizeof(double);
        var cache = new ClipCache(budget: one * 2);

        cache.Add(Page, FillRule.NonZero, e1, m1);
        cache.Add(Page, FillRule.NonZero, e2, m2);
        Assert.True(cache.TryGet(Page, FillRule.NonZero, e1, out _)); // the first one is now the most recent
        cache.Add(Page, FillRule.NonZero, e3, m3);

        Assert.Equal(2, cache.Count);
        Assert.True(cache.Bytes <= one * 2);
        Assert.True(cache.TryGet(Page, FillRule.NonZero, e1, out _));
        Assert.False(cache.TryGet(Page, FillRule.NonZero, e2, out _));
        Assert.True(cache.TryGet(Page, FillRule.NonZero, e3, out _));
    }

    [Fact]
    public void A_mask_bigger_than_the_whole_budget_is_not_kept()
    {
        var (edges, mask) = Clip(Page, Rect(0.3, 0.3, 5.7, 5.7));
        var cache = new ClipCache(budget: 10);
        cache.Add(Page, FillRule.NonZero, edges, mask);
        Assert.Equal(0, cache.Count);
        Assert.Equal(0, cache.Bytes);
    }

    [Fact]
    public void The_number_of_clips_kept_is_capped_too()
    {
        var cache = new ClipCache(budget: long.MaxValue);
        for (int i = 0; i < ClipCache.MaxEntries + 10; i++)
        {
            var (edges, mask) = Clip(Page, Rect(0.3, 0.3, 5.7 - i * 0.01, 5.7));
            cache.Add(Page, FillRule.NonZero, edges, mask);
        }
        Assert.Equal(ClipCache.MaxEntries, cache.Count);
    }

    [Fact]
    public void A_clip_found_in_the_cache_draws_the_same_pixels_as_one_rasterized_for_the_first_time()
    {
        // Word's way: every run of text inside q, a page-sized clip a hair off the grid, Q.
        var clip = Rect(0.000008871, 0, 10, 10);
        foreach (var rule in new[] { FillRule.NonZero, FillRule.EvenOdd })
        {
            var warm = Page(10, 10);
            for (int i = 0; i < 3; i++)
            {
                warm.SaveState();
                warm.Clip(clip, rule);
                warm.RestoreState();
            }
            warm.SaveState();
            warm.Clip(clip, rule); // found in the cache
            Fill(warm, Circle(5, 5, 3.3));
            warm.RestoreState();

            var fresh = Page(10, 10);
            fresh.SaveState();
            fresh.Clip(clip, rule);
            Fill(fresh, Circle(5, 5, 3.3));
            fresh.RestoreState();

            Assert.Equal(fresh.GetRgba(), warm.GetRgba());
            Assert.NotEqual(0, Area(warm));
        }
    }
}
