using System.Globalization;
using System.Text;

namespace MotorPdf.Core;

internal static partial class AppearanceBuilder
{
    /// <summary>
    /// The style of a piece of rich text. Family is the CSS family list, or null for DA's font. Colour is the fill
    /// colour as content operators. Rise is the shift of the baseline in points, up when positive. Align is the
    /// paragraph alignment a block or the body asked for (0 left, 1 centre, 2 right), or null when none did.
    /// </summary>
    internal readonly record struct RichStyle(string? Family, bool Bold, bool Italic, double Size, string Colour,
        double Rise, bool Underline, bool Strike, int? Align);

    /// <summary>A piece of text in one style. A run whose text is "\n" is a line break (br).</summary>
    internal sealed record RichRun(string Text, RichStyle Style);

    /// <summary>A paragraph: its runs, and the style it was opened with, which gives an empty line its height.</summary>
    internal sealed class RichParagraph(RichStyle style)
    {
        public RichStyle Style { get; } = style;
        public List<RichRun> Runs { get; } = [];
    }

    /// <summary>
    /// Rich text strings (12.7.3.4): XHTML with a few CSS properties, read by a small reader of our own. Markup that is
    /// not well formed (a tag left open, tags closed in the wrong order, a bad tag or attribute) gives null, and the
    /// caller falls back to the plain text. Elements: p and div start a paragraph, br breaks the line, b and i make
    /// the text bold or italic, body, span and any other element only carry a style. Entities: the five of XML,
    /// numeric ones, and &amp;nbsp; as a space that does not break. Other named entities stay as text.
    /// </summary>
    internal static class RichText
    {
        public const int MaxDepth = 64, MaxElements = 10_000;

        /// <summary>The paragraphs of <paramref name="xml"/>, or null when it is not well formed or goes over a limit.</summary>
        public static List<RichParagraph>? Parse(string xml, RichStyle style, int maxText) =>
            new Reader(xml, style, maxText).Read();

        /// <summary>True when the text has something to show: a character that is not white space.</summary>
        public static bool HasText(List<RichParagraph> paragraphs) =>
            paragraphs.Exists(p => p.Runs.Exists(r => r.Text != "\n" && r.Text.Trim().Length > 0));

        /// <summary>
        /// The family of a BaseFont: without its subset prefix (ABCDEF+) and the part after - or , that names the
        /// weight and style. "ABCDEF+Arial-BoldMT" gives "Arial".
        /// </summary>
        public static string FamilyOf(string baseFont)
        {
            string name = WithoutSubset(baseFont);
            int cut = name.IndexOfAny(['-', ',']);
            return cut < 0 ? name : name[..cut];
        }

        /// <summary>
        /// True when a BaseFont is this family in this weight and style. Names are compared without the subset prefix,
        /// spaces, case and the PS and MT endings of PostScript names, so "Times New Roman" is TimesNewRomanPSMT.
        /// The weight and style are read from the part after - or ,: Bold, Italic or Oblique.
        /// </summary>
        public static bool SameFont(string baseFont, string family, bool bold, bool italic)
        {
            string name = WithoutSubset(baseFont).Replace(" ", "").ToLowerInvariant();
            int cut = name.IndexOfAny(['-', ',']);
            string words = cut < 0 ? "" : name[(cut + 1)..];
            bool isBold = words.Contains("bold") || words.Contains("black") || words.Contains("heavy");
            bool isItalic = words.Contains("italic") || words.Contains("oblique");
            return isBold == bold && isItalic == italic
                && Plain(cut < 0 ? name : name[..cut]) == Plain(family.Replace(" ", "").ToLowerInvariant());
        }

        private static string WithoutSubset(string name) =>
            name.Length > 7 && name[6] == '+' && name.AsSpan(0, 6).ContainsAnyExceptInRange('A', 'Z') is false ? name[7..] : name;

        private static string Plain(string family)
        {
            foreach (var ending in (ReadOnlySpan<string>)["psmt", "mt", "ps"])
                if (family.Length > ending.Length && family.EndsWith(ending, StringComparison.Ordinal)) return family[..^ending.Length];
            return family;
        }

