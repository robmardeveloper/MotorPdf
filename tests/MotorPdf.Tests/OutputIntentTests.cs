using System.Text;

namespace MotorPdf.Tests;

/// <summary>
/// The output intent of a PDF/X or PDF/A document (14.11.5): its CMYK profile says what DeviceCMYK means, so device
/// CMYK colours go to the screen through it.
/// </summary>
public sealed class OutputIntentTests
{
    // The test profile only looks at the black ink: without it every colour is white, so cyan through it is white.
    // Plain DeviceCMYK shows cyan as cyan. A pixel tells which conversion was used.
    private static bool IsCyan(byte[] p) => p[0] < 100 && p[1] > 120 && p[2] > 200;
    private static bool IsWhite(byte[] p) => p[0] > 240 && p[1] > 240 && p[2] > 240;

    private static string ProfileObject(int n = 4) => ProfileObject(Convert.ToHexString(PdfDocumentTests.GrayBlackCmykProfile()), n);

    private static string ProfileObject(string hex, int n) =>
        $"<< /N {n} /Filter /ASCIIHexDecode /Length {hex.Length + 1} >>\nstream\n{hex}>\nendstream";

    private static string Intents(params string[] subtypes) =>
        $"/OutputIntents [{string.Join(" ", subtypes.Select(s => $"<< /Type /OutputIntent /S /{s} /OutputConditionIdentifier (Test) /DestOutputProfile 5 0 R >>"))}] ";

    private static byte[] CentrePixel(byte[] pdf, int page = 0, RenderOptions? options = null)
    {
        var document = PdfDocument.Open(pdf.AsMemory());
        return PdfDocumentTests.Pixel(document.RenderPage(page, options), 5, 5);
    }

    private const string Shading =
        "/Shading << /S << /ShadingType 2 /ColorSpace /DeviceCMYK /Coords [0 0 10 0] " +
        "/Function << /FunctionType 2 /Domain [0 1] /C0 [1 0 0 0] /C1 [1 0 0 0] /N 1 >> >> >>";

    [Theory]
    [InlineData("1 0 0 0 k 0 0 10 10 re f")]
    [InlineData("1 0 0 0 K 4 w 0 5 m 10 5 l S")]
    [InlineData("/DeviceCMYK cs 1 0 0 0 sc 0 0 10 10 re f")]
    [InlineData("q 10 0 0 10 0 0 cm BI /W 1 /H 1 /CS /CMYK /BPC 8 /F /AHx ID FF000000> EI Q")]
    [InlineData("/S sh")]
    public void Device_CMYK_goes_through_the_profile_of_the_output_intent(string content)
    {
        string page = $"/MediaBox [0 0 10 10] /Resources << {Shading} >>";
        var without = CentrePixel(Pdf.Pages([page], [content], ProfileObject()));
        var with = CentrePixel(Pdf.PagesWithCatalog(Intents("GTS_PDFX"), [page], [content], ProfileObject()));

        Assert.True(IsCyan(without), string.Join(",", without));
        Assert.True(IsWhite(with), string.Join(",", with));
    }

    [Theory]
    [InlineData("/Group << /S /Transparency /CS /DeviceCMYK >>", "1 0 0 0 k 0 0 10 10 re f")]
    [InlineData("", "/X Do")]
    public void A_group_that_blends_in_device_CMYK_shows_through_the_output_intent(string pageGroup, string content)
    {
        // A CMYK group keeps the inks of its colours and shows them through its own space. That space must be the
        // DeviceCMYK of the output intent too, or the inks would go to the screen by the plain conversion.
        // The page group, or a form group (object 6).
        string page = $"/MediaBox [0 0 10 10] {pageGroup} /Resources << /XObject << /X 6 0 R >> >>";
        const string form = "<< /Type /XObject /Subtype /Form /BBox [0 0 10 10] " +
            "/Group << /S /Transparency /CS /DeviceCMYK >> /Length 24 >>\nstream\n1 0 0 0 k 0 0 10 10 re f\nendstream";
        var without = CentrePixel(Pdf.Pages([page], [content], ProfileObject(), form));
        var with = CentrePixel(Pdf.PagesWithCatalog(Intents("GTS_PDFX"), [page], [content], ProfileObject(), form));

        Assert.True(IsCyan(without), string.Join(",", without));
        Assert.True(IsWhite(with), string.Join(",", with));
    }

