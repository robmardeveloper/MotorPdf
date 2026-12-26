using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using MotorPdf.Core.Parsing;
using MotorPdf.Core.Security;

namespace MotorPdf.Core;

internal enum XrefKind : byte { Free, InFile, InObjectStream }

/// <summary>One cross-reference entry: where object N lives.</summary>
internal readonly record struct XrefEntry(XrefKind Kind, long Offset, int Generation, int StreamNumber = 0, int Index = 0);

/// <summary>
/// The low level file: cross-reference table, object loading and stream decoding.
/// Reads the classic xref, xref streams, hybrid files (/XRefStm) and object streams, and rebuilds the table by
/// scanning the file when it is missing or wrong.
/// </summary>
/// <remarks>
/// After <see cref="Open"/> it can be used by several threads at once. Objects already loaded are read without a lock.
/// Loading a new one takes a lock, so each object is parsed once and a /Length that points to its own object is still
/// caught. Decoding streams needs no lock.
/// </remarks>
internal sealed class PdfFile : IPdfResolver
{
    private const int MaxReferenceHops = 32;
    private const int MaxXrefSections = 4096;
    private const int MaxFilters = 16;

    private readonly ReadOnlyMemory<byte> _data;
    private readonly Dictionary<string, IStreamFilter> _filters;
    private readonly Dictionary<int, XrefEntry> _xref = [];
    private readonly ConcurrentDictionary<int, PdfObject> _cache = new();
    private readonly Lock _gate = new(); // loading objects, object streams, the scan and the warnings
    private readonly HashSet<int> _loading = [];
    private readonly Dictionary<int, ObjectStream?> _objectStreams = [];
    private Dictionary<int, long>? _scan;
    private readonly List<string> _warnings = [];
    private readonly List<int> _pendingFree = [];
    private SecurityHandler? _security;
    private int _encryptNumber = -1;

    private PdfFile(ReadOnlyMemory<byte> data, IEnumerable<IStreamFilter> filters, DecodeLimits limits)
    {
        _data = data;
        Limits = limits;
        _filters = new(StringComparer.Ordinal);
        foreach (var f in filters) _filters[f.Name] = f;
    }

    /// <summary>
    /// The limits in force. They carry no token: each call sets its own with <see cref="DecodeLimits.UseCancellation"/>.
    /// </summary>
    public DecodeLimits Limits { get; }

    /// <summary>The CJK font from the open options, or null.</summary>
    public string? CjkFontPath { get; set; }

    /// <summary>The newest trailer, with /Root, /Info, /Encrypt and /ID filled from older ones when missing.</summary>
    public PdfDictionary Trailer { get; private set; } = PdfDictionary.Empty;

    /// <summary>True if the cross-reference table had to be rebuilt by scanning the file.</summary>
    public bool WasRepaired { get; private set; }

    /// <summary>Problems found and worked around, for logs.</summary>
    public IReadOnlyList<string> Warnings
    {
        get
        {
            lock (_gate) return [.. _warnings];
        }
    }

    internal int XrefCount => _xref.Count;

    /// <summary>
    /// Opens a file. Never throws for damaged structure: it is repaired by scanning the file for its objects, and if
    /// nothing usable is found <see cref="Root"/> is null. Throws <see cref="PdfLimitException"/>, cancellation, or
    /// <see cref="PdfEncryptionException"/> when the file is encrypted and neither <paramref name="password"/>
    /// nor the empty password opens it, or it is encrypted for certificates and <paramref name="certificate"/> (with its
    /// key, or with <paramref name="privateKeyPkcs8"/>) does not.
    /// </summary>
    public static PdfFile Open(ReadOnlyMemory<byte> data, IEnumerable<IStreamFilter> filters, DecodeLimits? limits = null,
        string? password = null, X509Certificate2? certificate = null, byte[]? privateKeyPkcs8 = null)
    {
        var file = new PdfFile(data, filters, limits ?? DecodeLimits.Default);
        file.Limits.Cancellation.ThrowIfCancellationRequested();
        bool ok;
        try { ok = file.ReadXrefChain(); }
        catch (PdfFormatException ex) { file._warnings.Add("xref: " + ex.Message); ok = false; }
        file._cache.Clear();
        // A /Root that is not a catalog (a damaged table can point it at the /Info dictionary) is repaired as a missing
        // one, as Poppler does: the catalog is then looked for in the file.
        if (!ok || !file.IsCatalog(file.Root))
        {
            file._warnings.Add("cross-reference table missing or broken, rebuilt by scanning the file");
            file.Repair();
        }
        file.SetUpSecurity(password, certificate, privateKeyPkcs8);
        return file;
    }