        private sealed class Reader(string s, RichStyle baseStyle, int maxText)
        {
            private readonly List<RichParagraph> _paragraphs = [];
            private readonly List<(string Name, RichStyle Style)> _open = [];
            private readonly StringBuilder _pending = new();
            private RichParagraph? _current;
            private bool _skipSpace = true;
            private int _elements, _text;

            private RichStyle Style => _open.Count > 0 ? _open[^1].Style : baseStyle;

            public List<RichParagraph>? Read()
            {
                int i = 0;
                while (i < s.Length)
                {
                    char c = s[i];
                    if (c == '<')
                    {
                        Flush();
                        i = Markup(i);
                        if (i < 0) return null;
                    }
                    else if (c == '&') i = Entity(s, i, _pending);
                    else
                    {
                        _pending.Append(c);
                        i++;
                    }
                }
                Flush();
                return _open.Count == 0 ? _paragraphs : null;
            }

            /// <summary>Reads the markup at <paramref name="i"/> and returns where it ends, or -1 when it is broken.</summary>
            private int Markup(int i)
            {
                if (At(i, "<!--")) return After(s.IndexOf("-->", i + 4, StringComparison.Ordinal), 3);
                if (At(i, "<![CDATA["))
                {
                    int end = s.IndexOf("]]>", i + 9, StringComparison.Ordinal);
                    if (end < 0) return -1;
                    _pending.Append(s, i + 9, end - i - 9);
                    Flush();
                    return end + 3;
                }
                if (At(i, "<?")) return After(s.IndexOf("?>", i + 2, StringComparison.Ordinal), 2);
                if (At(i, "<!"))
                {
                    // A DOCTYPE, maybe with its own declarations between [ and ].
                    int close = s.IndexOf('>', i + 2), open = s.IndexOf('[', i + 2);
                    if (open >= 0 && (close < 0 || open < close))
                    {
                        int end = s.IndexOf(']', open);
                        close = end < 0 ? -1 : s.IndexOf('>', end);
                    }
                    return After(close, 1);
                }
                if (At(i, "</"))
                {
                    int p = Name(i + 2, out string name);
                    if (p < 0) return -1;
                    p = SkipSpace(p);
                    if (p >= s.Length || s[p] != '>') return -1;
                    if (_open.Count == 0 || !string.Equals(_open[^1].Name, name, StringComparison.OrdinalIgnoreCase)) return -1;
                    _open.RemoveAt(_open.Count - 1);
                    if (Local(name) is "p" or "div") EndParagraph();
                    return p + 1;
                }
                return StartTag(i);
            }

            private int StartTag(int i)
            {
                int p = Name(i + 1, out string name);
                if (p < 0) return -1;
                string? css = null;
                while (true)
                {
                    int q = SkipSpace(p);
                    if (q >= s.Length) return -1;
                    if (s[q] == '>') { p = q + 1; break; }
                    if (At(q, "/>")) return Open(name, css, closed: true) ? q + 2 : -1;
                    // An attribute needs space before it, a name, = and a quoted value with no < in it.
                    if (q == p) return -1;
                    q = Name(q, out string attribute);
                    if (q < 0) return -1;
                    q = SkipSpace(q);
                    if (q >= s.Length || s[q] != '=') return -1;
                    q = SkipSpace(q + 1);
                    if (q >= s.Length || s[q] is not ('"' or '\'')) return -1;
                    int end = s.IndexOf(s[q], q + 1);
                    if (end < 0 || s.IndexOf('<', q + 1, end - q - 1) >= 0) return -1;
                    if (Local(attribute) == "style") css = Decode(s.AsSpan(q + 1, end - q - 1));
                    p = end + 1;
                }
                if (!Open(name, css, closed: false)) return -1;
                return p;
            }

