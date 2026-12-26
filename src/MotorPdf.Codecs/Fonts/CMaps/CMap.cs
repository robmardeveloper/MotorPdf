using System.Text;

namespace MotorPdf.Codecs.Fonts.CMaps;

/// <summary>
/// A CMap: how to split a string into codes (codespace ranges), and what each code means,
/// either a CID (encoding CMaps of Type0 fonts) or Unicode text (ToUnicode CMaps).
/// Codes are looked up by value. The byte length only matters for splitting the string.
/// </summary>
internal sealed class CMap
{
    /// <summary>Entries beyond this count make the CMap fail with <see cref="PdfLimitException"/>.</summary>
    public const int MaxEntries = 1_000_000;

    private readonly record struct Codespace(int Length, byte[] Low, byte[] High);
    private readonly record struct CidRange(uint Low, uint High, int Cid);
    private readonly record struct TextRange(uint Low, uint High, byte[]? Start, string[]? Values);

    private readonly List<Codespace> _codespaces = [];
    private readonly Dictionary<uint, int> _cidChars = [];
    private readonly List<CidRange> _cidRanges = [];
    private readonly Dictionary<uint, string> _textChars = [];
    private readonly List<TextRange> _textRanges = [];
    // notdefchar and notdefrange: every code of a range maps to the same CID (9.7.6.3).
    private readonly Dictionary<uint, int> _notdefChars = [];
    private readonly List<CidRange> _notdefRanges = [];
    // CMaps named by usecmap or /UseCMap. They are asked only when this CMap has no mapping of its own (9.7.5.4).
    private readonly List<CMap> _parents = [];
    private bool _sorted;
    private int _entries;

    public string? Name { get; private set; }

    /// <summary>0 horizontal, 1 vertical.</summary>
    public int WMode { get; internal set; }

    /// <summary>True for Identity-H and Identity-V, and for any CMap built on them with usecmap.</summary>
    public bool IsIdentity { get; private set; }

    public bool IsVertical => WMode == 1;

    public static CMap Identity(bool vertical)
    {
        var m = new CMap { Name = vertical ? "Identity-V" : "Identity-H", WMode = vertical ? 1 : 0, IsIdentity = true };
        m._codespaces.Add(new Codespace(2, [0, 0], [0xFF, 0xFF]));
        return m;
    }

    /// <summary>A predefined CMap by name: Identity-H and V built in, the rest from Adobe's set. Null when unknown.</summary>
    public static CMap? Named(string? name, DecodeLimits limits) => Predefined(name) ?? AdobeCMaps.Load(name, limits);

    /// <summary>The predefined CMaps available without external data, or null.</summary>
    public static CMap? Predefined(string? name) => name switch
    {
        "Identity-H" => Identity(false),
        "Identity-V" => Identity(true),
        _ => null,
    };

    /// <summary>
    /// Parses a CMap stream. <paramref name="useCMap"/> resolves the name given to usecmap (or the
    /// stream's /UseCMap), which is asked only for the codes this CMap does not map itself.
    /// Broken syntax is skipped. Only too many entries throw <see cref="PdfLimitException"/>.
    /// </summary>
    public static CMap Parse(ReadOnlySpan<byte> data, DecodeLimits limits, CMap? parent = null, Func<string, CMap?>? useCMap = null)
    {
        var m = new CMap();
        if (parent is not null) m.Inherit(parent);
        var lexer = new PsLexer(data);
        var operands = new List<PsToken>();
        int steps = 0;
        while (true)
        {
            if ((++steps & 0xFFF) == 0) limits.Cancellation.ThrowIfCancellationRequested();
            var t = lexer.Next();
            if (t.Kind == PsKind.End) break;
            if (t.Kind != PsKind.Operator)
            {
                if (operands.Count > 64) operands.RemoveAt(0);
                operands.Add(t);
                continue;
            }
            switch (t.Text)
            {
                case "begincodespacerange": m.ReadCodespaces(ref lexer); break;
                case "begincidrange": m.ReadCidRanges(ref lexer, limits, m._cidRanges); break;
                case "begincidchar": m.ReadCidChars(ref lexer, limits, m._cidChars); break;
                case "beginbfrange": m.ReadTextRanges(ref lexer, limits); break;
                case "beginbfchar": m.ReadTextChars(ref lexer, limits); break;
                case "beginnotdefrange": m.ReadCidRanges(ref lexer, limits, m._notdefRanges); break;
                case "beginnotdefchar": m.ReadCidChars(ref lexer, limits, m._notdefChars); break;
                case "def":
                    if (operands.Count >= 2 && operands[^2].Kind == PsKind.Name)
                    {
                        var key = operands[^2].Text;
                        var value = operands[^1];
                        if (key == "WMode" && value.Kind == PsKind.Number) m.WMode = value.Number == 1 ? 1 : 0;
                        else if (key == "CMapName" && value.Kind == PsKind.Name) m.Name = value.Text;
                    }
                    break;
                case "usecmap":
                    if (operands.Count >= 1 && operands[^1].Kind == PsKind.Name
                        && (Predefined(operands[^1].Text) ?? useCMap?.Invoke(operands[^1].Text)) is { } used)
                        m.Inherit(used);
                    break;
            }
            operands.Clear();
        }
        m.SortRanges(); // sorted once here, so lookups never write and a shared CMap is safe across threads
        return m;
    }

