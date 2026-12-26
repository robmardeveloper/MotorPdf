using System.Text;
using MotorPdf.Codecs.Fonts;
using static MotorPdf.Codecs.Tests.TestResolver;

namespace MotorPdf.Codecs.Tests;

/// <summary>Writes small Type 1 fonts: clear part, eexec part in binary or hex, or PFB segments.</summary>
public static class Type1Builder
{
    public enum Layout { Binary, Hex, Pfb }

    /// <summary>Encodes a Type 1 charstring (not encrypted). Ints are operands, strings are operators.</summary>
    public static byte[] Cs(params object[] items)
    {
        var b = new List<byte>();
        foreach (var item in items)
        {
            switch (item)
            {
                case int v when v is >= -107 and <= 107: b.Add((byte)(v + 139)); break;
                case int v when v is >= 108 and <= 1131: b.Add((byte)((v - 108) / 256 + 247)); b.Add((byte)((v - 108) % 256)); break;
                case int v when v is >= -1131 and <= -108: b.Add((byte)((-v - 108) / 256 + 251)); b.Add((byte)((-v - 108) % 256)); break;
                case int v: b.Add(255); b.Add((byte)(v >> 24)); b.Add((byte)(v >> 16)); b.Add((byte)(v >> 8)); b.Add((byte)v); break;
                case string op: b.AddRange(Operators[op]); break;
            }
        }
        return [.. b];
    }

    private static readonly Dictionary<string, byte[]> Operators = new()
    {
        ["hstem"] = [1], ["vstem"] = [3], ["vmoveto"] = [4], ["rlineto"] = [5], ["hlineto"] = [6], ["vlineto"] = [7],
        ["rrcurveto"] = [8], ["closepath"] = [9], ["callsubr"] = [10], ["return"] = [11], ["hsbw"] = [13],
        ["endchar"] = [14], ["rmoveto"] = [21], ["hmoveto"] = [22], ["vhcurveto"] = [30], ["hvcurveto"] = [31],
        ["dotsection"] = [12, 0], ["seac"] = [12, 6], ["sbw"] = [12, 7], ["div"] = [12, 12],
        ["callothersubr"] = [12, 16], ["pop"] = [12, 17], ["setcurrentpoint"] = [12, 33],
    };

    /// <summary>The Subrs every font carries for flex (0, 1, 2) and hint replacement (3, 4).</summary>
    public static byte[][] StandardSubrs() =>
    [
        Cs(3, 0, "callothersubr", "pop", "pop", "setcurrentpoint", "return"),
        Cs(0, 1, "callothersubr", "return"),
        Cs(0, 2, "callothersubr", "return"),
        Cs("return"),
        Cs(1, 3, "callothersubr", "pop", "callsubr", "return"),
    ];

    public static byte[] Encrypt(byte[] plain, ushort key, int skip)
    {
        var data = new byte[skip + plain.Length];
        for (int k = 0; k < skip; k++) data[k] = (byte)(0x5A + k);
        plain.CopyTo(data, skip);
        ushort r = key;
        for (int k = 0; k < data.Length; k++)
        {
            byte c = (byte)(data[k] ^ (r >> 8));
            r = (ushort)((c + r) * 52845 + 22719);
            data[k] = c;
        }
        return data;
    }