            /// <summary>Opens an element. False when it goes over the depth or the number of elements.</summary>
            private bool Open(string name, string? css, bool closed)
            {
                if (++_elements > MaxElements || _open.Count >= MaxDepth) return false;
                string local = Local(name);
                var parent = Style;
                var style = local switch
                {
                    "b" => parent with { Bold = true },
                    "i" => parent with { Italic = true },
                    _ => parent,
                };
                if (css is not null) style = Css.Apply(style, css);
                bool block = local is "p" or "div";
                // Alignment belongs to blocks: an inline element keeps the one of its block.
                if (!block && local != "body") style = style with { Align = parent.Align };
                if (block)
                {
                    EndParagraph();
                    _current = new RichParagraph(style);
                    _paragraphs.Add(_current);
                }
                else if (local == "br") Break(style);
                if (closed)
                {
                    if (block) EndParagraph();
                }
                else _open.Add((name, style));
                return true;
            }

            private void Break(RichStyle style)
            {
                Paragraph(style).Runs.Add(new RichRun("\n", style));
                _skipSpace = true;
            }

            private void EndParagraph()
            {
                _current = null;
                _skipSpace = true;
            }

            private RichParagraph Paragraph(RichStyle style)
            {
                if (_current is null)
                {
                    _current = new RichParagraph(style);
                    _paragraphs.Add(_current);
                }
                return _current;
            }

            /// <summary>
            /// Adds the text read so far in the current style. White space runs become one space, and none is kept at
            /// the start of a line, as in HTML. The text stops at the limit.
            /// </summary>
            private void Flush()
            {
                if (_pending.Length == 0) return;
                var text = new StringBuilder();
                foreach (char c in _pending.ToString())
                {
                    if (_text >= maxText) break;
                    if (c is ' ' or '\t' or '\r' or '\n')
                    {
                        if (_skipSpace) continue;
                        text.Append(' ');
                        _skipSpace = true;
                    }
                    else
                    {
                        text.Append(c);
                        _skipSpace = false;
                    }
                    _text++;
                }
                _pending.Clear();
                if (text.Length > 0) Paragraph(Style).Runs.Add(new RichRun(text.ToString(), Style));
            }

            private bool At(int i, string what) => string.CompareOrdinal(s, i, what, 0, what.Length) == 0;

            private static int After(int found, int length) => found < 0 ? -1 : found + length;

            private int SkipSpace(int i)
            {
                while (i < s.Length && s[i] is ' ' or '\t' or '\r' or '\n') i++;
                return i;
            }

