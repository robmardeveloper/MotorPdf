using System.Text;
using MotorPdf.Codecs.Fonts.CMaps;

namespace MotorPdf.Codecs.Tests;

public class CMapTests
{
    private static CMap Parse(string text, DecodeLimits? limits = null) =>
        CMap.Parse(Encoding.ASCII.GetBytes(text), limits ?? DecodeLimits.Default);

    private const string Mixed = """
        %!PS-Adobe-3.0 Resource-CMap
        /CIDInit /ProcSet findresource begin
        12 dict begin begincmap
        /CMapName /Test-H def
        /WMode 1 def
        2 begincodespacerange
        <00> <80>
        <8140> <9FFC>
        endcodespacerange
        2 begincidrange
        <20> <7E> 1
        <8140> <817E> 633
        endcidrange
        1 begincidchar
        <41> 999
        endcidchar
        endcmap CMapName currentdict /CMap defineresource pop end end
        """;

    [Fact]
    public void Codespaces_SplitMixedLengths()
    {
        var m = Parse(Mixed);
        byte[] text = [0x41, 0x81, 0x41, 0x20];
        int pos = 0;
        var codes = new List<(uint, int)>();
        while (pos < text.Length) codes.Add((m.ReadCode(text, ref pos, out int len), len));
        Assert.Equal([(0x41u, 1), (0x8141u, 2), (0x20u, 1)], codes);
        Assert.Equal("Test-H", m.Name);
        Assert.True(m.IsVertical);
    }

    [Fact]
    public void Cids_FromRangesAndChars()
    {
        var m = Parse(Mixed);
        Assert.Equal(999, m.Cid(0x41));       // cidchar wins over the range
        Assert.Equal(1, m.Cid(0x20));
        Assert.Equal(2, m.Cid(0x21));
        Assert.Equal(634, m.Cid(0x8141));
        Assert.Null(m.Cid(0x7F));
    }

    [Fact]
    public void Codespaces_NoMatchStillMovesOn()
    {
        var m = Parse(Mixed);
        byte[] text = [0xA0, 0xFF];        // 0xA0 starts no range: shortest length
        int pos = 0;
        m.ReadCode(text, ref pos, out int len);
        Assert.Equal(1, len);
        byte[] partial = [0x81, 0x00];     // first byte of a two-byte range, second byte out of range
        pos = 0;
        Assert.Equal(0x8100u, m.ReadCode(partial, ref pos, out len));
        Assert.Equal(2, len);
        byte[] cut = [0x81];               // truncated code at the end
        pos = 0;
        m.ReadCode(cut, ref pos, out len);
        Assert.Equal(1, pos);
    }

    [Fact]
    public void Codespaces_InvalidCodeTakesTheLongestPartialMatch()
    {
        // 9.7.6.3 b: the four-byte range matches two bytes of 81 30 FF FF and the two-byte one only the first,
        // so the invalid code is four bytes long. With partial matches of the same length the shorter range wins.
        var m = Parse("""
            3 begincodespacerange
            <00> <7F>
            <8140> <9FFC>
            <81308130> <8139FE39>
            endcodespacerange
            """);
        byte[] text = [0x81, 0x30, 0xFF, 0xFF];
        int pos = 0;
        Assert.Equal(0x8130FFFFu, m.ReadCode(text, ref pos, out int len, out bool valid));
        Assert.Equal(4, len);
        Assert.False(valid);
        byte[] tie = [0x81, 0x00, 0x00, 0x00];
        pos = 0;
        m.ReadCode(tie, ref pos, out len, out valid);
        Assert.Equal(2, len);
        Assert.False(valid);
        byte[] good = [0x81, 0x41];
        pos = 0;
        m.ReadCode(good, ref pos, out len, out valid);
        Assert.Equal(2, len);
        Assert.True(valid);
    }

    [Fact]
    public void Notdef_CharsAndRangesGiveOneCidPerRange()
    {
        var m = Parse("""
            1 begincodespacerange <00> <FF> endcodespacerange
            1 begincidrange <20> <7E> 1 endcidrange
            1 beginnotdefrange <00> <1F> 500 endnotdefrange
            1 beginnotdefchar <7F> 600 endnotdefchar
            """);
        Assert.Null(m.Cid(0x10));
        Assert.Equal(500, m.NotdefCid(0x00));
        Assert.Equal(500, m.NotdefCid(0x1F));   // every code of the range maps to the same CID
        Assert.Equal(600, m.NotdefCid(0x7F));
        Assert.Null(m.NotdefCid(0x80));
        Assert.Equal(1, m.Cid(0x20));
    }

    [Fact]
    public void UseCMap_OwnRangesWinOverInheritedSingleCodes()
    {
        // 9.7.5.4: the used CMap only fills what this one does not map, whatever kind of entry it has.
        Func<string, CMap?> used = name => name == "Base" ? Parse("""
            1 begincodespacerange <0000> <FFFF> endcodespacerange
            1 begincidchar <0005> 77 endcidchar
            1 beginnotdefchar <0009> 88 endnotdefchar
            1 beginbfchar <0005> <0041> endbfchar
            """) : null;
        var m = CMap.Parse(Encoding.ASCII.GetBytes("""
            /Base usecmap
            1 begincidrange <0000> <0006> 100 endcidrange
            """), DecodeLimits.Default, useCMap: used);
        Assert.Equal(105, m.Cid(5));            // own range, not the inherited 77
        Assert.Null(m.Cid(7));
        Assert.Equal(88, m.NotdefCid(9));       // notdef mappings are inherited too
        Assert.Equal("A", m.Text(5));
        byte[] two = [0x00, 0x05];
        int pos = 0;
        Assert.Equal(5u, m.ReadCode(two, ref pos, out int len));   // the codespaces are inherited
        Assert.Equal(2, len);
    }