    public PdfDictionary? Root => Resolve(Trailer.GetRaw("Root")) as PdfDictionary;

    /// <summary>
    /// A catalog says so with /Type /Catalog. One without /Type is still taken if it has /Pages, as damaged files often
    /// leave the type out.
    /// </summary>
    private bool IsCatalog(PdfDictionary? d) =>
        d is not null && (Resolve(d.GetRaw("Type")) is PdfName { Value: "Catalog" } || d.GetRaw("Pages") is not null);

    // ---------------------------------------------------------------- resolver

    public PdfObject Resolve(PdfObject? obj)
    {
        for (int hops = 0; obj is PdfReference r; hops++)
        {
            if (hops >= MaxReferenceHops) return PdfNull.Instance; // a chain of references that loops
            obj = GetObject(r.Number);
        }
        return obj ?? PdfNull.Instance;
    }

    /// <summary>The object with this number, or <see cref="PdfNull"/>. The generation is not checked, as in most readers.</summary>
    internal PdfObject GetObject(int number)
    {
        if (_cache.TryGetValue(number, out var cached)) return cached;
        // The lock can be taken again by the same thread, as loading an object loads the ones it refers to.
        lock (_gate)
        {
            if (_cache.TryGetValue(number, out cached)) return cached;
            // Asking for an object while it is being loaded (a /Length that points to its own object) gives null.
            if (!_loading.Add(number)) return PdfNull.Instance;
            try
            {
                PdfObject result;
                try { result = Load(number) ?? PdfNull.Instance; }
                catch (PdfFormatException ex)
                {
                    _warnings.Add($"object {number}: {ex.Message}");
                    result = PdfNull.Instance;
                }
                _cache[number] = result;
                return result;
            }
            finally { _loading.Remove(number); }
        }
    }

    private PdfObject? Load(int number)
    {
        if (_xref.TryGetValue(number, out var e))
        {
            switch (e.Kind)
            {
                case XrefKind.Free:
                    return null;
                case XrefKind.InFile:
                    if (ReadIndirectAt(e.Offset, number) is { } found) return Decrypt(found);
                    break;
                case XrefKind.InObjectStream:
                    if (LoadFromObjectStream(e.StreamNumber, e.Index, number) is { } inStream) return inStream;
                    break;
            }
        }
        // Not in the table or the table is wrong: look for "N G obj" in the file.
        EnsureScan();
        if (_scan!.TryGetValue(number, out long offset) && (e.Kind != XrefKind.InFile || offset != e.Offset))
        {
            if (ReadIndirectAt(offset, number) is { } found) return Decrypt(found);
        }
        return null;
    }

    /// <summary>True if the file has an /Encrypt dictionary (and it could be opened, or Open would have thrown).</summary>
    public bool IsEncrypted => _security is not null;

