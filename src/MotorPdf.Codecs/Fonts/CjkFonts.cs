using System.Buffers.Binary;
using System.Text;

namespace MotorPdf.Codecs.Fonts;

/// <summary>
/// Outlines for a CJK font left out of the file (9.7.4), from a font the caller gives: Noto Sans CJK, as one
/// collection (NotoSansCJK.ttc, the 45 faces of every region and weight) or a folder of single faces
/// (NotoSansCJKjp-Regular.otf and so on). The font is not part of the engine. The caller passes its path in
/// PdfOpenOptions, and without it these fonts stay undrawn, as before.
/// <para>
/// Each Adobe collection takes the face of its region: Japan1 the Japanese face, GB1 Simplified Chinese, CNS1
/// Traditional Chinese, Korea1 and KR Korean. The face is found by its PostScript name in the name table. Only the
/// tables of that face are read, not the whole collection, and the face is kept for the life of the process,
/// once per path and name.
/// </para>
/// </summary>
internal static class CjkFonts
{
    private static readonly Dictionary<(string Path, string Name), byte[]?> s_faces = [];
    private static readonly Lock s_lock = new();

    // Limits for a file that is not a font: no real collection has this many faces or tables.
    private const int MaxFaces = 1024, MaxTables = 512, MaxNameTable = 1 << 20;

    /// <summary>The PostScript name of the face for an Adobe CJK collection, or null for any other collection.</summary>
    public static string? FaceName(string? registry, string? ordering, bool bold)
    {
        if (registry != "Adobe") return null;
        string? region = ordering switch
        {
            "Japan1" => "jp",
            "GB1" => "sc",
            "CNS1" => "tc",
            "Korea1" or "KR" => "kr",
            _ => null,
        };
        return region is null ? null : "NotoSansCJK" + region + (bold ? "-Bold" : "-Regular");
    }

    /// <summary>The program of the face, opened with the limits of the document, or null when the path does not have it.</summary>
    public static FontProgram? Open(string path, string postScriptName, DecodeLimits limits)
    {
        if (Face(path, postScriptName) is not { } bytes) return null;
        try
        {
            return FontProgram.Open(bytes, limits);
        }
        catch (PdfFormatException) { }
        catch (PdfLimitException) { }
        return null;
    }

