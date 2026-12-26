using MotorPdf.Core.Parsing;

namespace MotorPdf.Core.Content;

/// <summary>
/// Reads a content stream as a sequence of operators, each with the operands written before it
/// (ISO 32000-1, 7.8.2). It never throws on bad input: stray tokens are skipped and an operator with
/// unusable operands is left for the interpreter to ignore. Arrays or dictionaries nested deeper than the limit
/// end the stream there: what came before is kept.
/// Inline images (BI ... ID data EI) come out as one "BI" operator whose only operand is the image as a stream.
/// </summary>
internal sealed class ContentParser
{
    /// <summary>More operands than any operator takes: junk. The oldest ones are dropped.</summary>
    private const int MaxOperands = 4096;

    private readonly Lexer _lexer;
    private readonly ObjectParser _objects;
    private bool _ended;

    public ContentParser(ReadOnlyMemory<byte> data, int maxDepth)
    {
        _lexer = new Lexer(data);
        _objects = new ObjectParser(_lexer, maxDepth);
    }

    public List<PdfObject> Operands { get; } = [];

    /// <summary>Reads the next operator and its operands. False at the end of the data.</summary>
    public bool Next(out string op)
    {
        Operands.Clear();
        op = "";
        if (_ended) return false;
        while (true)
        {
            int before = _lexer.Position;
            var t = _lexer.Next();
            switch (t.Kind)
            {
                case TokenKind.Eof:
                    return false;
                case TokenKind.Integer:
                    Add(new PdfInteger(t.Integer));
                    break;
                case TokenKind.Real:
                    Add(new PdfReal(t.Real));
                    break;
                case TokenKind.Name:
                    Add(PdfName.Get(t.Text!));
                    break;
                case TokenKind.String:
                    Add(new PdfString(t.Bytes!));
                    break;
                case TokenKind.ArrayStart:
                case TokenKind.DictStart:
                    _lexer.Position = before;
                    PdfObject? composite;
                    try
                    {
                        composite = _objects.ReadObject();
                    }
                    catch (PdfFormatException)
                    {
                        // nested deeper than the limit: the rest of the stream cannot be trusted
                        _ended = true;
                        Operands.Clear();
                        return false;
                    }
                    if (composite is not null) Add(composite);
                    else _lexer.Next(); // cannot happen for [ and <<, but never loop on the same byte
                    break;
                case TokenKind.Keyword:
                    switch (t.Text)
                    {
                        case "true": Add(PdfBoolean.True); break;
                        case "false": Add(PdfBoolean.False); break;
                        case "null": Add(PdfNull.Instance); break;
                        case "BI":
                            Operands.Clear();
                            Operands.Add(ReadInlineImage());
                            op = "BI";
                            return true;
                        default:
                            op = t.Text!;
                            return true;
                    }
                    break;
                default:
                    break; // ] >> { } out of place: skip
            }
        }
    }

    private void Add(PdfObject o)
    {
        if (Operands.Count >= MaxOperands) Operands.RemoveRange(0, MaxOperands / 2);
        Operands.Add(o);
    }

    // ---------------------------------------------------------------- inline images

    private PdfStream ReadInlineImage()
    {
        var entries = new Dictionary<PdfName, PdfObject>();
        while (true)
        {
            var t = _lexer.Peek();
            if (t.Kind == TokenKind.Eof) break;
            if (t.IsKeyword("ID")) { _lexer.Next(); break; }
            if (t.IsKeyword("EI")) { _lexer.Next(); return new PdfStream(new PdfDictionary(Expand(entries)), ReadOnlyMemory<byte>.Empty); }
            if (t.Kind != TokenKind.Name)
            {
                if (_objects.ReadObject() is null) _lexer.Next();
                continue;
            }
            _lexer.Next();
            var key = PdfName.Get(t.Text!);
            var after = _lexer.Peek();
            if (after.IsKeyword("ID") || after.IsKeyword("EI")) continue; // key without value
            var value = _objects.ReadObject();
            if (value is null) { _lexer.Next(); continue; }
            if (value is not PdfNull) entries[key] = value;
        }

        var dictionary = new PdfDictionary(Expand(entries));
        var data = _lexer.Data;
        var s = data.Span;
        int start = _lexer.Position;
        // One whitespace byte separates ID from the data (two for CR LF, which some writers use).
        if (start < s.Length && s[start] == '\r' && start + 1 < s.Length && s[start + 1] == '\n') start += 2;
        else if (start < s.Length && Lexer.IsWhitespace(s[start])) start++;

        int end = FindInlineImageEnd(s, start, dictionary);
        int length = Math.Max(0, end - start);
        // Skip "EI".
        int resume = end;
        while (resume < s.Length && Lexer.IsWhitespace(s[resume])) resume++;
        if (resume + 1 < s.Length && s[resume] == 'E' && s[resume + 1] == 'I') resume += 2;
        _lexer.Position = Math.Min(resume, s.Length);
        return new PdfStream(dictionary, data.Slice(start, length));
    }

