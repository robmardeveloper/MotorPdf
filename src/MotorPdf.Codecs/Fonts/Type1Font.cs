using System.Text;

namespace MotorPdf.Codecs.Fonts;

/// <summary>
/// Reads a Type 1 font program (FontFile, Adobe Type 1 Font Format): plain or in PFB segments, with the
/// encrypted part in binary or in hex. The clear part gives FontName, FontMatrix and the built-in Encoding.
/// The eexec part gives lenIV, Subrs and CharStrings. The PostScript is not run: the parser looks for the
/// usual patterns ("dup i n RD ...", "/name n RD ..."), which is what every font generator writes.
/// Glyph 0 is always .notdef. Outlines come from <see cref="Type1Charstring"/>.
/// </summary>
internal sealed class Type1Font
{
    public const int MaxGlyphs = 65_536;
    public const int MaxSubrs = 65_536;
    private const ushort EexecKey = 55665, CharstringKey = 4330;

    private readonly List<ReadOnlyMemory<byte>> _charStrings = [];
    private readonly List<string> _names = [];
    private readonly Dictionary<string, int> _byName = new(StringComparer.Ordinal);
    private readonly ReadOnlyMemory<byte>[] _subrs = [];
    private readonly string?[]? _encoding; // null: StandardEncoding
    private readonly DecodeLimits _limits;

    public string? Name { get; private set; }
    public Matrix FontMatrix { get; private set; } = new(0.001, 0, 0, 0.001, 0, 0);
    public int NumGlyphs => _charStrings.Count;

    private Type1Font(ReadOnlyMemory<byte> program, DecodeLimits limits)
    {
        _limits = limits;
        var (clear, encrypted) = Split(program.Span);

        _encoding = ReadClearPart(clear);

        // A font with no eexec part keeps everything in the clear.
        byte[] privatePart = encrypted is null ? clear : Decrypt(encrypted, EexecKey, 4);
        int lenIV = 4;
        var rawGlyphs = new List<(string Name, ReadOnlyMemory<byte> Data)>();
        ReadPrivatePart(privatePart, ref lenIV, ref _subrs, rawGlyphs);

        if (rawGlyphs.Count == 0) throw new PdfFormatException("Type 1 font has no CharStrings.");
        for (int k = 0; k < _subrs.Length; k++) _subrs[k] = Decrypt(_subrs[k].Span, CharstringKey, lenIV);

        // .notdef first, so that glyph 0 means "missing" as in the other formats. The first of a repeated name wins.
        int notdef = rawGlyphs.FindIndex(g => g.Name == ".notdef");
        Add(".notdef", notdef >= 0 ? rawGlyphs[notdef].Data : ReadOnlyMemory<byte>.Empty, encrypted: notdef >= 0, lenIV);
        foreach (var (name, data) in rawGlyphs)
            if (!_byName.ContainsKey(name)) Add(name, data, encrypted: true, lenIV);
    }

    private void Add(string name, ReadOnlyMemory<byte> data, bool encrypted, int lenIV)
    {
        _byName[name] = _charStrings.Count;
        _names.Add(name);
        _charStrings.Add(encrypted ? Decrypt(data.Span, CharstringKey, lenIV) : data);
    }

    public static Type1Font Parse(ReadOnlyMemory<byte> program, DecodeLimits limits) => new(program, limits);

    /// <summary>A Type 1 program starts with a PFB segment marker or with the "%!" of its PostScript header.</summary>
    public static bool LooksLikeType1(ReadOnlySpan<byte> s) =>
        (s.Length >= 2 && s[0] == 0x80 && s[1] == 1) || (s.Length >= 2 && s[0] == '%' && s[1] == '!');

    public string? GlyphName(int glyphId) => glyphId >= 0 && glyphId < _names.Count ? _names[glyphId] : null;

    /// <summary>Glyph for a name, 0 when the font has no such glyph.</summary>
    public int GlyphIdForName(string name) => _byName.TryGetValue(name, out int g) ? g : 0;

    private int[]? _builtInEncoding;

    /// <summary>The font's own encoding: glyph per code, 0 when the code has none.</summary>
    public int[] BuiltInEncoding => _builtInEncoding ??= BuildEncoding();