    // Spaces with DeviceCMYK nested in them, all painting full cyan: a Separation and a DeviceN whose alternate is
    // DeviceCMYK, an Indexed one with a DeviceCMYK base, a shading in the Separation, and an uncoloured pattern (object 6)
    // over DeviceCMYK.
    private const string Nested =
        "/ColorSpace << /Sp [/Separation /Spot /DeviceCMYK << /FunctionType 2 /Domain [0 1] /C0 [0 0 0 0] /C1 [1 0 0 0] /N 1 >>] " +
        "/Dn [/DeviceN [/Spot] /DeviceCMYK << /FunctionType 2 /Domain [0 1] /C0 [0 0 0 0] /C1 [1 0 0 0] /N 1 >>] " +
        "/Ix [/Indexed /DeviceCMYK 0 <FF000000>] /Pc [/Pattern /DeviceCMYK] >> " +
        "/Shading << /S2 << /ShadingType 2 /ColorSpace [/Separation /Spot /DeviceCMYK << /FunctionType 2 /Domain [0 1] /C0 [0 0 0 0] /C1 [1 0 0 0] /N 1 >>] /Coords [0 0 10 0] " +
        "/Function << /FunctionType 2 /Domain [0 1] /C0 [1] /C1 [1] /N 1 >> >> >> /Pattern << /P 6 0 R >>";

    private const string Tile =
        "<< /PatternType 1 /PaintType 2 /TilingType 1 /BBox [0 0 10 10] /XStep 10 /YStep 10 /Resources << >> /Length 14 >>\n" +
        "stream\n0 0 10 10 re f\nendstream";

    public static TheoryData<string> NestedContents =>
    [
        "/Sp cs 1 sc 0 0 10 10 re f",
        "/Dn cs 1 sc 0 0 10 10 re f",
        "/Ix cs 0 sc 0 0 10 10 re f",
        "q 10 0 0 10 0 0 cm BI /W 1 /H 1 /CS /Ix /BPC 8 /F /AHx ID 00> EI Q",
        "/S2 sh",
        "/Pc cs 1 0 0 0 /P scn 0 0 10 10 re f",
    ];

    [Theory]
    [MemberData(nameof(NestedContents))]
    public void Device_CMYK_nested_in_another_space_goes_through_the_output_intent(string content)
    {
        // The alternate, the base or the space under the pattern is DeviceCMYK too, so it means the same as alone.
        string page = $"/MediaBox [0 0 10 10] /Resources << {Nested} >>";
        var without = CentrePixel(Pdf.Pages([page], [content], ProfileObject(), Tile));
        var with = CentrePixel(Pdf.PagesWithCatalog(Intents("GTS_PDFX"), [page], [content], ProfileObject(), Tile));

        Assert.True(IsCyan(without), string.Join(",", without));
        Assert.True(IsWhite(with), string.Join(",", with));
    }

    [Theory]
    [MemberData(nameof(NestedContents))]
    public void Default_CMYK_replaces_device_CMYK_nested_in_another_space(string content)
    {
        // 8.6.5.6: DefaultCMYK (here through the test profile, object 5) stands for DeviceCMYK wherever it is used,
        // also as a base or an alternate. No output intent.
        string page = $"/MediaBox [0 0 10 10] /Resources << {Nested.Replace("/ColorSpace << ", "/ColorSpace << /DefaultCMYK [/ICCBased 5 0 R] ")} >>";
        var plain = CentrePixel(Pdf.Pages([$"/MediaBox [0 0 10 10] /Resources << {Nested} >>"], [content], ProfileObject(), Tile));
        var replaced = CentrePixel(Pdf.Pages([page], [content], ProfileObject(), Tile));

        Assert.True(IsCyan(plain), string.Join(",", plain));
        Assert.True(IsWhite(replaced), string.Join(",", replaced));
    }

