using MotorPdf.Core.Content;

namespace MotorPdf.Core.Tests;

// The glyph outlines kept by the document (GlyphCache): each glyph of each font is built once, and what is drawn
// from the copy kept is what the font itself would draw.
public partial class InterpreterTests
{
    private const string TwoBoxFonts = "/Resources << /Font << /F << /Type /Font /Width 500 >> /G << /Type /Font /Width 300 >> >> >>";

    private static (RecordingDevice Device, BoxFonts Fonts) RenderBoxes(string content)
    {
        var pdf = TestPdf.Simple("/MediaBox [0 0 200 100] " + TwoBoxFonts + " /Contents 4 0 R");
        Stream(pdf, 4, "", TestPdf.Latin1(content));
        pdf.ClassicXref("<< /Size 100 /Root 1 0 R >>");
        var fonts = new BoxFonts();
        var doc = ParsedDocument.Open(pdf.ToArray(), new EngineParts { Filters = [new TestFlate()], ImageCodecs = [], Fonts = fonts, Graphics = new FakeGraphics() });
        var device = new RecordingDevice(200, 100);
        PageRenderer.Render(doc, doc.Pages[0], device);
        return (device, fonts);
    }

    /// <summary>The corners of every box drawn, in device pixels.</summary>
    private static List<(double X, double Y)> Corners(RecordingDevice device)
    {
        var sink = new PointSink();
        foreach (var (path, _) in device.Fills) path.WriteTo(sink, Matrix.Identity);
        return sink.Points;
    }

    [Fact]
    public void Each_glyph_of_a_font_is_built_once_however_often_it_is_shown()
    {
        var (device, fonts) = RenderBoxes("BT /F 10 Tf 10 20 Td (aab) Tj (ba) Tj ET");
        Assert.Equal(2, fonts.Built["F"].Outlines); // a and b
        Assert.Equal(new[] { (10.0, 80.0), (15.0, 80.0), (20.0, 80.0), (25.0, 80.0), (30.0, 80.0) }, Origins(device));
    }

    [Fact]
    public void The_same_glyph_id_in_another_font_gets_that_fonts_own_outline()
    {
        var (device, fonts) = RenderBoxes("BT /F 10 Tf 10 20 Td (a) Tj /G 10 Tf (a) Tj ET");
        Assert.Equal(1, fonts.Built["F"].Outlines);
        Assert.Equal(1, fonts.Built["G"].Outlines);
        // F draws a box 5 wide at 10, G one 3 wide right after it at 15.
        Assert.Equal(new[] { (10.0, 80.0), (15.0, 80.0), (15.0, 70.0), (10.0, 70.0), (15.0, 80.0), (18.0, 80.0), (18.0, 70.0), (15.0, 70.0) },
            Corners(device));
    }

    [Fact]
    public void Glyphs_drawn_from_the_cache_match_the_ones_built_for_the_first_time()
    {
        // The second string is drawn from the outlines kept: the same boxes, moved by the advance.
        var (device, _) = RenderBoxes("BT /F 10 Tf 10 20 Td (ab) Tj ET BT /F 10 Tf 10 50 Td (ab) Tj ET");
        var first = Corners(device).Take(8).Select(p => (p.X, p.Y - 30));
        Assert.Equal(first, Corners(device).Skip(8));
    }

    /// <summary>Boxes as wide as the font's /Width, that count how many outlines each font was asked for.</summary>
    internal sealed class BoxFonts : IFontFactory
    {
        public Dictionary<string, BoxFont> Built { get; } = [];

        public IPdfFont Create(PdfDictionary fontDictionary, IPdfResolver resolver)
        {
            var width = fontDictionary.GetRaw("Width") is PdfInteger w ? (int)w.Value : 500;
            var font = new BoxFont(width);
            Built[width == 500 ? "F" : "G"] = font;
            return font;
        }
    }

    internal sealed class BoxFont(int width) : IPdfFont
    {
        public int Outlines;
        public Matrix FontMatrix => new(0.001, 0, 0, 0.001, 0, 0);
        public bool IsVertical => false;
        public GlyphRun ReadGlyph(ReadOnlySpan<byte> text, ref int position)
        {
            int code = text[position++];
            return new GlyphRun(code, code, width / 1000.0, 0, code == 32);
        }
        public void WriteOutline(int glyphId, IPathSink sink)
        {
            Interlocked.Increment(ref Outlines);
            sink.MoveTo(0, 0);
            sink.LineTo(width, 0);
            sink.LineTo(width, 1000);
            sink.LineTo(0, 1000);
            sink.Close();
        }
        public PdfStream? GetType3Procedure(int code) => null;
        public PdfDictionary? Type3Resources => null;
        public string? ToUnicode(int code) => null;
    }
}