    private int[] BuildEncoding()
    {
        var names = _encoding ?? Encodings.Standard;
        var glyphs = new int[256];
        for (int c = 0; c < 256; c++) glyphs[c] = names[c] is { } n ? GlyphIdForName(n) : 0;
        return glyphs;
    }

    /// <summary>Writes the outline in 1/1000 em. Returns false and writes nothing for a missing or damaged glyph.</summary>
    public bool WriteOutline(int glyphId, IPathSink sink)
    {
        if (glyphId < 0 || glyphId >= NumGlyphs) return false;
        var path = new PdfPath();
        try
        {
            Run(glyphId, path);
        }
        catch (PdfFormatException)
        {
            return false;
        }
        if (path.IsEmpty) return false;
        path.WriteTo(sink, ToThousand);
        return true;
    }

    /// <summary>Advance width in 1/1000 em, from hsbw or sbw.</summary>
    public double? GetAdvance(int glyphId)
    {
        if (glyphId < 0 || glyphId >= NumGlyphs) return null;
        try
        {
            return Run(glyphId, null) * ToThousand.A;
        }
        catch (PdfFormatException)
        {
            return null;
        }
    }

    private Matrix ToThousand => Matrix.Multiply(FontMatrix, new Matrix(1000, 0, 0, 1000, 0, 0));

    private double Run(int glyphId, IPathSink? sink, bool allowSeac = true)
    {
        var interpreter = new Type1Charstring(_subrs, _limits);
        double width = interpreter.Run(_charStrings[glyphId], sink);

        // seac: the base glyph where it is, the accent moved. Components that are themselves seac are not followed.
        if (interpreter.Seac is { } seac && allowSeac && sink is not null)
        {
            int baseGlyph = StandardCodeToGlyph(seac.BaseCode), accentGlyph = StandardCodeToGlyph(seac.AccentCode);
            if (baseGlyph > 0) Run(baseGlyph, sink, allowSeac: false);
            if (accentGlyph > 0)
                Run(accentGlyph, new TransformSink(sink, new Matrix(1, 0, 0, 1, seac.Adx, seac.Ady)), allowSeac: false);
        }
        return width;
    }

    private int StandardCodeToGlyph(int code) =>
        code is >= 0 and < 256 && Encodings.Standard[code] is { } name ? GlyphIdForName(name) : 0;

    // ---------------- the file ----------------

    /// <summary>
    /// Splits the program into the clear part and the encrypted part (still encrypted, hex already decoded).
    /// The encrypted part is null when there is no eexec.
    /// </summary>
    private static (byte[] Clear, byte[]? Encrypted) Split(ReadOnlySpan<byte> s)
    {
        if (s.Length >= 2 && s[0] == 0x80 && s[1] == 1) return SplitPfb(s);

        int eexec = s.IndexOf("eexec"u8);
        if (eexec < 0) return (s.ToArray(), null);
        var clear = s[..eexec].ToArray();
        int p = eexec + 5;
        // One whitespace ends the eexec line (CR LF counts as one). The binary part may start with any byte after it.
        if (p < s.Length && s[p] == '\r') p++;
        if (p < s.Length && (s[p] == '\n' || s[p] == ' ' || s[p] == '\t')) p++;
        return (clear, HexOrBinary(s[p..]));
    }

    private static (byte[] Clear, byte[]? Encrypted) SplitPfb(ReadOnlySpan<byte> s)
    {
        // Segments: 0x80, type (1 text, 2 binary, 3 end), little-endian length. The text before the first binary
        // segment is the clear part. The binary segments are the encrypted part. The text after it (the zeros
        // and cleartomark) is not needed.
        var clear = new List<byte>();
        var binary = new List<byte>();
        int p = 0;
        while (p + 6 <= s.Length && s[p] == 0x80)
        {
            int type = s[p + 1];
            if (type == 3) break;
            uint length = (uint)(s[p + 2] | (s[p + 3] << 8) | (s[p + 4] << 16) | (s[p + 5] << 24));
            p += 6;
            int take = (int)Math.Min(length, s.Length - p);
            var segment = s.Slice(p, take);
            if (type == 2) binary.AddRange(segment);
            else if (type == 1 && binary.Count == 0) clear.AddRange(segment);
            p += take;
        }
        if (binary.Count > 0) return ([.. clear], [.. binary]);
        // Only text segments: a plain font inside a PFB wrapper.
        return Split(clear.ToArray());
    }