    private void Inherit(CMap parent)
    {
        // The parent is kept whole and asked after this CMap, so a single code it maps never hides a range of
        // this CMap. It was sorted when it was parsed, so asking it never writes.
        _codespaces.AddRange(parent._codespaces);
        _parents.Insert(0, parent); // a later usecmap is asked first
        IsIdentity |= parent.IsIdentity;
        WMode = parent.WMode;
        _entries += parent._entries;
    }

    // ---- splitting strings into codes ----

    /// <summary>True when the CMap has its own codespace ranges.</summary>
    public bool HasCodespaces => _codespaces.Count > 0;

    /// <summary>Reads the next code. See the overload that says whether the code is valid.</summary>
    public uint ReadCode(ReadOnlySpan<byte> text, ref int position, out int length) =>
        ReadCode(text, ref position, out length, out _);

    /// <summary>
    /// Reads the next code. A code that matches no codespace range is invalid (9.7.6.3): its length is that of
    /// the range with the longest partial match, the one with the shortest codes among equal matches, and that
    /// of the shortest range when not even the first byte matches. So the reader always moves on.
    /// </summary>
    public uint ReadCode(ReadOnlySpan<byte> text, ref int position, out int length, out bool valid)
    {
        valid = true;
        int left = text.Length - position;
        if (left <= 0)
        {
            length = 0;
            return 0;
        }
        if (_codespaces.Count == 0)
        {
            length = 1;
            return text[position++];
        }
        uint code = 0;
        for (int n = 1; n <= 4 && n <= left; n++)
        {
            code = code << 8 | text[position + n - 1];
            foreach (var cs in _codespaces)
                if (cs.Length == n && Matches(cs, text.Slice(position, n)))
                {
                    position += n;
                    length = n;
                    return code;
                }
        }
        valid = false;
        int best = int.MaxValue, bestMatch = 0, shortest = int.MaxValue;
        foreach (var cs in _codespaces)
        {
            shortest = Math.Min(shortest, cs.Length);
            int k = 0;
            while (k < cs.Length && k < left && text[position + k] >= cs.Low[k] && text[position + k] <= cs.High[k]) k++;
            if (k > bestMatch || (k == bestMatch && k > 0 && cs.Length < best))
            {
                bestMatch = k;
                best = cs.Length;
            }
        }
        length = Math.Min(bestMatch > 0 ? best : shortest, left);
        code = 0;
        for (int i = 0; i < length; i++) code = code << 8 | text[position + i];
        position += length;
        return code;
    }

    private static bool Matches(Codespace cs, ReadOnlySpan<byte> bytes)
    {
        for (int i = 0; i < bytes.Length; i++)
            if (bytes[i] < cs.Low[i] || bytes[i] > cs.High[i]) return false;
        return true;
    }

    // ---- lookups ----

    /// <summary>The CID of a code, or null when the CMap does not map it.</summary>
    public int? Cid(uint code) => MappedCid(code) ?? (IsIdentity ? (int)(code & 0xFFFF) : null);

    private int? MappedCid(uint code)
    {
        if (_cidChars.TryGetValue(code, out int cid)) return cid;
        SortRanges();
        int i = FindRange(_cidRanges, code, r => r.Low);
        // Ranges can overlap in broken files: look back over the ones that start before the code.
        for (int j = i; j >= 0 && j > i - 8; j--)
            if (code >= _cidRanges[j].Low && code <= _cidRanges[j].High)
                return _cidRanges[j].Cid + (int)(code - _cidRanges[j].Low);
        foreach (var parent in _parents)
            if (parent.MappedCid(code) is int inherited) return inherited;
        return null;
    }