            /// <summary>Reads an XML name at <paramref name="i"/>; -1 when there is none.</summary>
            private int Name(int i, out string name)
            {
                int start = i;
                if (i < s.Length && (char.IsLetter(s[i]) || s[i] is '_' or ':'))
                    while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] is '_' or ':' or '-' or '.')) i++;
                name = s[start..i];
                return i > start ? i : -1;
            }

            /// <summary>The name without its namespace prefix, in lower case.</summary>
            private static string Local(string name) => name[(name.LastIndexOf(':') + 1)..].ToLowerInvariant();

            private static string Decode(ReadOnlySpan<char> value)
            {
                var sb = new StringBuilder(value.Length);
                string v = value.ToString();
                for (int i = 0; i < v.Length;)
                {
                    if (v[i] == '&') i = Entity(v, i, sb);
                    else sb.Append(v[i++]);
                }
                return sb.ToString();
            }

            /// <summary>
            /// Reads the entity at <paramref name="i"/> into <paramref name="sb"/> and returns where it ends. One we do
            /// not know, or a lone &amp;, is kept as it is.
            /// </summary>
            private static int Entity(string s, int i, StringBuilder sb)
            {
                int end = s.IndexOf(';', i + 1);
                if (end > i + 1 && end - i <= 32)
                {
                    string name = s[(i + 1)..end];
                    string? value = name switch
                    {
                        "amp" => "&",
                        "lt" => "<",
                        "gt" => ">",
                        "quot" => "\"",
                        "apos" => "'",
                        "nbsp" => " ",
                        _ when name.StartsWith("#x", StringComparison.OrdinalIgnoreCase) => Character(name[2..], NumberStyles.AllowHexSpecifier),
                        _ when name.StartsWith('#') => Character(name[1..], NumberStyles.None),
                        _ => null,
                    };
                    if (value is not null)
                    {
                        sb.Append(value);
                        return end + 1;
                    }
                }
                sb.Append('&');
                return i + 1;
            }

            private static string? Character(string digits, NumberStyles style) =>
                digits.Length > 0 && int.TryParse(digits, style, CultureInfo.InvariantCulture, out int code)
                && code is > 0 and <= 0x10FFFF and not (>= 0xD800 and <= 0xDFFF)
                    ? char.ConvertFromUtf32(code) : null;
        }
    }

    /// <summary>
    /// The CSS properties rich text reads (12.7.3.4, table 226 of PDF 2.0): font and its parts, color, text-align,
    /// vertical-align and text-decoration. Sizes are in points, with pt or no unit. Anything else is skipped.
    /// </summary>
    internal static class Css
    {
        public static RichStyle Apply(RichStyle style, string css)
        {
            foreach (var declaration in css.Split(';'))
            {
                int colon = declaration.IndexOf(':');
                if (colon < 0) continue;
                string property = declaration[..colon].Trim().ToLowerInvariant();
                string value = declaration[(colon + 1)..].Trim();
                string lower = value.ToLowerInvariant();
                switch (property)
                {
                    case "font-family":
                        if (value.Length > 0) style = style with { Family = value };
                        break;
                    case "font-size":
                        if (Points(value) is double size && size > 0) style = style with { Size = Math.Min(size, 1000) };
                        break;
                    case "font-weight":
                        if (Weight(lower) is bool bold) style = style with { Bold = bold };
                        break;
                    case "font-style":
                        if (lower is "italic" or "oblique") style = style with { Italic = true };
                        else if (lower is "normal") style = style with { Italic = false };
                        break;
                    case "color":
                        if (DefaultStyle.ColourOf(value) is { } colour) style = style with { Colour = colour };
                        break;
                    case "text-align":
                        int? align = lower switch { "left" or "start" or "justify" => 0, "center" => 1, "right" or "end" => 2, _ => null };
                        if (align is not null) style = style with { Align = align };
                        break;
                    case "vertical-align":
                        if (lower == "baseline") break;
                        if (Points(value, signed: true) is double rise) style = style with { Rise = Math.Clamp(style.Rise + rise, -1000, 1000) };
                        break;
                    case "text-decoration":
                        if (lower.Contains("underline")) style = style with { Underline = true };
                        if (lower.Contains("line-through")) style = style with { Strike = true };
                        break;
                    case "font":
                        style = Font(style, value);
                        break;
                }
            }
            return style;
        }

        /// <summary>
        /// The font shorthand: style and weight words, a size (maybe with /line-height), then the family list. The
        /// style and weight it does not name go back to normal. Acrobat also writes the family first
        /// ("Helvetica,sans-serif 12.0pt"), so the size is looked for anywhere.
        /// </summary>
        private static RichStyle Font(RichStyle style, string value)
        {
            bool bold = false, italic = false;
            double? size = null;
            var rest = new List<string>();
            foreach (var word in value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                string lower = word.ToLowerInvariant();
                if (lower is "italic" or "oblique") italic = true;
                else if (Weight(lower) is bool b) bold |= b;
                else if (lower is "normal") { }
                else if (size is null && Points(word.Split('/')[0]) is double s && s > 0) size = s;
                else rest.Add(word);
            }
            style = style with { Bold = bold, Italic = italic };
            if (size is double sz) style = style with { Size = Math.Min(sz, 1000) };
            if (rest.Count > 0) style = style with { Family = string.Join(' ', rest) };
            return style;
        }

        /// <summary>True for a bold weight (bold, bolder, 600 to 900), false for a light or normal one, else null.</summary>
        private static bool? Weight(string lower) => lower switch
        {
            "bold" or "bolder" or "600" or "700" or "800" or "900" => true,
            "normal" or "lighter" or "100" or "200" or "300" or "400" or "500" => false,
            _ => null,
        };

        /// <summary>A length in points, with pt or no unit. Other units are not read.</summary>
        public static double? Points(string value, bool signed = false)
        {
            string v = value.Trim().ToLowerInvariant();
            if (v.EndsWith("pt")) v = v[..^2];
            var styles = signed ? NumberStyles.Float : NumberStyles.Float & ~NumberStyles.AllowLeadingSign;
            return double.TryParse(v, styles, CultureInfo.InvariantCulture, out double n) && double.IsFinite(n) ? n : null;
        }
    }
}