    /// <summary>Hex when the first four characters after the whitespace are hex digits, else binary (Type 1 spec 7.2).</summary>
    private static byte[] HexOrBinary(ReadOnlySpan<byte> s)
    {
        int p = 0;
        while (p < s.Length && IsWhite(s[p])) p++;
        bool hex = p + 4 <= s.Length;
        for (int k = 0; hex && k < 4; k++) hex = HexValue(s[p + k]) >= 0;
        if (!hex) return s.ToArray();

        var bytes = new byte[(s.Length - p) / 2 + 1];
        int count = 0, high = -1;
        for (; p < s.Length; p++)
        {
            int v = HexValue(s[p]);
            if (v < 0)
            {
                if (IsWhite(s[p])) continue;
                break; // the end of the hex data
            }
            if (high < 0) high = v;
            else { bytes[count++] = (byte)(high << 4 | v); high = -1; }
        }
        return bytes.AsSpan(0, count).ToArray();
    }

    private static int HexValue(byte b) => b switch
    {
        >= (byte)'0' and <= (byte)'9' => b - '0',
        >= (byte)'a' and <= (byte)'f' => b - 'a' + 10,
        >= (byte)'A' and <= (byte)'F' => b - 'A' + 10,
        _ => -1,
    };

    private static bool IsWhite(byte b) => b is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or (byte)'\f' or 0;

    /// <summary>eexec and charstring decryption (Type 1 spec 7.1): r = (c + r) * 52845 + 22719, dropping the first bytes.</summary>
    internal static byte[] Decrypt(ReadOnlySpan<byte> data, ushort key, int skip)
    {
        if (skip < 0) return data.ToArray(); // lenIV -1: charstrings not encrypted
        if (data.Length <= skip) return [];
        var plain = new byte[data.Length - skip];
        ushort r = key;
        for (int k = 0; k < data.Length; k++)
        {
            byte c = data[k];
            if (k >= skip) plain[k - skip] = (byte)(c ^ (r >> 8));
            r = (ushort)((c + r) * 52845 + 22719);
        }
        return plain;
    }

    // ---------------- the PostScript ----------------

    /// <summary>FontName, FontMatrix and the Encoding. Returns null for StandardEncoding (or no encoding).</summary>
    private string?[]? ReadClearPart(byte[] clear)
    {
        string?[]? encoding = null;
        var lex = new Lexer(clear);
        while (lex.Next() != Tok.End)
        {
            if (lex.Kind != Tok.Name) continue;
            switch (lex.Text)
            {
                case "FontName":
                    if (lex.Next() == Tok.Name) Name = lex.Text;
                    break;
                case "FontMatrix":
                    if (ReadMatrix(lex) is { } m) FontMatrix = m;
                    break;
                case "Encoding":
                    if (lex.Next() == Tok.Word && lex.Text == "StandardEncoding") break;
                    encoding = ReadEncodingEntries(lex);
                    break;
            }
        }
        return encoding;
    }

    private static Matrix? ReadMatrix(Lexer lex)
    {
        if (lex.Next() != Tok.Other || lex.Text is not ("[" or "{")) return null;
        Span<double> v = stackalloc double[6];
        for (int k = 0; k < 6; k++)
        {
            if (lex.Next() != Tok.Number || !double.IsFinite(lex.Number)) return null;
            v[k] = lex.Number;
        }
        var m = new Matrix(v[0], v[1], v[2], v[3], v[4], v[5]);
        return m.TryInvert(out _) ? m : null;
    }

