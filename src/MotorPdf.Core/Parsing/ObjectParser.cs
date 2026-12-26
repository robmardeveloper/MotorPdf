namespace MotorPdf.Core.Parsing;

/// <summary>
/// Builds PDF objects from tokens. Nesting deeper than <see cref="DecodeLimits.MaxNestingDepth"/> throws
/// <see cref="PdfFormatException"/>, so a hostile file cannot overflow the stack.
/// </summary>
internal sealed class ObjectParser(Lexer lexer, int maxDepth)
{
    public Lexer Lexer { get; } = lexer;

    /// <summary>
    /// Reads one object. Returns null (and leaves the position before it) when the next token ends a structure
    /// instead of starting an object: end of data, "endobj", "stream", "obj", "]" or "&gt;&gt;" out of place.
    /// </summary>
    public PdfObject? ReadObject() => ReadObject(0);

    private PdfObject? ReadObject(int depth)
    {
        while (true)
        {
            var o = ReadOne(depth, out bool skipped);
            if (!skipped) return o;
        }
    }

    private PdfObject? ReadOne(int depth, out bool skipped)
    {
        skipped = false;
        int before = Lexer.Position;
        var t = Lexer.Next();
        switch (t.Kind)
        {
            case TokenKind.Eof:
                return null;
            case TokenKind.Integer:
                return ReadIntegerOrReference(t);
            case TokenKind.Real:
                return new PdfReal(t.Real);
            case TokenKind.Name:
                return PdfName.Get(t.Text!);
            case TokenKind.String:
                return new PdfString(t.Bytes!);
            case TokenKind.ArrayStart:
                return ReadArray(depth + 1);
            case TokenKind.DictStart:
                return ReadDictionary(depth + 1);
            case TokenKind.Keyword:
                switch (t.Text)
                {
                    case "true": return PdfBoolean.True;
                    case "false": return PdfBoolean.False;
                    case "null": return PdfNull.Instance;
                    case "endobj" or "stream" or "endstream" or "obj" or "xref" or "trailer" or "startxref":
                        Lexer.Position = before;
                        return null;
                    default:
                        // Junk inside an object: skip it, as other readers do (a loop, not recursion).
                        skipped = true;
                        return null;
                }
            default:
                // ] >> { } out of place: let the caller see them.
                Lexer.Position = before;
                return null;
        }
    }

    private PdfObject ReadIntegerOrReference(Token first)
    {
        // "N G R" is a reference. Look ahead two tokens without consuming them otherwise.
        int after = Lexer.Position;
        var second = Lexer.Next();
        if (second.Kind == TokenKind.Integer)
        {
            var third = Lexer.Next();
            if (third.IsKeyword("R") && first.Integer is >= 0 and <= int.MaxValue && second.Integer is >= 0 and <= int.MaxValue)
                return new PdfReference((int)first.Integer, (int)second.Integer);
        }
        Lexer.Position = after;
        return new PdfInteger(first.Integer);
    }

    private PdfArray ReadArray(int depth)
    {
        if (depth > maxDepth) throw new PdfFormatException("arrays or dictionaries nested too deep");
        var items = new List<PdfObject>();
        while (true)
        {
            var o = ReadObject(depth);
            if (o is not null) { items.Add(o); continue; }
            var t = Lexer.Peek();
            if (t.Kind == TokenKind.ArrayEnd) { Lexer.Next(); break; }
            if (t.Kind is TokenKind.DictEnd or TokenKind.BraceOpen or TokenKind.BraceClose) { Lexer.Next(); continue; } // stray, skip
            break; // end of data or a structural keyword: the array was not closed
        }
        return new PdfArray(items);
    }

    private PdfDictionary ReadDictionary(int depth)
    {
        if (depth > maxDepth) throw new PdfFormatException("arrays or dictionaries nested too deep");
        var entries = new Dictionary<PdfName, PdfObject>();
        while (true)
        {
            var t = Lexer.Peek();
            if (t.Kind == TokenKind.DictEnd) { Lexer.Next(); break; }
            if (t.Kind == TokenKind.Eof) break;
            if (t.Kind != TokenKind.Name)
            {
                if (t.Kind == TokenKind.Keyword && t.Text is "endobj" or "stream" or "endstream" or "obj" or "trailer" or "xref" or "startxref")
                    break; // unclosed dictionary
                // Not a key: skip it (a whole object if it is one, else the token), and only it. A name
                // with a space in it (/Arial,Unicode MS) leaves a stray word that must not take the next key.
                int before = Lexer.Position;
                ReadOne(depth, out _);
                if (Lexer.Position == before) Lexer.Next();
                continue;
            }
            Lexer.Next();
            var key = PdfName.Get(t.Text!);
            var value = ReadObject(depth);
            if (value is null)
            {
                // "/Key >>" or "/Key" at the end: the key has no value. A null value means the key is absent.
                continue;
            }
            if (value is not PdfNull) entries[key] = value;
        }
        return new PdfDictionary(entries);
    }
}