    /// <summary>
    /// Reads /Encrypt and opens it with the password given, or the empty one, or with the certificate. Throws <see cref="PdfEncryptionException"/>
    /// if that fails: guessing would only produce garbage pages.
    /// </summary>
    private void SetUpSecurity(string? password, X509Certificate2? certificate, byte[]? privateKeyPkcs8)
    {
        var raw = Trailer.GetRaw("Encrypt");
        if (raw is null or PdfNull) return;
        if (raw is PdfReference r) _encryptNumber = r.Number;
        // Loaded before _security is set, so it stays as written. It is cached, so it is never decrypted later.
        if (Resolve(raw) is not PdfDictionary encrypt)
        {
            _warnings.Add("/Encrypt is not a dictionary, ignored");
            return;
        }
        byte[] firstId = Resolve(Trailer.GetRaw("ID")) is PdfArray ids && ids.Count > 0 && Resolve(ids[0]) is PdfString id
            ? id.Bytes.ToArray() : [];
        try
        {
            _security = SecurityHandler.Open(encrypt, firstId, this, password, certificate, privateKeyPkcs8);
        }
        // Damaged keys or encryption data can make .NET cryptography throw. Cancellation is not caught.
        catch (Exception ex) when (ex is CryptographicException or PlatformNotSupportedException)
        {
            throw new PdfEncryptionException($"the encryption data could not be used: {ex.Message}", ex);
        }
        // Objects read while opening (the catalog, the page tree) were read without decryption.
        foreach (var number in _cache.Keys.ToList())
            if (number != _encryptNumber) _cache.TryRemove(number, out _);
        _objectStreams.Clear();
    }

    private PdfObject Decrypt(IndirectObject found)
    {
        if (_security is null || found.Number == _encryptNumber) return found.Object;
        return _security.Decrypt(found.Object, found.Number, found.Generation);
    }

    public byte[] DecodeStream(PdfStream stream) => DecodeStream(stream, held: 0);

    /// <summary>
    /// The stream with its byte filters applied. The limit counts what is alive at once: <paramref name="held"/>
    /// bytes the caller keeps meanwhile, the output of the previous filter of the chain and the current one with its
    /// copies.
    /// </summary>
    internal byte[] DecodeStream(PdfStream stream, long held)
    {
        // An embedded file encrypted with a key the file was not opened with: never read as empty or as garbage.
        if (_security?.IsLocked(stream) == true)
            throw new PdfEncryptionException("the embedded file is encrypted: open the document with its password to read it");
        var chain = GetFilterChain(stream.Dictionary);
        byte[]? current = null;
        foreach (var (name, parms) in chain)
        {
            if (IsImageCodec(name)) break; // DCT, JPX, JBIG2 and CCITT are applied by the image code
            if (name == "Crypt") continue; // Identity crypt filter. Encryption is handled before filters.
            if (!_filters.TryGetValue(name, out var filter)) throw new PdfFormatException($"filter /{name} is not supported");
            Limits.Cancellation.ThrowIfCancellationRequested();
            long alive = held + (current?.LongLength ?? 0);
            IPdfResolver resolver = alive == 0 ? this : new HeldResolver(this, alive);
            current = filter.Decode(current ?? stream.Encoded, parms, resolver);
            if (current.LongLength > Limits.MaxDecodedStreamBytes)
                throw new PdfLimitException($"decoded stream larger than {Limits.MaxDecodedStreamBytes} bytes");
        }
        return current ?? stream.Encoded.ToArray();
    }

    /// <summary>The file for a filter, with the limit lowered by the bytes that stay alive while it decodes.</summary>
    private sealed class HeldResolver(PdfFile file, long held) : IPdfResolver
    {
        public DecodeLimits Limits { get; } = file.Limits with { MaxDecodedStreamBytes = file.Limits.MaxDecodedStreamBytes - held };
        public string? CjkFontPath => file.CjkFontPath;
        public PdfObject Resolve(PdfObject? obj) => file.Resolve(obj);
        public byte[] DecodeStream(PdfStream stream) => file.DecodeStream(stream);
    }