    /// <summary>
    /// Where the data ends. Without filters the size is known from the dictionary, and "EI" must follow it.
    /// Otherwise (or if that check fails) the first "EI" with whitespace before and whitespace or the end after it.
    /// </summary>
    private static int FindInlineImageEnd(ReadOnlySpan<byte> s, int start, PdfDictionary d)
    {
        if (d.GetRaw("Filter") is null && ExpectedLength(d) is long expected && expected >= 0 && start + expected <= s.Length)
        {
            int p = start + (int)expected;
            int q = p;
            while (q < s.Length && Lexer.IsWhitespace(s[q])) q++;
            if (q + 1 < s.Length && s[q] == 'E' && s[q + 1] == 'I' && (q + 2 == s.Length || !Lexer.IsRegular(s[q + 2])))
                return p;
        }
        for (int i = start; i + 1 < s.Length; i++)
        {
            if (s[i] != 'E' || s[i + 1] != 'I') continue;
            bool before = i == start || Lexer.IsWhitespace(s[i - 1]);
            bool after = i + 2 == s.Length || Lexer.IsWhitespace(s[i + 2]);
            if (before && after) return i > start && Lexer.IsWhitespace(s[i - 1]) ? i - 1 : i;
        }
        return s.Length;
    }

    private static long? ExpectedLength(PdfDictionary d)
    {
        if (d.GetRaw("Width") is not PdfInteger { Value: > 0 and <= 1 << 20 } w) return null;
        if (d.GetRaw("Height") is not PdfInteger { Value: > 0 and <= 1 << 20 } h) return null;
        bool mask = d.GetRaw("ImageMask") is PdfBoolean { Value: true };
        long bpc = mask ? 1 : d.GetRaw("BitsPerComponent") is PdfInteger { Value: 1 or 2 or 4 or 8 or 16 } b ? b.Value : 0;
        if (bpc == 0) return null;
        int comps = mask ? 1 : d.GetRaw("ColorSpace") switch
        {
            PdfName { Value: "DeviceGray" or "CalGray" } => 1,
            PdfName { Value: "DeviceRGB" or "CalRGB" } => 3,
            PdfName { Value: "DeviceCMYK" } => 4,
            PdfArray { Count: > 0 } a when a[0] is PdfName { Value: "Indexed" } => 1,
            _ => 0,
        };
        if (comps == 0) return null;
        return h.Value * ((w.Value * comps * bpc + 7) / 8);
    }

    /// <summary>Inline image abbreviations (ISO 32000-1, tables 93 and 94) turned into the full names.</summary>
    private static Dictionary<PdfName, PdfObject> Expand(Dictionary<PdfName, PdfObject> entries)
    {
        var result = new Dictionary<PdfName, PdfObject>(entries.Count);
        foreach (var (k, v) in entries)
        {
            string key = k.Value switch
            {
                "BPC" => "BitsPerComponent",
                "CS" => "ColorSpace",
                "D" => "Decode",
                "DP" => "DecodeParms",
                "F" => "Filter",
                "H" => "Height",
                "IM" => "ImageMask",
                "I" => "Interpolate",
                "W" => "Width",
                "L" => "Length",
                _ => k.Value,
            };
            var value = key switch
            {
                "ColorSpace" => ExpandColorSpace(v),
                "Filter" => ExpandFilters(v),
                _ => v,
            };
            result[PdfName.Get(key)] = value;
        }
        return result;
    }

    private static PdfObject ExpandColorSpace(PdfObject v) => v switch
    {
        PdfName n => PdfName.Get(ExpandColorName(n.Value)),
        PdfArray { Count: > 0 } a => new PdfArray(a.Items.Select((item, i) => i <= 1 && item is PdfName n ? PdfName.Get(ExpandColorName(n.Value)) : item).ToList()),
        _ => v,
    };

    private static string ExpandColorName(string name) => name switch
    {
        "G" => "DeviceGray",
        "RGB" => "DeviceRGB",
        "CMYK" => "DeviceCMYK",
        "I" => "Indexed",
        _ => name,
    };

    private static PdfObject ExpandFilters(PdfObject v) => v switch
    {
        PdfName n => PdfName.Get(PdfFile.ExpandFilterName(n.Value)),
        PdfArray a => new PdfArray(a.Items.Select(item => item is PdfName n ? PdfName.Get(PdfFile.ExpandFilterName(n.Value)) : item).ToList()),
        _ => v,
    };
}
