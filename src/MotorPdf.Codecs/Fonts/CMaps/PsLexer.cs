using System.Globalization;
using System.Text;

namespace MotorPdf.Codecs.Fonts.CMaps;

internal enum PsKind { End, Number, Name, HexString, LiteralString, Operator, ArrayStart, ArrayEnd, DictStart, DictEnd }

internal readonly record struct PsToken(PsKind Kind, string Text = "", byte[]? Bytes = null, double Number = 0);

/// <summary>
/// A small tokenizer for the PostScript subset used by CMaps and Type 1 font headers.
/// It never throws: unknown bytes are skipped and an unterminated string ends at the end of the data.
/// </summary>
internal ref struct PsLexer(ReadOnlySpan<byte> data)
{
    private readonly ReadOnlySpan<byte> _data = data;
    public int Position;

    public PsToken Next()
    {
        while (true)
        {
            SkipSpace();
            if (Position >= _data.Length) return new PsToken(PsKind.End);
            byte b = _data[Position];
            switch (b)
            {
                case (byte)'%':
                    while (Position < _data.Length && _data[Position] is not ((byte)'\r' or (byte)'\n')) Position++;
                    continue;
                case (byte)'/':
                    Position++;
                    return new PsToken(PsKind.Name, ReadRegular());
                case (byte)'[':
                    Position++;
                    return new PsToken(PsKind.ArrayStart);
                case (byte)']':
                    Position++;
                    return new PsToken(PsKind.ArrayEnd);
                case (byte)'{' or (byte)'}':
                    Position++;
                    return new PsToken(PsKind.Operator, b == '{' ? "{" : "}");
                case (byte)'<':
                    if (Position + 1 < _data.Length && _data[Position + 1] == '<')
                    {
                        Position += 2;
                        return new PsToken(PsKind.DictStart);
                    }
                    Position++;
                    return new PsToken(PsKind.HexString, Bytes: ReadHex());
                case (byte)'>':
                    Position += Position + 1 < _data.Length && _data[Position + 1] == '>' ? 2 : 1;
                    return new PsToken(PsKind.DictEnd);
                case (byte)'(':
                    Position++;
                    return new PsToken(PsKind.LiteralString, Bytes: ReadLiteral());
                case (byte)')':
                    Position++;
                    continue;
            }
            string word = ReadRegular();
            if (word.Length == 0)
            {
                Position++;
                continue;
            }
            if (TryNumber(word, out double number)) return new PsToken(PsKind.Number, word, Number: number);
            return new PsToken(PsKind.Operator, word);
        }
    }

    public static bool IsSpace(byte b) => b is 0 or 9 or 10 or 12 or 13 or 32;

    private static bool IsDelimiter(byte b) => b is (byte)'(' or (byte)')' or (byte)'<' or (byte)'>' or (byte)'[' or (byte)']'
        or (byte)'{' or (byte)'}' or (byte)'/' or (byte)'%';

    private void SkipSpace()
    {
        while (Position < _data.Length && IsSpace(_data[Position])) Position++;
    }

    private string ReadRegular()
    {
        int start = Position;
        while (Position < _data.Length && !IsSpace(_data[Position]) && !IsDelimiter(_data[Position])) Position++;
        return Encoding.Latin1.GetString(_data[start..Position]);
    }

    private byte[] ReadHex()
    {
        var bytes = new List<byte>();
        int high = -1;
        while (Position < _data.Length)
        {
            byte c = _data[Position++];
            if (c == '>') break;
            int v = HexValue(c);
            if (v < 0) continue;
            if (high < 0) high = v;
            else
            {
                bytes.Add((byte)(high << 4 | v));
                high = -1;
            }
        }
        if (high >= 0) bytes.Add((byte)(high << 4));
        return [.. bytes];
    }

    private byte[] ReadLiteral()
    {
        var bytes = new List<byte>();
        int depth = 1;
        while (Position < _data.Length)
        {
            byte c = _data[Position++];
            if (c == '(') depth++;
            else if (c == ')' && --depth == 0) break;
            else if (c == '\\' && Position < _data.Length)
            {
                byte e = _data[Position++];
                switch (e)
                {
                    case (byte)'n': bytes.Add(10); continue;
                    case (byte)'r': bytes.Add(13); continue;
                    case (byte)'t': bytes.Add(9); continue;
                    case (byte)'b': bytes.Add(8); continue;
                    case (byte)'f': bytes.Add(12); continue;
                    case (byte)'\r':
                        if (Position < _data.Length && _data[Position] == '\n') Position++;
                        continue;
                    case (byte)'\n': continue;
                }
                if (e is >= (byte)'0' and <= (byte)'7')
                {
                    int v = e - '0';
                    for (int i = 0; i < 2 && Position < _data.Length && _data[Position] is >= (byte)'0' and <= (byte)'7'; i++)
                        v = v * 8 + (_data[Position++] - '0');
                    bytes.Add((byte)v);
                    continue;
                }
                bytes.Add(e);
                continue;
            }
            bytes.Add(c);
        }
        return [.. bytes];
    }

    private static int HexValue(byte c) => c switch
    {
        >= (byte)'0' and <= (byte)'9' => c - '0',
        >= (byte)'a' and <= (byte)'f' => c - 'a' + 10,
        >= (byte)'A' and <= (byte)'F' => c - 'A' + 10,
        _ => -1,
    };

    private static bool TryNumber(string word, out double value)
    {
        value = 0;
        char first = word[0];
        if (!(char.IsAsciiDigit(first) || first is '-' or '+' or '.')) return false;
        int hash = word.IndexOf('#');
        if (hash > 0)
        {
            // radix number such as 16#FF
            if (!int.TryParse(word.AsSpan(0, hash), NumberStyles.None, CultureInfo.InvariantCulture, out int radix) || radix is < 2 or > 36)
                return false;
            long v = 0;
            foreach (char c in word.AsSpan(hash + 1))
            {
                int d = char.IsAsciiDigit(c) ? c - '0' : char.IsAsciiLetter(c) ? char.ToLowerInvariant(c) - 'a' + 10 : 99;
                if (d >= radix) return false;
                v = v * radix + d;
                if (v > int.MaxValue) return false;
            }
            value = v;
            return true;
        }
        return double.TryParse(word, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);
    }
}