    /// <summary>The /Filter and /DecodeParms of a stream as a list, with abbreviations expanded.</summary>
    internal List<(string Name, PdfDictionary? Parms)> GetFilterChain(PdfDictionary dictionary)
    {
        var result = new List<(string, PdfDictionary?)>();
        // In a stream dictionary /F is an external file, not the short form of /Filter (that is only for inline images).
        var filter = Resolve(dictionary.GetRaw("Filter"));
        var parms = Resolve(dictionary.GetRaw("DecodeParms"));
        if (filter is PdfName single)
        {
            result.Add((ExpandFilterName(single.Value), parms as PdfDictionary ?? (parms is PdfArray pa && pa.Count > 0 ? Resolve(pa[0]) as PdfDictionary : null)));
        }
        else if (filter is PdfArray list)
        {
            for (int i = 0; i < list.Count && i < MaxFilters; i++)
            {
                if (Resolve(list[i]) is not PdfName n) continue;
                PdfDictionary? p = parms switch
                {
                    PdfArray a when i < a.Count => Resolve(a[i]) as PdfDictionary,
                    PdfDictionary d when list.Count == 1 => d,
                    _ => null,
                };
                result.Add((ExpandFilterName(n.Value), p));
            }
        }
        return result;
    }

    internal static string ExpandFilterName(string name) => name switch
    {
        "AHx" => "ASCIIHexDecode",
        "A85" => "ASCII85Decode",
        "LZW" => "LZWDecode",
        "Fl" => "FlateDecode",
        "RL" => "RunLengthDecode",
        "CCF" => "CCITTFaxDecode",
        "DCT" => "DCTDecode",
        _ => name,
    };

    internal static bool IsImageCodec(string name) => name is "DCTDecode" or "JPXDecode" or "JBIG2Decode" or "CCITTFaxDecode";

    // ---------------------------------------------------------------- indirect objects

    internal readonly record struct IndirectObject(int Number, int Generation, PdfObject Object);

    /// <summary>Reads "N G obj ... endobj" at an offset. Returns null if there is no object header there (or a different number).</summary>
    internal IndirectObject? ReadIndirectAt(long offset, int? expectedNumber)
    {
        if (offset < 0 || offset >= _data.Length) return null;
        var lexer = new Lexer(_data) { Position = (int)offset };
        var t1 = lexer.Next();
        var t2 = lexer.Next();
        var t3 = lexer.Next();
        if (t1.Kind != TokenKind.Integer || t2.Kind != TokenKind.Integer || !t3.IsKeyword("obj")) return null;
        if (t1.Integer is < 0 or > int.MaxValue || t2.Integer is < 0 or > int.MaxValue) return null;
        int number = (int)t1.Integer;
        if (expectedNumber is int n && n != number) return null;

        var parser = new ObjectParser(lexer, Limits.MaxNestingDepth);
        var obj = parser.ReadObject() ?? PdfNull.Instance;
        if (obj is PdfDictionary dict && lexer.Peek().IsKeyword("stream"))
        {
            lexer.Next();
            var data = ReadStreamData(dict, lexer.Position);
            // With /F the data is in an external file and the bytes here are ignored (7.3.8.2). External files are
            // not read, so the stream is empty.
            if (dict.GetRaw("F") is { } external && external is not PdfNull) data = ReadOnlyMemory<byte>.Empty;
            obj = new PdfStream(dict, data);
        }
        return new IndirectObject(number, (int)t2.Integer, obj);
    }

    /// <summary>
    /// The encoded bytes of a stream whose "stream" keyword ends just before <paramref name="afterKeyword"/>.
    /// Trusts /Length only if "endstream" follows it, otherwise searches for "endstream".
    /// </summary>
    private ReadOnlyMemory<byte> ReadStreamData(PdfDictionary dict, int afterKeyword)
    {
        var s = _data.Span;
        int start = afterKeyword;
        if (start < s.Length && s[start] == '\r') start++;
        if (start < s.Length && s[start] == '\n') start++;

        if (Resolve(dict.GetRaw("Length")) is PdfInteger len && len.Value >= 0 && len.Value <= s.Length - start)
        {
            int end = start + (int)len.Value;
            int p = end;
            while (p < s.Length && Lexer.IsWhitespace(s[p])) p++;
            if (s[p..].StartsWith("endstream"u8)) return _data.Slice(start, end - start);
        }

        int found = s[start..].IndexOf("endstream"u8);
        int stop;
        if (found >= 0) stop = start + found;
        else
        {
            found = s[start..].IndexOf("endobj"u8);
            stop = found >= 0 ? start + found : s.Length;
        }
        // The end of line before "endstream" is not part of the data.
        if (stop > start && s[stop - 1] == '\n') stop--;
        if (stop > start && s[stop - 1] == '\r') stop--;
        return _data.Slice(start, stop - start);
    }

