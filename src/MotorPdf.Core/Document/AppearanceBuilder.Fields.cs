using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using MotorPdf.Core.Content;

namespace MotorPdf.Core;

// Appearances of form fields with variable text: text fields, combo boxes and list boxes (ISO 32000-1, 12.7.3.3,
// 12.7.4.3 and 12.7.4.4). A field without a usable /AP gets a new one. With NeedAppearances in the AcroForm, the
// /AP the file brings is kept and only its marked content /Tx BMC ... EMC is written again, as 12.7.3.3 says, so
// borders and backgrounds drawn by the program that made the file stay as they were.
internal static partial class AppearanceBuilder
{
    // Field flags (tables 226, 228 and 230), counted from bit 1.
    private const long FlagMultiline = 1L << 12, FlagPassword = 1L << 13, FlagCombo = 1L << 17, FlagComb = 1L << 24,
        FlagRichText = 1L << 25;

    /// <summary>How far up the /Parent chain inheritable entries are looked for.</summary>
    private const int MaxParents = 32;

    /// <summary>Characters of a value, lines of a text field and options of a list. Past this the rest is not drawn.</summary>
    private const int MaxText = 20_000, MaxLines = 1_000, MaxOptions = 10_000;

    // Sizes the standard leaves to the viewer (own decisions, see COBERTURA).
    private const double Padding = 2, LineFactor = 1.15, AutoMaximum = 12, AutoMinimum = 4, ListSize = 12;
    private const double AscentFactor = 0.8, CentreFactor = 0.3;

    /// <summary>The colour behind a selected option of a list box: the one Acrobat uses, as pdf.js does.</summary>
    private const string SelectedColour = "0.6 0.7569 0.8549 rg";

    private static readonly Regex TxStart = new(@"/Tx\s*BMC", RegexOptions.CultureInvariant);
    private static readonly Regex TextObject = new(@"(?<![A-Za-z0-9])BT(?![A-Za-z0-9])", RegexOptions.CultureInvariant);
    private static readonly Regex MarkedContent = new(@"(?<![A-Za-z0-9])(BMC|BDC|EMC)(?![A-Za-z0-9])", RegexOptions.CultureInvariant);

    /// <summary>A Helvetica for fields whose DA names a font that DR does not have. Shared: nobody changes it.</summary>
    private static readonly PdfDictionary FallbackFont = new(new Dictionary<PdfName, PdfObject>
    {
        [PdfName.Get("Type")] = PdfName.Get("Font"),
        [PdfName.Get("Subtype")] = PdfName.Get("Type1"),
        [PdfName.Get("BaseFont")] = PdfName.Get("Helvetica"),
        [PdfName.Get("Encoding")] = PdfName.Get("WinAnsiEncoding"),
    });

    /// <summary>True for the widget of a text field or a choice field, whose look comes from its value.</summary>
    public static bool IsVariableTextField(PdfFile file, PdfDictionary annot) =>
        annot.GetName(file, "Subtype") == "Widget" && Inherited(file, annot, "FT") is PdfName { Value: "Tx" or "Ch" };

    /// <summary>
    /// True for the widget of a comb text field: MaxLen cells with one character in each, so the gaps between them are
    /// not spaces (table 228: Comb counts only with MaxLen and without Multiline, Password and FileSelect).
    /// </summary>
    public static bool IsCombField(PdfFile file, PdfDictionary annot)
    {
        const long FlagFileSelect = 1L << 20;
        if (annot.GetName(file, "Subtype") != "Widget" || Inherited(file, annot, "FT") is not PdfName { Value: "Tx" }) return false;
        long flags = Inherited(file, annot, "Ff") is { } f && file.Resolve(f) is PdfInteger i ? i.Value : 0;
        return (flags & FlagComb) != 0 && (flags & (FlagMultiline | FlagPassword | FlagFileSelect)) == 0
            && Inherited(file, annot, "MaxLen") is { } m && file.Resolve(m) is PdfInteger { Value: > 0 };
    }

    /// <summary>NeedAppearances in the interactive form dictionary (table 218).</summary>
    public static bool NeedAppearances(PdfFile file) =>
        file.Root?.GetDictionary(file, "AcroForm") is { } form && form.GetBoolean(file, "NeedAppearances", false);