    [Fact]
    public void A_default_space_with_the_wrong_number_of_components_is_not_nested_either()
    {
        // DefaultCMYK given as an RGB space is ignored alone, and so in the Separation's alternate.
        string page = $"/MediaBox [0 0 10 10] /Resources << {Nested.Replace("/ColorSpace << ", "/ColorSpace << /DefaultCMYK /DeviceRGB ")} >>";
        var pixel = CentrePixel(Pdf.Pages([page], ["/Sp cs 1 sc 0 0 10 10 re f"], ProfileObject(), Tile));
        Assert.True(IsCyan(pixel), string.Join(",", pixel));
    }

    [Theory]
    [InlineData(true, "GTS_PDFX")]
    [InlineData(true, "GTS_PDFA1")]
    [InlineData(true, "ISO_PDFE1", "GTS_PDFA1")]
    [InlineData(false, "ISO_PDFE1")]
    [InlineData(false, "Other")]
    public void Only_a_PDF_X_or_PDF_A_intent_counts(bool used, params string[] subtypes)
    {
        var pixel = CentrePixel(Pdf.PagesWithCatalog(Intents(subtypes), ["/MediaBox [0 0 10 10]"],
            ["1 0 0 0 k 0 0 10 10 re f"], ProfileObject()));
        Assert.True(used ? IsWhite(pixel) : IsCyan(pixel), string.Join(",", pixel));
    }

    [Fact]
    public void The_PDF_X_intent_wins_over_the_PDF_A_one()
    {
        // The PDF/A intent has the profile, but the PDF/X one decides, and its profile (object 6) is not a CMYK one.
        string intents = "/OutputIntents [<< /S /GTS_PDFA1 /DestOutputProfile 5 0 R >> << /S /GTS_PDFX /DestOutputProfile 6 0 R >>] ";
        var pixel = CentrePixel(Pdf.PagesWithCatalog(intents, ["/MediaBox [0 0 10 10]"],
            ["1 0 0 0 k 0 0 10 10 re f"], ProfileObject(), ProfileObject(3)));
        Assert.True(IsCyan(pixel), string.Join(",", pixel));
    }

    [Theory]
    [InlineData(3)] // a CMYK profile said to have 3 components
    [InlineData(4, "00")] // a profile that cannot be read
    public void A_profile_that_is_not_a_usable_CMYK_one_keeps_plain_device_CMYK(int n, string? hex = null)
    {
        string profile = hex is null ? ProfileObject(n) : ProfileObject(hex, n);
        var pixel = CentrePixel(Pdf.PagesWithCatalog(Intents("GTS_PDFX"), ["/MediaBox [0 0 10 10]"],
            ["1 0 0 0 k 0 0 10 10 re f"], profile));
        Assert.True(IsCyan(pixel), string.Join(",", pixel));
    }

    [Fact]
    public void A_profile_without_N_is_used_when_its_header_says_CMYK()
    {
        string hex = Convert.ToHexString(PdfDocumentTests.GrayBlackCmykProfile());
        string profile = $"<< /Filter /ASCIIHexDecode /Length {hex.Length + 1} >>\nstream\n{hex}>\nendstream";
        var pixel = CentrePixel(Pdf.PagesWithCatalog(Intents("GTS_PDFX"), ["/MediaBox [0 0 10 10]"],
            ["1 0 0 0 k 0 0 10 10 re f"], profile));
        Assert.True(IsWhite(pixel), string.Join(",", pixel));
    }

    [Fact]
    public void Default_CMYK_wins_over_the_output_intent()
    {
        // DefaultCMYK is an ICCBased space whose profile (object 6) cannot be read, so it shows plain cyan.
        string page = "/MediaBox [0 0 10 10] /Resources << /ColorSpace << /DefaultCMYK [/ICCBased 6 0 R] >> >>";
        var pixel = CentrePixel(Pdf.PagesWithCatalog(Intents("GTS_PDFX"), [page], ["1 0 0 0 k 0 0 10 10 re f"],
            ProfileObject(), ProfileObject("00", 4)));
        Assert.True(IsCyan(pixel), string.Join(",", pixel));
    }