    /// <summary>"dup code /name put" until "def". The PostScript around it (array, the .notdef loop) is skipped.</summary>
    private static string?[] ReadEncodingEntries(Lexer lex)
    {
        var names = new string?[256];
        do
        {
            if (lex.Kind == Tok.Word && lex.Text == "def") break;
            if (lex.Kind != Tok.Word || lex.Text != "dup") continue;
            if (lex.Next() != Tok.Number) continue;
            double code = lex.Number;
            if (lex.Next() != Tok.Name) continue;
            if (code is >= 0 and <= 255 && code == Math.Floor(code)) names[(int)code] = lex.Text;
        }
        while (lex.Next() != Tok.End);
        return names;
    }

    private enum Mode { None, Subrs, CharStrings }

    /// <summary>lenIV, the Subrs ("dup i n RD bytes NP") and the CharStrings ("/name n RD bytes ND"), still encrypted.</summary>
    private void ReadPrivatePart(byte[] data, ref int lenIV, ref ReadOnlyMemory<byte>[] subrs, List<(string, ReadOnlyMemory<byte>)> glyphs)
    {
        var lex = new Lexer(data);
        var mode = Mode.None;
        bool subrsRead = false, charStringsRead = false, storeSubrs = false, storeGlyphs = false;
        int tokens = 0;
        // An entry cut short ends on a token that was read to check it, like the /CharStrings in "dup /CharStrings":
        // that token is looked at again instead of being lost.
        bool again = false;
        while (again ? lex.Kind != Tok.End : lex.Next() != Tok.End)
        {
            again = false;
            if ((++tokens & 4095) == 0) _limits.Cancellation.ThrowIfCancellationRequested();

            if (lex.Kind == Tok.Name)
            {
                switch (lex.Text)
                {
                    case "lenIV":
                        if (lex.Next() != Tok.Number) again = true;
                        else if (lex.Number is >= -1 and <= 64) lenIV = (int)lex.Number;
                        continue;
                    // Only the first Subrs and CharStrings are kept, as FreeType does: some fonts (Courier Oblique
                    // from Adobe, for one) carry a second set, used when the base font is already loaded. Its
                    // entries are still read, so that their bytes are skipped.
                    case "Subrs":
                        storeSubrs = !subrsRead;
                        subrsRead = true;
                        if (lex.Next() != Tok.Number) again = true;
                        else if (lex.Number is >= 0 && storeSubrs) subrs = new ReadOnlyMemory<byte>[(int)Math.Min(lex.Number, MaxSubrs)];
                        mode = Mode.Subrs;
                        continue;
                    case "CharStrings":
                        storeGlyphs = !charStringsRead;
                        charStringsRead = true;
                        mode = Mode.CharStrings;
                        continue;
                }
                if (mode != Mode.CharStrings) continue;

                // /name n RD <n bytes>
                string name = lex.Text;
                if (lex.Next() != Tok.Number || lex.ReadBinary() is not { } bytes) { again = true; continue; }
                if (storeGlyphs && glyphs.Count < MaxGlyphs) glyphs.Add((name, bytes));
                continue;
            }

            if (lex.Kind != Tok.Word) continue;
            if (mode == Mode.CharStrings && lex.Text == "end") { mode = Mode.None; continue; }
            if (mode != Mode.Subrs || lex.Text != "dup") continue;

            // dup i n RD <n bytes>
            if (lex.Next() != Tok.Number) { again = true; continue; }
            double index = lex.Number;
            if (lex.Next() != Tok.Number || lex.ReadBinary() is not { } subr) { again = true; continue; }
            if (storeSubrs && index >= 0 && index < subrs.Length && index == Math.Floor(index)) subrs[(int)index] = subr;
        }
    }

    private enum Tok { End, Name, Number, Word, Other }

    /// <summary>A small PostScript tokenizer: names, numbers, words, and the rest as "Other".</summary>
    private sealed class Lexer(byte[] data)
    {
        private const int MaxText = 256;
        private int _pos;

        public Tok Kind { get; private set; }
        public string Text { get; private set; } = "";
        public double Number { get; private set; }

        /// <summary>The bytes after "n RD" or "n -|", read as soon as the word is seen, wherever it is.</summary>
        public ReadOnlyMemory<byte>? Binary { get; private set; }