    /// <summary>
    /// The CID that notdefchar or notdefrange give a code, or null. It is used when the code has no mapping,
    /// is invalid, or maps to a CID without a glyph (9.7.6.3).
    /// </summary>
    public int? NotdefCid(uint code)
    {
        if (_notdefChars.TryGetValue(code, out int cid)) return cid;
        SortRanges();
        int i = FindRange(_notdefRanges, code, r => r.Low);
        for (int j = i; j >= 0 && j > i - 8; j--)
            if (code >= _notdefRanges[j].Low && code <= _notdefRanges[j].High)
                return _notdefRanges[j].Cid;
        foreach (var parent in _parents)
            if (parent.NotdefCid(code) is int inherited) return inherited;
        return null;
    }

    /// <summary>The Unicode text of a code, or null.</summary>
    public string? Text(uint code)
    {
        if (_textChars.TryGetValue(code, out var s)) return s;
        SortRanges();
        int i = FindRange(_textRanges, code, r => r.Low);
        for (int j = i; j >= 0 && j > i - 8; j--)
        {
            var r = _textRanges[j];
            if (code < r.Low || code > r.High) continue;
            int k = (int)(code - r.Low);
            if (r.Values is not null) return k < r.Values.Length ? r.Values[k] : null;
            return Utf16(r.Start!, k);
        }
        foreach (var parent in _parents)
            if (parent.Text(code) is { } inherited) return inherited;
        return null;
    }

    public bool HasText => _textChars.Count > 0 || _textRanges.Count > 0 || _parents.Any(p => p.HasText);

    /// <summary>
    /// Every code to CID mapping, single codes first, then the ranges one code at a time, then those of the
    /// CMaps it uses. A code can come more than once when ranges overlap or a used CMap maps it too.
    /// Meant for the small CMaps of Adobe's set, not for hostile streams.
    /// </summary>
    public IEnumerable<(uint Code, int Cid)> CidEntries()
    {
        foreach (var (code, cid) in _cidChars) yield return (code, cid);
        foreach (var r in _cidRanges)
            for (uint code = r.Low; ; code++)
            {
                yield return (code, r.Cid + (int)(code - r.Low));
                if (code >= r.High) break;
            }
        foreach (var parent in _parents)
            foreach (var entry in parent.CidEntries()) yield return entry;
    }

    private void SortRanges()
    {
        if (_sorted) return;
        // Stable sort by start so that later definitions stay after earlier ones with the same start.
        var cid = _cidRanges.Select((r, i) => (r, i)).OrderBy(x => x.r.Low).ThenBy(x => x.i).Select(x => x.r).ToList();
        _cidRanges.Clear();
        _cidRanges.AddRange(cid);
        var text = _textRanges.Select((r, i) => (r, i)).OrderBy(x => x.r.Low).ThenBy(x => x.i).Select(x => x.r).ToList();
        _textRanges.Clear();
        _textRanges.AddRange(text);
        var notdef = _notdefRanges.Select((r, i) => (r, i)).OrderBy(x => x.r.Low).ThenBy(x => x.i).Select(x => x.r).ToList();
        _notdefRanges.Clear();
        _notdefRanges.AddRange(notdef);
        _sorted = true;
    }

    /// <summary>Index of the last range whose start is not after the code, or -1.</summary>
    private static int FindRange<T>(List<T> ranges, uint code, Func<T, uint> low)
    {
        int lo = 0, hi = ranges.Count - 1, found = -1;
        while (lo <= hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (low(ranges[mid]) <= code)
            {
                found = mid;
                lo = mid + 1;
            }
            else hi = mid - 1;
        }
        return found;
    }

    // ---- parsing sections ----

    private static void SkipTo(ref PsLexer lexer, string end)
    {
        while (lexer.Next() is var t && t.Kind != PsKind.End)
            if (t.Kind == PsKind.Operator && t.Text == end) return;
    }

    private void Count(DecodeLimits limits)
    {
        if (++_entries > MaxEntries) throw new PdfLimitException("CMap has too many entries.");
        if ((_entries & 0xFFF) == 0) limits.Cancellation.ThrowIfCancellationRequested();
    }