    public static byte[] Build((string Name, byte[] Charstring)[] glyphs, byte[][] subrs, string encoding = "StandardEncoding",
        Layout layout = Layout.Binary, int lenIV = 4, bool secondSubrs = false, bool dupBeforeNames = false)
    {
        var clear = new StringBuilder();
        clear.Append("%!PS-AdobeFont-1.0: Test 001\n% a comment with /Encoding in it\n");
        clear.Append("12 dict begin\n/FontName /Test def\n/FontMatrix [0.001 0 0 0.001 0 0] readonly def\n");
        clear.Append("/Encoding ").Append(encoding).Append('\n');
        clear.Append("currentfile eexec\n");

        var priv = new List<byte>();
        void Text(string s) => priv.AddRange(Encoding.Latin1.GetBytes(s));
        byte[] Enc(byte[] cs) => lenIV < 0 ? cs : Encrypt(cs, 4330, lenIV);
        Text("dup /Private 8 dict dup begin\n/RD{string currentfile exch readstring pop}executeonly def\n");
        Text("/ND{noaccess def}executeonly def\n/NP{noaccess put}executeonly def\n");
        Text($"/lenIV {lenIV} def\n/BlueValues [-10 0 700 710] def\n/Subrs {subrs.Length} array\n");
        for (int i = 0; i < subrs.Length; i++)
        {
            var e = Enc(subrs[i]);
            Text($"dup {i} {e.Length} RD ");
            priv.AddRange(e);
            Text(" NP\n");
        }
        Text("ND\n");
        if (secondSubrs)
        {
            // A second set, as in fonts that reuse a base font when it is loaded. Its bytes would derail a
            // tokenizer that did not skip them: "(" opens a string, "<" a hex string, "%" a comment.
            // "dup 3 -1 roll" has the shape of a Subrs entry but is PostScript code.
            Text("end put\nFontDirectory /Base known{/Base findfont}if\ndup /Private 8 dict dup begin\n");
            Text("/Erode{6.5 dup 3 -1 roll pop pop}def\n");
            Text(dupBeforeNames ? "dup/Subrs 2 array\n" : "/Subrs 2 array\n");
            Text("dup 0 4 RD ((%( NP\ndup 1 3 RD )<( NP\nND\n");
        }
        // Some fonts write "dup/CharStrings" where most write "2 index /CharStrings".
        Text(dupBeforeNames ? $"dup/CharStrings {glyphs.Length} dict dup begin\n" : $"2 index /CharStrings {glyphs.Length} dict dup begin\n");
        foreach (var (name, cs) in glyphs)
        {
            var e = Enc(cs);
            Text($"/{name} {e.Length} -| ");
            priv.AddRange(e);
            Text(" |-\n");
        }
        Text("end\nend\nreadonly put\nnoaccess put\ndup /FontName get exch definefont pop\nmark currentfile closefile\n");
        var encrypted = Encrypt([.. priv], 55665, 4);

        var trailer = new StringBuilder();
        for (int k = 0; k < 8; k++) trailer.Append(new string('0', 64)).Append('\n');
        trailer.Append("cleartomark\n");

        var clearBytes = Encoding.Latin1.GetBytes(clear.ToString());
        var trailerBytes = Encoding.Latin1.GetBytes(trailer.ToString());
        var o = new List<byte>();
        switch (layout)
        {
            case Layout.Binary:
                o.AddRange(clearBytes); o.AddRange(encrypted); o.AddRange(trailerBytes);
                break;
            case Layout.Hex:
                o.AddRange(clearBytes);
                for (int k = 0; k < encrypted.Length; k++)
                {
                    o.AddRange(Encoding.ASCII.GetBytes(encrypted[k].ToString("x2")));
                    if (k % 32 == 31) o.Add((byte)'\r');
                    if (k % 32 == 31) o.Add((byte)'\n');
                }
                o.Add((byte)'\n');
                o.AddRange(trailerBytes);
                break;
            case Layout.Pfb:
                Segment(o, 1, clearBytes); Segment(o, 2, encrypted); Segment(o, 1, trailerBytes);
                o.Add(0x80); o.Add(3);
                break;
        }
        return [.. o];
    }

    private static void Segment(List<byte> o, int type, byte[] data)
    {
        o.Add(0x80); o.Add((byte)type);
        o.Add((byte)data.Length); o.Add((byte)(data.Length >> 8)); o.Add((byte)(data.Length >> 16)); o.Add((byte)(data.Length >> 24));
        o.AddRange(data);
    }
}

public class Type1FontTests
{
    private static readonly PdfFontFactory Factory = new();
    private static readonly TestResolver R = new();

    private const string CustomEncoding =
        "256 array\n0 1 255 {1 index exch /.notdef put} for\ndup 65 /A put\ndup 66 /Aacute put\ndup 67 /flexy put\ndup 68 /big put\nreadonly def";

    // A: a 500 x 700 box from the sidebearing point (50, 0), advance 600.
    private static readonly byte[] A = Type1Builder.Cs(50, 600, "hsbw", 0, 0, "rmoveto", 500, 0, "rlineto", 0, 700, "rlineto", "closepath", "endchar");

    // acute: a 100 x 100 box at (20, 600), advance 300.
    private static readonly byte[] Acute = Type1Builder.Cs(20, 300, "hsbw", 0, 600, "rmoveto", 100, 0, "rlineto", 0, 100, "rlineto", "closepath", "endchar");

    // Aacute: seac with asb 20, the accent at (200, 100) from the base, A is StandardEncoding 65, acute is 194.
    private static readonly byte[] Aacute = Type1Builder.Cs(50, 600, "hsbw", 20, 200, 100, 65, 194, "seac");

    // flexy: a hint replacement call, then a flex from (100, 100) to (300, 100) through (200, 120), then a line up.
    private static readonly byte[] Flexy = Type1Builder.Cs(
        0, 500, "hsbw", 5, 4, "callsubr",
        100, 100, "rmoveto",
        1, "callsubr",
        100, 0, "rmoveto", 2, "callsubr",
        -80, 10, "rmoveto", 2, "callsubr",
        30, 10, "rmoveto", 2, "callsubr",
        50, 0, "rmoveto", 2, "callsubr",
        50, 0, "rmoveto", 2, "callsubr",
        30, -10, "rmoveto", 2, "callsubr",
        20, -10, "rmoveto", 2, "callsubr",
        50, 300, 100, 0, "callsubr",
        0, 100, "rlineto", "closepath", "endchar");

