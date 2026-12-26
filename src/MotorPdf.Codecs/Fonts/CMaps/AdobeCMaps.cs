using System.IO.Compression;
using System.Text;

namespace MotorPdf.Codecs.Fonts.CMaps;

/// <summary>
/// The predefined CMaps of ISO 32000-2 9.7.5.2 (90ms-RKSJ-H, UniGB-UCS2-H and the rest), taken verbatim from
/// Adobe's cmap-resources (BSD-3-Clause, see THIRD-PARTY-NOTICES.md) and packed into one embedded file,
/// each CMap compressed on its own. A CMap is inflated and parsed the first time a font asks for it,
/// then kept for the life of the process.
/// </summary>
internal static class AdobeCMaps
{
    private const string ResourceName = "MotorPdf.Codecs.AdobeCMaps.bin";
    private const int MaxOriginalLength = 4 << 20;   // the largest Adobe CMap is under 1 MB
    private const int MaxUseCMapDepth = 8;

    private static readonly Lazy<Dictionary<string, (int Offset, int Compressed, int Original)>?> s_index = new(ReadIndex);
    private static readonly Dictionary<string, CMap> s_cache = new(StringComparer.Ordinal);
    private static readonly Lock s_lock = new();

    /// <summary>All the names in the pack.</summary>
    public static IEnumerable<string> Names => s_index.Value?.Keys ?? Enumerable.Empty<string>();

    /// <summary>The CMap with this name, or null when there is none.</summary>
    public static CMap? Load(string? name, DecodeLimits limits) => Load(name, limits, 0);

    private static CMap? Load(string? name, DecodeLimits limits, int depth)
    {
        if (name is null || depth > MaxUseCMapDepth) return null;
        lock (s_lock)
        {
            if (s_cache.TryGetValue(name, out var cached)) return cached;
        }
        if (s_index.Value is not { } index || !index.TryGetValue(name, out var entry)) return null;

        var data = Inflate(entry.Offset, entry.Compressed, entry.Original);
        if (data is null) return null;
        // Parsed outside the lock: usecmap loads another CMap, and parsing can be cancelled.
        var map = CMap.Parse(data, limits, useCMap: n => CMap.Predefined(n) ?? Load(n, limits, depth + 1));
        lock (s_lock)
        {
            return s_cache.TryAdd(name, map) ? map : s_cache[name];
        }
    }

    private static Stream? Open() => typeof(AdobeCMaps).Assembly.GetManifestResourceStream(ResourceName);

    private static Dictionary<string, (int, int, int)>? ReadIndex()
    {
        using var stream = Open();
        if (stream is null) return null;
        using var reader = new BinaryReader(stream);
        if (reader.ReadUInt32() != 0x4D43504D || reader.ReadUInt16() != 1) return null; // "MPCM", version 1
        int count = reader.ReadUInt16();
        var index = new Dictionary<string, (int, int, int)>(count, StringComparer.Ordinal);
        for (int i = 0; i < count; i++)
        {
            string name = Encoding.ASCII.GetString(reader.ReadBytes(reader.ReadByte()));
            index[name] = ((int)reader.ReadUInt32(), (int)reader.ReadUInt32(), (int)reader.ReadUInt32());
        }
        return index;
    }

    private static byte[]? Inflate(int offset, int compressed, int original)
    {
        if (original is <= 0 or > MaxOriginalLength) return null;
        using var stream = Open();
        if (stream is null || offset < 0 || compressed < 0 || offset + (long)compressed > stream.Length) return null;
        stream.Position = offset;
        var packed = new byte[compressed];
        stream.ReadExactly(packed);
        using var inflater = new DeflateStream(new MemoryStream(packed), CompressionMode.Decompress);
        var data = new byte[original];
        inflater.ReadExactly(data);
        return data;
    }
}
