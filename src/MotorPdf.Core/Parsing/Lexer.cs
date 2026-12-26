using System.Globalization;
using System.Text;

namespace MotorPdf.Core.Parsing;

internal enum TokenKind : byte
{
    Eof,
    Integer,
    Real,
    Name,
    String,
    ArrayStart,
    ArrayEnd,
    DictStart,
    DictEnd,
    BraceOpen,
    BraceClose,
    Keyword,
}

/// <summary>One token. <see cref="Text"/> holds the name or keyword, <see cref="Bytes"/> the string bytes.</summary>
internal readonly record struct Token(TokenKind Kind, int Start, long Integer = 0, double Real = 0, string? Text = null, byte[]? Bytes = null)
{
    public bool IsKeyword(string k) => Kind == TokenKind.Keyword && Text == k;
}

/// <summary>
/// Splits PDF bytes into tokens (ISO 32000-1, 7.2 and 7.3). It never throws on bad input:
/// unknown bytes become keywords and unterminated strings end at the end of the data.
/// </summary>
internal sealed class Lexer(ReadOnlyMemory<byte> data)
{
    private static readonly Encoding Latin1 = Encoding.Latin1;

    public ReadOnlyMemory<byte> Data { get; } = data;
    public int Position { get; set; }

    public static bool IsWhitespace(byte b) => b is 0 or 9 or 10 or 12 or 13 or 32;

    public static bool IsDelimiter(byte b) => b is (byte)'(' or (byte)')' or (byte)'<' or (byte)'>' or (byte)'[' or (byte)']'
        or (byte)'{' or (byte)'}' or (byte)'/' or (byte)'%';

    public static bool IsRegular(byte b) => !IsWhitespace(b) && !IsDelimiter(b);

    /// <summary>Skips whitespace and comments.</summary>
    public void SkipWhitespace()
    {
        var s = Data.Span;
        int p = Position;
        while (p < s.Length)
        {
            byte b = s[p];
            if (IsWhitespace(b)) { p++; continue; }
            if (b == '%')
            {
                while (p < s.Length && s[p] != '\n' && s[p] != '\r') p++;
                continue;
            }
            break;
        }
        Position = p;
    }

    public Token Peek()
    {
        int p = Position;
        var t = Next();
        Position = p;
        return t;
    }

    public Token Next()
    {
        SkipWhitespace();
        var s = Data.Span;
        int start = Position;
        if (start >= s.Length) return new Token(TokenKind.Eof, start);
        byte b = s[start];
        switch (b)
        {
            case (byte)'[': Position++; return new Token(TokenKind.ArrayStart, start);
            case (byte)']': Position++; return new Token(TokenKind.ArrayEnd, start);
            case (byte)'{': Position++; return new Token(TokenKind.BraceOpen, start);
            case (byte)'}': Position++; return new Token(TokenKind.BraceClose, start);
            case (byte)'/': return ReadName(start);
            case (byte)'(': return ReadLiteralString(start);
            case (byte)'<':
                if (start + 1 < s.Length && s[start + 1] == '<') { Position += 2; return new Token(TokenKind.DictStart, start); }
                return ReadHexString(start);
            case (byte)'>':
                if (start + 1 < s.Length && s[start + 1] == '>') { Position += 2; return new Token(TokenKind.DictEnd, start); }
                Position++;
                return new Token(TokenKind.Keyword, start, Text: ">");
            case (byte)')':
                Position++;
                return new Token(TokenKind.Keyword, start, Text: ")");
        }
        if (b is (byte)'+' or (byte)'-' or (byte)'.' || (b >= '0' && b <= '9')) return ReadNumber(start);

        int end = start;
        while (end < s.Length && IsRegular(s[end])) end++;
        Position = end;
        return new Token(TokenKind.Keyword, start, Text: Latin1.GetString(s[start..end]));
    }

    private Token ReadNumber(int start)
    {
        var s = Data.Span;
        int end = start;
        while (end < s.Length && s[end] is (byte)'+' or (byte)'-' or (byte)'.' or >= (byte)'0' and <= (byte)'9') end++;
        // A number glued to letters ("12abc") is a keyword for the content parser, as in other readers.
        if (end < s.Length && IsRegular(s[end]))
        {
            int k = end;
            while (k < s.Length && IsRegular(s[k])) k++;
            Position = k;
            return new Token(TokenKind.Keyword, start, Text: Latin1.GetString(s[start..k]));
        }
        Position = end;
        return ParseNumber(s[start..end], start);
    }