    /// <summary>The bytes of the face as a font of its own, read once per process. A path that cannot be read gives null.</summary>
    internal static byte[]? Face(string path, string postScriptName)
    {
        string key;
        try
        {
            key = Path.GetFullPath(path);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException)
        {
            return null;
        }
        lock (s_lock)
        {
            if (s_faces.TryGetValue((key, postScriptName), out var cached)) return cached;
        }
        byte[]? face = null;
        try
        {
            foreach (var file in Files(key))
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.RandomAccess);
                if ((face = ReadFace(stream, postScriptName)) is not null) break;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            face = null;
        }
        lock (s_lock)
        {
            return s_faces.TryAdd((key, postScriptName), face) ? face : s_faces[(key, postScriptName)];
        }
    }

    // A file, or the font files of a folder in name order.
    private static IEnumerable<string> Files(string path)
    {
        if (File.Exists(path)) return [path];
        if (!Directory.Exists(path)) return [];
        return Directory.EnumerateFiles(path)
            .Where(f => Path.GetExtension(f).ToLowerInvariant() is ".otf" or ".ttf" or ".otc" or ".ttc")
            .Order(StringComparer.Ordinal);
    }

    /// <summary>
    /// The face with this PostScript name in a font or a collection ("ttcf"), copied out as a font of its own: its
    /// table directory and its tables, at new offsets. Null when no face has the name or the file is not a font.
    /// </summary>
    internal static byte[]? ReadFace(Stream stream, string postScriptName)
    {
        if (Read(stream, 0, 12) is not { } header) return null;
        uint tag = BinaryPrimitives.ReadUInt32BigEndian(header);
        long[] faces;
        if (tag == 0x74746366) // "ttcf"
        {
            uint count = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(8));
            if (count is 0 or > MaxFaces || Read(stream, 12, (int)count * 4) is not { } offsets) return null;
            faces = new long[count];
            for (int i = 0; i < faces.Length; i++) faces[i] = BinaryPrimitives.ReadUInt32BigEndian(offsets.AsSpan(i * 4));
        }
        else faces = [0];

        foreach (long face in faces)
        {
            if (Read(stream, face, 12) is not { } table) continue;
            int numTables = BinaryPrimitives.ReadUInt16BigEndian(table.AsSpan(4));
            if (numTables is 0 or > MaxTables || Read(stream, face + 12, numTables * 16) is not { } directory) continue;
            var records = new (uint Tag, uint Checksum, long Offset, int Length)[numTables];
            int name = -1;
            bool fits = true;
            for (int i = 0; i < numTables; i++)
            {
                var r = directory.AsSpan(i * 16);
                long offset = BinaryPrimitives.ReadUInt32BigEndian(r[8..]);
                uint length = BinaryPrimitives.ReadUInt32BigEndian(r[12..]);
                if (length > int.MaxValue || offset + length > stream.Length) { fits = false; break; }
                records[i] = (BinaryPrimitives.ReadUInt32BigEndian(r), BinaryPrimitives.ReadUInt32BigEndian(r[4..]), offset, (int)length);
                if (records[i].Tag == 0x6E616D65) name = i; // "name"
            }
            if (!fits || name < 0 || records[name].Length > MaxNameTable) continue;
            if (Read(stream, records[name].Offset, records[name].Length) is not { } names || PostScriptName(names) != postScriptName)
                continue;
            return Copy(stream, BinaryPrimitives.ReadUInt32BigEndian(table), records);
        }
        return null;
    }

    // The face as a font of its own. The checksums are copied: the engine does not check them.
    private static byte[]? Copy(Stream stream, uint version, (uint Tag, uint Checksum, long Offset, int Length)[] records)
    {
        long size = 12 + records.Length * 16L;
        foreach (var r in records) size += (r.Length + 3L) & ~3L;
        if (size > Array.MaxLength) return null;
        var font = new byte[size];
        var s = font.AsSpan();
        int n = records.Length, power = 1, log = 0;
        while (power * 2 <= n) { power *= 2; log++; }
        BinaryPrimitives.WriteUInt32BigEndian(s, version);
        BinaryPrimitives.WriteUInt16BigEndian(s[4..], (ushort)n);
        BinaryPrimitives.WriteUInt16BigEndian(s[6..], (ushort)(power * 16));
        BinaryPrimitives.WriteUInt16BigEndian(s[8..], (ushort)log);
        BinaryPrimitives.WriteUInt16BigEndian(s[10..], (ushort)(n * 16 - power * 16));
        int at = 12 + n * 16;
        for (int i = 0; i < n; i++)
        {
            var r = records[i];
            var entry = s[(12 + i * 16)..];
            BinaryPrimitives.WriteUInt32BigEndian(entry, r.Tag);
            BinaryPrimitives.WriteUInt32BigEndian(entry[4..], r.Checksum);
            BinaryPrimitives.WriteUInt32BigEndian(entry[8..], (uint)at);
            BinaryPrimitives.WriteUInt32BigEndian(entry[12..], (uint)r.Length);
            stream.Position = r.Offset;
            stream.ReadExactly(font, at, r.Length);
            at += (r.Length + 3) & ~3;
        }
        return font;
    }

    /// <summary>The PostScript name (name ID 6) of a name table: the Windows Unicode record, else the Macintosh Roman one.</summary>
    internal static string? PostScriptName(ReadOnlySpan<byte> names)
    {
        if (names.Length < 6) return null;
        int count = BinaryPrimitives.ReadUInt16BigEndian(names[2..]);
        int strings = BinaryPrimitives.ReadUInt16BigEndian(names[4..]);
        string? mac = null;
        for (int i = 0; i < count && 6 + i * 12 + 12 <= names.Length; i++)
        {
            var r = names[(6 + i * 12)..];
            int platform = BinaryPrimitives.ReadUInt16BigEndian(r);
            int id = BinaryPrimitives.ReadUInt16BigEndian(r[6..]);
            int length = BinaryPrimitives.ReadUInt16BigEndian(r[8..]);
            int offset = strings + BinaryPrimitives.ReadUInt16BigEndian(r[10..]);
            if (id != 6 || offset + length > names.Length) continue;
            var text = names.Slice(offset, length);
            if (platform == 3) return Encoding.BigEndianUnicode.GetString(text);
            if (platform == 1) mac ??= Encoding.Latin1.GetString(text);
        }
        return mac;
    }

    private static byte[]? Read(Stream stream, long offset, int count)
    {
        if (offset < 0 || offset + count > stream.Length) return null;
        var bytes = new byte[count];
        stream.Position = offset;
        stream.ReadExactly(bytes);
        return bytes;
    }
}