    // ---------------------------------------------------------------- object streams

    private sealed class ObjectStream(byte[] data, int first, (int Number, int Offset)[] entries)
    {
        public byte[] Data { get; } = data;
        public int First { get; } = first;
        public (int Number, int Offset)[] Entries { get; } = entries;
    }

    private PdfObject? LoadFromObjectStream(int streamNumber, int index, int number)
    {
        var os = GetObjectStream(streamNumber);
        if (os is null) return null;
        int offset = -1;
        if (index >= 0 && index < os.Entries.Length && os.Entries[index].Number == number) offset = os.Entries[index].Offset;
        else
        {
            foreach (var (num, off) in os.Entries)
                if (num == number) { offset = off; break; }
        }
        if (offset < 0) return null;
        long at = (long)os.First + offset;
        if (at >= os.Data.Length) return null;
        var lexer = new Lexer(os.Data) { Position = (int)at };
        return new ObjectParser(lexer, Limits.MaxNestingDepth).ReadObject();
    }

    private ObjectStream? GetObjectStream(int streamNumber)
    {
        if (_objectStreams.TryGetValue(streamNumber, out var known)) return known;
        _objectStreams[streamNumber] = null; // guards against an object stream that contains itself
        ObjectStream? result = null;
        try
        {
            if (GetObject(streamNumber) is PdfStream stream) result = ParseObjectStream(stream);
        }
        catch (PdfFormatException ex) { _warnings.Add($"object stream {streamNumber}: {ex.Message}"); }
        _objectStreams[streamNumber] = result;
        return result;
    }

    private ObjectStream? ParseObjectStream(PdfStream stream)
    {
        var d = stream.Dictionary;
        if (d.GetInteger(this, "N") is not long n || n < 0 || d.GetInteger(this, "First") is not long first || first < 0) return null;
        var data = DecodeStream(stream);
        if (first > data.Length) return null;
        var lexer = new Lexer(data);
        var entries = new List<(int, int)>();
        for (long i = 0; i < n && lexer.Position < first; i++)
        {
            var a = lexer.Next();
            var b = lexer.Next();
            if (a.Kind != TokenKind.Integer || b.Kind != TokenKind.Integer) break;
            if (a.Integer is < 0 or > int.MaxValue || b.Integer is < 0 or > int.MaxValue) continue;
            entries.Add(((int)a.Integer, (int)b.Integer));
        }
        return new ObjectStream(data, (int)first, [.. entries]);
    }

    // ---------------------------------------------------------------- cross-reference chain

    private bool ReadXrefChain()
    {
        long start = FindStartXref();
        if (start < 0) return false;
        var visited = new HashSet<long>();
        PdfDictionary? newest = null;
        var merged = new Dictionary<PdfName, PdfObject>();
        long? offset = start;
        for (int sections = 0; offset is long o && sections < MaxXrefSections; sections++)
        {
            Limits.Cancellation.ThrowIfCancellationRequested();
            if (!visited.Add(o)) { _warnings.Add("xref /Prev chain loops"); break; }
            var trailer = ReadXrefSection(o);
            if (trailer is null)
            {
                if (newest is null) return false;
                _warnings.Add($"xref section at {o} unreadable, older sections ignored");
                break;
            }
            newest ??= trailer;
            foreach (var (k, v) in trailer.Entries) merged.TryAdd(k, v);

            // Hybrid file: the stream at /XRefStm comes right after this section's objects in use and before its free
            // entries (the classic table usually marks the objects hidden in the stream as free) and before /Prev.
            if (trailer.GetRaw("XRefStm") is PdfInteger xs && visited.Add(xs.Value)) ReadXrefSection(xs.Value, streamOnly: true);
            foreach (int free in _pendingFree) _xref.TryAdd(free, new XrefEntry(XrefKind.Free, 0, 0));
            _pendingFree.Clear();

            offset = trailer.GetRaw("Prev") is PdfInteger prev ? prev.Value : null;
        }
        if (newest is null || _xref.Count == 0) return false;
        Trailer = CleanTrailer(merged);
        return true;
    }

