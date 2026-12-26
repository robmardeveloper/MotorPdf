namespace MotorPdf.Core.Tests;

// Appearances of button fields (ISO 32000-1, 12.7.4.2), drawn with RenderField from InterpreterTests.Fields. A check
// box is 20 by 20 at (10, 10): without BS the border is 1 wide, so the inside is 18 by 18 from (11, 11) on the page.
// DR has no ZapfDingbats, so marks use the built-in one, a FakeFont here whose glyphs are 0.5 em wide.
public partial class InterpreterTests
{
    private const string Box = "[10 10 30 30]";

    /// <summary>A page whose widget (object 4) has states in /AP /N: each name points to a stream that fills in a colour.</summary>
    private static RecordingDevice RenderStates(string widget, string parent = "", string acroForm = "")
    {
        static string Fill(string colour)
        {
            string content = $"{colour} rg 0 0 10 10 re f";
            return $"<< /Type /XObject /Subtype /Form /BBox [0 0 20 20] /Length {content.Length} >>\nstream\n{content}\nendstream";
        }
        var pdf = new TestPdf();
        pdf.Object(1, $"<< /Type /Catalog /Pages 2 0 R /AcroForm << {FieldDr} {acroForm} >> >>");
        pdf.Object(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        pdf.Object(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 100] /Annots [4 0 R] >>");
        pdf.Object(4, $"<< /Type /Annot /Subtype /Widget /Rect {Box} /AP << /N << /Yes 5 0 R /Off 6 0 R >> >> {widget} >>");
        pdf.Object(5, Fill("0 0 1"));
        pdf.Object(6, Fill("1 0 0"));
        if (parent.Length > 0) pdf.Object(7, parent);
        pdf.ClassicXref("<< /Size 100 /Root 1 0 R >>");
        var doc = ParsedDocument.Open(pdf.ToArray(), Parts(null), cancellation: TestContext.Current.CancellationToken);
        var device = new RecordingDevice(200, 100);
        PageRenderer.Render(doc, doc.Pages[0], device);
        return device;
    }

    [Fact]
    public void Checked_box_without_appearance_shows_a_mark_in_the_middle()
    {
        // Size 0.8 x 18 = 14.4, so the glyph is 7.2 wide: x = 11 + (18 - 7.2) / 2 and the baseline 0.3 em under the middle.
        var device = RenderField("/FT /Btn /V /Yes", rect: Box);
        var origin = Assert.Single(Origins(device));
        Assert.Equal(16.4, origin.X, 6);
        Assert.Equal(100 - (20 - 14.4 * 0.3), origin.Y, 6);
        var (_, y0, _, y1) = Bounds(device.Fills[0].Path);
        Assert.Equal(14.4, y1 - y0, 4);
    }

    [Fact]
    public void Mark_in_a_composite_font_is_the_code_for_its_character()
    {
        // FakeCompositeFont glyphs are 1 em wide: size 14.4, so x = 11 + (18 - 14.4) / 2.
        var device = RenderField("/FT /Btn /V /Yes /DA (/T0 0 Tf)", rect: Box);
        var origin = Assert.Single(Origins(device));
        Assert.Equal(12.8, origin.X, 6);
    }

    [Theory]
    [InlineData("/V /Off")]
    [InlineData("/V /Yes /AS /Off")] // AS wins over V
    [InlineData("")]                  // no value: off
    public void Box_that_is_off_draws_no_mark(string entries)
    {
        var device = RenderField($"/FT /Btn {entries}", rect: Box);
        Assert.Empty(device.Fills);
    }

    [Fact]
    public void Box_that_is_off_still_draws_its_frame()
    {
        var device = RenderField("/FT /Btn /AS /Off /MK << /BG [1] /BC [0] >>", rect: Box);
        var background = Assert.Single(device.Fills);
        Assert.Equal((10.0, 70.0, 30.0, 90.0), Bounds(background.Path));
        Assert.Single(device.Strokes);
    }

    [Fact]
    public void Caption_and_size_come_from_mk_and_da()
    {
        // Size 10: the glyph is 5 wide, x = 11 + (18 - 5) / 2, baseline at 11 + 9 - 3. Red from DA.
        var device = RenderField("/FT /Btn /AS /Yes /DA (/ZaDb 10 Tf 1 0 0 rg) /MK << /CA (8) >>", rect: Box);
        Assert.Equal(new[] { (17.5, 83.0) }, Origins(device));
        Assert.Equal(new double[] { 1, 0, 0 }, Components(device.Fills[0].Paint));
    }

    [Fact]
    public void Radio_button_has_a_round_frame()
    {
        var device = RenderField("/FT /Btn /Ff 32768 /AS /a /MK << /BG [0.5] /BC [0] >>", rect: Box);
        Assert.Equal(2, device.Fills.Count); // the background and the dot
        var background = device.Fills[0].Path;
        Assert.True(background.Points.Count > 10, "an ellipse is made of curves, not the four corners of a rectangle");
        Assert.Equal((10.0, 70.0, 30.0, 90.0), Bounds(background));
        Assert.Single(device.Strokes);
    }

    [Fact]
    public void Pushbutton_shows_its_caption_in_the_middle()
    {
        // 100 by 20: "Go" is 10 wide at size 10, so x = 11 + (98 - 10) / 2.
        var device = RenderField("/FT /Btn /Ff 65536 /DA (/Helv 10 Tf) /MK << /CA (Go) /BG [0.5] >>");
        Assert.Equal(2, device.Fills.Count); // the background and the caption
        Assert.Equal(new[] { (55.0, 83.0), (60.0, 83.0) }, Origins(device).Skip(1));
    }

    [Fact]
    public void Turned_pushbutton_shows_its_caption_upwards()
    {
        // The same caption laid out in 100 by 20 at (45, 7) and (50, 7), turned a quarter into a rectangle 20 wide.
        var device = RenderField("/FT /Btn /Ff 65536 /DA (/Helv 10 Tf) /MK << /CA (Go) /BG [0.5] /R 90 >>", rect: "[10 0 30 100]");
        Assert.Equal((10.0, 0.0, 30.0, 100.0), Bounds(device.Fills[0].Path));
        var origins = Origins(device).Skip(1).ToArray();
        Assert.Equal(2, origins.Length);
        Assert.Equal(23, origins[0].X, 6);
        Assert.Equal(55, origins[0].Y, 6);
        Assert.Equal(23, origins[1].X, 6);
        Assert.Equal(50, origins[1].Y, 6);
    }

    [Fact]
    public void Pushbutton_with_nothing_to_show_draws_nothing()
    {
        var device = RenderField("/FT /Btn /Ff 65536 /V /Yes");
        Assert.Empty(device.Fills);
        Assert.Empty(device.Strokes);
    }

    [Theory]
    [InlineData("/FT /Btn /AS /Yes", 0, 0, 1)]
    [InlineData("/FT /Btn /V /Yes", 0, 0, 1)]          // no AS: V names the state
    [InlineData("/FT /Btn /V /Off", 1, 0, 0)]
    [InlineData("/FT /Btn /V /Yes /AS /Off", 1, 0, 0)]
    public void State_of_a_box_with_appearances_comes_from_as_or_v(string widget, double r, double g, double b)
    {
        var fill = Assert.Single(RenderStates(widget).Fills);
        Assert.Equal(new[] { r, g, b }, Components(fill.Paint));
    }

    [Fact]
    public void Radio_button_state_comes_from_the_value_of_its_parent()
    {
        var device = RenderStates("/Parent 7 0 R", "<< /FT /Btn /Ff 32768 /V /Yes /Kids [4 0 R] >>");
        Assert.Equal(new double[] { 0, 0, 1 }, Components(Assert.Single(device.Fills).Paint));
    }

    [Fact]
    public void Appearances_of_a_box_are_kept_with_need_appearances()
    {
        var device = RenderStates("/FT /Btn /AS /Yes /MK << /BG [1] >>", acroForm: Need);
        Assert.Equal(new double[] { 0, 0, 1 }, Components(Assert.Single(device.Fills).Paint));
    }

    [Fact]
    public void Value_does_not_pick_an_appearance_outside_button_fields()
    {
        Assert.Empty(RenderStates("/FT /Tx /V /Yes").Fills);
    }

    [Fact]
    public void Broken_button_entries_never_throw()
    {
        string[] values = ["", "null", "/X", "/Off", "/Yes", "(s)", "()", "(\\377)", "-1", "1e400", "[]", "[1]", "<< >>",
            "<< /CA (4) /BG [1] /BC [0 0 0] >>", "<< /CA 5 /BG (x) >>", "99999999999999999999", "32768", "65536", "(/ZaDb 0 Tf)"];
        string[] keys = ["DA", "V", "AS", "Ff", "MK", "BS", "Border", "Parent"];
        var random = new Random(1323);
        for (int i = 0; i < 400; i++)
        {
            var entries = string.Join(' ', Enumerable.Range(0, 5).Select(_ => $"/{keys[random.Next(keys.Length)]} {values[random.Next(values.Length)]}"));
            int errors = -1;
            RenderField($"/FT /Btn {entries}", rect: random.Next(2) == 0 ? Box : "[0 0 0 0]", stats: s => errors = s.Errors);
            Assert.Equal(0, errors);
        }
    }

    // Pushbutton icons (MK /I, /IF and /TP). The icon is a blue square, BBox [0 0 10 10], object 6. The widget is
    // 100 by 20 at (10, 10) unless a test says otherwise, so inside its border it is 98 by 18 from (11, 11) on the page.

    private static string IconObject(string extra = "")
    {
        const string content = "0 0 1 rg 0 0 10 10 re f";
        return $"<< /Type /XObject /Subtype /Form /BBox [0 0 10 10] {extra} /Length {content.Length} >>\nstream\n{content}\nendstream";
    }

    private static RecordingDevice RenderIcon(string mk, string rect = "[10 10 110 30]", string iconExtra = "") =>
        RenderField($"/FT /Btn /Ff 65536 /DA (/Helv 10 Tf) /MK << /CA (Go) /I 6 0 R {mk} >>", extraObject: IconObject(iconExtra), rect: rect);

    private static List<PdfPath> BlueFills(RecordingDevice device) =>
        device.Fills.Where(f => f.Paint is SolidPaint p && p.Components.SequenceEqual(new double[] { 0, 0, 1 })).Select(f => f.Path).ToList();

    [Theory]
    // Icon only: scaled to 18 by 18 keeping its shape, centred: x = 11 + (98 - 18) / 2.
    [InlineData("/TP 1", "", 51, 71, 69, 89)]
    // The same with its Matrix doubling it first.
    [InlineData("/TP 1", "/Matrix [2 0 0 2 0 0]", 51, 71, 69, 89)]
    // Never scaled, and the space left goes to the right and the top.
    [InlineData("/TP 1 /IF << /SW /N /A [0 0] >>", "", 11, 79, 21, 89)]
    // Scaled only when bigger: it is smaller, so it stays 10 by 10, centred.
    [InlineData("/TP 1 /IF << /SW /B >>", "", 55, 75, 65, 85)]
    // Stretched both ways to fill the inside.
    [InlineData("/TP 1 /IF << /S /A >>", "", 11, 71, 109, 89)]
    // FB: the whole box, border included: 20 by 20 from x = 10 + (100 - 20) / 2.
    [InlineData("/TP 1 /IF << /FB true >>", "", 50, 70, 70, 90)]
    public void Pushbutton_icon_is_fitted_by_if(string mk, string iconExtra, double x0, double y0, double x1, double y1)
    {
        var device = RenderIcon(mk, iconExtra: iconExtra);
        var icon = Assert.Single(BlueFills(device));
        var b = Bounds(icon);
        Assert.Equal(x0, b.X0, 4); Assert.Equal(y0, b.Y0, 4); Assert.Equal(x1, b.X1, 4); Assert.Equal(y1, b.Y1, 4);
        Assert.Single(device.Fills); // no caption with TP 1
    }

    [Fact]
    public void Pushbutton_with_tp_zero_shows_only_its_caption()
    {
        var device = RenderIcon("/TP 0");
        Assert.Empty(BlueFills(device));
        Assert.Equal(new[] { (55.0, 83.0), (60.0, 83.0) }, Origins(device));
    }

    [Fact]
    public void Pushbutton_caption_goes_under_its_icon()
    {
        // 100 by 80: the caption takes a band 10 * 1.15 + 4 = 15.5 high at the bottom, the icon the 62.5 above it.
        var device = RenderIcon("/TP 2", rect: "[10 10 110 90]");
        var b = Bounds(Assert.Single(BlueFills(device)));
        Assert.Equal(28.75, b.X0, 4); Assert.Equal(11, b.Y0, 4); Assert.Equal(91.25, b.X1, 4); Assert.Equal(73.5, b.Y1, 4);
        var text = Origins(device).Where(o => o.Y > 80).ToList();
        Assert.Equal(55, text[0].X, 4);
        Assert.Equal(84.25, text[0].Y, 4);
    }

    [Fact]
    public void Pushbutton_caption_goes_right_of_its_icon()
    {
        // The caption takes 10 + 4 = 14 on the right, the icon is centred in the 84 left.
        var device = RenderIcon("/TP 4");
        var b = Bounds(Assert.Single(BlueFills(device)));
        Assert.Equal(44, b.X0, 4); Assert.Equal(62, b.X1, 4);
        var text = Origins(device).Where(o => o.X > 90).ToList();
        Assert.Equal(97, text[0].X, 4);
        Assert.Equal(83, text[0].Y, 4);
    }

    [Fact]
    public void Pushbutton_caption_over_its_icon()
    {
        var device = RenderIcon("/TP 6");
        Assert.Single(BlueFills(device));
        Assert.Contains((55.0, 83.0), Origins(device));
    }

    [Fact]
    public void Pushbutton_icon_that_is_not_a_form_is_ignored()
    {
        var device = RenderField("/FT /Btn /Ff 65536 /DA (/Helv 10 Tf) /MK << /CA (Go) /I 6 0 R /TP 1 >>", extraObject: "<< /Foo 1 >>");
        Assert.Equal(new[] { (55.0, 83.0), (60.0, 83.0) }, Origins(device));
    }

    [Fact]
    public void Bevelled_radio_button_is_a_plain_circle_of_its_width()
    {
        var device = RenderField("/FT /Btn /Ff 32768 /AS /Off /BS << /W 1 /S /B >> /MK << /BC [0] >>", rect: Box);
        var stroke = Assert.Single(device.Strokes);
        Assert.Equal(1, stroke.Style.LineWidth);
    }

    [Fact]
    public void Bevelled_pushbutton_keeps_its_caption_in_the_middle()
    {
        // The border is 2 deep: x = 12 + (96 - 10) / 2.
        var device = RenderField("/FT /Btn /Ff 65536 /DA (/Helv 10 Tf) /BS << /S /I >> /MK << /CA (Go) >>");
        Assert.Equal(new[] { (55.0, 83.0), (60.0, 83.0) }, Origins(device).Skip(2));
    }
}