    /// <summary>
    /// Tolerant number parsing: "--5" or "+-5" read as -5, "5-" as 5, "1.2.3" as 1.2, a lone "-" or "." as 0
    /// (what Acrobat and most readers do). Integers too large for a long become reals.
    /// </summary>
    internal static Token ParseNumber(ReadOnlySpan<byte> text, int start)
    {
        int i = 0;
        bool negative = false;
        while (i < text.Length && text[i] is (byte)'+' or (byte)'-') { if (text[i] == '-') negative = true; i++; }

        int digitsStart = i;
        while (i < text.Length && text[i] is >= (byte)'0' and <= (byte)'9') i++;
        int intEnd = i;
        bool hasDot = i < text.Length && text[i] == '.';
        if (!hasDot)
        {
            if (intEnd == digitsStart) return new Token(TokenKind.Integer, start, Integer: 0);
            var digits = text[digitsStart..intEnd];
            if (long.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out long v))
                return new Token(TokenKind.Integer, start, Integer: negative ? -v : v);
            double big = double.Parse(Encoding.ASCII.GetString(digits), CultureInfo.InvariantCulture);
            return new Token(TokenKind.Real, start, Real: negative ? -big : big);
        }
        i++;
        while (i < text.Length && text[i] is >= (byte)'0' and <= (byte)'9') i++;
        var num = text[digitsStart..i];
        double value = 0;
        if (num.Length > 1 || (num.Length == 1 && num[0] != '.'))
            double.TryParse(Encoding.ASCII.GetString(num), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value);
        return new Token(TokenKind.Real, start, Real: negative ? -value : value);
    }

    private Token ReadName(int start)
    {
        var s = Data.Span;
        int p = start + 1;
        int end = p;
        bool hasEscape = false;
        while (end < s.Length && IsRegular(s[end])) { if (s[end] == '#') hasEscape = true; end++; }
        Position = end;
        if (!hasEscape) return new Token(TokenKind.Name, start, Text: Latin1.GetString(s[p..end]));

        // #xx escapes. A '#' not followed by two hex digits is kept as is.
        var buffer = new byte[end - p];
        int n = 0;
        for (int i = p; i < end; i++)
        {
            if (s[i] == '#' && i + 2 < end && HexValue(s[i + 1]) >= 0 && HexValue(s[i + 2]) >= 0)
            {
                buffer[n++] = (byte)(HexValue(s[i + 1]) * 16 + HexValue(s[i + 2]));
                i += 2;
            }
            else buffer[n++] = s[i];
        }
        return new Token(TokenKind.Name, start, Text: Latin1.GetString(buffer, 0, n));
    }

    public static int HexValue(byte b) => b switch
    {
        >= (byte)'0' and <= (byte)'9' => b - '0',
        >= (byte)'a' and <= (byte)'f' => b - 'a' + 10,
        >= (byte)'A' and <= (byte)'F' => b - 'A' + 10,
        _ => -1,
    };

    private Token ReadLiteralString(int start)
    {
        var s = Data.Span;
        int p = start + 1;
        var output = new List<byte>(Math.Min(64, s.Length - p));
        int depth = 1;
        while (p < s.Length)
        {
            byte b = s[p++];
            if (b == '(') { depth++; output.Add(b); continue; }
            if (b == ')')
            {
                if (--depth == 0) break;
                output.Add(b);
                continue;
            }
            if (b == '\r')
            {
                // An end of line inside a string is always a single LF.
                if (p < s.Length && s[p] == '\n') p++;
                output.Add((byte)'\n');
                continue;
            }
            if (b != '\\') { output.Add(b); continue; }
            if (p >= s.Length) break;
            byte e = s[p++];
            switch (e)
            {
                case (byte)'n': output.Add((byte)'\n'); break;
                case (byte)'r': output.Add((byte)'\r'); break;
                case (byte)'t': output.Add((byte)'\t'); break;
                case (byte)'b': output.Add((byte)'\b'); break;
                case (byte)'f': output.Add((byte)'\f'); break;
                case (byte)'\r': if (p < s.Length && s[p] == '\n') p++; break;
                case (byte)'\n': break;
                case >= (byte)'0' and <= (byte)'7':
                {
                    int v = e - '0';
                    for (int k = 0; k < 2 && p < s.Length && s[p] is >= (byte)'0' and <= (byte)'7'; k++) v = v * 8 + (s[p++] - '0');
                    output.Add((byte)v);
                    break;
                }
                default: output.Add(e); break; // \( \) \\ and unknown escapes: the backslash is dropped
            }
        }
        Position = p;
        return new Token(TokenKind.String, start, Bytes: [.. output]);
    }

    private Token ReadHexString(int start)
    {
        var s = Data.Span;
        int p = start + 1;
        var output = new List<byte>();
        int high = -1;
        while (p < s.Length)
        {
            byte b = s[p++];
            if (b == '>') break;
            int v = HexValue(b);
            if (v < 0) continue; // whitespace and stray bytes are ignored
            if (high < 0) high = v;
            else { output.Add((byte)(high * 16 + v)); high = -1; }
        }
        if (high >= 0) output.Add((byte)(high * 16)); // odd count: the last digit is followed by 0
        Position = p;
        return new Token(TokenKind.String, start, Bytes: [.. output]);
    }
}