    /// <summary>Keeps only trailer keys: an xref stream dictionary also has /W, /Index, /Filter...</summary>
    private static PdfDictionary CleanTrailer(Dictionary<PdfName, PdfObject> merged)
    {
        foreach (var key in TableOnlyKeys) merged.Remove(PdfName.Get(key));
        return new PdfDictionary(merged);
    }

    private static readonly string[] TableOnlyKeys = ["Prev", "XRefStm", "W", "Index", "Length", "Filter", "DecodeParms", "Type", "Size", "N", "First"];

    private long FindStartXref()
    {
        var s = _data.Span;
        int tail = Math.Max(0, s.Length - 4096);
        int at = s[tail..].LastIndexOf("startxref"u8);
        if (at >= 0) at += tail;
        else at = s.LastIndexOf("startxref"u8);
        if (at < 0) return -1;
        var lexer = new Lexer(_data) { Position = at + "startxref".Length };
        var t = lexer.Next();
        return t.Kind == TokenKind.Integer && t.Integer >= 0 && t.Integer < s.Length ? t.Integer : -1;
    }

    /// <summary>Reads one classic section or xref stream. Adds entries not already known and returns its trailer.</summary>
    private PdfDictionary? ReadXrefSection(long offset, bool streamOnly = false)
    {
        if (offset < 0 || offset >= _data.Length) return null;
        var lexer = new Lexer(_data) { Position = (int)offset };
        var t = lexer.Peek();
        if (t.IsKeyword("xref") && !streamOnly) return ReadClassicSection(lexer);
        if (t.Kind == TokenKind.Integer) return ReadXrefStream(offset);
        return null;
    }

    private PdfDictionary? ReadClassicSection(Lexer lexer)
    {
        lexer.Next(); // xref
        while (true)
        {
            var t = lexer.Next();
            if (t.IsKeyword("trailer"))
            {
                var trailer = new ObjectParser(lexer, Limits.MaxNestingDepth).ReadObject();
                return trailer as PdfDictionary;
            }
            if (t.Kind != TokenKind.Integer) return null;
            var c = lexer.Next();
            if (c.Kind != TokenKind.Integer) return null;
            long first = t.Integer, count = c.Integer;
            for (long k = 0; k < count; k++)
            {
                if ((k & 4095) == 0) Limits.Cancellation.ThrowIfCancellationRequested();
                int before = lexer.Position;
                var off = lexer.Next();
                var gen = lexer.Next();
                var kind = lexer.Next();
                if (off.Kind != TokenKind.Integer || gen.Kind != TokenKind.Integer || kind.Kind != TokenKind.Keyword || kind.Text is not ("n" or "f"))
                {
                    lexer.Position = before; // fewer entries than announced
                    break;
                }
                // A common mistake: the first subsection says "1 N" but starts with the free entry of object 0.
                if (k == 0 && first == 1 && off.Integer == 0 && gen.Integer == 65535 && kind.Text == "f") first = 0;
                long number = first + k;
                if (number < 0 || number > int.MaxValue) continue; // negative or huge numbers are ignored
                if (kind.Text == "n" && off.Integer > 0)
                    _xref.TryAdd((int)number, new XrefEntry(XrefKind.InFile, off.Integer, (int)Math.Clamp(gen.Integer, 0, int.MaxValue)));
                else
                    _pendingFree.Add((int)number); // added by the caller, after /XRefStm
            }
        }
    }

