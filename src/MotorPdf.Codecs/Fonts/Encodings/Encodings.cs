namespace MotorPdf.Codecs.Fonts;

internal static partial class Encodings
{
    /// <summary>The table for a /BaseEncoding or /Encoding name, or null for an unknown name.</summary>
    public static string?[]? ByName(string? name) => name switch
    {
        "StandardEncoding" => Standard,
        "WinAnsiEncoding" => WinAnsi,
        "MacRomanEncoding" => MacRoman,
        "MacExpertEncoding" => MacExpert,
        _ => null,
    };

    /// <summary>
    /// Decodes a PDF text string: UTF-16BE or UTF-8 with their byte order marks, else PDFDocEncoding.
    /// </summary>
    public static string DecodeTextString(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            return System.Text.Encoding.BigEndianUnicode.GetString(bytes[2..(2 + (bytes.Length - 2) / 2 * 2)]);
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return System.Text.Encoding.UTF8.GetString(bytes[3..]);
        var chars = new char[bytes.Length];
        int n = 0;
        foreach (byte b in bytes)
        {
            ushort u = PdfDocToUnicode[b];
            if (u != 0) chars[n++] = (char)u;
        }
        return new string(chars, 0, n);
    }
}
