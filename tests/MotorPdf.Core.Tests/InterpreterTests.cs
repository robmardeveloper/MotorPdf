using MotorPdf.Core.Content;

namespace MotorPdf.Core.Tests;

public partial class InterpreterTests
{
    // ---------------------------------------------------------------- parser

    [Fact]
    public void Parser_gives_operands_and_operators()
    {
        var p = new ContentParser(TestPdf.Latin1("1 0.5 /Name (str) [1 2] << /A 1 >> true null op1 op2"), 64);
        Assert.True(p.Next(out var op));
        Assert.Equal("op1", op);
        Assert.Equal(8, p.Operands.Count);
        Assert.IsType<PdfInteger>(p.Operands[0]);
        Assert.IsType<PdfReal>(p.Operands[1]);
        Assert.Equal(PdfName.Get("Name"), p.Operands[2]);
        Assert.IsType<PdfArray>(p.Operands[4]);
        Assert.IsType<PdfDictionary>(p.Operands[5]);
        Assert.True(p.Next(out op));
        Assert.Equal("op2", op);
        Assert.Empty(p.Operands);
        Assert.False(p.Next(out _));
    }

    [Fact]
    public void Inline_image_is_one_stream_operand_with_full_key_names()
    {
        var content = TestPdf.Latin1("BI /W 2 /H 1 /BPC 8 /CS /G ID EI EI Q");
        var p = new ContentParser(content, 64);
        Assert.True(p.Next(out var op));
        Assert.Equal("BI", op);
        var image = Assert.IsType<PdfStream>(Assert.Single(p.Operands));
        Assert.Equal(PdfName.Get("DeviceGray"), image.Dictionary.GetRaw("ColorSpace"));
        Assert.Equal(8, ((PdfInteger)image.Dictionary.GetRaw("BitsPerComponent")!).Value);
        // Without a filter the length comes from W x H x BPC, so the "EI" inside the data is not the end.
        Assert.Equal("EI"u8.ToArray(), image.Encoded.ToArray());
        Assert.True(p.Next(out op));
        Assert.Equal("Q", op);
    }

    // ---------------------------------------------------------------- page matrix

    [Theory]
    [InlineData(0, 0, 0, 0, 100)]     // bottom-left of the crop box
    [InlineData(0, 200, 100, 200, 0)] // top-right
    [InlineData(90, 0, 0, 0, 0)]      // rotated clockwise: bottom-left goes to the top-left
    [InlineData(90, 0, 100, 100, 0)]
    [InlineData(180, 0, 0, 200, 0)]
    [InlineData(270, 0, 0, 100, 200)]
    public void Page_matrix_maps_the_crop_box_onto_the_device(int rotate, double x, double y, double px, double py)
    {
        var doc = Open($"/MediaBox [0 0 200 100] /Rotate {rotate}", "");
        var page = doc.Pages[0];
        var (w, h) = page.SizeInPoints;
        var m = PageRenderer.PageMatrix(page, (int)w, (int)h);
        var (dx, dy) = m.Transform(x, y);
        Assert.Equal(px, dx, 6);
        Assert.Equal(py, dy, 6);
    }

    [Fact]
    public void Page_matrix_honours_the_crop_box_origin()
    {
        var doc = Open("/MediaBox [0 0 400 400] /CropBox [100 50 300 150]", "");
        var m = PageRenderer.PageMatrix(doc.Pages[0], 200, 100);
        Assert.Equal((0.0, 100.0), m.Transform(100, 50));
        Assert.Equal((200.0, 0.0), m.Transform(300, 150));
    }

    [Fact]
    public void User_unit_scales_the_size_in_points()
    {
        var doc = Open("/MediaBox [0 0 200 100] /UserUnit 2", "");
        Assert.Equal((400.0, 200.0), doc.Pages[0].SizeInPoints);
        Assert.Equal((200, 100), doc.Pages[0].PixelSize(200));
    }

    // ---------------------------------------------------------------- drawing

    [Fact]
    public void Rectangle_fill_reaches_the_device_in_pixels_with_its_colour()
    {
        var device = Render("0 0 1 rg 10 20 30 40 re f");
        var fill = Assert.Single(device.Fills);
        Assert.Equal(new[] { 0.0, 0.0, 1.0 }, ((SolidPaint)fill.Paint).Components);
        Assert.Equal("DeviceRGB", ((SolidPaint)fill.Paint).Space.Name);
        // y is flipped: the page is 100 high
        Assert.Equal(10, fill.Path.Points[0], 6);
        Assert.Equal(80, fill.Path.Points[1], 6);
    }

    [Fact]
    public void Stroke_gets_the_user_path_and_the_ctm()
    {
        var device = Render("2 0 0 2 0 0 cm 5 w 0 0 m 10 10 l S");
        var stroke = Assert.Single(device.Strokes);
        Assert.Equal(5, stroke.Style.LineWidth);
        Assert.Equal(2, stroke.Ctm.A);
        Assert.Equal(-2, stroke.Ctm.D);
        Assert.Equal(10, stroke.Path.Points[2]);
    }

    [Fact]
    public void Unbalanced_q_is_unwound_and_extra_Q_is_ignored()
    {
        var device = Render("Q Q q q q 0 0 1 1 re W n Q");
        Assert.Equal(device.Saves, device.Restores);
        Assert.Equal(4, device.Saves); // the three q, plus the state the page contents run in
        Assert.Single(device.Clips);
    }

    [Fact]
    public void A_broken_operator_does_not_stop_the_page()
    {
        var device = Render("1 2 3 m (x) 0 0 10 10 re /Bad cs 0.5 g f");
        Assert.Single(device.Fills);
    }

    [Fact]
    public void Operator_budget_stops_the_page()
    {
        var limits = DecodeLimits.Default with { MaxOperatorsPerPage = 3 };
        var stats = default(RenderStats);
        var device = Render("0 0 10 10 re f 0 0 10 10 re f", limits, s => stats = s);
        Assert.True(stats.Stopped);
        Assert.Single(device.Fills); // re and f ran, the third operator ended the budget
    }

    [Fact]
    public void Form_that_draws_itself_stops_at_the_nesting_guard()
    {
        var pdf = TestPdf.Simple("/MediaBox [0 0 200 100] /Contents 4 0 R /Resources << /XObject << /F 5 0 R >> >>");
        Stream(pdf, 4, "", TestPdf.Latin1("/F Do"));
        Stream(pdf, 5, "/Type /XObject /Subtype /Form /BBox [0 0 10 10] /Resources << /XObject << /F 5 0 R >> >>",
            TestPdf.Latin1("0 0 5 5 re f /F Do"));
        var device = RenderDocument(pdf);
        Assert.Single(device.Fills); // the form runs once, its call to itself is refused
    }