    /// <summary>
    /// The appearance of a text or choice field. <paramref name="existing"/> is the /AP the file brings, if any: its
    /// /Tx section is replaced and the rest is kept. Null when there is nothing to draw with.
    /// </summary>
    public static PdfStream? BuildField(RenderContext ctx, PdfFile file, PdfDictionary annot, Rect rect, PdfStream? existing)
    {
        var acroForm = file.Root?.GetDictionary(file, "AcroForm");
        var dr = acroForm?.GetDictionary(file, "DR");

        // The box to lay out in: the existing form's BBox, or (0, 0, width, height) for a new one (12.7.3.3), turned by MK /R.
        byte[]? oldContent = null;
        int rotation = Rotation(file, annot);
        Rect box = RotatedBox(rect, rotation);
        if (existing is not null)
        {
            if (PdfPage.ReadBox(file, existing.Dictionary.GetRaw("BBox")) is not { } b) existing = null;
            else
            {
                box = b;
                try { oldContent = file.DecodeStream(existing); }
                catch (Exception ex) when (ContentInterpreter.IsRecoverable(ex)) { existing = null; }
            }
            // Text drawn outside a /Tx section cannot be told apart from the frame, so the old look would show under
            // the new text: then the whole appearance is made again, as PDFium and Acrobat do.
            if (oldContent is not null && !TxStart.IsMatch(Encoding.Latin1.GetString(oldContent))
                && TextObject.IsMatch(Encoding.Latin1.GetString(oldContent)))
                existing = null;
            if (existing is null) { oldContent = null; box = RotatedBox(rect, rotation); }
        }
        if (box.Width <= 0 || box.Height <= 0) return null;

        // Resources: the existing ones win over DR when both have a name (12.7.3.3).
        var resources = existing is not null && existing.Dictionary.GetDictionary(file, "Resources") is { } own
            ? Merge(file, own, dr) : dr;
        var da = Parse(TextOf(file, Inherited(file, annot, "DA") ?? acroForm?.GetRaw("DA")));
        var fontDict = resources?.GetDictionary(file, "Font")?.GetDictionary(file, da.Font);
        if (fontDict is null)
        {
            resources = WithFont(file, resources, da.Font, FallbackFont);
            fontDict = FallbackFont;
        }
        var font = new FieldFont(ctx, fontDict);
        var rich = RichField(ctx, file, annot, da, resources, fontDict);

        var field = new FieldLayout(file, annot, box, da, font, rich);
        var tx = new ContentWriter();
        tx.Line("/Tx BMC");
        tx.Line("q");
        field.Write(tx);
        tx.Line("Q");
        tx.Line("EMC");
        // The fonts rich text chose are known once it is written.
        if (rich is not null) resources = rich.Fonts.Resources();

        if (existing is not null && oldContent is not null)
        {
            var entries = new Dictionary<PdfName, PdfObject>();
            foreach (var (key, value) in existing.Dictionary.Entries)
                if (key.Value is not ("Length" or "Filter" or "DecodeParms" or "Resources")) entries[key] = value;
            if (resources is not null) entries[PdfName.Get("Resources")] = resources;
            return new PdfStream(new PdfDictionary(entries), Replace(oldContent, tx.ToBytes()));
        }

        var w = new ContentWriter();
        field.WriteFrame(w);
        w.Append(tx);
        var fresh = new Dictionary<PdfName, PdfObject>
        {
            [PdfName.Get("Type")] = PdfName.Get("XObject"),
            [PdfName.Get("Subtype")] = PdfName.Get("Form"),
            [PdfName.Get("BBox")] = new PdfArray([new PdfReal(0), new PdfReal(0), new PdfReal(box.Width), new PdfReal(box.Height)]),
        };
        if (resources is not null) fresh[PdfName.Get("Resources")] = resources;
        AddRotation(fresh, rotation);
        return new PdfStream(new PdfDictionary(fresh), w.ToBytes());
    }

    /// <summary>
    /// RV of a text field with the RichText flag (Ff bit 26, table 228), styled by DA and DS and cut to MaxLen. Null
    /// when the field has no such value, or the value cannot be read: then V is shown as plain text. A password field
    /// shows nothing either way, and a comb field shows V, one character per cell.
    /// </summary>
    private static RichBlock? RichField(RenderContext ctx, PdfFile file, PdfDictionary annot, DefaultAppearance da,
        PdfDictionary? resources, PdfDictionary daFont)
    {
        if (Inherited(file, annot, "FT") is not PdfName { Value: "Tx" }) return null;
        long flags = Inherited(file, annot, "Ff") is { } f && file.Resolve(f) is PdfInteger i ? i.Value : 0;
        if ((flags & FlagRichText) == 0 || (flags & FlagPassword) != 0) return null;
        int? maxLen = Inherited(file, annot, "MaxLen") is { } m && file.Resolve(m) is PdfInteger n && n.Value > 0
            ? (int)Math.Min(n.Value, MaxText) : null;
        if ((flags & FlagComb) != 0 && maxLen is not null) return null;
        return Rich(ctx, file, TextOf(file, Inherited(file, annot, "RV")), TextOf(file, Inherited(file, annot, "DS")), da,
            resources, daFont, maxLen ?? MaxText);
    }

    /// <summary>
    /// MK /R (table 189): how far the widget is turned anticlockwise, as 0, 90, 180 or 270. Any other value counts as 0.
    /// </summary>
    private static int Rotation(PdfFile file, PdfDictionary annot)
    {
        double r = file.Resolve(annot.GetDictionary(file, "MK")?.GetRaw("R")) switch
        {
            PdfInteger i => i.Value,
            PdfReal d => d.Value,
            _ => 0,
        };
        if (!double.IsFinite(r) || r != Math.Floor(r) || r % 90 != 0) return 0;
        return (int)(((r % 360) + 360) % 360);
    }

    /// <summary>The box a new appearance is laid out in: the annotation's, with width and height swapped when turned a quarter.</summary>
    private static Rect RotatedBox(Rect rect, int rotation) =>
        rotation is 90 or 270 ? new Rect(0, 0, rect.Height, rect.Width) : new Rect(0, 0, rect.Width, rect.Height);

    /// <summary>
    /// The turn as the form's Matrix. Drawing fits the turned BBox into the annotation's rectangle (8.4.4.4), so only
    /// the turn is needed and no shift.
    /// </summary>
    private static void AddRotation(Dictionary<PdfName, PdfObject> form, int rotation)
    {
        if (rotation == 0) return;
        (int a, int b) = rotation switch { 90 => (0, 1), 180 => (-1, 0), _ => (0, -1) };
        form[PdfName.Get("Matrix")] = new PdfArray([new PdfInteger(a), new PdfInteger(b), new PdfInteger(-b), new PdfInteger(a), new PdfInteger(0), new PdfInteger(0)]);
    }