    private void ReadCodespaces(ref PsLexer lexer)
    {
        while (true)
        {
            var a = lexer.Next();
            if (a.Kind != PsKind.HexString) return;   // endcodespacerange or garbage
            var b = lexer.Next();
            if (b.Kind != PsKind.HexString) return;
            if (a.Bytes!.Length is >= 1 and <= 4 && a.Bytes.Length == b.Bytes!.Length)
                _codespaces.Add(new Codespace(a.Bytes.Length, a.Bytes, b.Bytes));
        }
    }

    private void ReadCidRanges(ref PsLexer lexer, DecodeLimits limits, List<CidRange> ranges)
    {
        while (true)
        {
            var a = lexer.Next();
            if (a.Kind != PsKind.HexString) return;
            var b = lexer.Next();
            var c = lexer.Next();
            if (b.Kind != PsKind.HexString || c.Kind != PsKind.Number) return;
            Count(limits);
            uint low = ToCode(a.Bytes!), high = ToCode(b.Bytes!);
            if (high >= low && c.Number is >= 0 and <= int.MaxValue) ranges.Add(new CidRange(low, high, (int)c.Number));
            _sorted = false;
        }
    }

    private void ReadCidChars(ref PsLexer lexer, DecodeLimits limits, Dictionary<uint, int> chars)
    {
        while (true)
        {
            var a = lexer.Next();
            if (a.Kind != PsKind.HexString) return;
            var c = lexer.Next();
            if (c.Kind != PsKind.Number) return;
            Count(limits);
            if (c.Number is >= 0 and <= int.MaxValue) chars[ToCode(a.Bytes!)] = (int)c.Number;
        }
    }

    private void ReadTextRanges(ref PsLexer lexer, DecodeLimits limits)
    {
        while (true)
        {
            var a = lexer.Next();
            if (a.Kind != PsKind.HexString) return;
            var b = lexer.Next();
            if (b.Kind != PsKind.HexString) return;
            uint low = ToCode(a.Bytes!), high = ToCode(b.Bytes!);
            var d = lexer.Next();
            Count(limits);
            if (d.Kind == PsKind.HexString)
            {
                if (high >= low) _textRanges.Add(new TextRange(low, high, d.Bytes, null));
            }
            else if (d.Kind == PsKind.ArrayStart)
            {
                var values = new List<string>();
                while (lexer.Next() is var e && e.Kind is PsKind.HexString or PsKind.Name)
                {
                    Count(limits);
                    values.Add(e.Kind == PsKind.HexString ? Utf16(e.Bytes!, 0) : GlyphNames.ToUnicode(e.Text) ?? "");
                }
                if (high >= low) _textRanges.Add(new TextRange(low, high, null, [.. values]));
            }
            else if (d.Kind == PsKind.Name)
            {
                // A glyph name instead of a string, as some old files have.
                if (high >= low && GlyphNames.ToUnicode(d.Text) is { } s) _textRanges.Add(new TextRange(low, high, Encoding.BigEndianUnicode.GetBytes(s), null));
            }
            else return;
            _sorted = false;
        }
    }

    private void ReadTextChars(ref PsLexer lexer, DecodeLimits limits)
    {
        while (true)
        {
            var a = lexer.Next();
            if (a.Kind != PsKind.HexString) return;
            var d = lexer.Next();
            Count(limits);
            if (d.Kind == PsKind.HexString) _textChars[ToCode(a.Bytes!)] = Utf16(d.Bytes!, 0);
            else if (d.Kind == PsKind.Name) { if (GlyphNames.ToUnicode(d.Text) is { } s) _textChars[ToCode(a.Bytes!)] = s; }
            else return;
        }
    }

    private static uint ToCode(byte[] bytes)
    {
        uint code = 0;
        foreach (byte b in bytes.AsSpan(Math.Max(0, bytes.Length - 4))) code = code << 8 | b;
        return code;
    }

    /// <summary>
    /// UTF-16BE text with <paramref name="offset"/> added to its last code unit, as bfrange does.
    /// A single byte is read as one character.
    /// </summary>
    private static string Utf16(byte[] bytes, int offset)
    {
        if (bytes.Length == 0) return "";
        if (bytes.Length == 1) return ((char)(bytes[0] + offset)).ToString();
        var chars = new char[bytes.Length / 2];
        for (int i = 0; i < chars.Length; i++) chars[i] = (char)(bytes[2 * i] << 8 | bytes[2 * i + 1]);
        chars[^1] = (char)(chars[^1] + offset);
        return new string(chars);
    }
}