    [Fact]
    public void Form_matrix_and_bbox_clip_apply()
    {
        var pdf = TestPdf.Simple("/MediaBox [0 0 200 100] /Contents 4 0 R /Resources << /XObject << /F 5 0 R >> >>");
        Stream(pdf, 4, "", TestPdf.Latin1("/F Do"));
        Stream(pdf, 5, "/Subtype /Form /BBox [0 0 10 10] /Matrix [1 0 0 1 50 0]", TestPdf.Latin1("0 0 5 5 re f"));
        var device = RenderDocument(pdf);
        Assert.Single(device.Clips);
        Assert.Equal(50, device.Fills[0].Path.Points[0], 6);
    }

    [Theory]
    [InlineData(274877906944L, 536870912L)] // 2^38 x 2^29: the product wraps around to 0
    [InlineData(4294967296L, 4294967296L)]  // 2^32 x 2^32: also 0
    [InlineData(100000L, 100000L)]          // simply over the limit
    public void An_image_too_big_is_not_drawn_even_when_its_size_wraps_around(long width, long height)
    {
        var pdf = TestPdf.Simple("/MediaBox [0 0 200 100] /Contents 4 0 R /Resources << /XObject << /I 5 0 R >> >>");
        Stream(pdf, 4, "", TestPdf.Latin1("/I Do"));
        Stream(pdf, 5, $"/Type /XObject /Subtype /Image /Width {width} /Height {height} /ColorSpace /DeviceGray /BitsPerComponent 8",
            [0, 0, 0, 0]);
        Assert.Empty(RenderDocument(pdf).Images);
    }

    [Fact]
    public void Inline_image_is_drawn_with_the_ctm()
    {
        var device = Render("q 20 0 0 10 5 5 cm BI /W 2 /H 1 /BPC 8 /CS /RGB ID ÿ\u0000\u0000\u0000ÿ\u0000 EI Q");
        var (image, matrix) = Assert.Single(device.Images);
        Assert.Equal(2, image.Image.Width);
        Assert.Equal(3, image.Image.Components);
        Assert.Equal(20, matrix.A);
        Assert.Equal(-10, matrix.D);
    }

    [Fact]
    public void Contents_array_is_joined_with_newlines()
    {
        var pdf = TestPdf.Simple("/MediaBox [0 0 200 100] /Contents [4 0 R 5 0 R]");
        Stream(pdf, 4, "", TestPdf.Latin1("0 0 10 10 re"));
        Stream(pdf, 5, "", TestPdf.Latin1("f"));
        var device = RenderDocument(pdf);
        Assert.Single(device.Fills);
    }

    [Fact]
    public void Annotation_appearance_is_fitted_to_its_rect()
    {
        var pdf = TestPdf.Simple("/MediaBox [0 0 200 100] /Annots [4 0 R 6 0 R]");
        pdf.Object(4, "<< /Type /Annot /Subtype /Square /Rect [100 0 120 20] /AP << /N 5 0 R >> >>");
        Stream(pdf, 5, "/Subtype /Form /BBox [0 0 10 10]", TestPdf.Latin1("0 0 10 10 re f"));
        pdf.Object(6, "<< /Type /Annot /Subtype /Square /F 2 /Rect [0 0 20 20] /AP << /N 5 0 R >> >>"); // hidden
        var device = RenderDocument(pdf);
        var fill = Assert.Single(device.Fills);
        Assert.Equal(100, fill.Path.Points[0], 6);
        Assert.Equal(100, fill.Path.Points[1], 6);
        Assert.Equal(120, fill.Path.Points[4], 6); // the 10-unit box became 20 units wide
    }

    [Theory]
    [InlineData("/Off", false)]
    [InlineData("/On", true)]
    [InlineData("/AnyOn", true)]
    [InlineData("/AllOn", false)]
    [InlineData("/Expr", false)]   // [/And on off]
    [InlineData("/Missing", true)] // unknown properties never hide anything
    public void Optional_content_hides_what_is_switched_off(string property, bool drawn)
    {
        var pdf = new TestPdf();
        pdf.Object(1, "<< /Type /Catalog /Pages 2 0 R /OCProperties << /OCGs [5 0 R 6 0 R] /D << /OFF [6 0 R] >> >> >>");
        pdf.Object(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        pdf.Object(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 100] /Contents 4 0 R /Resources << /Properties << " +
            "/On 5 0 R /Off 6 0 R /AnyOn << /Type /OCMD /OCGs [5 0 R 6 0 R] >> /AllOn << /Type /OCMD /OCGs [5 0 R 6 0 R] /P /AllOn >> " +
            "/Expr << /Type /OCMD /VE [/And 5 0 R 6 0 R] >> >> >> >>");
        Stream(pdf, 4, "", TestPdf.Latin1($"/OC {property} BDC 0 0 10 10 re f /Span BMC EMC EMC 0 0 5 5 re f"));
        pdf.Object(5, "<< /Type /OCG /Name (on) >>");
        pdf.Object(6, "<< /Type /OCG /Name (off) >>");
        var device = RenderDocument(pdf);
        Assert.Equal(drawn ? 2 : 1, device.Fills.Count); // the fill after EMC is always drawn
    }

