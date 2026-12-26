namespace MotorPdf.Codecs.Fonts.CMaps;

/// <summary>
/// Text for the CIDs of Adobe's CJK character collections when the PDF has no ToUnicode (ISO 32000-2 9.10.2,
/// second method). Adobe's set has no CID to Unicode tables, so each one is built by turning round the
/// collection's Unicode CMap (UniJIS-UTF16-H for Adobe-Japan1 and so on), which maps Unicode to CIDs.
/// </summary>
internal static class CidToUnicode
{
    private static readonly Dictionary<string, IReadOnlyDictionary<int, string>> s_cache = new(StringComparer.Ordinal);
    private static readonly Lock s_lock = new();

    /// <summary>The Unicode CMap of each collection of the Adobe registry.</summary>
    public static string? UnicodeCMapName(string? registry, string? ordering) => registry != "Adobe" ? null : ordering switch
    {
        "Japan1" => "UniJIS-UTF16-H",
        "GB1" => "UniGB-UTF16-H",
        "CNS1" => "UniCNS-UTF16-H",
        "Korea1" => "UniKS-UTF16-H",
        "KR" => "UniAKR-UTF16-H",
        "Manga1" => "UniManga-UTF16-H",
        _ => null,
    };

    /// <summary>The CID to text table of a collection, built on first use and kept. Null for other collections.</summary>
    public static IReadOnlyDictionary<int, string>? For(string? registry, string? ordering, DecodeLimits limits)
    {
        if (UnicodeCMapName(registry, ordering) is not { } name) return null;
        lock (s_lock)
        {
            if (s_cache.TryGetValue(name, out var cached)) return cached;
        }
        if (AdobeCMaps.Load(name, limits) is not { } cmap) return null;
        var table = Invert(cmap);
        lock (s_lock)
        {
            return s_cache.TryAdd(name, table) ? table : s_cache[name];
        }
    }

    /// <summary>
    /// Turns a UTF-16 CMap round. When several characters share a CID, private use characters never win,
    /// the Kangxi and CJK radicals lose to the ideographs they look like, and otherwise the lowest one wins.
    /// </summary>
    internal static IReadOnlyDictionary<int, string> Invert(CMap unicodeCMap)
    {
        var best = new Dictionary<int, int>();
        foreach (var (code, cid) in unicodeCMap.CidEntries())
        {
            int u = CodePoint(code);
            if (u < 0 || IsPrivateUse(u) || cid <= 0) continue;
            if (!best.TryGetValue(cid, out int old) || Better(u, old)) best[cid] = u;
        }
        var table = new Dictionary<int, string>(best.Count);
        foreach (var (cid, u) in best) table[cid] = char.ConvertFromUtf32(u);
        return table;
    }

    private static bool Better(int u, int old)
    {
        bool radical = IsRadical(u), oldRadical = IsRadical(old);
        return radical != oldRadical ? oldRadical : u < old;
    }

    /// <summary>A UTF-16 code of one or two units as a code point, or -1 for a lone surrogate.</summary>
    private static int CodePoint(uint code)
    {
        if (code <= 0xFFFF) return code is >= 0xD800 and <= 0xDFFF ? -1 : (int)code;
        uint high = code >> 16, low = code & 0xFFFF;
        if (high is < 0xD800 or > 0xDBFF || low is < 0xDC00 or > 0xDFFF) return -1;
        return 0x10000 + (int)((high - 0xD800) << 10) + (int)(low - 0xDC00);
    }

    private static bool IsPrivateUse(int u) => u is >= 0xE000 and <= 0xF8FF || u >= 0xF0000;

    private static bool IsRadical(int u) => u is >= 0x2E80 and <= 0x2FDF;
}