    private PdfDictionary? ReadXrefStream(long offset)
    {
        if (ReadIndirectAt(offset, null) is not { Object: PdfStream stream }) return null;
        var d = stream.Dictionary;
        if (d.GetName(this, "Type") != "XRef" && d.GetRaw("W") is null) return null;
        if (d.GetArray(this, "W") is not { Count: >= 3 } wArray) return null;
        int[] w = new int[3];
        for (int i = 0; i < 3; i++)
        {
            if (Resolve(wArray[i]) is not PdfInteger wi || wi.Value is < 0 or > 8) return null;
            w[i] = (int)wi.Value;
        }
        int entrySize = w[0] + w[1] + w[2];
        if (entrySize == 0) return null;

        byte[] data;
        try { data = DecodeStream(stream); }
        catch (PdfFormatException ex) { _warnings.Add("xref stream: " + ex.Message); return null; }

        var ranges = new List<(long First, long Count)>();
        if (d.GetArray(this, "Index") is { } index)
        {
            for (int i = 0; i + 1 < index.Count; i += 2)
                if (Resolve(index[i]) is PdfInteger a && Resolve(index[i + 1]) is PdfInteger b) ranges.Add((a.Value, b.Value));
        }
        else ranges.Add((0, d.GetInteger(this, "Size") ?? data.Length / entrySize));

        long pos = 0;
        foreach (var (first, count) in ranges)
        {
            if (count <= 0) continue;
            // Never trust the count: only as many entries as there are bytes.
            long available = (data.Length - pos) / entrySize;
            long n = Math.Min(count, available);
            for (long k = 0; k < n; k++, pos += entrySize)
            {
                if ((k & 4095) == 0) Limits.Cancellation.ThrowIfCancellationRequested();
                if (first < 0 || first > int.MaxValue || k > int.MaxValue - first) continue;
                int number = (int)(first + k);
                int p = (int)pos;
                long type = w[0] == 0 ? 1 : ReadBigEndian(data, p, w[0]);
                long f2 = ReadBigEndian(data, p + w[0], w[1]);
                long f3 = ReadBigEndian(data, p + w[0] + w[1], w[2]);
                XrefEntry? entry = type switch
                {
                    0 => new XrefEntry(XrefKind.Free, 0, 0),
                    1 when f2 > 0 => new XrefEntry(XrefKind.InFile, f2, (int)Math.Clamp(f3, 0, int.MaxValue)),
                    2 when f2 is > 0 and <= int.MaxValue && f3 is >= 0 and <= int.MaxValue =>
                        new XrefEntry(XrefKind.InObjectStream, 0, 0, (int)f2, (int)f3),
                    _ => null,
                };
                if (entry is { } e) _xref.TryAdd(number, e);
            }
            if (n < count) break; // ran out of data
        }
        return d;
    }

    private static long ReadBigEndian(byte[] data, int at, int width)
    {
        long v = 0;
        for (int i = 0; i < width; i++) v = (v << 8) | data[at + i];
        return v;
    }

    // ---------------------------------------------------------------- repair

    /// <summary>Finds every "N G obj" header in the file. Later copies win, as with incremental updates.</summary>
    [MemberNotNull(nameof(_scan))]
    private void EnsureScan()
    {
        lock (_gate)
        {
            if (_scan is null) Scan();
        }
    }

    [MemberNotNull(nameof(_scan))]
    private void Scan()
    {
        _scan = [];
        var s = _data.Span;
        int i = 0;
        int found;
        long iterations = 0;
        while ((found = s[i..].IndexOf("obj"u8)) >= 0)
        {
            if ((++iterations & 1023) == 0) Limits.Cancellation.ThrowIfCancellationRequested();
            int at = i + found;
            i = at + 3;
            if (i < s.Length && Lexer.IsRegular(s[i])) continue; // "objstm", "object"...
            int q = at - 1;
            while (q >= 0 && Lexer.IsWhitespace(s[q])) q--;
            int genEnd = q + 1;
            while (q >= 0 && s[q] is >= (byte)'0' and <= (byte)'9') q--;
            int genStart = q + 1;
            if (genStart == genEnd || q < 0 || !Lexer.IsWhitespace(s[q])) continue;
            while (q >= 0 && Lexer.IsWhitespace(s[q])) q--;
            int numEnd = q + 1;
            while (q >= 0 && s[q] is >= (byte)'0' and <= (byte)'9') q--;
            int numStart = q + 1;
            if (numStart == numEnd || numEnd - numStart > 10 || genEnd - genStart > 10) continue;
            if (q >= 0 && Lexer.IsRegular(s[q])) continue;
            long number = 0;
            for (int k = numStart; k < numEnd; k++) number = number * 10 + (s[k] - '0');
            if (number > int.MaxValue) continue;
            _scan[(int)number] = numStart;
        }
    }

