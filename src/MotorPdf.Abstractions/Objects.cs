namespace MotorPdf;

// Minimal PDF object model shared by every part of the engine.
// Core parses files into these types. Graphics and Codecs only read them.
// All types are immutable once built.

internal abstract class PdfObject;

internal sealed class PdfNull : PdfObject
{
    public static readonly PdfNull Instance = new();
    private PdfNull() { }
}

internal sealed class PdfBoolean(bool value) : PdfObject
{
    public static readonly PdfBoolean True = new(true), False = new(false);
    public bool Value { get; } = value;
}

internal sealed class PdfInteger(long value) : PdfObject
{
    public long Value { get; } = value;
}

internal sealed class PdfReal(double value) : PdfObject
{
    public double Value { get; } = value;
}

/// <summary>
/// Short names are interned up to a fixed table size, so a hostile file with millions of names cannot grow it without bound.
/// Always compare with <see cref="Equals(PdfName?)"/> (by value), never by reference.
/// </summary>
internal sealed class PdfName : PdfObject, IEquatable<PdfName>
{
    private const int MaxInternedLength = 127;
    private const int MaxInternedCount = 65_536;
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, PdfName> Table = new();
    public string Value { get; }
    private PdfName(string value) => Value = value;

    public static PdfName Get(string value)
    {
        if (Table.TryGetValue(value, out var known)) return known;
        if (value.Length > MaxInternedLength || Table.Count >= MaxInternedCount) return new PdfName(value);
        return Table.GetOrAdd(value, v => new PdfName(v));
    }

    public bool Equals(PdfName? other) =>
        ReferenceEquals(this, other) || (other is not null && string.Equals(Value, other.Value, StringComparison.Ordinal));
    public override bool Equals(object? obj) => Equals(obj as PdfName);
    public static bool operator ==(PdfName? a, PdfName? b) => a is null ? b is null : a.Equals(b);
    public static bool operator !=(PdfName? a, PdfName? b) => !(a == b);
    public override int GetHashCode() => Value.GetHashCode(StringComparison.Ordinal);
    public override string ToString() => "/" + Value;
}

/// <summary>String bytes after unescaping and decryption.</summary>
internal sealed class PdfString(ReadOnlyMemory<byte> bytes) : PdfObject
{
    public ReadOnlyMemory<byte> Bytes { get; } = bytes;
}

internal sealed class PdfArray(IReadOnlyList<PdfObject> items) : PdfObject
{
    public IReadOnlyList<PdfObject> Items { get; } = items;
    public int Count => Items.Count;
    public PdfObject this[int i] => Items[i];
}

internal sealed class PdfDictionary(IReadOnlyDictionary<PdfName, PdfObject> entries) : PdfObject
{
    public static readonly PdfDictionary Empty = new(new Dictionary<PdfName, PdfObject>());
    public IReadOnlyDictionary<PdfName, PdfObject> Entries { get; } = entries;

    /// <summary>Raw entry, possibly a <see cref="PdfReference"/>. Use <see cref="IPdfResolver"/> to follow it.</summary>
    public PdfObject? GetRaw(string key) => Entries.TryGetValue(PdfName.Get(key), out var v) ? v : null;
}

/// <summary>A stream with its dictionary and the encoded bytes, still filtered.</summary>
internal sealed class PdfStream(PdfDictionary dictionary, ReadOnlyMemory<byte> encoded) : PdfObject
{
    public PdfDictionary Dictionary { get; } = dictionary;
    public ReadOnlyMemory<byte> Encoded { get; } = encoded;
}

internal sealed class PdfReference(int number, int generation) : PdfObject
{
    public int Number { get; } = number;
    public int Generation { get; } = generation;
}

/// <summary>
/// Implemented by Core. Follows indirect references and decodes streams, always within the limits.
/// Any part that receives a dictionary also receives a resolver.
/// </summary>
internal interface IPdfResolver
{
    DecodeLimits Limits { get; }

    /// <summary>The CJK font the caller gave in the open options (a file or a folder), or null. See CjkFonts in Codecs.</summary>
    string? CjkFontPath => null;

    /// <summary>Follows references until a direct object. Broken or cyclic references give <see cref="PdfNull"/>.</summary>
    PdfObject Resolve(PdfObject? obj);

    /// <summary>
    /// Applies the stream's byte filters (Flate, LZW, ASCII85, ASCIIHex, RunLength, Crypt).
    /// Image codecs (DCT, JPX, JBIG2, CCITT) are not applied here: see <see cref="IImageCodec"/>.
    /// </summary>
    byte[] DecodeStream(PdfStream stream);
}

/// <summary>Typed helpers so every team reads dictionaries the same tolerant way.</summary>
internal static class PdfDictionaryExtensions
{
    public static PdfObject Get(this PdfDictionary d, IPdfResolver r, string key) => r.Resolve(d.GetRaw(key));

    public static double? GetNumber(this PdfDictionary d, IPdfResolver r, string key) => r.Resolve(d.GetRaw(key)) switch
    {
        PdfInteger i => i.Value,
        PdfReal x => x.Value,
        _ => null,
    };

    public static long? GetInteger(this PdfDictionary d, IPdfResolver r, string key) => r.Resolve(d.GetRaw(key)) switch
    {
        PdfInteger i => i.Value,
        PdfReal x when double.IsFinite(x.Value) && Math.Abs(x.Value) < long.MaxValue => (long)x.Value,
        _ => null,
    };

    public static string? GetName(this PdfDictionary d, IPdfResolver r, string key) =>
        r.Resolve(d.GetRaw(key)) is PdfName n ? n.Value : null;

    public static PdfDictionary? GetDictionary(this PdfDictionary d, IPdfResolver r, string key) => r.Resolve(d.GetRaw(key)) switch
    {
        PdfDictionary x => x,
        PdfStream s => s.Dictionary,
        _ => null,
    };

    public static PdfArray? GetArray(this PdfDictionary d, IPdfResolver r, string key) =>
        r.Resolve(d.GetRaw(key)) as PdfArray;

    public static bool GetBoolean(this PdfDictionary d, IPdfResolver r, string key, bool fallback) =>
        r.Resolve(d.GetRaw(key)) is PdfBoolean b ? b.Value : fallback;
}
