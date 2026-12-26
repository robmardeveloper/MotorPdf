using MotorPdf.Core.Content;

namespace MotorPdf.Core.Tests;

// Annotation flags that change where or whether an appearance is drawn (12.5.3), and where the glyphs of a Type3
// font find their resources (9.6.5 and 7.8.3).
public partial class InterpreterTests
{
    /// <summary>A page of 200 × 100 with the given /Rotate and one annotation whose appearance fills /Rect [10 50 50 70].</summary>
    private static RecordingDevice RenderRotatedAnnotation(int rotate, string subtype, string flags)
    {
        var pdf = TestPdf.Simple($"/MediaBox [0 0 200 100] /Rotate {rotate} /Annots [4 0 R]");
        pdf.Object(4, $"<< /Type /Annot /Subtype /{subtype} {flags} /Rect [10 50 50 70] /AP << /N 5 0 R >> >>");
        Stream(pdf, 5, "/Subtype /Form /BBox [0 0 40 20]", TestPdf.Latin1("0 0 40 20 re f"));
        pdf.ClassicXref("<< /Size 100 /Root 1 0 R >>");
        var doc = ParsedDocument.Open(pdf.ToArray(), Parts(null));
        var (width, height) = doc.Pages[0].SizeInPoints;
        var device = new RecordingDevice((int)width, (int)height);
        PageRenderer.Render(doc, doc.Pages[0], device);
        return device;
    }

    private static (double X0, double Y0, double X1, double Y1) Bounds(RecordingDevice device)
    {
        var corners = Corners(device);
        return (Math.Round(corners.Min(c => c.X), 6), Math.Round(corners.Min(c => c.Y), 6),
            Math.Round(corners.Max(c => c.X), 6), Math.Round(corners.Max(c => c.Y), 6));
    }

    [Theory]
    // Rotate 90 shows the user point (x, y) at (y, x). The top-left corner of /Rect, (10, 70), is at (70, 10).
    [InlineData(90, "Square", "", 50, 10, 70, 50)]          // turned with the page: 20 wide, 40 high
    [InlineData(90, "Square", "/F 16", 70, 10, 110, 30)]    // NoRotate: upright, 40 × 20, hanging from (70, 10)
    [InlineData(90, "Text", "", 70, 10, 110, 30)]           // Text always behaves as NoRotate (12.5.6.4)
    [InlineData(90, "Text", "/F 16", 70, 10, 110, 30)]
    // Rotate 270 shows (x, y) at (100 - y, 200 - x). The corner (10, 70) is at (30, 190).
    [InlineData(270, "Square", "", 30, 150, 50, 190)]
    [InlineData(270, "Square", "/F 16", 30, 190, 70, 210)]
    // Rotate 180 shows (x, y) at (200 - x, y). The corner (10, 70) is at (190, 70).
    [InlineData(180, "Square", "", 150, 50, 190, 70)]
    [InlineData(180, "Square", "/F 16", 190, 70, 230, 90)]
    // Without /Rotate the flag changes nothing.
    [InlineData(0, "Square", "/F 16", 10, 30, 50, 50)]
    [InlineData(0, "Text", "", 10, 30, 50, 50)]
    public void No_rotate_keeps_the_appearance_upright_about_its_top_left_corner(int rotate, string subtype, string flags,
        double x0, double y0, double x1, double y1)
    {
        Assert.Equal((x0, y0, x1, y1), Bounds(RenderRotatedAnnotation(rotate, subtype, flags)));
    }

    [Fact]
    public void No_zoom_changes_nothing()
    {
        // NoZoom (8) is not applied: the scale of a drawing is an output resolution, not a zoom.
        foreach (var rotate in new[] { 0, 90 })
            Assert.Equal(Bounds(RenderRotatedAnnotation(rotate, "Square", "")), Bounds(RenderRotatedAnnotation(rotate, "Square", "/F 8")));
    }

    [Theory]
    [InlineData("Square", true, 1)]       // a standard type is drawn: Invisible is only about unknown types
    [InlineData("Projection", true, 1)]   // a type that came in PDF 2.0 is a standard type too
    [InlineData("Custom", false, 1)]      // an unknown type without the flag: its /AP is drawn
    [InlineData("Custom", true, 0)]       // with it, nothing
    public void Invisible_hides_only_annotations_of_unknown_types(string subtype, bool invisible, int fills)
    {
        foreach (var print in new[] { false, true })
        {
            // On paper the Print flag (4) is set too, so only Invisible decides.
            int flags = (invisible ? 1 : 0) | (print ? 4 : 0);
            var pdf = TestPdf.Simple("/MediaBox [0 0 200 100] /Annots [4 0 R]");
            pdf.Object(4, $"<< /Type /Annot /Subtype /{subtype} /F {flags} /Rect [0 0 20 20] /AP << /N 5 0 R >> >>");
            Stream(pdf, 5, "/Subtype /Form /BBox [0 0 10 10]", TestPdf.Latin1("0 0 10 10 re f"));
            Assert.Equal(fills, RenderDocument(pdf, print).Fills.Count);
        }
    }