    [Theory]
    [InlineData("", "", false)]                          // both View by default: the group hides
    [InlineData("/Intent /View", "", false)]
    [InlineData("/Intent /Design", "", true)]            // a Design group is left out of a normal view
    [InlineData("/Intent [/Design /Other]", "", true)]   // a list without View too
    [InlineData("/Intent [/Design /View]", "", false)]
    [InlineData("/Intent /Design", "/Intent /Design", false)]
    [InlineData("/Intent /Design", "/Intent [/View /Design]", false)]
    [InlineData("/Intent /Design", "/Intent /All", false)]
    [InlineData("/Intent /View", "/Intent /Design", true)]
    [InlineData("/Intent 7", "", false)]                 // unreadable: View
    public void Optional_content_groups_count_only_when_their_intent_matches_the_configuration(
        string groupIntent, string configIntent, bool drawn)
    {
        var pdf = new TestPdf();
        pdf.Object(1, $"<< /Type /Catalog /Pages 2 0 R /OCProperties << /OCGs [5 0 R] /D << /OFF [5 0 R] {configIntent} >> >> >>");
        pdf.Object(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        pdf.Object(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 100] /Contents 4 0 R /Resources << /Properties << /L 5 0 R >> >> >>");
        Stream(pdf, 4, "", TestPdf.Latin1("/OC /L BDC 0 0 10 10 re f EMC"));
        pdf.Object(5, $"<< /Type /OCG /Name (capa) {groupIntent} >>");
        Assert.Equal(drawn ? 1 : 0, RenderDocument(pdf).Fills.Count);
    }

    [Theory]
    [InlineData("", true, false)]          // no flags: on screen only
    [InlineData("/F 4", true, true)]       // Print
    [InlineData("/F 36", false, true)]     // Print and NoView: on paper only
    [InlineData("/F 32", false, false)]    // NoView without Print
    [InlineData("/F 6", false, false)]     // Hidden wins over Print
    public void The_print_flag_decides_which_annotations_print(string flags, bool onScreen, bool onPaper)
    {
        foreach (var (print, drawn) in new[] { (false, onScreen), (true, onPaper) })
        {
            var pdf = TestPdf.Simple("/MediaBox [0 0 200 100] /Annots [4 0 R]");
            pdf.Object(4, $"<< /Type /Annot /Subtype /Square {flags} /Rect [0 0 20 20] /AP << /N 5 0 R >> >>");
            Stream(pdf, 5, "/Subtype /Form /BBox [0 0 10 10]", TestPdf.Latin1("0 0 10 10 re f"));
            Assert.Equal(drawn ? 1 : 0, RenderDocument(pdf, print).Fills.Count);
        }
    }

    [Theory]
    // The /AS entries of the View event decide the screen, those of the Print event the paper.
    [InlineData("<< /Event /View /OCGs [5 0 R] /Category [/View] >> << /Event /Print /OCGs [5 0 R] /Category [/Print] >>", false, true)]
    [InlineData("<< /Event /Print /OCGs [5 0 R] /Category [/Print] >>", true, true)]  // nothing for the screen: as /D says
    [InlineData("<< /Event /View /OCGs [5 0 R] /Category [/Zoom] >>", true, true)]    // other categories are not read
    [InlineData("<< /Event /View /Category [/View] >>", true, true)]                  // no groups listed
    [InlineData("<< /Event /Print /OCGs [5 0 R] /Category [/View] >>", true, false)]  // the category names the entry read: ViewState on paper
    public void Usage_application_sets_layers_for_the_screen_or_for_paper(string applications, bool onScreen, bool onPaper)
    {
        foreach (var (print, drawn) in new[] { (false, onScreen), (true, onPaper) })
        {
            var pdf = new TestPdf();
            pdf.Object(1, $"<< /Type /Catalog /Pages 2 0 R /OCProperties << /OCGs [5 0 R] /D << /AS [{applications}] >> >> >>");
            pdf.Object(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
            pdf.Object(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 100] /Contents 4 0 R /Resources << /Properties << /L 5 0 R >> >> >>");
            Stream(pdf, 4, "", TestPdf.Latin1("/OC /L BDC 0 0 10 10 re f EMC"));
            // A print-only layer, as a watermark made by Acrobat: hidden on screen, shown on paper.
            pdf.Object(5, "<< /Type /OCG /Name (marca) /Usage << /View << /ViewState /OFF >> /Print << /PrintState /ON >> >> >>");
            Assert.Equal(drawn ? 1 : 0, RenderDocument(pdf, print).Fills.Count);
        }
    }

    [Fact]
    public void Print_state_can_also_hide_a_layer_shown_on_screen()
    {
        foreach (var (print, drawn) in new[] { (false, true), (true, false) })
        {
            var pdf = new TestPdf();
            pdf.Object(1, "<< /Type /Catalog /Pages 2 0 R /OCProperties << /OCGs [5 0 R] /D << /AS [<< /Event /Print /OCGs [5 0 R] /Category [/Print] >>] >> >> >>");
            pdf.Object(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
            pdf.Object(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 100] /Contents 4 0 R /Resources << /Properties << /L 5 0 R >> >> >>");
            Stream(pdf, 4, "", TestPdf.Latin1("/OC /L BDC 0 0 10 10 re f EMC"));
            pdf.Object(5, "<< /Type /OCG /Name (pantalla) /Usage << /Print << /PrintState /OFF >> >> >>");
            Assert.Equal(drawn ? 1 : 0, RenderDocument(pdf, print).Fills.Count);
        }
    }

    [Theory]
    [InlineData("/FixedPrint << /Matrix [1 0 0 1 10 0] /H 0.5 /V 0.25 >>", 120, 25)] // 10 + 10 + 0.5 × 200, and 0 + 0.25 × 100
    [InlineData("/FixedPrint << >>", 10, 0)]                                           // an empty one changes nothing
    [InlineData("/FixedPrint << /H (x) >>", 10, 0)]                                    // unreadable numbers count as 0
    public void A_watermark_moves_by_fixed_print_only_on_paper(string fixedPrint, double paperX, double paperY)
    {
        foreach (var (print, x, y) in new[] { (false, 10.0, 0.0), (true, paperX, paperY) })
        {
            var pdf = TestPdf.Simple("/MediaBox [0 0 200 100] /Annots [4 0 R]");
            pdf.Object(4, $"<< /Type /Annot /Subtype /Watermark /F 4 /Rect [10 0 30 20] {fixedPrint} /AP << /N 5 0 R >> >>");
            Stream(pdf, 5, "/Subtype /Form /BBox [0 0 10 10]", TestPdf.Latin1("0 0 10 10 re f"));
            var fill = Assert.Single(RenderDocument(pdf, print).Fills);
            Assert.Equal(x, fill.Path.Points[0], 6);
            Assert.Equal(100 - y, fill.Path.Points[1], 6); // the device has y down
        }
    }

    [Fact]
    public void Fixed_print_moves_only_watermarks()
    {
        var pdf = TestPdf.Simple("/MediaBox [0 0 200 100] /Annots [4 0 R]");
        pdf.Object(4, "<< /Type /Annot /Subtype /Square /F 4 /Rect [10 0 30 20] /FixedPrint << /H 0.5 >> /AP << /N 5 0 R >> >>");
        Stream(pdf, 5, "/Subtype /Form /BBox [0 0 10 10]", TestPdf.Latin1("0 0 10 10 re f"));
        Assert.Equal(10, Assert.Single(RenderDocument(pdf, print: true).Fills).Path.Points[0], 6);
    }

    [Fact]
    public void Hidden_form_xobject_is_skipped()
    {
        var pdf = new TestPdf();
        pdf.Object(1, "<< /Type /Catalog /Pages 2 0 R /OCProperties << /OCGs [6 0 R] /D << /BaseState /OFF >> >> >>");
        pdf.Object(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        pdf.Object(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 100] /Contents 4 0 R /Resources << /XObject << /F 5 0 R >> >> >>");
        Stream(pdf, 4, "", TestPdf.Latin1("/F Do"));
        Stream(pdf, 5, "/Subtype /Form /BBox [0 0 10 10] /OC 6 0 R", TestPdf.Latin1("0 0 5 5 re f"));
        pdf.Object(6, "<< /Type /OCG /Name (layer) >>");
        Assert.Empty(RenderDocument(pdf).Fills);
    }

    // ---------------------------------------------------------------- graphics state, paths and colour

    [Fact]
    public void Line_style_operators_reach_the_stroke()
    {
        var device = Render("3 w 2 J 1 j 5 M [4 2] 1 d 0 0 m 10 0 l S " +
            "-2 w 7 J -1 j 0.5 M [0 0] 3 d 0 0 m 10 0 l S");
        var first = device.Strokes[0].Style;
        Assert.Equal((3.0, (LineCap)2, (LineJoin)1, 5.0, 1.0), (first.LineWidth, first.Cap, first.Join, first.MiterLimit, first.DashPhase));
        Assert.Equal([4.0, 2.0], first.DashArray);
        // Out of range values are brought back: width by its size, cap and join to 0..2, the miter limit to 1, and an
        // all-zero dash to a solid line.
        var second = device.Strokes[1].Style;
        Assert.Equal((2.0, (LineCap)2, (LineJoin)0, 1.0, 0),
            (second.LineWidth, second.Cap, second.Join, second.MiterLimit, second.DashArray.Length));
    }

    [Fact]
    public void Ext_g_state_sets_the_line_style_and_q_restores_it()
    {
        var device = RenderWith("/Resources << /ExtGState << /L << /LW 4 /LC 1 /LJ 2 /ML 3 /D [[2 1] 1] /Unknown 5 >> >> >>",
            "q /L gs 0 0 m 10 0 l S Q 0 0 m 10 0 l S /Missing gs 0 0 m 10 0 l S");
        var set = device.Strokes[0].Style;
        Assert.Equal((4.0, (LineCap)1, (LineJoin)2, 3.0, 1.0), (set.LineWidth, set.Cap, set.Join, set.MiterLimit, set.DashPhase));
        Assert.Equal([2.0, 1.0], set.DashArray);
        var restored = device.Strokes[1].Style;
        Assert.Equal((1.0, (LineCap)0, (LineJoin)0, 10.0, 0),
            (restored.LineWidth, restored.Cap, restored.Join, restored.MiterLimit, restored.DashArray.Length));
        var after = device.Strokes[2].Style; // an unknown state changes nothing
        Assert.Equal((restored.LineWidth, restored.Cap, restored.Join, restored.MiterLimit, restored.DashArray.Length),
            (after.LineWidth, after.Cap, after.Join, after.MiterLimit, after.DashArray.Length));
    }

    [Fact]
    public void Stroke_adjustment_comes_from_the_ext_g_state_and_q_restores_it()
    {
        var device = RenderWith("/Resources << /ExtGState << /A << /SA true >> /N << /SA false >> /B << /SA 1 >> >> >>",
            "0 0 m 1 0 l S q /A gs 0 0 m 1 0 l S /B gs 0 0 m 1 0 l S /N gs 0 0 m 1 0 l S Q 0 0 m 1 0 l S");
        // Off by default, on with /SA true, a value that is not a boolean is ignored, off again with false and after Q.
        Assert.Equal([false, true, true, false, false], device.Strokes.Select(s => s.Style.Adjust));
    }

    [Fact]
    public void Rendering_intent_comes_from_ri_and_the_ext_g_state_and_q_restores_it()
    {
        var device = RenderWith("/Resources << /ExtGState << /P << /RI /Perceptual >> /X << /RI 3 >> >> >>",
            "0 0 1 1 re f /Saturation ri 0 0 1 1 re f q /P gs 0 0 1 1 re f /X gs 0 0 1 1 re f /Unknown ri 0 0 1 1 re f " +
            "/AbsoluteColorimetric ri 0 0 1 1 re f Q 0 0 1 1 re f");
        // An RI that is not a name changes nothing, and a name this reader does not know means RelativeColorimetric.
        Assert.Equal(["DeviceGray", "DeviceGray@Saturation", "DeviceGray@Perceptual", "DeviceGray@Perceptual", "DeviceGray",
            "DeviceGray@AbsoluteColorimetric", "DeviceGray@Saturation"], device.Fills.Select(f => ((SolidPaint)f.Paint).Space.Name));
    }

    [Fact]
    public void Rendering_intent_reaches_images_and_shadings_and_an_image_can_ask_for_its_own()
    {
        var device = RenderWith("/Resources << /Shading << /R << /ShadingType 2 /ColorSpace /DeviceRGB >> >> >>",
            "/R sh /Perceptual ri /R sh q 10 0 0 10 0 0 cm BI /W 1 /H 1 /BPC 8 /CS /RGB ID \u00ff\u0000\u0000 EI " +
            "BI /W 1 /H 1 /BPC 8 /CS /RGB /Intent /Saturation ID \u00ff\u0000\u0000 EI Q");
        Assert.Equal(["DeviceRGB", "DeviceRGB@Perceptual"], device.Shadings.Select(s => s.ColorSpace.Name));
        Assert.Equal(["DeviceRGB@Perceptual", "DeviceRGB@Saturation"], device.Images.Select(i => i.Image.Space?.Name));
    }

    [Fact]
    public void Fill_and_clip_rules_follow_the_operator()
    {
        var device = Render("0 0 10 10 re f 0 0 10 10 re f* 0 0 10 10 re B* 0 0 10 10 re b " +
            "0 0 10 10 re W* n 0 0 5 5 re W n");
        Assert.Equal([FillRule.NonZero, FillRule.EvenOdd, FillRule.EvenOdd, FillRule.NonZero], device.FillRules);
        Assert.Equal(2, device.Strokes.Count);
        Assert.Equal([FillRule.EvenOdd, FillRule.NonZero], device.ClipRules);
        Assert.Equal(4, device.Fills.Count);
    }

    [Fact]
    public void A_clip_applies_after_the_paint_of_its_path()
    {
        // W marks the path, the painting operator after it draws first and then clips (8.5.4).
        var device = Render("0 0 10 10 re W f");
        Assert.Single(device.Fills);
        Assert.Single(device.Clips);
        Assert.Equal(new[] { "fill", "clip" }, device.Events.Where(e => e is "fill" or "clip"));
    }

    private const string Defaults = "/Resources << /ColorSpace << /DefaultRGB [/CalRGB << >>] /DefaultCMYK [/ICCBased4 << >>] " +
        "/DefaultGray [/CalRGB << >>] >> >>";

    [Fact]
    public void Default_spaces_replace_the_device_spaces()
    {
        var device = RenderWith(Defaults, "1 0 0 rg 0 0 1 1 re f /DeviceRGB cs 0 1 0 sc 0 0 1 1 re f 0 0 0 1 k 0 0 1 1 re f " +
            "0.5 g 0 0 1 1 re f 1 0 0 RG 0 0 m 1 1 l S");
        Assert.Equal(new[] { "CalRGB", "CalRGB", "ICCBased4", "DeviceGray" }, device.Fills.Select(f => ((SolidPaint)f.Paint).Space.Name));
        // DefaultGray has three components, not one: it is ignored and DeviceGray stays.
    }

    [Fact]
    public void Default_spaces_apply_to_images_too()
    {
        var device = RenderWith(Defaults, "q 10 0 0 10 0 0 cm BI /W 1 /H 1 /BPC 8 /CS /RGB ID \u00ff\u0000\u0000 EI Q");
        Assert.Equal("CalRGB", Assert.Single(device.Images).Image.Space?.Name);
    }

    private const string ShadingDefaults = "/Resources << /ColorSpace << /DefaultRGB [/CalRGB << >>] " +
        "/DefaultCMYK [/ICCBased4 << >>] /DefaultGray [/CalRGB << >>] >> " +
        "/Shading << /R << /ShadingType 2 /ColorSpace /DeviceRGB >> /K << /ShadingType 2 /ColorSpace /DeviceCMYK >> " +
        "/G << /ShadingType 2 /ColorSpace /DeviceGray >> /L << /ShadingType 2 /ColorSpace [/Lab << >>] >> >> " +
        "/Pattern << /P << /PatternType 2 /Shading << /ShadingType 2 /ColorSpace /DeviceRGB >> >> >> >>";

    [Fact]
    public void Default_spaces_apply_to_shadings()
    {
        var device = RenderWith(ShadingDefaults, "/R sh /K sh /G sh /L sh /Pattern cs /P scn 0 0 1 1 re f");
        // DefaultGray has three components: it is ignored. A space that is not a device space is left alone.
        Assert.Equal(new[] { "CalRGB", "ICCBased4", "DeviceGray", "Lab" }, device.Shadings.Select(s => s.ColorSpace.Name));
        var paint = Assert.IsType<ShadingPaint>(Assert.Single(device.Fills).Paint);
        Assert.Equal("CalRGB", paint.Shading.ColorSpace.Name);
    }

    [Fact]
    public void Shadings_keep_their_own_space_without_defaults()
    {
        var device = RenderWith("/Resources << /Shading << /R << /ShadingType 2 /ColorSpace /DeviceRGB >> >> >>", "/R sh");
        Assert.Equal("DeviceRGB", Assert.Single(device.Shadings).ColorSpace.Name);
    }

    // ---------------------------------------------------------------- group forms and annotations

    [Fact]
    public void Group_form_opens_a_group_with_the_current_compositing()
    {
        var pdf = TestPdf.Simple("/MediaBox [0 0 200 100] /Contents 4 0 R " +
            "/Resources << /XObject << /F 5 0 R /P 6 0 R >> /ExtGState << /H << /ca 0.5 /BM /Multiply >> >> >>");
        Stream(pdf, 4, "", TestPdf.Latin1("/H gs /F Do /P Do"));
        Stream(pdf, 5, "/Subtype /Form /BBox [0 0 10 10] /Group << /S /Transparency /I true /K true /CS /DeviceRGB >>",
            TestPdf.Latin1("0 0 5 5 re f"));
        Stream(pdf, 6, "/Subtype /Form /BBox [0 0 10 10] /Group << /S /Other >>", TestPdf.Latin1("0 0 5 5 re f"));
        var device = RenderDocument(pdf);

        var group = Assert.Single(device.Groups);
        Assert.True(group.Isolated);
        Assert.True(group.Knockout);
        Assert.Equal("DeviceRGB", group.ColorSpace?.Name);
        Assert.Equal(new Rect(0, 0, 10, 10), group.BoundingBox);
        Assert.Equal(new Compositing(0.5, BlendMode.Multiply), group.Compositing);
        // Inside, the content starts opaque and Normal. A form without a transparency group is drawn as it is.
        Assert.Equal(Compositing.Normal, device.FillCompositings[0]);
        Assert.Equal(new Compositing(0.5, BlendMode.Multiply), device.FillCompositings[1]);
        Assert.Equal(new[] { "begin", "fill", "end", "fill" }, device.Events.Where(e => e != "clip"));
    }

    [Theory]
    [InlineData("/AS /On", 5)]
    [InlineData("/AS /Off", 6)]
    [InlineData("/AS /Missing", 0)]
    [InlineData("", 0)]                 // a state dictionary needs /AS
    [InlineData("/AS /On /F 32", 0)]    // NoView
    [InlineData("/AS /On /F 4", 5)]     // Print alone does not hide it
    public void Appearance_state_picks_the_appearance(string entries, int width)
    {
        var pdf = TestPdf.Simple("/MediaBox [0 0 200 100] /Annots [4 0 R]");
        pdf.Object(4, $"<< /Type /Annot /Subtype /Widget /Rect [0 0 10 10] /AP << /N << /On 5 0 R /Off 6 0 R >> >> {entries} >>");
        Stream(pdf, 5, "/Subtype /Form /BBox [0 0 10 10]", TestPdf.Latin1("0 0 5 10 re f"));
        Stream(pdf, 6, "/Subtype /Form /BBox [0 0 10 10]", TestPdf.Latin1("0 0 6 10 re f"));
        var device = RenderDocument(pdf);
        if (width == 0)
        {
            Assert.Empty(device.Fills);
            return;
        }
        var fill = Assert.Single(device.Fills);
        Assert.Equal(width == 5 ? 5 : 6, fill.Path.Points[4], 6);
    }

    [Fact]
    public void Appearance_with_a_group_is_drawn_in_its_group()
    {
        var pdf = TestPdf.Simple("/MediaBox [0 0 200 100] /Annots [4 0 R]");
        pdf.Object(4, "<< /Type /Annot /Subtype /Square /Rect [0 0 10 10] /AP << /N 5 0 R >> >>");
        Stream(pdf, 5, "/Subtype /Form /BBox [0 0 10 10] /Group << /S /Transparency /I true >> " +
            "/Resources << /ExtGState << /M << /BM /Multiply >> >> >>", TestPdf.Latin1("/M gs 0 0 5 5 re f"));
        var device = RenderDocument(pdf);
        Assert.True(Assert.Single(device.Groups).Isolated);
        Assert.Equal(new[] { "begin", "fill", "end" }, device.Events.Where(e => e != "clip"));
        Assert.Equal(BlendMode.Multiply, device.FillCompositings[0].Blend);
    }

    // ---------------------------------------------------------------- transparency

    private const string HalfAlpha = "/Resources << /ExtGState << /H << /ca 0.5 /CA 0.5 >> /S << /AIS true /ca 0.5 >> " +
        "/M << /BM /Multiply >> /N << /TK false /ca 0.5 >> >> >>";

    private static RecordingDevice RenderWith(string pageEntries, string content)
    {
        var doc = Open("/MediaBox [0 0 200 100] " + pageEntries, content);
        var device = new RecordingDevice(200, 100);
        PageRenderer.Render(doc, doc.Pages[0], device);
        return device;
    }

    [Fact]
    public void Alpha_is_shape_comes_from_the_ext_g_state_and_q_restores_it()
    {
        var device = RenderWith(HalfAlpha, "q /S gs 0 0 10 10 re f 0 0 m 5 5 l S Q 0 0 10 10 re f");
        Assert.Equal(new Compositing(0.5, BlendMode.Normal, AlphaIsShape: true), device.FillCompositings[0]);
        Assert.True(device.StrokeCompositings[0].AlphaIsShape);
        Assert.Equal(Compositing.Normal, device.FillCompositings[1]);
    }

    private const string DeviceStates = "/Resources << /ExtGState << " +
        "/O << /OP true /OPM 1 >> /F << /op true >> /Off << /OP false >> " +
        "/T << /TR << /FunctionType 2 /N 1 >> >> /T2 << /TR << /FunctionType 2 /N 1 >> /TR2 << /FunctionType 2 /N 2 >> >> " +
        "/Four << /TR [<< /FunctionType 2 /N 1 >> /Identity << /FunctionType 2 /N 3 >> << /FunctionType 2 /N 4 >>] >> " +
        "/Id << /TR2 /Default >> /Bad << /TR [<< /FunctionType 2 /N 1 >>] >> /Broken << /TR 7 >> " +
        "/Print << /BG << /FunctionType 2 /N 5 >> /BG2 /Default /UCR << /FunctionType 2 /N 6 >> /UCR2 /Default " +
        "/HT << /Type /Halftone /HalftoneType 1 /Frequency 60 /Angle 45 /SpotFunction /Round >> >> >> >>";

    private static int Id(IPdfFunction f) => ((FakeFunction)f).Id;

    [Fact]
    public void Overprint_comes_from_the_ext_g_state_and_op_follows_op_when_missing()
    {
        var device = RenderWith(DeviceStates, "q /O gs 0 0 10 10 re f 0 0 m 5 5 l S Q 0 0 10 10 re f");
        Assert.Equal(new DeviceColour(true, 1, null), device.FillCompositings[0].Colour);
        Assert.Equal(new DeviceColour(true, 1, null), device.StrokeCompositings[0].Colour);
        Assert.Null(device.FillCompositings[1].Colour);
    }

    [Fact]
    public void Fill_overprint_alone_leaves_strokes_alone()
    {
        var device = RenderWith(DeviceStates, "/F gs 0 0 10 10 re f 0 0 m 5 5 l S /Off gs 0 0 10 10 re f");
        Assert.True(device.FillCompositings[0].Colour?.Overprint);
        Assert.Null(device.StrokeCompositings[0].Colour);
        Assert.Null(device.FillCompositings[1].Colour);
    }

    [Fact]
    public void Transfer_comes_from_tr_and_tr2_wins()
    {
        var device = RenderWith(DeviceStates, "/T gs 0 0 10 10 re f /T2 gs 0 0 10 10 re f /Id gs 0 0 10 10 re f");
        Assert.Equal([1], device.FillCompositings[0].Colour!.Transfer!.Select(Id));
        Assert.Equal([2], device.FillCompositings[1].Colour!.Transfer!.Select(Id));
        Assert.Null(device.FillCompositings[2].Colour);
    }

    [Fact]
    public void Four_transfer_functions_keep_their_order_and_identity()
    {
        var device = RenderWith(DeviceStates, "/Four gs 0 0 10 10 re f");
        var four = device.FillCompositings[0].Colour!.Transfer!;
        Assert.Equal(4, four.Length);
        Assert.Equal(1, Id(four[0]));
        Assert.Equal(0.25, Eval(four[1], 0.25));
        Assert.Equal([3, 4], four[2..].Select(Id));
    }

    private static double Eval(IPdfFunction f, double x)
    {
        Span<double> output = stackalloc double[1];
        f.Evaluate([x], output);
        return output[0];
    }

    [Theory]
    [InlineData("/Bad")]
    [InlineData("/Broken")]
    public void An_unusable_transfer_keeps_the_one_before(string state)
    {
        var device = RenderWith(DeviceStates, $"/T gs {state} gs 0 0 10 10 re f");
        Assert.Equal([1], device.FillCompositings[0].Colour!.Transfer!.Select(Id));
    }

    [Fact]
    public void Black_generation_undercolour_removal_and_halftones_are_accepted_and_change_nothing()
    {
        var device = RenderWith(DeviceStates, "/Print gs 0 0 10 10 re f");
        Assert.Single(device.Fills);
        Assert.Equal(Compositing.Normal, device.FillCompositings[0]);
    }

    [Fact]
    public void Page_group_wraps_the_whole_page()
    {
        var device = RenderWith("/CropBox [10 0 110 100] /Group << /S /Transparency /CS /DeviceRGB /K true >>", "0 0 10 10 re f");
        var group = Assert.Single(device.Groups);
        Assert.True(group.Isolated);
        Assert.True(group.Knockout);
        Assert.Equal("DeviceRGB", group.ColorSpace?.Name);
        Assert.Equal(new Rect(10, 0, 110, 100), group.BoundingBox);
        Assert.Equal(Compositing.Normal, group.Compositing);
        Assert.Equal(new[] { "begin", "fill", "end" }, device.Events);
    }

    [Theory]
    [InlineData("")]
    [InlineData("/Group << /S /Other >>")]
    [InlineData("/Group 5")]
    public void Without_a_transparency_group_the_page_has_no_group(string entries) =>
        Assert.Equal(new[] { "fill" }, RenderWith(entries, "0 0 10 10 re f").Events);

    [Theory]
    [InlineData("/H gs BT ET", true)]
    [InlineData("/M gs BT ET", true)]
    [InlineData("BT ET", false)]          // opaque Normal text: a group would change nothing
    [InlineData("/N gs BT ET", false)]    // TK false
    [InlineData("/H gs BT 1 0 0 rg ET BT ET", true)]
    public void Text_knockout_wraps_transparent_text_objects(string content, bool grouped)
    {
        var device = RenderWith(HalfAlpha, content);
        int texts = content.Split("BT").Length - 1;
        if (!grouped)
        {
            Assert.Empty(device.Events);
            return;
        }
        Assert.Equal(Enumerable.Repeat(new[] { "begin", "end" }, texts).SelectMany(e => e), device.Events);
        Assert.All(device.Groups, g => Assert.True(g.Knockout && !g.Isolated));
    }

    [Fact]
    public void Text_group_is_closed_when_et_is_missing()
    {
        var device = RenderWith(HalfAlpha, "/H gs BT 0 0 10 10 re f");
        Assert.Equal(new[] { "begin", "fill", "end" }, device.Events);
    }

    [Fact]
    public void Text_group_inside_a_form_does_not_leak_out()
    {
        var pdf = TestPdf.Simple("/MediaBox [0 0 200 100] /Contents 4 0 R " +
            "/Resources << /XObject << /F 5 0 R >> /ExtGState << /H << /ca 0.5 >> >> >>");
        Stream(pdf, 4, "", TestPdf.Latin1("/H gs BT /F Do 0 0 1 1 re f ET 0 0 2 2 re f"));
        Stream(pdf, 5, "/Type /XObject /Subtype /Form /BBox [0 0 10 10]", TestPdf.Latin1("BT 0 0 5 5 re f"));
        var device = RenderDocument(pdf);
        Assert.Equal(new[] { "begin", "begin", "fill", "end", "fill", "end", "fill" }, device.Events.Where(e => e != "clip"));
    }

    // ---------------------------------------------------------------- helpers

    private static void Stream(TestPdf pdf, int number, string entries, byte[] data) =>
        pdf.Stream(number, $"<< {entries} /Length {data.Length} >>", data);

    private static ParsedDocument Open(string pageEntries, string content, DecodeLimits? limits = null)
    {
        var pdf = TestPdf.Simple($"{pageEntries} /Contents 4 0 R");
        Stream(pdf, 4, "", TestPdf.Latin1(content));
        pdf.ClassicXref("<< /Size 100 /Root 1 0 R >>");
        return ParsedDocument.Open(pdf.ToArray(), Parts(limits));
    }

    private static RecordingDevice Render(string content, DecodeLimits? limits = null, Action<RenderStats>? stats = null)
    {
        var doc = Open("/MediaBox [0 0 200 100]", content, limits);
        var device = new RecordingDevice(200, 100);
        var s = PageRenderer.Render(doc, doc.Pages[0], device);
        stats?.Invoke(s);
        return device;
    }

    private static RecordingDevice RenderDocument(TestPdf pdf, bool print = false)
    {
        pdf.ClassicXref("<< /Size 100 /Root 1 0 R >>");
        var doc = ParsedDocument.Open(pdf.ToArray(), Parts(null));
        var device = new RecordingDevice(200, 100);
        PageRenderer.Render(doc, doc.Pages[0], device, print: print);
        return device;
    }

    private static EngineParts Parts(DecodeLimits? limits) => new()
    {
        Filters = [new TestFlate()],
        ImageCodecs = [],
        Fonts = new FakeFonts(),
        Graphics = new FakeGraphics(),
        Limits = limits ?? DecodeLimits.Default,
    };
}

/// <summary>Fonts for the text tests: a dictionary with /V true writes vertically.</summary>
internal sealed class FakeFonts : IFontFactory
{
    public IPdfFont Create(PdfDictionary fontDictionary, IPdfResolver resolver) =>
        fontDictionary.GetRaw("Codes") is PdfName { Value: var codes }
            ? new FakeLongCodeFont(codes == "UTF32")
            : fontDictionary.GetRaw("Subtype") is PdfName { Value: "Type3" }
            ? new FakeType3Font(fontDictionary, resolver)
            : fontDictionary.GetRaw("Subtype") is PdfName { Value: "Type0" }
            ? new FakeCompositeFont(fontDictionary.GetRaw("NoText") is PdfBoolean { Value: true })
            : new FakeFont(fontDictionary.GetRaw("V") is PdfBoolean { Value: true });
}

/// <summary>
/// One byte per glyph. Every glyph is a box 500 wide and 1000 high in glyph space that starts at its origin,
/// advances 0.5 across, or 1 down in vertical writing with its origin at (0.25, 0.88) as in the default W2.
/// </summary>
internal sealed class FakeFont(bool vertical) : IPdfFont
{
    public Matrix FontMatrix => new(0.001, 0, 0, 0.001, 0, 0);
    public bool IsVertical => vertical;
    public GlyphRun ReadGlyph(ReadOnlySpan<byte> text, ref int position)
    {
        int code = text[position++];
        return vertical
            ? new GlyphRun(code, code, 0.5, -1, code == 32, 0.25, 0.88)
            : new GlyphRun(code, code, 0.5, 0, code == 32);
    }
    public void WriteOutline(int glyphId, IPathSink sink)
    {
        sink.MoveTo(0, 0);
        sink.LineTo(500, 0);
        sink.LineTo(500, 1000);
        sink.LineTo(0, 1000);
        sink.Close();
    }
    public PdfStream? GetType3Procedure(int code) => null;
    public PdfDictionary? Type3Resources => null;
    public string? ToUnicode(int code) => null;
}

internal sealed class FakeSpace(string name, int components) : IColorSpace
{
    private readonly double[] _initial = new double[components];
    public string Name => name;
    public int Components => components;
    public ReadOnlySpan<double> InitialColor => _initial;
    public ReadOnlySpan<double> DefaultDecode(int bitsPerComponent)
    {
        var d = new double[components * 2];
        for (int i = 0; i < components; i++) d[2 * i + 1] = 1;
        return d;
    }
    public void ToRgb(ReadOnlySpan<double> c, Span<double> rgb) => rgb.Fill(c.Length > 0 ? c[0] : 0);
    public IColorSpace? BaseSpace => null;
    public bool IsPattern => name == "Pattern";
    /// <summary>Another intent gives a space named after it, so tests can see which intent reached a paint.</summary>
    public IColorSpace ForIntent(RenderingIntent intent) =>
        intent == RenderingIntent.RelativeColorimetric || IsPattern ? this : new FakeSpace($"{name}@{intent}", components);
}

internal sealed record FakeFunction(int Id) : IPdfFunction
{
    public int Inputs => 1;
    public int Outputs => 1;
    public void Evaluate(ReadOnlySpan<double> input, Span<double> output) => output[0] = input[0];
}

internal sealed class FakeShading(IColorSpace space) : IShading
{
    public int Type => 2;
    public IColorSpace ColorSpace => space;
    public Rect? BoundingBox => null;
    public double[]? Background => null;
}

internal sealed class FakeGraphics : IGraphicsFactory
{
    public IColorSpace CreateColorSpace(PdfObject spaceObject, IPdfResolver resolver) => spaceObject switch
    {
        PdfName { Value: "DeviceRGB" } => new FakeSpace("DeviceRGB", 3),
        PdfName { Value: "DeviceCMYK" } => new FakeSpace("DeviceCMYK", 4),
        PdfName { Value: "Pattern" } => new FakeSpace("Pattern", 0),
        PdfName { Value: "DeviceGray" } => new FakeSpace("DeviceGray", 1),
        // Arrays stand for other spaces: the name says how many components, CalGray 1, a trailing digit, or else 3.
        PdfArray { Count: > 0 } a when a[0] is PdfName { Value: var n } =>
            new FakeSpace(n, n == "CalGray" ? 1 : char.IsDigit(n[^1]) ? n[^1] - '0' : 3),
        _ => throw new NotSupportedException("unknown space"),
    };
    /// <summary>Only for transfer functions: a dictionary with /FunctionType gives a function named by its /N.</summary>
    public IPdfFunction CreateFunction(PdfObject functionObject, IPdfResolver resolver) =>
        functionObject is PdfDictionary d && d.GetRaw("FunctionType") is not null
            ? new FakeFunction(d.GetRaw("N") is PdfInteger n ? (int)n.Value : 0)
            : throw new NotSupportedException();
    /// <summary>A shading that only knows its space: the one Core passes, or else its own /ColorSpace.</summary>
    public IShading CreateShading(PdfObject shadingObject, IPdfResolver resolver, IColorSpace? colorSpace = null) =>
        new FakeShading(colorSpace ?? CreateColorSpace(
            resolver.Resolve(((PdfDictionary)resolver.Resolve(shadingObject)).GetRaw("ColorSpace")), resolver));
    public IPageDevice CreatePage(int width, int height, bool transparentBackground) => new RecordingDevice(width, height);
}

internal sealed class RecordingDevice(int width, int height) : IPageDevice
{
    public int Width => width;
    public int Height => height;
    public int Saves, Restores;
    public List<(PdfPath Path, Paint Paint)> Fills { get; } = [];
    public List<(PdfPath Path, Matrix Ctm, StrokeStyle Style)> Strokes { get; } = [];
    public List<PdfPath> Clips { get; } = [];
    public List<FillRule> FillRules { get; } = [];
    public List<int> RestoresAtFill { get; } = [];
    public List<FillRule> ClipRules { get; } = [];
    public List<(ImageToDraw Image, Matrix Matrix)> Images { get; } = [];
    public List<Compositing> FillCompositings { get; } = [];
    public List<Compositing> StrokeCompositings { get; } = [];
    public List<Paint> StrokePaints { get; } = [];
    public List<TransparencyGroup> Groups { get; } = [];
    /// <summary>Drawing calls in order: "fill", "stroke", "clip", "begin", "end".</summary>
    public List<string> Events { get; } = [];

    public void SaveState() => Saves++;
    public void RestoreState() => Restores++;
    public void FillPath(PdfPath devicePath, FillRule rule, Paint paint, Compositing compositing, SoftMask? mask)
    {
        Fills.Add((Copy(devicePath), paint));
        RestoresAtFill.Add(Restores);
        FillRules.Add(rule);
        FillCompositings.Add(compositing);
        Events.Add("fill");
    }
    public void StrokePath(PdfPath userPath, Matrix ctm, StrokeStyle style, Paint paint, Compositing compositing, SoftMask? mask)
    {
        Strokes.Add((Copy(userPath), ctm, style));
        StrokePaints.Add(paint);
        StrokeCompositings.Add(compositing);
        Events.Add("stroke");
    }
    public void Clip(PdfPath devicePath, FillRule rule)
    {
        Clips.Add(Copy(devicePath));
        ClipRules.Add(rule);
        Events.Add("clip");
    }
    public void DrawImage(ImageToDraw image, Matrix imageMatrix, Compositing compositing, SoftMask? mask) => Images.Add((image, imageMatrix));
    public List<IShading> Shadings { get; } = [];
    public void FillShading(IShading shading, Matrix ctm, Compositing compositing, SoftMask? mask) => Shadings.Add(shading);
    public void BeginGroup(TransparencyGroup group)
    {
        Groups.Add(group);
        Events.Add("begin");
    }
    public void EndGroup() => Events.Add("end");
    public byte[] GetRgba() => new byte[width * height * 4];

    private static PdfPath Copy(PdfPath p)
    {
        var c = new PdfPath();
        p.WriteTo(c, Matrix.Identity);
        return c;
    }
}