    [Fact]
    public void A_page_output_intent_of_PDF_2_wins_over_the_document()
    {
        // Two pages, objects 3 to 6. The profile is object 7, the page intent names it, the catalog has none.
        string pageIntent = "/OutputIntents [<< /S /GTS_PDFX /DestOutputProfile 7 0 R >>]";
        var pdf = Pdf.Pages([$"/MediaBox [0 0 10 10] {pageIntent}", "/MediaBox [0 0 10 10]"],
            ["1 0 0 0 k 0 0 10 10 re f", "1 0 0 0 k 0 0 10 10 re f"], ProfileObject());
        Assert.True(IsWhite(CentrePixel(pdf, 0)));
        Assert.True(IsCyan(CentrePixel(pdf, 1)));
    }

    [Fact]
    public void Overprint_mode_1_still_applies_to_device_CMYK_with_an_output_intent()
    {
        // Magenta with overprint mode 1. With the output intent it is still DeviceCMYK, so the overprint simulation
        // takes it, as without the intent. Were it another space, mode 1 would not apply and the magenta would go
        // through the test profile and turn white.
        string page = "/MediaBox [0 0 10 10] /Resources << /ExtGState << /O << /OP true /op true /OPM 1 >> >> >>";
        string content = "/O gs 0 1 0 0 k 0 0 10 10 re f";
        var options = new RenderOptions { SimulateOverprint = OverprintSimulation.On };
        var without = CentrePixel(Pdf.Pages([page], [content], ProfileObject()), options: options);
        var with = CentrePixel(Pdf.PagesWithCatalog(Intents("GTS_PDFX"), [page], [content], ProfileObject()), options: options);

        // The simulation itself converts the inks without the profile: that part of PageDevice is not covered yet
        // (see docs/COVERAGE.md), so both are the same magenta.
        Assert.Equal(without, with);
        Assert.True(with[0] > 200 && with[1] < 100 && with[2] > 100, string.Join(",", with));
    }

    [Theory]
    [InlineData("", OverprintSimulation.Auto, false)]
    [InlineData("GTS_PDFX", OverprintSimulation.Auto, true)]
    [InlineData("GTS_PDFA1", OverprintSimulation.Auto, false)]
    [InlineData("GTS_PDFA1 GTS_PDFX", OverprintSimulation.Auto, true)] // any PDF/X intent, not only the first one
    [InlineData("GTS_PDFX", OverprintSimulation.Off, false)]
    [InlineData("", OverprintSimulation.On, true)]
    public void Auto_simulates_overprint_for_PDF_X_documents_only(string subtypes, OverprintSimulation simulation, bool mixed)
    {
        // Cyan, then magenta with overprint mode 1. The intents carry no profile, so DeviceCMYK keeps the plain
        // conversion and only the overprint changes the pixel: blue when simulated, magenta when not.
        string intents = subtypes.Length == 0 ? "" : "/OutputIntents [" + string.Join(" ", subtypes.Split(' ').Select(
            s => $"<< /Type /OutputIntent /S /{s} /OutputConditionIdentifier (Test) >>")) + "]";
        string page = "/MediaBox [0 0 10 10] /Resources << /ExtGState << /O << /OP true /op true /OPM 1 >> >> >>";
        string content = "1 0 0 0 k 0 0 10 10 re f /O gs 0 1 0 0 k 0 0 10 10 re f";
        var pixel = CentrePixel(Pdf.PagesWithCatalog(intents, [page], [content]), options: new RenderOptions { SimulateOverprint = simulation });

        if (mixed) Assert.True(pixel[0] < 80 && pixel[1] < 80 && pixel[2] > 100, string.Join(",", pixel));
        else Assert.True(pixel[0] > 200 && pixel[1] < 80 && pixel[2] > 100, string.Join(",", pixel));
    }