        public Tok Next()
        {
            bool afterNumber = Kind == Tok.Number;
            double count = Number;
            Text = "";
            Binary = null;
            while (_pos < data.Length)
            {
                byte b = data[_pos];
                if (IsWhite(b)) { _pos++; continue; }
                if (b == '%') { while (_pos < data.Length && data[_pos] is not ((byte)'\r' or (byte)'\n')) _pos++; continue; }
                break;
            }
            if (_pos >= data.Length) return Kind = Tok.End;

            byte c = data[_pos];
            switch (c)
            {
                case (byte)'/':
                    _pos++;
                    Text = Regular();
                    return Kind = Tok.Name;
                case (byte)'(':
                    SkipString();
                    return Kind = Tok.Other;
                case (byte)'<' or (byte)'>':
                    _pos++;
                    if (_pos < data.Length && data[_pos] == c) _pos++;          // << or >>
                    else if (c == '<') while (_pos < data.Length && data[_pos++] != '>') { } // hex string
                    return Kind = Tok.Other;
                case (byte)'[' or (byte)']' or (byte)'{' or (byte)'}':
                    _pos++;
                    Text = ((char)c).ToString();
                    return Kind = Tok.Other;
            }

            int start = _pos;
            string word = Regular();
            if (_pos == start) { _pos++; return Kind = Tok.Other; } // a stray ')' or similar
            if (TryNumber(word, out double v)) { Number = v; return Kind = Tok.Number; }
            Text = word;
            if (afterNumber && word is "RD" or "-|") Binary = Take(count);
            return Kind = Tok.Word;
        }

        /// <summary>
        /// After "n": the word RD or -|, one space and n bytes. Null when the next token is something else, as in
        /// the PostScript "dup 3 -1 roll", which looks like a Subrs entry. Other names for RD are not followed
        /// (FreeType does not follow them either).
        /// </summary>
        public ReadOnlyMemory<byte>? ReadBinary() => Next() == Tok.Word ? Binary : null;

        /// <summary>One space, then n bytes. Null (and the position at the end) when the data ends first.</summary>
        private ReadOnlyMemory<byte>? Take(double length)
        {
            int start = _pos + 1;
            if (length < 0 || length != Math.Floor(length) || length > data.Length - start)
            {
                _pos = data.Length;
                return null;
            }
            int n = (int)length;
            _pos = start + n;
            return data.AsMemory(start, n);
        }

        private string Regular()
        {
            int start = _pos;
            while (_pos < data.Length && !IsWhite(data[_pos]) && data[_pos] is not ((byte)'/' or (byte)'(' or (byte)')'
                       or (byte)'<' or (byte)'>' or (byte)'[' or (byte)']' or (byte)'{' or (byte)'}' or (byte)'%'))
                _pos++;
            int length = _pos - start;
            return length is > 0 and <= MaxText ? Encoding.Latin1.GetString(data, start, length) : "";
        }

        private void SkipString()
        {
            int depth = 0;
            while (_pos < data.Length)
            {
                byte b = data[_pos++];
                if (b == '\\') _pos++;
                else if (b == '(') depth++;
                else if (b == ')' && --depth == 0) return;
            }
        }

        private static bool TryNumber(string s, out double v)
        {
            v = 0;
            if (s.Length == 0) return false;
            int hash = s.IndexOf('#'); // radix numbers: 16#FF
            if (hash > 0)
            {
                if (!int.TryParse(s.AsSpan(0, hash), System.Globalization.NumberStyles.None, null, out int radix) || radix is < 2 or > 36) return false;
                long value = 0;
                foreach (char ch in s.AsSpan(hash + 1))
                {
                    int d = char.IsAsciiDigit(ch) ? ch - '0' : char.IsAsciiLetter(ch) ? char.ToLowerInvariant(ch) - 'a' + 10 : 99;
                    if (d >= radix || value > int.MaxValue) return false;
                    value = value * radix + d;
                }
                v = value;
                return hash + 1 < s.Length;
            }
            char first = s[0];
            if (!(char.IsAsciiDigit(first) || first is '-' or '+' or '.')) return false;
            return double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v)
                && double.IsFinite(v);
        }
    }
}