    /// <summary>An entry of the field, looked up in the widget and then up its /Parent chain (12.7.3.1).</summary>
    private static PdfObject? Inherited(PdfFile file, PdfDictionary annot, string key)
    {
        var d = annot;
        for (int i = 0; i < MaxParents && d is not null; i++)
        {
            if (d.GetRaw(key) is { } v && file.Resolve(v) is not PdfNull) return v;
            d = d.GetDictionary(file, "Parent");
        }
        return null;
    }

    /// <summary>The old content with its /Tx BMC ... EMC replaced, or with the new section added at the end.</summary>
    private static byte[] Replace(byte[] old, byte[] section)
    {
        string text = Encoding.Latin1.GetString(old);
        var start = TxStart.Match(text);
        if (start.Success)
        {
            int depth = 1;
            for (var m = MarkedContent.Match(text, start.Index + start.Length); m.Success; m = m.NextMatch())
            {
                depth += m.Value == "EMC" ? -1 : 1;
                if (depth == 0)
                {
                    int end = m.Index + m.Length;
                    return [.. old.AsSpan(0, start.Index), .. section, .. old.AsSpan(end)];
                }
            }
        }
        return [.. old, (byte)'\n', .. section];
    }

    /// <summary>Each category of <paramref name="own"/>, with the names of <paramref name="dr"/> it lacks added.</summary>
    private static PdfDictionary Merge(PdfFile file, PdfDictionary own, PdfDictionary? dr)
    {
        if (dr is null) return own;
        var result = new Dictionary<PdfName, PdfObject>();
        foreach (var (key, value) in dr.Entries) result[key] = value;
        foreach (var (key, value) in own.Entries)
        {
            if (file.Resolve(value) is PdfDictionary mine && dr.GetDictionary(file, key.Value) is { } theirs)
            {
                var names = new Dictionary<PdfName, PdfObject>();
                foreach (var (k, v) in theirs.Entries) names[k] = v;
                foreach (var (k, v) in mine.Entries) names[k] = v;
                result[key] = new PdfDictionary(names);
            }
            else result[key] = value;
        }
        return new PdfDictionary(result);
    }

    /// <summary><paramref name="resources"/> with one more font under <paramref name="name"/>.</summary>
    private static PdfDictionary WithFont(PdfFile file, PdfDictionary? resources, string name, PdfDictionary font)
    {
        var result = new Dictionary<PdfName, PdfObject>();
        if (resources is not null) foreach (var (k, v) in resources.Entries) result[k] = v;
        var fonts = new Dictionary<PdfName, PdfObject>();
        if (resources?.GetDictionary(file, "Font") is { } old) foreach (var (k, v) in old.Entries) fonts[k] = v;
        fonts[PdfName.Get(name)] = font;
        result[PdfName.Get("Font")] = new PdfDictionary(fonts);
        return new PdfDictionary(result);
    }

    /// <summary>A text string, or the text of a stream (12.7.4.3 allows both for V), decoded to Unicode.</summary>
    private static string? TextOf(PdfFile file, PdfObject? value)
    {
        switch (file.Resolve(value))
        {
            case PdfString s:
                return DecodeTextString(s.Bytes.Span);
            case PdfStream st:
                try { return DecodeTextString(file.DecodeStream(st)); }
                catch (Exception ex) when (ContentInterpreter.IsRecoverable(ex)) { return null; }
            default:
                return null;
        }
    }