    // big: the advance comes from 100000 / 200 (a 32-bit operand and div), so 500.
    private static readonly byte[] Big = Type1Builder.Cs(0, 100000, 200, "div", "hsbw", "endchar");

    private static byte[][] Subrs() => [.. Type1Builder.StandardSubrs(), Type1Builder.Cs(0, 10, "hstem", "return")];

    private static (string, byte[])[] Glyphs() =>
        [(".notdef", Type1Builder.Cs(0, 250, "hsbw", "endchar")), ("A", A), ("acute", Acute), ("Aacute", Aacute), ("flexy", Flexy), ("big", Big)];

    private static PdfDictionary Font(byte[] program, PdfObject? encoding = null, int flags = 32)
    {
        var descriptor = Dict(("Type", PdfName.Get("FontDescriptor")), ("Flags", Int(flags)), ("MissingWidth", Int(111)),
            ("FontFile", new PdfStream(PdfDictionary.Empty, program)));
        var entries = new List<(string, PdfObject)>
            { ("Type", PdfName.Get("Font")), ("Subtype", PdfName.Get("Type1")), ("FontDescriptor", descriptor) };
        if (encoding is not null) entries.Add(("Encoding", encoding));
        return Dict([.. entries]);
    }

    private static GlyphRun Glyph(IPdfFont font, char c)
    {
        int pos = 0;
        return font.ReadGlyph([(byte)c], ref pos);
    }

    private static PdfPath Outline(IPdfFont font, char c)
    {
        var path = new PdfPath();
        font.WriteOutline(Glyph(font, c).GlyphId, path);
        return path;
    }

    private static readonly double[] BoxA = [50, 0, 550, 0, 550, 700];

    [Theory]
    [InlineData(Type1Builder.Layout.Binary)]
    [InlineData(Type1Builder.Layout.Hex)]
    [InlineData(Type1Builder.Layout.Pfb)]
    public void AllLayouts_GiveTheSameGlyph(Type1Builder.Layout layout)
    {
        var font = Factory.Create(Font(Type1Builder.Build(Glyphs(), Subrs(), CustomEncoding, layout)), R);
        var a = Glyph(font, 'A');
        Assert.True(a.GlyphId > 0);
        Assert.Equal(0.6, a.Advance, 9);
        Assert.Equal("A", font.ToUnicode('A'));

        var path = Outline(font, 'A');
        Assert.Equal([PathVerb.MoveTo, PathVerb.LineTo, PathVerb.LineTo, PathVerb.Close], path.Verbs);
        Assert.Equal(BoxA, path.Points.Select(v => Math.Round(v, 6)));
    }

    [Fact]
    public void Seac_DrawsTheBaseAndTheMovedAccent()
    {
        var font = Factory.Create(Font(Type1Builder.Build(Glyphs(), Subrs(), CustomEncoding)), R);
        var path = Outline(font, 'B');
        Assert.Equal(8, path.Verbs.Count);
        // The accent: its own sidebearing point (20, 600) moved by 200 + 50 - 20 = 230 and 100.
        Assert.Equal([.. BoxA, 250, 700, 350, 700, 350, 800], path.Points.Select(v => Math.Round(v, 6)));
        Assert.Equal(0.6, Glyph(font, 'B').Advance, 9);
        Assert.Equal("Á", font.ToUnicode('B'));
    }

    [Fact]
    public void Flex_DrawsTwoCurvesAndHintReplacementIsHarmless()
    {
        var font = Factory.Create(Font(Type1Builder.Build(Glyphs(), Subrs(), CustomEncoding)), R);
        var path = Outline(font, 'C');
        Assert.Equal([PathVerb.MoveTo, PathVerb.CubicTo, PathVerb.CubicTo, PathVerb.LineTo, PathVerb.Close], path.Verbs);
        Assert.Equal([100.0, 100, 120, 110, 150, 120, 200, 120, 250, 120, 280, 110, 300, 100, 300, 200],
            path.Points.Select(v => Math.Round(v, 6)));
    }

    [Fact]
    public void SecondSubrsSet_IsSkippedAndTheFirstKept()
    {
        var font = Factory.Create(Font(Type1Builder.Build(Glyphs(), Subrs(), CustomEncoding, secondSubrs: true)), R);
        Assert.Equal(5, Outline(font, 'C').Verbs.Count); // the flex needs the first set
        Assert.Equal(BoxA, Outline(font, 'A').Points.Select(v => Math.Round(v, 6)));
    }

