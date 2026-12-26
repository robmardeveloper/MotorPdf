using MotorPdf.Core.Content;

namespace MotorPdf.Core.Tests;

// Text state and text showing in the interpreter (9.3, 9.4, 9.7.4.3), with the boxes of FakeFont: at size 10
// each glyph is 5 wide and 10 high and advances 5, or 10 down in vertical writing.
public partial class InterpreterTests
{
    private const string TextFonts = "/Resources << /Font << /F << /Type /Font >> /V << /Type /Font /V true >> >> >>";

    private static RecordingDevice RenderText(string content)
    {
        var doc = Open("/MediaBox [0 0 200 100] " + TextFonts, content);
        var device = new RecordingDevice(200, 100);
        PageRenderer.Render(doc, doc.Pages[0], device);
        return device;
    }

    /// <summary>Where each glyph starts, in device pixels: the first point of every box.</summary>
    private static List<(double X, double Y)> Origins(PdfPath path)
    {
        var sink = new PointSink();
        path.WriteTo(sink, Matrix.Identity);
        return sink.Starts;
    }

    private static List<(double X, double Y)> Origins(RecordingDevice device) =>
        device.Fills.SelectMany(f => Origins(f.Path)).ToList();

    private sealed class PointSink : IPathSink
    {
        public List<(double X, double Y)> Starts { get; } = [];
        public List<(double X, double Y)> Points { get; } = [];
        public void MoveTo(double x, double y)
        {
            Starts.Add((Math.Round(x, 6), Math.Round(y, 6)));
            Points.Add((Math.Round(x, 6), Math.Round(y, 6)));
        }
        public void LineTo(double x, double y) => Points.Add((Math.Round(x, 6), Math.Round(y, 6)));
        public void CubicTo(double x1, double y1, double x2, double y2, double x3, double y3) => LineTo(x3, y3);
        public void Close() { }
    }

    [Fact]
    public void Char_and_word_spacing_move_the_next_glyph()
    {
        // a, space, b: Tc after every glyph, Tw only after the space.
        var device = RenderText("BT /F 10 Tf 2 Tc 3 Tw 10 20 Td (a b) Tj ET");
        Assert.Equal(new[] { (10.0, 80.0), (17.0, 80.0), (27.0, 80.0) }, Origins(device));
    }

    [Fact]
    public void Horizontal_scaling_squeezes_the_glyphs_and_the_advance()
    {
        var device = RenderText("BT /F 10 Tf 50 Tz 2 Tc 10 20 Td (ab) Tj ET");
        Assert.Equal(new[] { (10.0, 80.0), (13.5, 80.0) }, Origins(device));
        var sink = new PointSink();
        device.Fills[0].Path.WriteTo(sink, Matrix.Identity);
        Assert.Equal((12.5, 80.0), sink.Points[1]); // the box is 2.5 wide instead of 5
    }

    [Fact]
    public void Leading_moves_t_star_quote_and_double_quote_to_the_next_line()
    {
        var device = RenderText(
            "BT /F 10 Tf 12 TL 10 50 Td (a) Tj T* (b) Tj (c) ' 3 1 (d d) \" 0 -5 TD (e) Tj T* (f) Tj ET");
        Assert.Equal(new[]
        {
            (10.0, 50.0), // a
            (10.0, 62.0), // b, one line of 12 down
            (10.0, 74.0), // c, the quote moves a line first
            (10.0, 86.0), (16.0, 86.0), (25.0, 86.0), // d d with Tw 3 and Tc 1 set by the double quote
            (10.0, 91.0), // e, TD moves 5 down and sets the leading to 5
            (10.0, 96.0), // f
        }, Origins(device));
    }

    [Fact]
    public void Rise_lifts_the_glyphs_without_moving_the_line()
    {
        var device = RenderText("BT /F 10 Tf 4 Ts 10 20 Td (a) Tj 0 Ts (b) Tj ET");
        Assert.Equal(new[] { (10.0, 76.0), (15.0, 80.0) }, Origins(device));
    }

    [Theory]
    [InlineData(100, 10.0, 25.0)]
    [InlineData(50, 10.0, 17.5)] // the adjustments are scaled by Tz too
    public void Tj_array_numbers_move_the_next_glyph_back(int scaling, double b, double c)
    {
        var device = RenderText($"BT /F 10 Tf {scaling} Tz 10 20 Td [(a) 500 (b) -1000 (c)] TJ ET");
        Assert.Equal(new[] { (10.0, 80.0), (b, 80.0), (c, 80.0) }, Origins(device));
    }

    [Theory]
    [InlineData("0", "fill fill")]
    [InlineData("1", "stroke fill")]
    [InlineData("2", "fill stroke fill")]
    [InlineData("3", "fill")]
    [InlineData("4", "fill fill clip")]
    [InlineData("5", "stroke fill clip")]
    [InlineData("6", "fill stroke fill clip")]
    [InlineData("7", "fill clip")]
    [InlineData("9", "fill clip")]  // out of range: the nearest mode
    [InlineData("-1", "fill fill")]
    public void Render_modes_fill_stroke_and_clip_at_et(string mode, string events)
    {
        // The rectangle after the text shows that the clip waits for ET.
        var device = RenderText($"BT /F 10 Tf {mode} Tr 10 20 Td (a) Tj 0 0 1 1 re f ET");
        Assert.Equal(events.Split(' '), device.Events);
    }

    [Fact]
    public void Clip_modes_gather_every_glyph_of_the_text_object()
    {
        var device = RenderText("BT /F 10 Tf 7 Tr 10 20 Td (a) Tj (b) Tj ET 0 0 1 1 re f");
        var clip = Assert.Single(device.Clips);
        Assert.Equal(new[] { (10.0, 80.0), (15.0, 80.0) }, Origins(clip));
        Assert.Equal(FillRule.NonZero, Assert.Single(device.ClipRules));
    }

    [Fact]
    public void Vertical_writing_goes_down_from_the_glyph_origin()
    {
        // The box starts at the origin moved by (-0.25, -0.88) of the size, and each glyph moves 10 down.
        var device = RenderText("BT /V 10 Tf 100 50 Td (ab) Tj ET");
        Assert.Equal(new[] { (97.5, 58.8), (97.5, 68.8) }, Origins(device));
    }

    [Fact]
    public void Vertical_writing_adds_char_spacing_and_ignores_horizontal_scaling_in_the_advance()
    {
        // ty = w1 * Tfs + Tc: -10 + 2 moves 8 down. Tz squeezes the box but not the advance.
        var device = RenderText("BT /V 10 Tf 2 Tc 50 Tz 100 50 Td (ab) Tj ET");
        Assert.Equal(new[] { (98.75, 58.8), (98.75, 66.8) }, Origins(device));
    }

    [Fact]
    public void Vertical_writing_moves_tj_array_numbers_down()
    {
        // A positive number is subtracted from the vertical coordinate: 500 moves the next glyph 5 down.
        var device = RenderText("BT /V 10 Tf 100 50 Td [(a) 500 (b)] TJ ET");
        Assert.Equal(new[] { (97.5, 58.8), (97.5, 73.8) }, Origins(device));
    }
}