    /// <summary>UTF-16BE or UTF-8 with their byte order marks, else PDFDocEncoding (7.9.2.2).</summary>
    internal static string DecodeTextString(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length > 2 * MaxText) bytes = bytes[..(2 * MaxText)];
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            return Encoding.BigEndianUnicode.GetString(bytes[2..(2 + (bytes.Length - 2) / 2 * 2)]);
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return Encoding.UTF8.GetString(bytes[3..]);
        var sb = new StringBuilder(bytes.Length);
        foreach (byte b in bytes)
        {
            char c = PdfDoc(b);
            if (c != '\0') sb.Append(c);
        }
        return sb.ToString();
    }

    /// <summary>PDFDocEncoding (annex D): Latin-1 except 18h to 1Fh and 80h to A0h. 0 where it has no character.</summary>
    private static char PdfDoc(byte b) => b switch
    {
        >= 0x18 and <= 0x1F => "˘ˇˆ˙˝˛˚˜"[b - 0x18],
        >= 0x80 and <= 0xA0 => "•†‡…—–ƒ⁄‹›−‰„“”‘’‚™ﬁﬂŁŒŠŸŽıłœšž\0€"[b - 0x80],
        0x7F or 0xAD => '\0',
        _ => (char)b,
    };

    // ---------------------------------------------------------------- the default appearance string

    /// <summary>
    /// DA split into its font name, its size (0 means automatic) and the colour and text state operators, kept as
    /// they are. A Tm is dropped whole: the text is placed with a Tm of our own. 12.7.3.3 would keep its scale and
    /// turn and replace only its position, which we do not do yet. A colour by pattern (scn with a name) is dropped.
    /// </summary>
    private readonly record struct DefaultAppearance(string Font, double Size, string Other, bool HasFont);

    private static DefaultAppearance Parse(string? da)
    {
        string font = "Helv";
        bool hasFont = false;
        double size = 0;
        var other = new StringBuilder();
        var operands = new List<string>();
        foreach (var token in (da ?? "").Split([' ', '\t', '\r', '\n', '\f', '\0'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (token.Length > 0 && (char.IsAsciiLetter(token[0]) || token[0] is '\'' or '"'))
            {
                if (token == "Tf" && operands.Count >= 2)
                {
                    if (operands[^2].StartsWith('/') && operands[^2].Length > 1 && IsPlainName(operands[^2][1..]))
                    {
                        font = operands[^2][1..];
                        hasFont = true;
                    }
                    size = double.TryParse(operands[^1], NumberStyles.Float, CultureInfo.InvariantCulture, out double s) && double.IsFinite(s)
                        ? Math.Abs(s) : 0;
                }
                else if (token is "cs" or "CS" && operands.Count == 1
                    && operands[0].StartsWith('/') && operands[0].Length > 1 && IsPlainName(operands[0][1..]))
                {
                    // A named colour space comes from DR, which the appearance has among its resources.
                    other.Append(operands[0]).Append(' ').Append(token).Append('\n');
                }
                else if (token is "g" or "rg" or "k" or "G" or "RG" or "K" or "sc" or "scn" or "SC" or "SCN"
                    or "Tc" or "Tw" or "Tz" or "TL" or "Ts" or "Tr"
                    && operands.TrueForAll(o => double.TryParse(o, NumberStyles.Float, CultureInfo.InvariantCulture, out double n) && double.IsFinite(n)))
                {
                    foreach (var o in operands) other.Append(o).Append(' ');
                    other.Append(token).Append('\n');
                }
                operands.Clear();
            }
            else if (operands.Count < 8) operands.Add(token);
        }
        return new DefaultAppearance(font, Math.Min(size, 1000), other.ToString(), hasFont);
    }

    /// <summary>A font name that can be written back as it is: printable ASCII without delimiters or #.</summary>
    private static bool IsPlainName(string name) =>
        name.Length <= 127 && name.All(c => c is > ' ' and < '' and not ('(' or ')' or '<' or '>' or '[' or ']' or '{' or '}' or '/' or '%' or '#'));

    // ---------------------------------------------------------------- the font

    /// <summary>
    /// The field's font, to turn Unicode into codes and measure them. A simple font has one byte per code. A composite
    /// font (Type0) is read backwards: every one and two byte code its CMap accepts, with the text its ToUnicode
    /// (or its program's cmap) gives and a glyph to draw. Longer codes are not tried. A composite font with no such
    /// code draws no text.
    /// </summary>
    private sealed class FieldFont
    {
        private static readonly IReadOnlyDictionary<string, byte[]> None = new Dictionary<string, byte[]>();

        private readonly IPdfFont? _font;
        private readonly IReadOnlyDictionary<string, byte[]>? _codes;

        /// <summary>True when the font's CMap reads codes of three or four bytes.</summary>
        private readonly bool _longCodes;

        /// <summary>Long codes found so far, by character. Each FieldFont belongs to one appearance: nothing shared.</summary>
        private readonly Dictionary<int, byte[]?> _longFound = [];

        public bool CanWrite { get; }
        public bool IsComposite { get; }

        public FieldFont(RenderContext ctx, PdfDictionary dict)
        {
            _font = ctx.GetFont(dict);
            IsComposite = dict.GetName(ctx.File, "Subtype") == "Type0";
            if (_font is null)
            {
                CanWrite = !IsComposite;
                return;
            }
            var codes = IsComposite ? ctx.Caches.FieldCodesOf(_font, CompositeCodes) : ctx.Caches.FieldCodesOf(_font, SimpleCodes);
            // A simple font with no names to go by takes Latin-1 codes, as WinAnsi has them.
            _codes = codes.Count > 0 ? codes : null;
            _longCodes = IsComposite && ReadsLongCodes(_font);
            CanWrite = !IsComposite || _codes is not null || _longCodes;
        }

        private static IReadOnlyDictionary<string, byte[]> SimpleCodes(IPdfFont font)
        {
            var codes = new Dictionary<string, byte[]>();
            for (int code = 1; code < 256; code++)
                if (font.ToUnicode(code) is { Length: > 0 } u) codes.TryAdd(u, [(byte)code]);
            return codes.Count > 0 ? codes : None;
        }

        private static IReadOnlyDictionary<string, byte[]> CompositeCodes(IPdfFont font)
        {
            var codes = new Dictionary<string, byte[]>();
            var bytes = new byte[4];
            // One byte codes first: a CMap with longer codes reads more than one byte and the code is not counted.
            for (int code = 0; code < 256; code++)
            {
                bytes[0] = (byte)code;
                TryCode(font, codes, bytes, 1, code);
            }
            for (int code = 0; code < 0x10000; code++)
            {
                bytes[0] = (byte)(code >> 8);
                bytes[1] = (byte)code;
                TryCode(font, codes, bytes, 2, code);
            }
            return codes.Count > 0 ? codes : None;
        }

        /// <summary>Keeps the code if the font reads exactly these bytes as it, draws a glyph for it and knows its text.</summary>
        private static void TryCode(IPdfFont font, Dictionary<string, byte[]> codes, byte[] bytes, int length, int code)
        {
            if (Reads(font, bytes.AsSpan(0, length)) is not { } run || run.Code != code) return;
            if (font.ToUnicode(code) is not { Length: > 0 } text || codes.ContainsKey(text)) return;
            codes[text] = bytes[..length];
        }

        /// <summary>
        /// The glyph the code reads as, if the font reads it whole and has a glyph for it. The code is read with a copy
        /// of itself after it, as in a string of them: alone, a CMap whose codes are longer can take a short code for one
        /// of its own, and in the field's text the same bytes would then be read with the next code's.
        /// </summary>
        private static GlyphRun? Reads(IPdfFont font, ReadOnlySpan<byte> code)
        {
            Span<byte> twice = stackalloc byte[2 * code.Length];
            code.CopyTo(twice);
            code.CopyTo(twice[code.Length..]);
            int position = 0;
            var run = font.ReadGlyph(twice, ref position);
            return position == code.Length && run.GlyphId > 0 ? run : null;
        }

        /// <summary>
        /// True when some code of three or four bytes reads as one. Codespace ranges go byte by byte, so each first
        /// byte is tried with a few following bytes: 00, 80, A0 and FF fall inside the ranges of the usual CMaps,
        /// UTF-8 among them.
        /// </summary>
        private static bool ReadsLongCodes(IPdfFont font)
        {
            var bytes = new byte[4];
            foreach (byte fill in (ReadOnlySpan<byte>)[0x00, 0x80, 0xA0, 0xFF])
            {
                bytes[1] = bytes[2] = bytes[3] = fill;
                for (int first = 0; first < 256; first++)
                {
                    bytes[0] = (byte)first;
                    int position = 0;
                    font.ReadGlyph(bytes, ref position);
                    if (position >= 3) return true;
                }
            }
            return false;
        }

        /// <summary>The codes for the text. Characters the font has no code for become its "?", or are left out.</summary>
        public byte[] Encode(string text)
        {
            var bytes = new List<byte>(text.Length);
            foreach (var rune in text.EnumerateRunes())
            {
                if (_codes is null && !IsComposite) { if (rune.Value is >= 32 and < 256) bytes.Add((byte)rune.Value); }
                else if (Code(rune) is { } c) bytes.AddRange(c);
                else if (Code(new Rune('?')) is { } q) bytes.AddRange(q);
            }
            return [.. bytes];
        }

        /// <summary>The code of one character: from the table of one and two byte codes, else a long code.</summary>
        private byte[]? Code(Rune rune)
        {
            if (_codes is not null && _codes.TryGetValue(rune.ToString(), out var c)) return c;
            if (!_longCodes || _font is null) return null;
            if (_longFound.TryGetValue(rune.Value, out var known)) return known;
            byte[]? found = null;
            string text = rune.ToString();
            foreach (var candidate in LongCandidates(rune))
            {
                if (Reads(_font, candidate) is { } run && _font.ToUnicode(run.Code) == text)
                {
                    found = candidate;
                    break;
                }
            }
            _longFound[rune.Value] = found;
            return found;
        }

        /// <summary>
        /// The three and four byte forms a character takes in the CMaps that have them: UTF-8, UTF-16 with a
        /// surrogate pair, and its number in three or four bytes (UTF-32). All the codes of three or four bytes
        /// cannot be tried, so these are the ones tried. Each must read back as a glyph with this character.
        /// </summary>
        private static IEnumerable<byte[]> LongCandidates(Rune rune)
        {
            int v = rune.Value;
            if (rune.Utf8SequenceLength >= 3)
            {
                var utf8 = new byte[rune.Utf8SequenceLength];
                rune.EncodeToUtf8(utf8);
                yield return utf8;
            }
            if (rune.Utf16SequenceLength == 2)
            {
                string pair = rune.ToString();
                yield return [(byte)(pair[0] >> 8), (byte)pair[0], (byte)(pair[1] >> 8), (byte)pair[1]];
            }
            yield return [(byte)(v >> 16), (byte)(v >> 8), (byte)v];
            yield return [(byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v];
        }

        /// <summary>The codes one by one, as the font reads them.</summary>
        public List<byte[]> Split(byte[] codes)
        {
            var parts = new List<byte[]>();
            int pos = 0;
            while (pos < codes.Length)
            {
                int start = pos;
                if (_font is null) pos++;
                else _font.ReadGlyph(codes, ref pos);
                pos = Math.Clamp(pos, start + 1, codes.Length);
                parts.Add(codes[start..pos]);
            }
            return parts;
        }

        /// <summary>Width of the codes at size 1, in text space. Half an em each when the font could not be read.</summary>
        public double Width(ReadOnlySpan<byte> codes)
        {
            if (_font is null) return codes.Length * 0.5;
            double width = 0;
            int pos = 0;
            while (pos < codes.Length)
            {
                var g = _font.ReadGlyph(codes, ref pos);
                width += double.IsFinite(g.Advance) ? g.Advance : 0;
            }
            return width;
        }
    }

    // ---------------------------------------------------------------- layout

    private readonly struct FieldLayout(PdfFile file, PdfDictionary annot, Rect box, DefaultAppearance da, FieldFont font,
        RichBlock? rich = null)
    {
        private long Flags => Inherited(file, annot, "Ff") is { } f && file.Resolve(f) is PdfInteger i ? i.Value : 0;

        private bool IsChoice => Inherited(file, annot, "FT") is PdfName { Value: "Ch" };

        /// <summary>BS /S: S solid, D dashed, B bevelled, I inset, U underline.</summary>
        private string BorderStyleName => annot.GetDictionary(file, "BS")?.GetName(file, "S") ?? "S";

        /// <summary>
        /// The depth of the border. A bevelled or inset border is twice its width deep, as PDFium draws it: a line of
        /// the border colour and inside it a band of light and shade as wide again.
        /// </summary>
        private double BorderWidth
        {
            get
            {
                double? w = null;
                if (annot.GetDictionary(file, "BS") is { } bs && bs.GetNumber(file, "W") is double d && double.IsFinite(d)) w = d;
                else if (file.Resolve(annot.GetRaw("Border")) is PdfArray b && b.Count >= 3 && ContentWriter.Finite(file.Resolve(b[2])) is double bw)
                    w = bw;
                bool bevel = BorderStyleName is "B" or "I";
                if (w is null && !bevel) return 1;
                return Math.Clamp((w ?? 1) * (bevel ? 2 : 1), 0, Math.Min(box.Width, box.Height) / 4);
            }
        }

        /// <summary>The box inside the border.</summary>
        public Rect Inside
        {
            get
            {
                double bw = BorderWidth;
                return new Rect(box.X0 + bw, box.Y0 + bw, box.X1 - bw, box.Y1 - bw);
            }
        }

        private int Quadding => QuaddingGiven ?? 0;

        /// <summary>Q of the field or the form, or null when neither gives a valid one.</summary>
        private int? QuaddingGiven =>
            (Inherited(file, annot, "Q") ?? file.Root?.GetDictionary(file, "AcroForm")?.GetRaw("Q")) is { } q
            && file.Resolve(q) is PdfInteger i && i.Value is >= 0 and <= 2 ? (int)i.Value : null;

        /// <summary>
        /// Background (MK /BG) and border (MK /BC) of a new appearance (12.5.6.19 and 12.5.4). A round one, for radio
        /// buttons, is the ellipse inscribed in the box.
        /// </summary>
        public void WriteFrame(ContentWriter w, bool round = false)
        {
            // In its own q ... Q, so the text after it does not take the frame's colours when DA has none.
            var frame = new ContentWriter();
            Frame(frame, round);
            if (frame.IsEmpty) return;
            w.Line("q");
            w.Append(frame);
            w.Line("Q");
        }

        private void Frame(ContentWriter w, bool round)
        {
            var mk = annot.GetDictionary(file, "MK");
            double bw = BorderWidth;
            if (Colour(mk, "BG", stroke: false) is { } bg)
            {
                w.Line(bg);
                if (round) Ellipse(w, 0, 0, box.Width, box.Height);
                else w.Op("re", 0, 0, box.Width, box.Height);
                w.Line("f");
            }
            string style = BorderStyleName;
            if (style is "B" or "I" && !round && bw > 0)
            {
                Bevel(w, Colour(mk, "BC", stroke: false), style == "B", bw / 2);
                return;
            }
            if (Colour(mk, "BC", stroke: true) is { } bc && bw > 0)
            {
                var bs = annot.GetDictionary(file, "BS");
                if (style is "B" or "I") bw /= 2; // a round one is drawn as a plain line of its width
                w.Op("w", bw);
                // Dashes from BS /D with style D (default [3]), or with no BS from the fourth element of Border.
                // A dash array that is not valid (empty, all zeros or a negative) draws a solid line.
                if (style == "D")
                {
                    if ((bs?.GetRaw("D") is { } d ? DashOf(d) : "3") is { } dash) w.Line($"[{dash}] 0 d");
                }
                else if (bs is null && file.Resolve(annot.GetRaw("Border")) is PdfArray border && border.Count >= 4
                    && DashOf(border[3]) is { } borderDash)
                    w.Line($"[{borderDash}] 0 d");
                w.Line(bc);
                if (round) Ellipse(w, bw / 2, bw / 2, box.Width - bw / 2, box.Height - bw / 2);
                else if (style == "U")
                {
                    w.Op("m", 0, bw / 2);
                    w.Op("l", box.Width, bw / 2);
                }
                else
                {
                    var (rx, ry) = BorderRadii(file, annot);
                    RoundedRect(w, bw / 2, bw / 2, box.Width - bw / 2, box.Height - bw / 2, rx, ry);
                }
                w.Line("S");
            }
        }

        /// <summary>A dash array of up to 16 numbers, none negative and not all 0, written for the d operator. Else null.</summary>
        private string? DashOf(PdfObject? value)
        {
            var f = file;
            return f.Resolve(value) is PdfArray d && d.Count is > 0 and <= 16
                && d.Items.All(x => ContentWriter.Finite(f.Resolve(x)) is >= 0) && d.Items.Any(x => ContentWriter.Finite(f.Resolve(x)) > 0)
                ? string.Join(' ', d.Items.Select(x => ContentWriter.Format(ContentWriter.Finite(f.Resolve(x))!.Value))) : null;
        }

        /// <summary>
        /// A bevelled (raised) or inset (sunk) border, as PDFium draws it: a ring of the border colour <paramref name="half"/>
        /// wide, and inside it a band as wide again, white above and on the left and grey 0.5 below and on the right
        /// when raised, grey 0.5 and 0.75 when sunk. The band is drawn even without a border colour.
        /// </summary>
        private void Bevel(ContentWriter w, string? bc, bool raised, double half)
        {
            double x1 = box.Width, y1 = box.Height, full = 2 * half;
            if (bc is not null)
            {
                w.Line(bc);
                w.Op("re", 0, 0, x1, y1);
                w.Op("re", half, half, x1 - full, y1 - full);
                w.Line("f*");
            }
            w.Line(raised ? "1 g" : "0.5 g");
            w.Op("m", half, half);
            w.Op("l", half, y1 - half);
            w.Op("l", x1 - half, y1 - half);
            w.Op("l", x1 - full, y1 - full);
            w.Op("l", full, y1 - full);
            w.Op("l", full, full);
            w.Line("h f");
            w.Line(raised ? "0.5 g" : "0.75 g");
            w.Op("m", x1 - half, y1 - half);
            w.Op("l", x1 - half, half);
            w.Op("l", half, half);
            w.Op("l", full, full);
            w.Op("l", x1 - full, full);
            w.Op("l", x1 - full, y1 - full);
            w.Line("h f");
        }

        private string? Colour(PdfDictionary? mk, string key, bool stroke)
        {
            if (file.Resolve(mk?.GetRaw(key)) is not PdfArray a || a.Count is not (1 or 3 or 4)) return null;
            var sb = new StringBuilder();
            foreach (var item in a.Items)
            {
                if (ContentWriter.Finite(file.Resolve(item)) is not double v) return null;
                sb.Append(ContentWriter.Format(Math.Clamp(v, 0, 1))).Append(' ');
            }
            return sb.Append((a.Count, stroke) switch
            {
                (1, true) => "G", (1, false) => "g",
                (3, true) => "RG", (3, false) => "rg",
                (_, true) => "K", _ => "k",
            }).ToString();
        }

        /// <summary>The inside of the /Tx section: clip, list highlights, then the text.</summary>
        public void Write(ContentWriter w)
        {
            double bw = BorderWidth;
            double x0 = box.X0 + bw, y0 = box.Y0 + bw, width = box.Width - 2 * bw, height = box.Height - 2 * bw;
            if (width <= 0 || height <= 0) return;
            w.Op("re", x0, y0, width, height);
            w.Line("W n");

            long flags = Flags;
            if (IsChoice && (flags & FlagCombo) == 0) { List(w, x0, y0, width, height); return; }
            if (rich is not null && !IsChoice)
            {
                // Rich text: wrapped from the top in a multiline field, else one line centred up and down.
                if ((flags & FlagMultiline) != 0) rich.Write(w, x0, y0, width, height, QuaddingGiven);
                else rich.WriteLine(w, x0, y0, width, height, QuaddingGiven);
                return;
            }

            string text = IsChoice ? ComboText() : FieldText(flags);
            if (text.Length == 0 || !font.CanWrite) return;

            bool multiline = !IsChoice && (flags & FlagMultiline) != 0;
            if (!multiline) text = text.Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ');
            double pad = Padding;
            double innerWidth = Math.Max(width - 2 * pad, 0), innerHeight = Math.Max(height - 2 * pad, 0);
            var placed = new List<(double X, double Y, byte[] Codes)>();
            double size;

            if (multiline)
            {
                size = da.Size > 0 ? da.Size : AutoMaximum;
                var lines = Wrap(font, text, size, innerWidth);
                if (da.Size <= 0)
                    while (size > AutoMinimum && lines.Count * size * LineFactor > innerHeight)
                    {
                        size = Math.Max(AutoMinimum, size - 0.5);
                        lines = Wrap(font, text, size, innerWidth);
                    }
                double y = y0 + height - pad - size * AscentFactor;
                foreach (var line in lines)
                {
                    if (y < box.Y0 - size || placed.Count >= MaxLines) break;
                    placed.Add((Align(line, size, x0 + pad, innerWidth), y, line));
                    y -= size * LineFactor;
                }
            }
            else
            {
                var codes = font.Encode(text);
                double unit = font.Width(codes);
                size = da.Size > 0 ? da.Size : Math.Min(innerHeight / LineFactor, unit > 0 ? innerWidth / unit : double.MaxValue);
                if (da.Size <= 0) size = Math.Clamp(size, AutoMinimum, Math.Max(AutoMinimum, innerHeight / LineFactor));
                double y = y0 + height / 2 - size * CentreFactor;
                if (!IsChoice && (flags & FlagComb) != 0 && MaxLen is int cells and > 0)
                {
                    // Comb: one character per cell, each centred in it (table 228).
                    double cell = width / cells;
                    var parts = font.Split(codes);
                    for (int i = 0; i < parts.Count && i < cells; i++)
                        placed.Add((x0 + cell * i + (cell - font.Width(parts[i]) * size) / 2, y, parts[i]));
                }
                else placed.Add((Align(codes, size, x0 + pad, innerWidth), y, codes));
            }

            w.Line("BT");
            if (da.Other.Length > 0) w.Line(da.Other.TrimEnd('\n'));
            w.Line($"/{da.Font} {ContentWriter.Format(size)} Tf");
            foreach (var (x, y, c) in placed) Show(w, x, y, c);
            w.Line("ET");
        }

        /// <summary>
        /// A caption centred in the box, inside the border: the mark of a check box or radio button, or the text of a
        /// pushbutton. Without a size in DA a mark takes <see cref="MarkFactor"/> of the box and a caption fits the box
        /// as a single line of text does. <paramref name="area"/> puts it in a part of the box instead, beside an icon.
        /// </summary>
        public void WriteCaption(ContentWriter w, byte[] codes, bool mark, Rect? area = null)
        {
            var a = area ?? Inside;
            double x0 = a.X0, y0 = a.Y0, width = a.Width, height = a.Height;
            if (width <= 0 || height <= 0 || codes.Length == 0 || !font.CanWrite) return;
            double unit = font.Width(codes);
            double size = da.Size;
            if (size <= 0 && mark) size = MarkFactor * Math.Min(height, unit > 0 ? width / unit : height);
            else if (size <= 0)
            {
                double innerWidth = Math.Max(width - 2 * Padding, 0), innerHeight = Math.Max(height - 2 * Padding, 0);
                size = Math.Min(innerHeight / LineFactor, unit > 0 ? innerWidth / unit : double.MaxValue);
                size = Math.Clamp(size, AutoMinimum, Math.Max(AutoMinimum, innerHeight / LineFactor));
            }
            w.Line("q");
            w.Op("re", x0, y0, width, height);
            w.Line("W n");
            w.Line("BT");
            if (da.Other.Length > 0) w.Line(da.Other.TrimEnd('\n'));
            w.Line($"/{da.Font} {ContentWriter.Format(size)} Tf");
            Show(w, x0 + (width - unit * size) / 2, y0 + height / 2 - size * CentreFactor, codes);
            w.Line("ET");
            w.Line("Q");
        }

        /// <summary>A list box: the options from TI down, the selected ones on a coloured band (12.7.4.4).</summary>
        private void List(ContentWriter w, double x0, double y0, double width, double height)
        {
            var options = Options();
            if (options.Count == 0) return;
            var selected = Selected(options);
            int top = Inherited(file, annot, "TI") is { } ti && file.Resolve(ti) is PdfInteger t && t.Value >= 0 && t.Value < options.Count
                ? (int)t.Value : 0;
            double size = da.Size > 0 ? da.Size : ListSize;
            double line = size * LineFactor;

            var rows = new List<(int Index, double Bottom)>();
            for (int i = top; i < options.Count && rows.Count < MaxLines; i++)
            {
                double bottom = y0 + height - (rows.Count + 1) * line;
                if (bottom + line <= y0) break;
                rows.Add((i, bottom));
            }
            foreach (var (index, bottom) in rows)
                if (selected.Contains(index))
                {
                    w.Line(SelectedColour);
                    w.Op("re", x0, bottom, width, line);
                    w.Line("f");
                }
            if (!font.CanWrite) return;
            w.Line("BT");
            if (da.Other.Length > 0) w.Line(da.Other.TrimEnd('\n'));
            w.Line($"/{da.Font} {ContentWriter.Format(size)} Tf");
            foreach (var (index, bottom) in rows)
            {
                var codes = font.Encode(options[index].Display);
                Show(w, Align(codes, size, x0 + Padding, Math.Max(width - 2 * Padding, 0)), bottom + line / 2 - size * CentreFactor, codes);
            }
            w.Line("ET");
        }

        private double Align(byte[] codes, double size, double left, double available)
        {
            double tw = font.Width(codes) * size;
            return Quadding switch
            {
                1 => left + (available - tw) / 2,
                2 => left + available - tw,
                _ => left,
            };
        }

        private static void Show(ContentWriter w, double x, double y, byte[] codes)
        {
            if (codes.Length == 0) return;
            w.Op("Tm", 1, 0, 0, 1, x, y);
            w.Line($"<{Convert.ToHexString(codes)}> Tj");
        }

        private int? MaxLen => Inherited(file, annot, "MaxLen") is { } m && file.Resolve(m) is PdfInteger i && i.Value > 0
            ? (int)Math.Min(i.Value, MaxText) : null;

        /// <summary>V of a text field, cut to MaxLen. A password field shows nothing (table 228).</summary>
        private string FieldText(long flags)
        {
            if ((flags & FlagPassword) != 0) return "";
            string text = TextOf(file, Inherited(file, annot, "V")) ?? "";
            int max = Math.Min(MaxLen ?? MaxText, MaxText);
            return text.Length > max ? text[..max] : text;
        }

        /// <summary>The text a combo box shows: its value, or the display text of the option with that value.</summary>
        private string ComboText()
        {
            var v = file.Resolve(Inherited(file, annot, "V"));
            if (v is PdfArray a && a.Count > 0) v = file.Resolve(a[0]);
            string? value = TextOf(file, v);
            if (value is null) return "";
            foreach (var o in Options()) if (o.Export == value) return Line(o.Display);
            return Line(value);
        }

        private static string Line(string s)
        {
            int cut = s.IndexOfAny(['\r', '\n']);
            return cut >= 0 ? s[..cut] : s;
        }

        /// <summary>Opt: text strings, or pairs of export value and display text (table 231).</summary>
        private List<(string Export, string Display)> Options()
        {
            var list = new List<(string, string)>();
            if (file.Resolve(Inherited(file, annot, "Opt")) is not PdfArray opt) return list;
            foreach (var item in opt.Items)
            {
                if (list.Count >= MaxOptions) break;
                switch (file.Resolve(item))
                {
                    case PdfArray pair when pair.Count >= 2:
                        list.Add((TextOf(file, pair[0]) ?? "", TextOf(file, pair[1]) ?? ""));
                        break;
                    case var single:
                        string text = TextOf(file, single) ?? "";
                        list.Add((text, text));
                        break;
                }
            }
            return list;
        }

        /// <summary>The selected options: I if present (table 231), else those whose export value is in V.</summary>
        private HashSet<int> Selected(List<(string Export, string Display)> options)
        {
            var set = new HashSet<int>();
            if (file.Resolve(Inherited(file, annot, "I")) is PdfArray indices)
            {
                foreach (var item in indices.Items)
                    if (file.Resolve(item) is PdfInteger i && i.Value >= 0 && i.Value < options.Count) set.Add((int)i.Value);
                if (set.Count > 0) return set;
            }
            var values = new HashSet<string>();
            switch (file.Resolve(Inherited(file, annot, "V")))
            {
                case PdfArray a:
                    foreach (var item in a.Items) if (TextOf(file, item) is { } s) values.Add(s);
                    break;
                case var one:
                    if (TextOf(file, one) is { } t) values.Add(t);
                    break;
            }
            for (int i = 0; i < options.Count; i++) if (values.Contains(options[i].Export)) set.Add(i);
            return set;
        }

        /// <summary>The paragraphs of the text, each broken into lines at spaces to fit <paramref name="width"/>.</summary>
        public static List<byte[]> Wrap(FieldFont font, string text, double size, double width)
        {
            var lines = new List<byte[]>();
            foreach (var paragraph in text.Replace("\r\n", "\n").Split('\n', '\r'))
            {
                var words = paragraph.Split(' ');
                var current = new StringBuilder();
                foreach (var word in words)
                {
                    if (lines.Count >= MaxLines) return lines;
                    string tryLine = current.Length == 0 ? word : current + " " + word;
                    if (current.Length == 0 || font.Width(font.Encode(tryLine)) * size <= width)
                    {
                        current.Clear().Append(tryLine);
                        continue;
                    }
                    lines.Add(font.Encode(current.ToString()));
                    current.Clear().Append(word);
                }
                lines.Add(font.Encode(current.ToString()));
            }
            return lines;
        }
    }
}