    [Fact]
    public void Overprint_simulation_is_auto_by_default()
    {
        Assert.Equal(OverprintSimulation.Auto, RenderOptions.Default.SimulateOverprint);
        string page = "/MediaBox [0 0 10 10] /Resources << /ExtGState << /O << /OP true /op true /OPM 1 >> >> >>";
        string content = "1 0 0 0 k 0 0 10 10 re f /O gs 0 1 0 0 k 0 0 10 10 re f";
        var pixel = CentrePixel(Pdf.PagesWithCatalog(
            "/OutputIntents [<< /Type /OutputIntent /S /GTS_PDFX /OutputConditionIdentifier (Test) >>]", [page], [content]));
        Assert.True(pixel[0] < 80 && pixel[1] < 80 && pixel[2] > 100, string.Join(",", pixel));
    }

    // DeviceGray in a PDF/X document is the black ink of the output intent (ISO 15930, 10.4.2 of the PDF spec): a
    // quarter gray is 75 % black and looks like it, through the test profile a lighter gray than the plain 64.
    private static readonly byte[] Black75 =
        CentrePixel(Pdf.PagesWithCatalog(Intents("GTS_PDFX"), ["/MediaBox [0 0 10 10]"], ["0 0 0 0.75 k 0 0 10 10 re f"], ProfileObject()));

    private const string GraySpaces =
        "/ColorSpace << /Ig [/Indexed /DeviceGray 0 <40>] " +
        "/Sg [/Separation /Spot /DeviceGray << /FunctionType 2 /Domain [0 1] /C0 [1] /C1 [0.25] /N 1 >>] >>";

    [Theory]
    [InlineData("0.25 g 0 0 10 10 re f")]
    [InlineData("0.25 G 4 w 0 5 m 10 5 l S")]
    [InlineData("q 10 0 0 10 0 0 cm BI /W 1 /H 1 /CS /G /BPC 8 /F /AHx ID 40> EI Q")]
    [InlineData("/Ig cs 0 sc 0 0 10 10 re f")]
    [InlineData("q 10 0 0 10 0 0 cm BI /W 1 /H 1 /CS /Ig /BPC 8 /F /AHx ID 00> EI Q")]
    [InlineData("/Sg cs 1 sc 0 0 10 10 re f")]
    public void Device_gray_in_a_PDF_X_document_is_the_black_ink_of_the_output_intent(string content)
    {
        string page = $"/MediaBox [0 0 10 10] /Resources << {GraySpaces} >>";
        var plain = CentrePixel(Pdf.Pages([page], [content], ProfileObject()));
        var pdfX = CentrePixel(Pdf.PagesWithCatalog(Intents("GTS_PDFX"), [page], [content], ProfileObject()));

        Assert.Equal(new byte[] { 64, 64, 64 }, plain[..3]);
        Assert.NotEqual(plain[..3], Black75[..3]);
        // The byte 0x40 is a gray of 0.251, not 0.25, so the ink is 0.749: one level off at most.
        Assert.True(CloseTo(Black75, pdfX), string.Join(",", pdfX));
    }

    private static bool CloseTo(byte[] expected, byte[] actual) =>
        expected.Length == actual.Length && expected.Zip(actual).All(t => Math.Abs(t.First - t.Second) <= 1);

    [Theory]
    [InlineData("GTS_PDFA1", 4)] // a PDF/A with a CMYK intent: accepted that its gray and its K look different
    [InlineData("GTS_PDFX", 3)] // a PDF/X whose profile is not a CMYK one
    public void Device_gray_stays_plain_without_a_PDF_X_CMYK_intent(string subtype, int n)
    {
        var pixel = CentrePixel(Pdf.PagesWithCatalog(Intents(subtype), ["/MediaBox [0 0 10 10]"],
            ["0.25 g 0 0 10 10 re f"], ProfileObject(n)));
        Assert.Equal(new byte[] { 64, 64, 64, 255 }, pixel);
    }

