using System.Buffers;
using System.Text;

namespace MotorPdf.Core.Tests;

// Field text in composite fonts whose CMap has codes of three or four bytes. /T8 reads UTF-8 and /T32 reads four
// byte codes. Each glyph is 1 em wide, so 10 apart at size 10, and the text starts at x 13.
public partial class InterpreterTests
{
    [Fact]
    public void Utf8_font_writes_one_two_three_and_four_byte_letters()
    {
        // A, Ω (2 bytes), 中 (3 bytes) and the G clef U+1D11E (4 bytes), in a UTF-16 text string.
        var device = RenderField("/FT /Tx /DA (/T8 10 Tf) /V <FEFF004103A94E2DD834DD1E>");
        Assert.Equal(new[] { (13.0, 83.0), (23.0, 83.0), (33.0, 83.0), (43.0, 83.0) }, Origins(device));
    }

    [Fact]
    public void Four_byte_font_writes_its_letters()
    {
        var device = RenderField("/FT /Tx /DA (/T32 10 Tf) /V <FEFF00414E2DD834DD1E>");
        Assert.Equal(new[] { (13.0, 83.0), (23.0, 83.0), (33.0, 83.0) }, Origins(device));
    }

    [Fact]
    public void Four_byte_font_splits_a_comb_field_by_code()
    {
        // 98 inside the border in 4 cells of 24.5. Each glyph is 10 wide, so 7.25 in from its cell.
        var device = RenderField("/FT /Tx /DA (/T32 10 Tf) /Ff 16777216 /MaxLen 4 /V (ab)");
        var xs = Origins(device).Select(o => o.X).ToArray();
        Assert.Equal(2, xs.Length);
        for (int i = 0; i < 2; i++) Assert.Equal(11 + 24.5 * i + 7.25, xs[i], 6);
    }

    [Fact]
    public void Letter_with_no_long_code_becomes_the_question_mark()
    {
        // U+FFFF is no character the fake font shows, so it takes the code of "?".
        var device = RenderField("/FT /Tx /DA (/T32 10 Tf) /V <FEFF0041FFFF>");
        Assert.Equal(2, Origins(device).Count);
    }
}

/// <summary>
/// A composite font whose CMap reads UTF-8, or codes of four bytes. The code is the character and its glyph, a box
/// 1 em wide. A broken or short code reads as glyph 0, which has no character.
/// </summary>
internal sealed class FakeLongCodeFont(bool fourBytes) : IPdfFont
{
    public Matrix FontMatrix => new(0.001, 0, 0, 0.001, 0, 0);
    public bool IsVertical => false;

    public GlyphRun ReadGlyph(ReadOnlySpan<byte> text, ref int position)
    {
        var rest = text[position..];
        if (fourBytes)
        {
            int n = Math.Min(4, rest.Length);
            position += n;
            if (n < 4) return new GlyphRun(0, 0, 1, 0, false);
            int code = rest[0] << 24 | rest[1] << 16 | rest[2] << 8 | rest[3];
            return new GlyphRun(code, code, 1, 0, false);
        }
        var status = Rune.DecodeFromUtf8(rest, out var rune, out int used);
        position += Math.Max(used, 1);
        return status == OperationStatus.Done ? new GlyphRun(rune.Value, rune.Value, 1, 0, false) : new GlyphRun(0, 0, 1, 0, false);
    }

    public void WriteOutline(int glyphId, IPathSink sink)
    {
        sink.MoveTo(0, 0);
        sink.LineTo(1000, 0);
        sink.LineTo(1000, 1000);
        sink.Close();
    }

    public PdfStream? GetType3Procedure(int code) => null;
    public PdfDictionary? Type3Resources => null;
    public string? ToUnicode(int code) =>
        code >= 0x20 && code != 0xFFFF && Rune.IsValid(code) ? char.ConvertFromUtf32(code) : null;
}