    [Fact]
    public void CharStrings_RightAfterADup_AreFound()
    {
        // "dup" ends the Subrs section like an entry "dup i n RD" that is cut short. The name after it must not be lost.
        var font = Factory.Create(Font(Type1Builder.Build(Glyphs(), Subrs(), CustomEncoding, dupBeforeNames: true)), R);
        Assert.Equal(BoxA, Outline(font, 'A').Points.Select(v => Math.Round(v, 6)));
        Assert.Equal(5, Outline(font, 'C').Verbs.Count);
    }

    [Fact]
    public void ASecondSubrs_RightAfterADup_IsStillSkipped()
    {
        // Read as entries of the first set, the second set would overwrite its Subrs 0 and 1 and break the flex of C.
        var font = Factory.Create(Font(Type1Builder.Build(Glyphs(), Subrs(), CustomEncoding, secondSubrs: true, dupBeforeNames: true)), R);
        Assert.Equal(5, Outline(font, 'C').Verbs.Count);
        Assert.Equal(BoxA, Outline(font, 'A').Points.Select(v => Math.Round(v, 6)));
    }

    [Fact]
    public void Width_FromA32BitOperandAndDiv()
    {
        var font = Factory.Create(Font(Type1Builder.Build(Glyphs(), Subrs(), CustomEncoding)), R);
        Assert.Equal(0.5, Glyph(font, 'D').Advance, 9);
        Assert.Equal(0.25, Glyph(font, 'E').Advance, 9); // no glyph for E: the width of .notdef
        Assert.Equal(0, Glyph(font, 'E').GlyphId);
    }

    [Fact]
    public void StandardEncoding_ByCodeWhenThePdfGivesNoEncoding()
    {
        var font = Factory.Create(Font(Type1Builder.Build(Glyphs(), Subrs())), R);
        Assert.True(Glyph(font, 'A').GlyphId > 0);
        var acute = Glyph(font, (char)194);
        Assert.True(acute.GlyphId > 0);
        Assert.Equal(0.3, acute.Advance, 9);
        Assert.Equal("´", font.ToUnicode(194));
    }

    [Fact]
    public void PdfEncodingWins_AndLenIVMinusOne()
    {
        // /Differences puts acute on code 65. Charstrings not encrypted (lenIV -1).
        var encoding = Dict(("Differences", new PdfArray([Int(65), PdfName.Get("acute")])));
        var font = Factory.Create(Font(Type1Builder.Build(Glyphs(), Subrs(), lenIV: -1), encoding), R);
        Assert.Equal(0.3, Glyph(font, 'A').Advance, 9);
        Assert.Equal([20.0, 600, 120, 600, 120, 700], Outline(font, 'A').Points.Select(v => Math.Round(v, 6)));
    }

    [Fact]
    public void Decrypt_ReversesEncrypt()
    {
        var plain = Encoding.ASCII.GetBytes("dup /Private 8 dict dup begin");
        Assert.Equal(plain, Type1Font.Decrypt(Type1Builder.Encrypt(plain, 55665, 4), 55665, 4));
    }

    [Fact]
    public void HostileInput_NeverThrows()
    {
        // A subroutine that calls itself, a callothersubr asking for more arguments than the stack holds,
        // a stack overflow, and a charstring cut in the middle of a number.
        byte[][] subrs = [Type1Builder.Cs(0, "callsubr", "return")];
        var tooMany = new List<object> { 0, 100, "hsbw" };
        for (int k = 0; k < 60; k++) tooMany.Add(1);
        (string, byte[])[] glyphs =
        [
            ("A", Type1Builder.Cs(0, 500, "hsbw", 0, 0, "rmoveto", 0, "callsubr", "endchar")),
            ("B", Type1Builder.Cs(0, 500, "hsbw", 1, 2, 3, 9, 1, "callothersubr", "endchar")),
            ("C", Type1Builder.Cs([.. tooMany])),
            ("D", [.. Type1Builder.Cs(0, 500, "hsbw"), 255, 1]),
        ];
        var program = Type1Builder.Build(glyphs, subrs, CustomEncoding.Replace("/Aacute", "/B").Replace("/flexy", "/C").Replace("/big", "/D"));
        var font = Factory.Create(Font(program), R);
        foreach (char c in "ABCD")
        {
            var path = Outline(font, c);
            Assert.True(path.IsEmpty);
        }

        // Every cut of the program, and noise after the eexec, gives a font without throwing.
        for (int length = 0; length < program.Length; length += 37)
        {
            var cut = Factory.Create(Font(program[..length]), R);
            foreach (char c in "ABCD") Outline(cut, c);
        }
        var noise = new byte[2000];
        new Random(1).NextBytes(noise);
        var noisy = Factory.Create(Font([.. "%!FontType1\n/Encoding StandardEncoding def\ncurrentfile eexec\n"u8.ToArray(), .. noise]), R);
        Outline(noisy, 'A');
    }
}