    [Fact]
    public void Default_gray_wins_over_the_black_ink()
    {
        // DefaultGray is an ICCBased space whose profile (object 6) cannot be read, so it shows the plain gray.
        string page = "/MediaBox [0 0 10 10] /Resources << /ColorSpace << /DefaultGray [/ICCBased 6 0 R] >> >>";
        var pixel = CentrePixel(Pdf.PagesWithCatalog(Intents("GTS_PDFX"), [page], ["0.25 g 0 0 10 10 re f"],
            ProfileObject(), ProfileObject("00", 1)));
        Assert.Equal(new byte[] { 64, 64, 64, 255 }, pixel);
    }

    [Fact]
    public void A_luminosity_mask_drawn_in_gray_is_not_turned_into_ink()
    {
        // The mask (object 6) paints black, so it hides the red fill fully. Through the black ink its black would
        // be the profile's dark gray and let some red through.
        string page = "/MediaBox [0 0 10 10] /Resources << /ExtGState << /M << /SMask << /S /Luminosity /G 6 0 R >> >> >> >>";
        const string mask = "<< /Type /XObject /Subtype /Form /BBox [0 0 10 10] " +
            "/Group << /S /Transparency /CS /DeviceGray >> /Length 18 >>\nstream\n0 g 0 0 10 10 re f\nendstream";
        var pixel = CentrePixel(Pdf.PagesWithCatalog(Intents("GTS_PDFX"), [page], ["/M gs 1 0 0 rg 0 0 10 10 re f"],
            ProfileObject(), mask));
        Assert.True(IsWhite(pixel), string.Join(",", pixel));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_same_gray_space_in_a_mask_and_on_the_page_keeps_each_meaning(bool maskFirst)
    {
        // One Indexed space over DeviceGray (object 7), used in a luminosity mask (object 6) and on the page. Built
        // once and kept, it must not carry the choice of its first use to the other one, in either order.
        // Left: red under the mask, which paints entry 0 (black), so it stays white. Right: entry 1 (a quarter gray)
        // on the page, the black ink of the profile.
        string page = "/MediaBox [0 0 20 10] /Resources << /ColorSpace << /Ig 7 0 R >> " +
            "/ExtGState << /M << /SMask << /S /Luminosity /G 6 0 R >> >> >> >>";
        const string masked = "q /M gs 1 0 0 rg 0 0 10 10 re f Q ", plain = "/Ig cs 1 sc 10 0 10 10 re f ";
        const string mask = "<< /Type /XObject /Subtype /Form /BBox [0 0 10 10] /Resources << /ColorSpace << /Ig 7 0 R >> >> " +
            "/Group << /S /Transparency /CS /DeviceGray >> /Length 26 >>\nstream\n/Ig cs 0 sc 0 0 10 10 re f\nendstream";
        var pdf = Pdf.PagesWithCatalog(Intents("GTS_PDFX"), [page], [maskFirst ? masked + plain : plain + masked],
            ProfileObject(), mask, "[/Indexed /DeviceGray 1 <0040>]");
        var image = PdfDocument.Open(pdf.AsMemory()).RenderPage(0);

        var left = PdfDocumentTests.Pixel(image, 5, 5);
        Assert.True(IsWhite(left), string.Join(",", left));
        var right = PdfDocumentTests.Pixel(image, 15, 5);
        Assert.True(CloseTo(Black75, right), string.Join(",", right));
    }

    [Fact]
    public void Text_extraction_is_the_same_with_an_output_intent()
    {
        string page = "/MediaBox [0 0 100 20] /Resources << /Font << /F << /Type /Font /Subtype /Type1 /BaseFont /Helvetica >> >> >>";
        string content = "1 0 0 0 k BT /F 10 Tf 2 5 Td (Cyan) Tj ET";
        var with = PdfDocument.Open(Pdf.PagesWithCatalog(Intents("GTS_PDFX"), [page], [content], ProfileObject()).AsMemory());
        Assert.Equal("Cyan", with.ExtractText(0).Text.Trim());
    }
}
