using System.Runtime.InteropServices;

namespace MotorPdf.Graphics.Raster;

/// <summary>
/// The clips a page has already computed, so a clip repeated many times is rasterized once. Word, for one, wraps every
/// run of text in <c>q 0.000008871 0 595.32 841.68 re W* n … Q</c>: a page-sized rectangle that misses the pixel grid
/// by a hair, so it cannot take the rectangle shortcut, and the same full-page mask was rasterized hundreds of times
/// per page.
/// <para>
/// The key is the clip it is applied to (the same object, as q/Q hand it back), the fill rule and the edges of the path
/// compared bit by bit. Intersecting depends on nothing else, so a hit gives exactly the mask that rasterizing would.
/// Masks never change once built, so they can be shared.
/// </para>
/// <para>
/// One cache per page device: pages drawn at the same time do not share it. The memory held is capped in bytes
/// (the masks it keeps and the ones it keeps alive as keys, plus the edges), and the clips used longest ago go first.
/// </para>
/// </summary>
internal sealed class ClipCache(long budget = ClipCache.DefaultBudget)
{
    /// <summary>32 MiB: a few dozen full-page masks at screen sizes, one or two at print sizes.</summary>
    public const long DefaultBudget = 32L << 20;

    /// <summary>Lookups go through every entry, so their number is capped too.</summary>
    public const int MaxEntries = 64;

    private readonly LinkedList<Entry> _recent = new(); // most recently used first
    private long _bytes;

    public long Bytes => _bytes;

    public int Count => _recent.Count;

    public bool TryGet(ClipMask previous, FillRule rule, ReadOnlySpan<double> edges, out ClipMask result)
    {
        var bits = MemoryMarshal.Cast<double, long>(edges);
        for (var node = _recent.First; node is not null; node = node.Next)
        {
            var entry = node.Value;
            if (entry.Previous != previous || entry.Rule != rule || !bits.SequenceEqual(entry.Edges)) continue;
            if (node != _recent.First)
            {
                _recent.Remove(node);
                _recent.AddFirst(node);
            }

            result = entry.Result;
            return true;
        }

        result = previous;
        return false;
    }

    /// <summary>Keeps <paramref name="result"/>, unless it alone is bigger than the budget.</summary>
    public void Add(ClipMask previous, FillRule rule, ReadOnlySpan<double> edges, ClipMask result)
    {
        long bytes = SizeOf(previous) + SizeOf(result) + (long)edges.Length * sizeof(double);
        if (bytes > budget) return;

        var entry = new Entry(previous, rule, MemoryMarshal.Cast<double, long>(edges).ToArray(), result, bytes);
        _recent.AddFirst(entry);
        _bytes += bytes;
        while (_bytes > budget || _recent.Count > MaxEntries)
        {
            _bytes -= _recent.Last!.Value.Bytes;
            _recent.RemoveLast();
        }
    }

    private static long SizeOf(ClipMask mask) => mask.Alpha?.LongLength ?? 0;

    private sealed record Entry(ClipMask Previous, FillRule Rule, long[] Edges, ClipMask Result, long Bytes);
}