    [Theory]
    // The glyph draws /X. The page's /X is red and the form's is blue.
    [InlineData("", "/X", 1.0)]                                   // no /Resources: the page's (9.6.4)
    [InlineData("", "/Y", 0.5)]                                   // a name only the form has: the form's
    [InlineData("/Resources << /XObject << /X 9 0 R >> >>", "/X", 0.25)] // the font's own always win
    [InlineData("", "/X", 0.75, "/Resources << /XObject << /X 12 0 R >> >>")] // the glyph stream's own, before the page's
    [InlineData("/Resources << /XObject << /X 9 0 R >> >>", "/X", 0.75, "/Resources << /XObject << /X 12 0 R >> >>")] // and before the font's
    public void A_type3_font_without_resources_reads_the_page_resources_first(string fontResources, string name, double red,
        string glyphResources = "")
    {
        var pdf = TestPdf.Simple("/MediaBox [0 0 200 100] /Contents 4 0 R /Resources << /XObject << /F 5 0 R /X 6 0 R >> >>");
        Stream(pdf, 4, "", TestPdf.Latin1("/F Do"));
        Stream(pdf, 5, "/Subtype /Form /BBox [0 0 200 100] /Resources << /Font << /T 10 0 R >> /XObject << /X 7 0 R /Y 8 0 R >> >>",
            TestPdf.Latin1("BT /T 10 Tf 0 0 Td (A) Tj ET"));
        Stream(pdf, 6, "/Subtype /Form /BBox [0 0 1000 1000]", TestPdf.Latin1("1 0 0 rg 0 0 10 10 re f"));
        Stream(pdf, 7, "/Subtype /Form /BBox [0 0 1000 1000]", TestPdf.Latin1("0 0 1 rg 0 0 10 10 re f"));
        Stream(pdf, 8, "/Subtype /Form /BBox [0 0 1000 1000]", TestPdf.Latin1("0.5 0 0 rg 0 0 10 10 re f"));
        Stream(pdf, 9, "/Subtype /Form /BBox [0 0 1000 1000]", TestPdf.Latin1("0.25 0 0 rg 0 0 10 10 re f"));
        pdf.Object(10, $"<< /Type /Font /Subtype /Type3 /CharProcs << /g 11 0 R >> {fontResources} >>");
        Stream(pdf, 11, glyphResources, TestPdf.Latin1($"500 0 d0 {name} Do"));
        Stream(pdf, 12, "/Subtype /Form /BBox [0 0 1000 1000]", TestPdf.Latin1("0.75 0 0 rg 0 0 10 10 re f"));
        var fill = Assert.Single(RenderDocument(pdf).Fills);
        Assert.Equal(red, ((SolidPaint)fill.Paint).Components[0]);
    }

    [Fact]
    public void The_images_of_a_type3_glyph_are_marked_as_such()
    {
        // The device leaves the images of a glyph where they fall, so it has to know which ones they are.
        var pdf = TestPdf.Simple("/MediaBox [0 0 200 100] /Contents 4 0 R /Resources << /Font << /T 10 0 R >> /XObject << /I 5 0 R >> >>");
        Stream(pdf, 4, "", TestPdf.Latin1("q 10 0 0 10 0 0 cm /I Do Q BT /T 10 Tf 0 0 Td (A) Tj ET q 10 0 0 10 0 0 cm /I Do Q"));
        Stream(pdf, 5, "/Subtype /Image /Width 1 /Height 1 /ColorSpace /DeviceGray /BitsPerComponent 8", [0]);
        pdf.Object(10, "<< /Type /Font /Subtype /Type3 /CharProcs << /g 11 0 R >> >>");
        Stream(pdf, 11, "", TestPdf.Latin1("500 0 d0 /I Do"));
        var images = RenderDocument(pdf).Images;
        Assert.Equal([false, true, false], images.Select(i => i.Image.InGlyph));
    }

    [Fact]
    public void A_clip_the_page_leaves_set_does_not_cut_the_annotations()
    {
        // The contents end with a clip outside q ... Q. The annotation starts from the initial state (12.5.5), so the
        // device state the contents ran in is restored before its fill.
        var pdf = TestPdf.Simple("/MediaBox [0 0 200 100] /Contents 6 0 R /Annots [4 0 R]");
        pdf.Object(4, "<< /Type /Annot /Subtype /Square /Rect [10 50 50 70] /AP << /N 5 0 R >> >>");
        Stream(pdf, 5, "/Subtype /Form /BBox [0 0 40 20]", TestPdf.Latin1("0 0 40 20 re f"));
        Stream(pdf, 6, "", TestPdf.Latin1("100 0 10 10 re W n"));
        var device = RenderDocument(pdf);
        Assert.Equal(2, device.Clips.Count); // the page's clip, then the BBox of the appearance
        Assert.Single(device.Fills);
        Assert.Equal(1, device.RestoresAtFill[0]); // the clip was undone before the annotation was drawn
    }
}

/// <summary>A Type3 font for the tests: every code draws the procedure /g of /CharProcs, with its own /Resources if any.</summary>
internal sealed class FakeType3Font(PdfDictionary font, IPdfResolver resolver) : IPdfFont
{
    public Matrix FontMatrix => new(0.001, 0, 0, 0.001, 0, 0);
    public bool IsVertical => false;
    public GlyphRun ReadGlyph(ReadOnlySpan<byte> text, ref int position)
    {
        int code = text[position++];
        return new GlyphRun(code, code, 0.5, 0, false);
    }
    public void WriteOutline(int glyphId, IPathSink sink) { }
    public PdfStream? GetType3Procedure(int code) =>
        font.GetDictionary(resolver, "CharProcs") is { } procs ? resolver.Resolve(procs.GetRaw("g")) as PdfStream : null;
    public PdfDictionary? Type3Resources => font.GetDictionary(resolver, "Resources");
    public string? ToUnicode(int code) => null;
}
