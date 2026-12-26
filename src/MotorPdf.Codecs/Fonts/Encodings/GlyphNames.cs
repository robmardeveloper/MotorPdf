using System.Globalization;
using System.Text;

namespace MotorPdf.Codecs.Fonts;

/// <summary>
/// Maps glyph names to Unicode text following the Adobe Glyph List specification:
/// the part before the first period is split at underscores and each component is looked up
/// in the Adobe Glyph List or read as uniXXXX[XXXX...] or uXXXX[XX].
/// </summary>
internal static partial class GlyphNames
{
    /// <summary>
    /// The Unicode text of a glyph name, or null when no component of the name maps to anything.
    /// Hexadecimal digits are accepted in either case, because broken files often use lowercase.
    /// </summary>
    public static string? ToUnicode(string? name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        int dot = name.IndexOf('.');
        ReadOnlySpan<char> baseName = dot >= 0 ? name.AsSpan(0, dot) : name.AsSpan();
        if (baseName.IsEmpty) return null;

        StringBuilder? text = null;
        foreach (Range part in baseName.Split('_'))
        {
            ReadOnlySpan<char> component = baseName[part];
            if (component.IsEmpty) continue;
            text ??= new StringBuilder();
            AppendComponent(component, text);
        }
        return text is { Length: > 0 } ? text.ToString() : null;
    }

    /// <summary>The Adobe Glyph List entry for a name, without the uni and u forms.</summary>
    public static string? FromList(ReadOnlySpan<char> name)
    {
        int lo = 0, hi = AglNames.Length - 1;
        while (lo <= hi)
        {
            int mid = lo + (hi - lo) / 2;
            int c = name.CompareTo(AglNames[mid], StringComparison.Ordinal);
            if (c == 0) return AglValues[mid];
            if (c < 0) hi = mid - 1; else lo = mid + 1;
        }
        return null;
    }

    private static void AppendComponent(ReadOnlySpan<char> component, StringBuilder text)
    {
        if (FromList(component) is { } listed)
        {
            text.Append(listed);
            return;
        }

        // uni followed by one or more groups of four hex digits, each a BMP value outside the surrogates.
        if (component.Length >= 7 && component.StartsWith("uni", StringComparison.Ordinal) && (component.Length - 3) % 4 == 0)
        {
            ReadOnlySpan<char> hex = component[3..];
            int start = text.Length;
            bool ok = true;
            for (int i = 0; i < hex.Length && ok; i += 4)
            {
                ok = TryHex(hex.Slice(i, 4), out int value) && !IsSurrogate(value);
                if (ok) text.Append((char)value);
            }
            if (ok) return;
            text.Length = start;
        }

        // u followed by four to six hex digits, a scalar value up to U+10FFFF outside the surrogates.
        if (component.Length is >= 5 and <= 7 && component[0] == 'u'
            && TryHex(component[1..], out int scalar) && scalar <= 0x10FFFF && !IsSurrogate(scalar))
        {
            text.Append(char.ConvertFromUtf32(scalar));
        }
    }

    private static bool TryHex(ReadOnlySpan<char> digits, out int value)
    {
        value = 0;
        foreach (char c in digits)
            if (!char.IsAsciiHexDigit(c)) return false;
        return int.TryParse(digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value);
    }

    private static bool IsSurrogate(int value) => value is >= 0xD800 and <= 0xDFFF;
}