    private void Repair()
    {
        WasRepaired = true;
        EnsureScan();
        _xref.Clear();
        _cache.Clear();
        _objectStreams.Clear();
        foreach (var (number, offset) in _scan!) _xref[number] = new XrefEntry(XrefKind.InFile, offset, 0);

        // Trailers: the last "trailer" dictionary, and xref stream dictionaries, give /Root and friends.
        var merged = new Dictionary<PdfName, PdfObject>();
        var s = _data.Span;
        var trailers = new List<PdfDictionary>();
        for (int i = 0, at; (at = s[i..].IndexOf("trailer"u8)) >= 0; i += at + 7)
        {
            Limits.Cancellation.ThrowIfCancellationRequested();
            var lexer = new Lexer(_data) { Position = i + at + 7 };
            try
            {
                if (new ObjectParser(lexer, Limits.MaxNestingDepth).ReadObject() is PdfDictionary t) trailers.Add(t);
            }
            catch (PdfFormatException) { }
        }

        // Objects inside object streams, and xref stream dictionaries. Objects found directly in the file win.
        int catalogNumber = -1;
        int checkedObjects = 0;
        foreach (var (number, _) in _scan.OrderBy(p => p.Value))
        {
            if ((++checkedObjects & 255) == 0) Limits.Cancellation.ThrowIfCancellationRequested();
            var obj = GetObject(number);
            var dict = obj switch { PdfStream st => st.Dictionary, PdfDictionary dd => dd, _ => null };
            if (dict is null) continue;
            string? type = dict.GetRaw("Type") is PdfName tn ? tn.Value : null;
            if (type == "XRef" && obj is PdfStream) trailers.Add(dict);
            else if (type == "Catalog") catalogNumber = number; // file order: the last one wins
            else if (type == "ObjStm" && obj is PdfStream && GetObjectStream(number) is { } os)
            {
                for (int k = 0; k < os.Entries.Length; k++)
                    _xref.TryAdd(os.Entries[k].Number, new XrefEntry(XrefKind.InObjectStream, 0, 0, number, k));
            }
        }

        for (int k = trailers.Count - 1; k >= 0; k--)
            foreach (var (key, value) in trailers[k].Entries) merged.TryAdd(key, value);
        Trailer = CleanTrailer(merged);

        if (!IsCatalog(Root))
        {
            // No usable trailer, or its /Root is not a catalog: take the catalog found in the file, or one inside an
            // object stream. With none, a /Root that is some other dictionary is left as it is.
            if (catalogNumber < 0)
            {
                foreach (var (number, entry) in _xref)
                {
                    if (entry.Kind != XrefKind.InObjectStream) continue;
                    if (GetObject(number) is PdfDictionary d && d.GetRaw("Type") is PdfName { Value: "Catalog" }) { catalogNumber = number; break; }
                }
            }
            if (catalogNumber >= 0)
            {
                merged[PdfName.Get("Root")] = new PdfReference(catalogNumber, 0);
                Trailer = new PdfDictionary(merged);
            }
        }
    }

    /// <summary>All objects whose dictionary has this /Type, in file order. Used to recover pages when the tree is broken.</summary>
    internal IEnumerable<(int Number, PdfDictionary Dictionary)> FindObjectsOfType(string type)
    {
        EnsureScan();
        foreach (var (number, _) in _scan!.OrderBy(p => p.Value))
        {
            var dict = GetObject(number) switch { PdfStream st => st.Dictionary, PdfDictionary d => d, _ => null };
            if (dict?.GetRaw("Type") is PdfName n && n.Value == type) yield return (number, dict);
        }
    }
}
