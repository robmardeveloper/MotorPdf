using System.Text;

namespace MotorPdf.Tests;

public sealed class PdfDocumentTests
{
    private static string FixturePath(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", name);

    /// <summary>The colour every encrypted fixture fills its 200 x 100 page with: .2 .4 .6 rg.</summary>
    private static readonly byte[] FixtureColour = [51, 102, 153, 255];

    // ---------------------------------------------------------------- opening

    [Fact]
    public void Path_stream_and_memory_open_the_same_document()
    {
        string path = FixturePath("encrypted_aes_128.pdf");
        using var stream = File.OpenRead(path);
        var documents = new[]
        {
            PdfDocument.Open(path),
            PdfDocument.Open(stream),
            PdfDocument.Open(File.ReadAllBytes(path).AsMemory()),
        };
        foreach (var document in documents)
        {
            Assert.Equal(1, document.PageCount);
            Assert.Equal(new PageSize(200, 100), document.GetPageSize(0));
            Assert.Equal(FixtureColour, Pixel(document.RenderPage(0), 100, 50));
        }
    }

    [Fact]
    public void A_stream_is_read_from_its_current_position()
    {
        var pdf = Pdf.Pages(["/MediaBox [0 0 30 40]"]);
        var stream = new MemoryStream([.. "junk"u8, .. pdf]) { Position = 4 };
        Assert.Equal(new PageSize(30, 40), PdfDocument.Open(stream).GetPageSize(0));
    }

    [Fact]
    public void Bytes_without_a_pdf_throw_a_format_exception()
    {
        Assert.Throws<PdfFormatException>(() => PdfDocument.Open(Encoding.ASCII.GetBytes("this is not a PDF").AsMemory()));
        Assert.Throws<PdfFormatException>(() => PdfDocument.Open(ReadOnlyMemory<byte>.Empty));
    }

    [Fact]
    public void A_catalog_without_pages_opens_with_no_pages()
    {
        // No header, no cross-reference table and no trailer: the catalog is found by searching the file.
        var document = PdfDocument.Open(Encoding.ASCII.GetBytes("1 0 obj\n<< /Type /Catalog >>\nendobj\n").AsMemory());
        Assert.Equal(0, document.PageCount);
        Assert.Throws<ArgumentOutOfRangeException>(() => document.GetPageSize(0));
    }

    [Theory]
    [InlineData("encrypted_passwords_rc4_40.pdf")]
    [InlineData("encrypted_passwords_aes_256.pdf")]
    public void The_password_comes_in_the_open_options(string name)
    {
        string path = FixturePath(name);
        var e = Assert.Throws<PdfEncryptionException>(() => PdfDocument.Open(path));
        Assert.Contains("needs a password", e.Message);

        foreach (var password in new[] { "user", "owner" })
        {
            var document = PdfDocument.Open(path, new PdfOpenOptions { Password = password });
            Assert.Equal(FixtureColour, Pixel(document.RenderPage(0), 10, 10));
        }
    }

    [Fact]
    public void A_certificate_and_its_private_key_apart_come_in_the_open_options()
    {
        // X25519: .NET cannot keep the key in the certificate, so it goes in PrivateKeyPkcs8, as its documentation shows.
        string path = FixturePath("public_key_x25519.pdf");
        using var certificate = System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadCertificateFromFile(
            FixturePath("public_key_x25519.crt"));
        var e = Assert.Throws<PdfEncryptionException>(() => PdfDocument.Open(path, new PdfOpenOptions { Certificate = certificate }));
        Assert.Contains("PrivateKeyPkcs8", e.Message);

        string pem = File.ReadAllText(FixturePath("public_key_x25519.key"));
        byte[] pkcs8 = Convert.FromBase64String(pem[System.Security.Cryptography.PemEncoding.Find(pem).Base64Data]);
        var document = PdfDocument.Open(path, new PdfOpenOptions { Certificate = certificate, PrivateKeyPkcs8 = pkcs8 });
        var page = document.RenderPage(0);
        Assert.Equal(FixtureColour, Pixel(page, 10, page.Height - 10)); // the rectangle at the bottom left
    }

    [Fact]
    public void A_private_key_in_pem_comes_in_the_open_options_with_its_own_password()
    {
        string path = FixturePath("public_key_aes_256.pdf");
        using var certificate = System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadCertificateFromFile(
            FixturePath("public_key_rsa.crt"));
        using var rsa = System.Security.Cryptography.RSA.Create();
        rsa.ImportFromPem(File.ReadAllText(FixturePath("public_key_rsa.key")));
        string pem = rsa.ExportEncryptedPkcs8PrivateKeyPem("secret", new System.Security.Cryptography.PbeParameters(
            System.Security.Cryptography.PbeEncryptionAlgorithm.Aes256Cbc, System.Security.Cryptography.HashAlgorithmName.SHA256, 2048));

        var document = PdfDocument.Open(path, new PdfOpenOptions { Certificate = certificate, PrivateKeyPem = pem, PrivateKeyPassword = "secret" });
        var page = document.RenderPage(0);
        Assert.Equal(FixtureColour, Pixel(page, 10, page.Height - 10)); // the rectangle at the bottom left

        // The password of the PDF does not decrypt the key: each one goes in its own option.
        var e = Assert.Throws<PdfEncryptionException>(() =>
            PdfDocument.Open(path, new PdfOpenOptions { Certificate = certificate, PrivateKeyPem = pem, Password = "secret" }));
        Assert.Contains("PrivateKeyPassword", e.Message);
        Assert.Throws<PdfEncryptionException>(() =>
            PdfDocument.Open(path, new PdfOpenOptions { Certificate = certificate, PrivateKeyPem = pem, PrivateKeyPassword = "otra" }));

        Assert.Throws<ArgumentException>(() => PdfDocument.Open(path, new PdfOpenOptions
        {
            Certificate = certificate, PrivateKeyPem = pem, PrivateKeyPassword = "secret", PrivateKeyPkcs8 = [1, 2, 3],
        }));
    }

    [Fact]
    public void A_cancelled_token_stops_opening()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() =>
            PdfDocument.Open(FixturePath("encrypted_aes_128.pdf"), cancellationToken: cancelled.Token));
    }

    [Fact]
    public void The_token_of_open_does_not_stay_with_the_document()
    {
        using var source = new CancellationTokenSource();
        var document = PdfDocument.Open(FixturePath("encrypted_aes_128.pdf"), cancellationToken: source.Token);
        source.Cancel();
        Assert.Equal(FixtureColour, Pixel(document.RenderPage(0), 100, 50));
    }

    // ---------------------------------------------------------------- sizes

    [Theory]
    [InlineData(0, 200, 100)]
    [InlineData(90, 100, 200)]
    [InlineData(180, 200, 100)]
    [InlineData(270, 100, 200)]
    [InlineData(-90, 100, 200)]
    public void Page_size_is_in_points_after_rotation(int rotate, double width, double height)
    {
        var document = PdfDocument.Open(Pdf.Pages([$"/MediaBox [0 0 200 100] /Rotate {rotate}"]).AsMemory());
        Assert.Equal(new PageSize(width, height), document.GetPageSize(0));
    }

    [Fact]
    public void Page_size_uses_the_crop_box_and_user_unit()
    {
        var document = PdfDocument.Open(Pdf.Pages([
            "/MediaBox [0 0 600 800] /CropBox [100 100 400 300]",
            "/MediaBox [0 0 100 50] /UserUnit 2",
        ]).AsMemory());
        Assert.Equal(2, document.PageCount);
        Assert.Equal(new PageSize(300, 200), document.GetPageSize(0));
        Assert.Equal(new PageSize(200, 100), document.GetPageSize(1));
    }

    [Theory]
    [InlineData(1.0, null, 200, 100)]
    [InlineData(2.0, null, 400, 200)]
    [InlineData(0.333, null, 67, 34)]
    [InlineData(0.001, null, 1, 1)]
    [InlineData(5.0, 50, 50, 25)]
    [InlineData(1.0, 1, 1, 1)]
    public void Pixel_size_follows_the_scale_or_the_long_side(double scale, int? longSide, int width, int height)
    {
        var document = PdfDocument.Open(FixturePath("encrypted_aes_128.pdf"));
        var options = new RenderOptions { Scale = scale, LongSide = longSide };
        var size = document.GetPixelSize(0, options);
        Assert.Equal(new PixelSize(width, height), size);
        Assert.Equal(4L * width * height, size.ByteCount);

        var page = document.RenderPage(0, options);
        Assert.Equal((width, height), (page.Width, page.Height));
        Assert.Equal(size.ByteCount, page.Rgba.Length);
    }

    [Fact]
    public void Long_side_of_a_portrait_page_is_its_height()
    {
        var document = PdfDocument.Open(Pdf.Pages(["/MediaBox [0 0 100 200]"]).AsMemory());
        Assert.Equal(new PixelSize(50, 100), document.GetPixelSize(0, new RenderOptions { LongSide = 100 }));
    }

    [Theory]
    [InlineData("132", 1.0, 132)]
    [InlineData("132.4", 1.0, 133)]
    [InlineData("132.001", 1.0, 132)]
    [InlineData("132.0011", 1.0, 133)]
    [InlineData("66", 2.0, 132)]
    [InlineData("33", 4.0, 132)]
    [InlineData("100", 0.1, 10)]
    [InlineData("100", 0.7, 70)]
    public void A_side_rounds_up_with_a_thousandth_of_a_pixel_of_margin(string width, double scale, int pixels)
    {
        var document = PdfDocument.Open(Pdf.Pages([$"/MediaBox [0 0 {width} 50]"]).AsMemory());
        Assert.Equal(pixels, document.GetPixelSize(0, new RenderOptions { Scale = scale }).Width);
    }

    [Theory]
    [InlineData("400 100", 200, 200, 50)]
    [InlineData("400 133", 300, 300, 100)]
    [InlineData("133 400", 300, 100, 300)]
    public void The_short_side_of_a_long_side_size_rounds_up(string size, int longSide, int width, int height)
    {
        // 300 * 133 / 400 = 99.75 rounds up to 100, while 200 * 100 / 400 = 50 is whole and stays.
        var document = PdfDocument.Open(Pdf.Pages([$"/MediaBox [0 0 {size}]"]).AsMemory());
        Assert.Equal(new PixelSize(width, height), document.GetPixelSize(0, new RenderOptions { LongSide = longSide }));
    }

    [Theory]
    [InlineData(0.0, null)]
    [InlineData(-1.0, null)]
    [InlineData(double.NaN, null)]
    [InlineData(double.PositiveInfinity, null)]
    [InlineData(1.0, 0)]
    public void Options_out_of_range_are_rejected(double scale, int? longSide)
    {
        var document = PdfDocument.Open(FixturePath("encrypted_aes_128.pdf"));
        Assert.Throws<ArgumentOutOfRangeException>(() => document.RenderPage(0, new RenderOptions { Scale = scale, LongSide = longSide }));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    public void Pages_out_of_range_are_rejected(int index)
    {
        var document = PdfDocument.Open(FixturePath("encrypted_aes_128.pdf"));
        Assert.Throws<ArgumentOutOfRangeException>(() => document.GetPageSize(index));
        Assert.Throws<ArgumentOutOfRangeException>(() => document.GetPixelSize(index));
        Assert.Throws<ArgumentOutOfRangeException>(() => document.RenderPage(index));
    }

    // ---------------------------------------------------------------- drawing

    [Fact]
    public void Rotated_pages_are_drawn_turned()
    {
        // Red on the left half of a 200 x 100 page. Turned 90 degrees clockwise the red half is at the top.
        var document = PdfDocument.Open(Pdf.Pages(["/MediaBox [0 0 200 100] /Rotate 90"], "1 0 0 rg 0 0 100 100 re f").AsMemory());
        var page = document.RenderPage(0);
        Assert.Equal((100, 200), (page.Width, page.Height));
        Assert.Equal(Red, Pixel(page, 50, 50));
        Assert.Equal(White, Pixel(page, 50, 150));
    }

    [Fact]
    public void Arrays_nested_too_deep_end_the_contents_and_keep_what_was_drawn()
    {
        // 65 open brackets go past the default nesting limit of 64.
        var content = "1 0 0 rg 0 0 10 10 re f " + new string('[', 65) + " 1 0 0 rg 10 0 10 10 re f";
        var document = PdfDocument.Open(Pdf.Pages(["/MediaBox [0 0 20 10]"], content).AsMemory());
        var page = document.RenderPage(0);
        Assert.Equal(Red, Pixel(page, 5, 5));
        Assert.Equal(White, Pixel(page, 15, 5));
    }

    [Fact]
    public void Background_is_white_or_transparent()
    {
        var document = PdfDocument.Open(Pdf.Pages(["/MediaBox [0 0 20 10]"], "1 0 0 rg 0 0 10 10 re f").AsMemory());
        var white = document.RenderPage(0);
        var clear = document.RenderPage(0, new RenderOptions { TransparentBackground = true });
        Assert.Equal(Red, Pixel(white, 5, 5));
        Assert.Equal(Red, Pixel(clear, 5, 5));
        Assert.Equal(White, Pixel(white, 15, 5));
        Assert.Equal(0, Pixel(clear, 15, 5)[3]);
    }

    [Theory]
    [InlineData("100.5 50", "", 1.0, null, 101, 50, true)]
    [InlineData("100.5 50", "/Rotate 90", 1.0, null, 50, 101, false)]
    [InlineData("50.25 25", "", 2.0, null, 101, 50, true)]
    [InlineData("200 99", "", 1.0, 100, 100, 50, false)]
    public void The_page_keeps_the_exact_scale_and_the_last_pixels_are_partly_covered(string size, string rotate, double scale,
        int? longSide, int width, int height, bool lastColumn)
    {
        // A page half a pixel wider (or taller) than a whole number of pixels, filled black exactly: the image is rounded
        // up and the page does not stretch to fill it, so the last column (or row) is half covered and shows grey.
        // Nothing clips to the crop box, as in Poppler and MuPDF, so the fill must not go past the page.
        var document = PdfDocument.Open(Pdf.Pages([$"/MediaBox [0 0 {size}] {rotate}"], $"0 g 0 0 {size} re f").AsMemory());
        var page = document.RenderPage(0, new RenderOptions { Scale = scale, LongSide = longSide });
        Assert.Equal((width, height), (page.Width, page.Height));

        var (x, y) = lastColumn ? (width - 1, height / 2) : (width / 2, height - 1);
        Assert.InRange(Pixel(page, x, y)[0], 100, 160);
        var (insideX, insideY) = lastColumn ? (x - 1, y) : (x, y - 1);
        Assert.Equal(0, Pixel(page, insideX, insideY)[0]);
    }

    [Fact]
    public void Simulate_overprint_lets_the_inks_under_a_colour_show_through()
    {
        // Cyan over the whole page, then magenta with overprint on the left half. OPM 1 keeps the cyan under it.
        var document = PdfDocument.Open(Pdf.Pages(
            ["/MediaBox [0 0 20 10] /Resources << /ExtGState << /O << /OP true /op true /OPM 1 >> >> >>"],
            "1 0 0 0 k 0 0 20 10 re f /O gs 0 1 0 0 k 0 0 10 10 re f").AsMemory());
        var plain = document.RenderPage(0);
        var preview = document.RenderPage(0, new RenderOptions { SimulateOverprint = OverprintSimulation.On });

        // Off: the magenta covers the cyan. On: cyan and magenta mix into blue.
        var covered = Pixel(plain, 5, 5);
        Assert.True(covered[0] > 200 && covered[1] < 80 && covered[2] > 100, string.Join(",", covered));
        var mixed = Pixel(preview, 5, 5);
        Assert.True(mixed[0] < 80 && mixed[1] < 80 && mixed[2] > 100, string.Join(",", mixed));
        // The cyan alone is the same either way.
        Assert.Equal(Pixel(plain, 15, 5), Pixel(preview, 15, 5));
    }

    [Theory]
    [InlineData("/O gs 0 1 0 0 k 0 0 10 10 re f", true)] // DeviceCMYK replaced by DefaultCMYK: still mode 1
    [InlineData("/O gs /DeviceCMYK cs 0 1 0 0 sc 0 0 10 10 re f", true)]
    [InlineData("/O gs /P cs 0 1 0 0 sc 0 0 10 10 re f", false)] // the same ICCBased space chosen as such: not mode 1
    public void Overprint_mode_1_applies_to_device_CMYK_under_Default_CMYK(string magenta, bool mixed)
    {
        // 8.6.5.7, NOTE 4 in PDF 2.0: a DeviceCMYK colour remapped through DefaultCMYK keeps overprint mode 1. The
        // DefaultCMYK here is an ICCBased space whose profile (object 5) cannot be read, so it shows like plain CMYK.
        var document = PdfDocument.Open(Pdf.Pages(
            ["/MediaBox [0 0 20 10] /Resources << /ColorSpace << /DefaultCMYK [/ICCBased 5 0 R] /P [/ICCBased 5 0 R] >> " +
                "/ExtGState << /O << /OP true /op true /OPM 1 >> >> >>"],
            [$"1 0 0 0 k 0 0 20 10 re f {magenta}"],
            "<< /N 4 /Length 1 >>\nstream\n0\nendstream").AsMemory());
        var pixel = Pixel(document.RenderPage(0, new RenderOptions { SimulateOverprint = OverprintSimulation.On }), 5, 5);

        if (mixed) Assert.True(pixel[0] < 80 && pixel[1] < 80 && pixel[2] > 100, string.Join(",", pixel));
        else Assert.True(pixel[0] > 200 && pixel[1] < 80 && pixel[2] > 100, string.Join(",", pixel));
    }

    [Fact]
    public void A_print_only_layer_shows_only_when_the_page_is_drawn_for_paper()
    {
        // A layer as watermarks are often made: hidden on screen and shown on paper, through the /AS entries.
        var document = PdfDocument.Open(Pdf.PagesWithCatalog(
            "/OCProperties << /OCGs [5 0 R] /D << /AS [<< /Event /View /OCGs [5 0 R] /Category [/View] >> " +
                "<< /Event /Print /OCGs [5 0 R] /Category [/Print] >>] >> >> ",
            ["/MediaBox [0 0 20 10] /Resources << /Properties << /L 5 0 R >> >>"],
            ["/OC /L BDC 1 0 0 rg 0 0 10 10 re f EMC"],
            "<< /Type /OCG /Name (marca) /Usage << /View << /ViewState /OFF >> /Print << /PrintState /ON >> >> >>").AsMemory());

        Assert.Equal(RenderUsage.View, RenderOptions.Default.Usage);
        Assert.Equal(White, Pixel(document.RenderPage(0), 5, 5));
        Assert.Equal(Red, Pixel(document.RenderPage(0, new RenderOptions { Usage = RenderUsage.Print }), 5, 5));
    }

    [Fact]
    public void Black_point_compensation_shows_a_gray_black_as_black()
    {
        // A printing profile whose black ink alone is only L = 20, a dark gray. Object 5 holds it.
        string hex = Convert.ToHexString(GrayBlackCmykProfile());
        var document = PdfDocument.Open(Pdf.Pages(
            ["/MediaBox [0 0 10 10] /Resources << /ColorSpace << /P [/ICCBased 5 0 R] >> >>"],
            ["/P cs 0 0 0 1 sc 0 0 10 10 re f"],
            $"<< /N 4 /Filter /ASCIIHexDecode /Length {hex.Length + 1} >>\nstream\n{hex}>\nendstream").AsMemory());

        Assert.True(RenderOptions.Default.BlackPointCompensation);
        var compensated = Pixel(document.RenderPage(0), 5, 5);
        var plain = Pixel(document.RenderPage(0, new RenderOptions { BlackPointCompensation = false }), 5, 5);
        Assert.True(plain[0] is > 40 and < 60, string.Join(",", plain));
        Assert.True(compensated[0] < 3 && compensated[1] < 3 && compensated[2] < 3, string.Join(",", compensated));
    }

    [Fact]
    public void Without_antialiasing_text_paints_whole_pixels()
    {
        var document = PdfDocument.Open(Pdf.Pages(
            ["/MediaBox [0 0 60 20] /Resources << /Font << /F1 5 0 R >> >>"],
            ["BT /F1 13 Tf 2.3 5.6 Td (Sharp) Tj ET"],
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>").AsMemory());

        Assert.True(RenderOptions.Default.Antialiasing);
        var smooth = document.RenderPage(0, new RenderOptions { TransparentBackground = true }).Rgba;
        var sharp = document.RenderPage(0, new RenderOptions { TransparentBackground = true, Antialiasing = false }).Rgba;
        bool partial = false;
        for (int i = 3; i < smooth.Length; i += 4)
        {
            partial |= smooth[i] is > 0 and < 255;
            Assert.Equal(smooth[i] > 0 ? 255 : 0, sharp[i]);
        }

        Assert.True(partial);
    }

    /// <summary>CMYK to Lab as lut16 over a 2-point grid: neutral, L = 100 without black ink and 20 with it.</summary>
    internal static byte[] GrayBlackCmykProfile()
    {
        static byte[] U16(int v) => [(byte)(v >> 8), (byte)v];
        static byte[] U32(int v) => [(byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v];
        var lut = new List<byte>(Encoding.ASCII.GetBytes("mft2"));
        lut.AddRange(new byte[] { 0, 0, 0, 0, 4, 3, 2, 0 });
        for (int i = 0; i < 9; i++) lut.AddRange(U32(i % 4 == 0 ? 65536 : 0));
        lut.AddRange([.. U16(2), .. U16(2)]);
        for (int i = 0; i < 4; i++) lut.AddRange([.. U16(0), .. U16(65535)]);
        for (int i = 0; i < 16; i++) lut.AddRange([.. U16(i % 2 == 1 ? 0x3300 : 0xFF00), .. U16(0x8000), .. U16(0x8000)]);
        for (int i = 0; i < 3; i++) lut.AddRange([.. U16(0), .. U16(65535)]);

        var profile = new byte[144];
        U32(profile.Length + lut.Count).CopyTo(profile, 0);
        new byte[] { 2, 0x10 }.CopyTo(profile, 8);
        Encoding.ASCII.GetBytes("prtrCMYKLab ").CopyTo(profile, 12);
        Encoding.ASCII.GetBytes("acsp").CopyTo(profile, 36);
        U32(1).CopyTo(profile, 128);
        Encoding.ASCII.GetBytes("A2B0").CopyTo(profile, 132);
        U32(144).CopyTo(profile, 136);
        U32(lut.Count).CopyTo(profile, 140);
        return [.. profile, .. lut];
    }

    [Fact]
    public void Rendering_into_a_buffer_gives_the_same_pixels()
    {
        var document = PdfDocument.Open(Pdf.Pages(["/MediaBox [0 0 20 10]"], "1 0 0 rg 0 0 10 10 re f").AsMemory());
        var options = new RenderOptions { Scale = 3 };
        var expected = document.RenderPage(0, options).Rgba;

        var buffer = new byte[expected.Length + 8];
        Array.Fill(buffer, (byte)7);
        var size = document.RenderPage(0, options, buffer);
        Assert.Equal(new PixelSize(60, 30), size);
        Assert.Equal(expected, buffer[..expected.Length]);
        Assert.All(buffer[expected.Length..], b => Assert.Equal(7, b));
    }

    [Fact]
    public void A_buffer_that_is_too_small_is_rejected()
    {
        var document = PdfDocument.Open(FixturePath("encrypted_aes_128.pdf"));
        var buffer = new byte[document.GetPixelSize(0).ByteCount - 1];
        Assert.Throws<ArgumentException>(() => document.RenderPage(0, null, buffer));
    }

    [Fact]
    public void A_page_bigger_than_the_pixel_limit_is_refused()
    {
        var options = new PdfOpenOptions { Limits = DecodeLimits.Default with { MaxImagePixels = 20_000 } };
        var document = PdfDocument.Open(FixturePath("encrypted_aes_128.pdf"), options);
        Assert.Equal(200, document.RenderPage(0).Width);
        Assert.Throws<PdfLimitException>(() => document.RenderPage(0, new RenderOptions { Scale = 2 }));
        Assert.Throws<PdfLimitException>(() => document.RenderPage(0, new RenderOptions { Scale = 1e12 }));
    }

    [Fact]
    public void A_cancelled_token_stops_rendering_and_the_document_still_works()
    {
        var document = PdfDocument.Open(FixturePath("encrypted_aes_128.pdf"));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => document.RenderPage(0, null, cancelled.Token));
        Assert.Equal(FixtureColour, Pixel(document.RenderPage(0), 100, 50));
    }

    [Fact]
    public void A_token_cancelled_while_drawing_stops_the_page()
    {
        // Far more operators than can run in 50 ms. The interpreter checks the token every 1024 of them.
        var content = new StringBuilder();
        for (int i = 0; i < 1_000_000; i++) content.Append("0 0 1 1 re f\n");
        var document = PdfDocument.Open(Pdf.Pages(["/MediaBox [0 0 10 10]"], content.ToString()).AsMemory());
        using var source = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        Assert.ThrowsAny<OperationCanceledException>(() => document.RenderPage(0, null, source.Token));
    }

    // ---------------------------------------------------------------- JPEG 2000

    [Fact]
    public void A_jpeg_2000_image_with_SMaskInData_is_drawn_with_its_own_opacity()
    {
        // 45 x 29 RGBA image: opacity grows from 0 at the left to 255 at the right, on rows 0 to 5 of every 8.
        // The /Decode array inverts the colours, but PDF says JPX images ignore it.
        var jpx = File.ReadAllBytes(FixturePath("jpx_rgba.jp2"));
        var raw = File.ReadAllBytes(FixturePath("jpx_rgba.raw"));
        string image = "<< /Type /XObject /Subtype /Image /Width 45 /Height 29 /SMaskInData 1 /Decode [1 0 1 0 1 0]"
            + $" /Filter [/ASCIIHexDecode /JPXDecode] /Length {jpx.Length * 2 + 1} >>\nstream\n"
            + Convert.ToHexString(jpx) + ">\nendstream";
        var pdf = Pdf.Pages(["/MediaBox [0 0 45 29] /Resources << /XObject << /Im1 5 0 R >> >>"],
            ["q 45 0 0 29 0 0 cm /Im1 Do Q"], image);
        var page = PdfDocument.Open(pdf.AsMemory()).RenderPage(0);

        // Almost opaque on the right: the image's own colour (not inverted) blended over white with its own alpha.
        var source = raw.AsSpan((2 * 45 + 43) * 4, 4).ToArray();
        var drawn = Pixel(page, 43, 2);
        for (int k = 0; k < 3; k++)
        {
            int expected = (source[k] * source[3] + 255 * (255 - source[3]) + 127) / 255;
            Assert.InRange(drawn[k], expected - 3, expected + 3);
        }
        // Nearly transparent on the left: the white page shows through.
        Assert.All(Pixel(page, 1, 2).Take(3), v => Assert.True(v > 240, $"channel {v}"));
    }

    [Fact]
    public void A_jpeg_2000_image_in_cielab_is_drawn_as_the_same_pdf_lab_space()
    {
        // Left: the JPX file with its own Lab parameters and no /ColorSpace. Right: the samples the decoder must give,
        // uncompressed, with the PDF /Lab space those parameters mean (white D65, a* and b* ranges from ra, oa, rb, ob).
        var jpx = File.ReadAllBytes(FixturePath("jpx_lab_parameters.jp2"));
        var raw = File.ReadAllBytes(FixturePath("jpx_lab_parameters.raw"));
        string jpxImage = "<< /Type /XObject /Subtype /Image /Width 45 /Height 29"
            + $" /Filter [/ASCIIHexDecode /JPXDecode] /Length {jpx.Length * 2 + 1} >>\nstream\n"
            + Convert.ToHexString(jpx) + ">\nendstream";
        string range = string.Join(" ", new[] { -150 * 100 / 255.0, 150 * 155 / 255.0, -180 * 60 / 255.0, 180 * 195 / 255.0 }
            .Select(v => v.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture)));
        string labImage = "<< /Type /XObject /Subtype /Image /Width 45 /Height 29 /BitsPerComponent 8"
            + $" /ColorSpace [/Lab << /WhitePoint [0.9505 1 1.089] /Range [{range}] >>]"
            + $" /Filter /ASCIIHexDecode /Length {raw.Length * 2 + 1} >>\nstream\n"
            + Convert.ToHexString(raw) + ">\nendstream";
        var pdf = Pdf.Pages(["/MediaBox [0 0 90 29] /Resources << /XObject << /Im1 5 0 R /Im2 6 0 R >> >>"],
            ["q 45 0 0 29 0 0 cm /Im1 Do Q q 45 0 0 29 45 0 cm /Im2 Do Q"], jpxImage, labImage);
        var page = PdfDocument.Open(pdf.AsMemory()).RenderPage(0);

        var differences = new List<string>();
        for (int y = 0; y < 29; y++)
        for (int x = 0; x < 45; x++)
        {
            var left = Pixel(page, x, y);
            var right = Pixel(page, x + 45, y);
            for (int k = 0; k < 3; k++)
                if (Math.Abs(left[k] - right[k]) > 1) differences.Add($"({x},{y}) {left[k]} vs {right[k]}");
        }
        Assert.Empty(differences);
        // And it is not grey: the a* and b* channels are in use.
        Assert.Contains(Enumerable.Range(0, 45), x => Pixel(page, x, 10) is var p && Math.Abs(p[0] - p[2]) > 20);
    }

    // ---------------------------------------------------------------- threads

    [Fact]
    public void Pages_rendered_from_several_threads_match_one_thread()
    {
        string[] colours = ["1 0 0", "0 1 0", "0 0 1", "1 1 0", "0 1 1", "1 0 1", ".5 .5 .5", "0 0 0"];
        var pages = colours.Select(c => "/MediaBox [0 0 60 40]").ToArray();
        var document = PdfDocument.Open(Pdf.Pages(pages, colours.Select(c => $"{c} rg 10 10 40 20 re f").ToArray()).AsMemory());
        var options = new RenderOptions { Scale = 2 };
        var expected = Enumerable.Range(0, document.PageCount).Select(i => document.RenderPage(i, options).Rgba).ToArray();

        var results = new byte[8 * document.PageCount][];
        Parallel.For(0, results.Length, new ParallelOptions { MaxDegreeOfParallelism = 8 },
            i => results[i] = document.RenderPage(i % document.PageCount, options).Rgba);

        for (int i = 0; i < results.Length; i++) Assert.Equal(expected[i % document.PageCount], results[i]);
    }

    [Fact]
    public void Pages_sharing_a_font_and_an_image_drawn_in_parallel_match_one_by_one()
    {
        // Every page uses the same font and image, so the first pages drawn at once all load them together.
        string[] colours = ["1 0 0", "0 1 0", "0 0 1", "1 1 0", "0 1 1", "1 0 1", ".5 .5 .5", "0 0 0"];
        int font = 3 + 2 * colours.Length, image = font + 1;
        var pages = colours.Select(_ =>
            $"/MediaBox [0 0 80 40] /Resources << /Font << /F1 {font} 0 R >> /XObject << /Im1 {image} 0 R >> >>").ToArray();
        var contents = colours.Select(c => $"{c} rg BT /F1 14 Tf 4 22 Td (Hello) Tj ET q 30 0 0 30 46 4 cm /Im1 Do Q").ToArray();
        var data = Pdf.Pages(pages, contents,
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
            "<< /Type /XObject /Subtype /Image /Width 2 /Height 2 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /ASCIIHexDecode /Length 26 >>\nstream\nFF0000 00FF00 0000FF FFFFFF>\nendstream");
        var options = new RenderOptions { Scale = 2 };
        var serial = PdfDocument.Open(data.AsMemory());
        var expected = Enumerable.Range(0, serial.PageCount).Select(i => serial.RenderPage(i, options).Rgba).ToArray();
        Assert.Contains(expected[0].Chunk(4), p => p[0] == 255 && p[1] == 0 && p[2] == 0);

        for (int round = 0; round < 4; round++)
        {
            var parallel = PdfDocument.Open(data.AsMemory());
            var results = new byte[4 * parallel.PageCount][];
            Parallel.For(0, results.Length, new ParallelOptions { MaxDegreeOfParallelism = 8 },
                i => results[i] = parallel.RenderPage(i % parallel.PageCount, options).Rgba);
            for (int i = 0; i < results.Length; i++) Assert.Equal(expected[i % parallel.PageCount], results[i]);
        }
    }

    [Theory]
    [InlineData("encrypted_rc4_128.pdf")]
    [InlineData("encrypted_aes_256.pdf")]
    public void An_encrypted_page_drawn_by_many_threads_at_once_is_decrypted_once(string name)
    {
        var document = PdfDocument.Open(FixturePath(name));
        var results = new RenderedPage[16];
        Parallel.For(0, results.Length, new ParallelOptions { MaxDegreeOfParallelism = 8 }, i => results[i] = document.RenderPage(0));
        Assert.All(results, page => Assert.Equal(FixtureColour, Pixel(page, 100, 50)));
    }

    [Fact]
    public void A_call_cancelled_while_drawing_does_not_stop_the_calls_of_other_threads()
    {
        // Page 0 takes far longer than 50 ms. Page 1 is quick, and is drawn without a token while page 0 is cancelled.
        var slow = new StringBuilder();
        for (int i = 0; i < 1_000_000; i++) slow.Append("0 0 1 1 re f\n");
        var document = PdfDocument.Open(Pdf.Pages(["/MediaBox [0 0 10 10]", "/MediaBox [0 0 10 10]"],
            [slow.ToString(), "1 0 0 rg 0 0 10 10 re f"]).AsMemory());
        int stopped = 0;
        var pages = new RenderedPage?[16];
        Parallel.For(0, pages.Length, new ParallelOptions { MaxDegreeOfParallelism = 8 }, i =>
        {
            if (i % 2 == 0)
            {
                // The cancel comes from a thread of its own: a timer of the thread pool can wait until the drawing
                // ends when Parallel.For keeps every pool thread busy, as on a CI machine with few cores.
                using var source = new CancellationTokenSource();
                var canceller = new Thread(() => { Thread.Sleep(50); source.Cancel(); });
                canceller.Start();
                try { document.RenderPage(0, null, source.Token); }
                catch (OperationCanceledException) { Interlocked.Increment(ref stopped); }
                canceller.Join();
            }
            else
            {
                for (int k = 0; k < 20; k++) pages[i] = document.RenderPage(1);
            }
        });
        Assert.Equal(8, stopped);
        Assert.All(pages.Where((_, i) => i % 2 == 1), page => Assert.Equal(Red, Pixel(page!, 5, 5)));
    }

    // ---------------------------------------------------------------- public surface

    [Fact]
    public void Only_the_facade_types_are_public()
    {
        var assemblies = new[] { typeof(PdfDocument).Assembly, typeof(DecodeLimits).Assembly }
            .Concat(typeof(PdfDocument).Assembly.GetReferencedAssemblies()
                .Where(a => a.Name!.StartsWith("MotorPdf.", StringComparison.Ordinal))
                .Select(System.Reflection.Assembly.Load))
            .Distinct();
        var exported = assemblies.SelectMany(a => a.GetExportedTypes()).Select(t => t.FullName).Order().ToArray();
        string[] expected =
        [
            "MotorPdf.DecodeLimits", "MotorPdf.PageSize", "MotorPdf.OverprintSimulation", "MotorPdf.PdfDocument", "MotorPdf.PdfEncryptionException",
            "MotorPdf.PdfFormatException", "MotorPdf.PdfLimitException", "MotorPdf.PdfOpenOptions", "MotorPdf.PixelSize", "MotorPdf.RenderOptions",
            "MotorPdf.RenderUsage", "MotorPdf.RenderedPage", "MotorPdf.PageText", "MotorPdf.TextBounds", "MotorPdf.TextChar",
            "MotorPdf.TextExtractionOptions", "MotorPdf.TextOrder",
        ];
        Assert.Equal(expected.Order(), exported);
    }

    // ---------------------------------------------------------------- helpers

    private static readonly byte[] Red = [255, 0, 0, 255];
    private static readonly byte[] White = [255, 255, 255, 255];

    internal static byte[] Pixel(RenderedPage page, int x, int y) => page.Rgba.AsSpan((y * page.Width + x) * 4, 4).ToArray();
}

/// <summary>Writes small valid PDFs: a catalog, a page tree and one page per entry, each with its own contents.</summary>
internal static class Pdf
{
    public static byte[] Pages(string[] pageEntries, string content = "") =>
        Pages(pageEntries, pageEntries.Select(_ => content).ToArray());

    public static byte[] Pages(string[] pageEntries, string[] contents, params string[] extraObjects) =>
        PagesWithCatalog("", pageEntries, contents, extraObjects);

    /// <summary>Like <see cref="Pages(string[], string[], string[])"/>, with more entries in the catalog.</summary>
    public static byte[] PagesWithCatalog(string catalogEntries, string[] pageEntries, string[] contents, params string[] extraObjects)
    {
        var objects = new List<string>
        {
            $"<< /Type /Catalog /Pages 2 0 R {catalogEntries}>>",
            $"<< /Type /Pages /Count {pageEntries.Length} /Kids [{string.Join(" ", pageEntries.Select((_, i) => $"{3 + 2 * i} 0 R"))}] >>",
        };
        for (int i = 0; i < pageEntries.Length; i++)
        {
            objects.Add($"<< /Type /Page /Parent 2 0 R {pageEntries[i]} /Contents {4 + 2 * i} 0 R >>");
            objects.Add($"<< /Length {Encoding.ASCII.GetByteCount(contents[i])} >>\nstream\n{contents[i]}\nendstream");
        }

        objects.AddRange(extraObjects);
        var output = new StringBuilder("%PDF-1.7\n");
        var offsets = new List<int>();
        for (int i = 0; i < objects.Count; i++)
        {
            offsets.Add(output.Length);
            output.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        int xref = output.Length;
        output.Append($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (int offset in offsets) output.Append($"{offset:D10} 00000 n \n");
        output.Append($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(output.ToString());
    }
}