    [Fact]
    public void ToUnicode_CharsRangesArraysAndLigatures()
    {
        var m = Parse("""
            1 begincodespacerange <0000> <FFFF> endcodespacerange
            2 beginbfchar
            <0003> <0020>
            <0010> <00660069>
            endbfchar
            2 beginbfrange
            <0020> <0022> <0041>
            <0030> <0031> [<0061> <D83DDE00>]
            endbfrange
            """);
        Assert.Equal(" ", m.Text(3));
        Assert.Equal("fi", m.Text(0x10));
        Assert.Equal("A", m.Text(0x20));
        Assert.Equal("C", m.Text(0x22));
        Assert.Equal("a", m.Text(0x30));
        Assert.Equal("\U0001F600", m.Text(0x31));
        Assert.Null(m.Text(0x23));
    }

    [Fact]
    public void UseCMap_IdentityAndPredefined()
    {
        var m = Parse("/Identity-H usecmap 1 begincidchar <0005> 77 endcidchar");
        Assert.Equal(77, m.Cid(5));
        Assert.Equal(6, m.Cid(6));            // inherited identity
        Assert.True(m.IsIdentity);
        Assert.NotNull(CMap.Predefined("Identity-V"));
        Assert.True(CMap.Predefined("Identity-V")!.IsVertical);
        Assert.Null(CMap.Predefined("UniGB-UCS2-H"));
        byte[] two = [0x12, 0x34];
        int pos = 0;
        Assert.Equal(0x1234u, CMap.Identity(false).ReadCode(two, ref pos, out _));
    }

    [Fact]
    public void Garbage_DoesNotThrow()
    {
        var rnd = new Random(7);
        for (int i = 0; i < 50; i++)
        {
            var data = new byte[rnd.Next(0, 400)];
            rnd.NextBytes(data);
            CMap.Parse(data, DecodeLimits.Default);
        }
        Parse("begincodespacerange <00> endcodespacerange beginbfrange <00> <FF> 12 endbfrange (unterminated <41");
    }

    [Fact]
    public void TooManyEntries_HitsTheLimit()
    {
        var sb = new StringBuilder("1 begincodespacerange <000000> <FFFFFF> endcodespacerange\n");
        sb.Append("100 begincidchar\n");
        for (int i = 0; i <= CMap.MaxEntries; i++) sb.Append($"<{i:X6}> 1\n");
        Assert.Throws<PdfLimitException>(() => Parse(sb.ToString()));
    }

    [Fact]
    public void AdobeCMaps_AllLoad()
    {
        var names = AdobeCMaps.Names.ToList();
        Assert.Equal(189, names.Count);
        foreach (var name in names)
        {
            var map = AdobeCMaps.Load(name, DecodeLimits.Default);
            Assert.NotNull(map);
            Assert.True(map.HasCodespaces, name);
        }
        Assert.Null(AdobeCMaps.Load("No-Such-CMap", DecodeLimits.Default));
        Assert.Same(AdobeCMaps.Load("90ms-RKSJ-H", DecodeLimits.Default), AdobeCMaps.Load("90ms-RKSJ-H", DecodeLimits.Default));
    }

    [Fact]
    public void AdobeCMaps_ShiftJisMixedLengths()
    {
        var map = CMap.Named("90ms-RKSJ-H", DecodeLimits.Default)!;
        byte[] text = [0x41, 0x81, 0x40];
        int pos = 0;
        Assert.Equal(264, map.Cid(map.ReadCode(text, ref pos, out int n1)));   // <20>..<7D> start at CID 231
        Assert.Equal(633, map.Cid(map.ReadCode(text, ref pos, out int n2)));
        Assert.Equal((1, 2), (n1, n2));
        Assert.False(map.IsVertical);
    }

    [Fact]
    public void AdobeCMaps_VerticalUsesTheHorizontalOne()
    {
        var map = CMap.Named("90ms-RKSJ-V", DecodeLimits.Default)!;
        Assert.True(map.IsVertical);
        Assert.Equal(7887, map.Cid(0x8141));   // its own vertical form
        Assert.Equal(633, map.Cid(0x8140));    // from 90ms-RKSJ-H through usecmap
    }

    [Fact]
    public void AdobeCMaps_UnicodeOnes()
    {
        Assert.Equal(843, CMap.Named("UniJIS-UCS2-H", DecodeLimits.Default)!.Cid(0x3042));
        var utf16 = CMap.Named("UniJIS-UTF16-H", DecodeLimits.Default)!;
        byte[] text = [0xD8, 0x40, 0xDC, 0x0B];
        int pos = 0;
        Assert.Equal(13839, utf16.Cid(utf16.ReadCode(text, ref pos, out int length)));
        Assert.Equal(4, length);
    }
}
