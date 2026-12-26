using System.Text;

namespace MotorPdf.Tests;

/// <summary>
/// An ICCBased CMYK colour inside a CMYK blending group: its numbers are inks of the press its profile describes, so
/// they enter the group as they are only when the group uses that same profile. Otherwise they go through their
/// profile like any other colour.
/// </summary>
public sealed class IccCmykInGroupTests
{
    private const string CmykGroup = "/Group << /S /Transparency /CS /DeviceCMYK >>";

    private static string Stream(byte[] profile)
    {
        string hex = Convert.ToHexString(profile);
        return $"<< /N 4 /Filter /ASCIIHexDecode /Length {hex.Length + 1} >>\nstream\n{hex}>\nendstream";
    }

    private static string Page(string group, int profileObject = 5) =>
        $"/MediaBox [0 0 10 10] {group} /Resources << /ColorSpace << /P [/ICCBased {profileObject} 0 R] >> >>";

    private const string Intent =
        "/OutputIntents [<< /Type /OutputIntent /S /GTS_PDFX /OutputConditionIdentifier (Test) /DestOutputProfile 5 0 R >>] ";

    private static byte[] Pixel(byte[] pdf) =>
        PdfDocumentTests.Pixel(PdfDocument.Open(pdf.AsMemory()).RenderPage(0), 5, 5);

    private static string Show(byte[] p) => string.Join(",", p[..3]);

    private static void Near(byte[] expected, byte[] actual, int tolerance) =>
        Assert.True(Enumerable.Range(0, 3).All(i => Math.Abs(expected[i] - actual[i]) <= tolerance),
            $"expected {Show(expected)}, got {Show(actual)}");

    [Fact]
    public void A_colour_with_its_own_profile_shows_what_the_profile_says_inside_a_CMYK_group()
    {
        // The profile only looks at black ink, so cyan through it is white. Taken as DeviceCMYK inks, it is cyan.
        var pixel = Pixel(Pdf.Pages([Page(CmykGroup)], ["/P cs 1 0 0 0 sc 0 0 10 10 re f"],
            Stream(PdfDocumentTests.GrayBlackCmykProfile())));
        Assert.True(pixel[0] > 240 && pixel[1] > 240 && pixel[2] > 240, Show(pixel));
    }

    [Theory]
    [InlineData("1 0 0 0")]
    [InlineData("0.3 0.6 0.2 0.5")]
    [InlineData("0.2 0.3 0.4 0.1")]
    public void The_group_does_not_change_a_colour_with_its_own_profile(string inks)
    {
        string content = $"/P cs {inks} sc 0 0 10 10 re f";
        var inside = Pixel(Pdf.Pages([Page(CmykGroup)], [content], Stream(PressProfile())));
        var outside = Pixel(Pdf.Pages([Page("")], [content], Stream(PressProfile())));
        // Without an output intent the group's DeviceCMYK has no profile, so the colour is fitted back through RGB.
        Near(outside, inside, 3);
    }

    [Theory]
    [InlineData("1 0 0 0")]
    [InlineData("0.3 0.6 0.2 0.5")]
    public void Device_CMYK_inside_a_CMYK_group_is_unchanged(string inks)
    {
        string content = $"{inks} k 0 0 10 10 re f";
        var inside = Pixel(Pdf.Pages([Page(CmykGroup)], [content], Stream(PressProfile())));
        var outside = Pixel(Pdf.Pages([Page("")], [content], Stream(PressProfile())));
        Near(outside, inside, 1);
    }

    [Theory]
    [InlineData(5)]
    [InlineData(6)]
    public void The_profile_of_the_output_intent_enters_its_inks_as_they_are(int profileObject)
    {
        // Object 5 is the output intent, so DeviceCMYK means its press. The colour uses that same stream, or another
        // stream with the same bytes: either way its numbers are the group's inks as they are. Fitted inks would show
        // the same colour alone, but not the same mix: Multiply over yellow mixes ink by ink, and a fit puts black
        // where the numbers had cyan, magenta and yellow. So the pixel must be exactly that of DeviceCMYK.
        const string inks = "0.3 0.6 0.2 0.5";
        string page = Page(CmykGroup, profileObject).Replace(">> >>",
            ">> /ExtGState << /M << /BM /Multiply >> >> >>");
        byte[] Render(string colour) => Pixel(Pdf.PagesWithCatalog(Intent, [page],
            [$"0 0 0.8 0 k 0 0 10 10 re f /M gs {colour} 0 0 10 10 re f"], Stream(PressProfile()), Stream(PressProfile())));

        var device = Render($"{inks} k");
        var icc = Render($"/P cs {inks} sc");
        Assert.Equal(Show(device), Show(icc));
    }

    // ---------------------------------------------------------------- inks chosen by the press profile

    private const string Draw = "q 10 0 0 10 0 0 cm /Im Do Q";
    private const string HalfBlack = "0 0 0 0.5 k 0 0 10 10 re f";

    /// <summary>A page in a CMYK group with an RGB profile as /R, the image 7 as /Im and two graphics states.</summary>
    private const string ImagePage = $"/MediaBox [0 0 10 10] {CmykGroup} /Resources << /ColorSpace << /R [/ICCBased 6 0 R] >> " +
        "/XObject << /Im 7 0 R >> /ExtGState << /M << /BM /Multiply >> /H << /ca 0.5 >> >> >>";

    private static string Image(string space, int width, string hex, int bits = 8, string more = "") =>
        $"<< /Type /XObject /Subtype /Image /Width {width} /Height 1 /ColorSpace {space} /BitsPerComponent {bits} {more}" +
        $"/Filter /ASCIIHexDecode /Length {hex.Length + 1} >>\nstream\n{hex}>\nendstream";

    private const string Rgb = "[/ICCBased 6 0 R]";

    /// <summary>The page in the CMYK group with the press profile and its extra objects, read at x and 5.</summary>
    private static byte[] InGroup(byte[] press, string content, int x = 5, params string[] objects) =>
        PdfDocumentTests.Pixel(PdfDocument.Open(Pdf.PagesWithCatalog(Intent, [ImagePage], [content],
            [Stream(press), RgbStream(LinearRgbProfile()), .. objects]).AsMemory()).RenderPage(0), x, 5);

    private static byte[] HalfBlackPress() => WithTag(PressProfile(), "B2A1", Inverse((_, _, _) => [0, 0, 0, 0.5]));

    [Theory]
    [InlineData(Rgb, 8, "FF0000")]
    [InlineData(Rgb, 16, "FFFF00000000")]
    [InlineData($"[/Indexed {Rgb} 1 <FF000000FF00>]", 8, "01")]
    public void An_image_with_its_own_profile_takes_the_inks_the_press_profile_chooses(string space, int bits, string hex)
    {
        // The press profile's BToA sends every colour to half black, so the image, through its own profile or through
        // the profile under its palette, shows the gray of 0 0 0 0.5 k. Fitted by RGB it would keep its hue.
        var gray = InGroup(HalfBlackPress(), HalfBlack);
        Near(gray, InGroup(HalfBlackPress(), Draw, 5, Image(space, 1, hex, bits)), 2);
    }

    [Fact]
    public void An_image_and_a_solid_colour_with_the_same_profile_take_the_same_inks()
    {
        // A BToA whose inks change with lightness and hue. The image goes through a table of the two profiles, the
        // solid colour exactly, and both land on the same pixel, which is not the one the RGB fit gives.
        var press = WithTag(PressProfile(), "B2A1",
            Inverse((l, a, b) => [0.2 + 0.4 * a, 0.1 + 0.5 * b, 0.3 * (1 - a), 0.6 * (1 - l)]));
        string image = Image(Rgb, 1, "33B366");
        var picture = InGroup(press, Draw, 5, image);
        var solid = InGroup(press, $"/R cs 0.2 {179 / 255.0:0.######} 0.4 sc 0 0 10 10 re f");
        Near(solid, picture, 2);

        var fitted = InGroup(PressProfile(), Draw, 5, image);
        Assert.True(Enumerable.Range(0, 3).Any(i => Math.Abs(fitted[i] - picture[i]) > 10),
            $"the press inks {Show(picture)} should not be the fit {Show(fitted)}");
    }

    [Fact]
    public void A_DeviceCMYK_image_enters_a_CMYK_group_with_its_inks_as_they_are()
    {
        // Multiply over yellow mixes ink by ink, so the image must give exactly the pixel of the same inks as k. Taken
        // through RGB and fitted, its cyan, magenta and yellow would partly turn into black.
        string over = "0 0 0.8 0 k 0 0 10 10 re f /M gs ";
        var solid = InGroup(HalfBlackPress(), over + $"{77 / 255.0:0.######} 0.6 0.2 {128 / 255.0:0.######} k 0 0 10 10 re f");
        var picture = InGroup(HalfBlackPress(), over + Draw, 5, Image("/DeviceCMYK", 1, "4D993380"));
        Assert.Equal(Show(solid), Show(picture));
    }

    [Theory]
    [InlineData("/Perceptual ri /R cs 1 0 0 sc 0 0 10 10 re f", true)]
    [InlineData("/RelativeColorimetric ri /R cs 1 0 0 sc 0 0 10 10 re f", false)]
    [InlineData("/Perceptual ri " + Draw, true)]
    [InlineData("/RelativeColorimetric ri " + Draw, false)]
    public void A_matrix_profile_carries_its_rendering_intent_to_the_press(string content, bool perceptual)
    {
        // A matrix profile has one table for every intent, but the press has one per intent: perceptual BToA0 gives
        // half black here and colorimetric BToA1 gives no ink at all.
        var press = WithTag(WithTag(PressProfile(), "B2A0", Inverse((_, _, _) => [0, 0, 0, 0.5])),
            "B2A1", Inverse((_, _, _) => [0, 0, 0, 0]));
        byte[] expected = perceptual ? InGroup(press, HalfBlack) : [255, 255, 255];
        Near(expected, InGroup(press, content, 5, Image(Rgb, 1, "FF0000")), 2);
    }

    [Fact]
    public void A_soft_mask_gives_the_press_inks_the_same_alpha()
    {
        // Left the mask is opaque, right it lets half through: the half black over white of a constant alpha of 0.5.
        string image = Image(Rgb, 2, "FF0000FF0000", more: "/SMask 8 0 R ");
        string mask = Image("/DeviceGray", 2, "FF80");
        Near(InGroup(HalfBlackPress(), HalfBlack), InGroup(HalfBlackPress(), Draw, 1, image, mask), 2);
        Near(InGroup(HalfBlackPress(), "/H gs " + HalfBlack, 8), InGroup(HalfBlackPress(), Draw, 8, image, mask), 2);
    }

    [Fact]
    public void A_colour_key_mask_hides_the_press_inks_where_it_hides_the_image()
    {
        // The red pixel is masked out, so only the green one shows, with the press inks.
        string image = Image(Rgb, 2, "FF000000FF00", more: "/Mask [255 255 0 0 0 0] ");
        Assert.Equal("255,255,255", Show(InGroup(HalfBlackPress(), Draw, 1, image)));
        Near(InGroup(HalfBlackPress(), HalfBlack), InGroup(HalfBlackPress(), Draw, 8, image), 2);
    }

    [Fact]
    public void A_finer_mask_image_hides_the_press_inks_where_it_hides_the_image()
    {
        // The mask has four pixels for the image's two, so the inks are enlarged with the image. One half is hidden
        // and the other shows the press inks.
        string image = Image(Rgb, 2, "FF0000FF0000", more: "/Mask 8 0 R ");
        string mask = "<< /Type /XObject /Subtype /Image /Width 4 /Height 1 /ImageMask true /Length 1 >>\nstream\n0\nendstream";
        var shown = new[] { Show(InGroup(HalfBlackPress(), Draw, 1, image, mask)), Show(InGroup(HalfBlackPress(), Draw, 8, image, mask)) };
        Assert.Contains("255,255,255", shown);
        var gray = InGroup(HalfBlackPress(), HalfBlack);
        Assert.Contains(shown, p => p.Split(',').Select(int.Parse).Zip(gray).All(t => Math.Abs(t.First - t.Second) <= 2));
    }

    [Theory]
    [InlineData(Draw)]
    [InlineData("/R cs 1 0 0 sc 0 0 10 10 re f")]
    public void Without_a_BToA_table_profiled_colours_keep_the_fit(string content)
    {
        // The same red with a press profile that has no BToA: fitted by RGB as before, so it stays red.
        var pixel = InGroup(PressProfile(), content, 5, Image(Rgb, 1, "FF0000"));
        Assert.True(pixel[0] > pixel[1] + 60 && pixel[0] > pixel[2] + 60, Show(pixel));
    }

    private static string RgbStream(byte[] profile)
    {
        string hex = Convert.ToHexString(profile);
        return $"<< /N 3 /Filter /ASCIIHexDecode /Length {hex.Length + 1} >>\nstream\n{hex}>\nendstream";
    }

    /// <summary>lut16 BToA from Lab to CMYK over a 2-point grid: the inks at each corner of L, a and b (0 or 1).</summary>
    internal static byte[] Inverse(Func<int, int, int, double[]> inks)
    {
        static byte[] U16(int v) => [(byte)(v >> 8), (byte)v];
        var lut = new List<byte>(Encoding.ASCII.GetBytes("mft2"));
        lut.AddRange(new byte[] { 0, 0, 0, 0, 3, 4, 2, 0 });
        for (int i = 0; i < 9; i++) lut.AddRange(BigEndian(i % 4 == 0 ? 65536 : 0));
        lut.AddRange([.. U16(2), .. U16(2)]);
        for (int i = 0; i < 3; i++) lut.AddRange([.. U16(0), .. U16(65535)]);
        for (int l = 0; l < 2; l++)
        for (int a = 0; a < 2; a++)
        for (int b = 0; b < 2; b++)
            foreach (double v in inks(l, a, b)) lut.AddRange(U16((int)Math.Round(v * 65535)));
        for (int i = 0; i < 4; i++) lut.AddRange([.. U16(0), .. U16(65535)]);
        return [.. lut];
    }

    /// <summary>An RGB matrix profile with the sRGB primaries under D50 and straight (gamma 1) curves.</summary>
    private static byte[] LinearRgbProfile()
    {
        static byte[] Xyz(double x, double y, double z) =>
            [.. Encoding.ASCII.GetBytes("XYZ "), 0, 0, 0, 0, .. new[] { x, y, z }.SelectMany(v => BigEndian((int)Math.Round(v * 65536)))];
        byte[] line = [.. Encoding.ASCII.GetBytes("curv"), 0, 0, 0, 0, 0, 0, 0, 0];
        return Profile("mntr", "RGB ", "XYZ ", [("rXYZ", Xyz(0.4360747, 0.2225045, 0.0139322)),
            ("gXYZ", Xyz(0.3850649, 0.7168786, 0.0971045)), ("bXYZ", Xyz(0.1430804, 0.0606169, 0.7141733)),
            ("rTRC", line), ("gTRC", line), ("bTRC", line)]);
    }

    /// <summary>The profile with one more tag.</summary>
    internal static byte[] WithTag(byte[] profile, string sig, byte[] data)
    {
        int count = ReadBigEndian(profile, 128);
        var tags = new List<(string, byte[])>();
        for (int i = 0; i < count; i++)
        {
            int at = 132 + 12 * i;
            tags.Add((Encoding.ASCII.GetString(profile, at, 4),
                profile.AsSpan(ReadBigEndian(profile, at + 4), ReadBigEndian(profile, at + 8)).ToArray()));
        }

        tags.Add((sig, data));
        return Profile(Encoding.ASCII.GetString(profile, 12, 4), Encoding.ASCII.GetString(profile, 16, 4),
            Encoding.ASCII.GetString(profile, 20, 4), tags);
    }

    private static byte[] Profile(string deviceClass, string space, string pcs, List<(string Sig, byte[] Data)> tags)
    {
        var head = new byte[128];
        var table = new List<byte>(BigEndian(tags.Count));
        var body = new List<byte>();
        int start = 128 + 4 + 12 * tags.Count;
        foreach (var (sig, data) in tags)
        {
            while (body.Count % 4 != 0) body.Add(0);
            table.AddRange([.. Encoding.ASCII.GetBytes(sig), .. BigEndian(start + body.Count), .. BigEndian(data.Length)]);
            body.AddRange(data);
        }

        BigEndian(128 + table.Count + body.Count).CopyTo(head, 0);
        new byte[] { 2, 0x10 }.CopyTo(head, 8);
        Encoding.ASCII.GetBytes(deviceClass + space + pcs).CopyTo(head, 12);
        Encoding.ASCII.GetBytes("acsp").CopyTo(head, 36);
        return [.. head, .. table, .. body];
    }

    private static byte[] BigEndian(int v) => [(byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v];
    private static int ReadBigEndian(byte[] b, int at) => b[at] << 24 | b[at + 1] << 16 | b[at + 2] << 8 | b[at + 3];

    /// <summary>
    /// CMYK to Lab as lut16 over a 2-point grid, roughly like a press: each ink darkens and tints, black darkens most.
    /// </summary>
    internal static byte[] PressProfile()
    {
        static byte[] U16(int v) => [(byte)(v >> 8), (byte)v];
        static byte[] U32(int v) => [(byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v];
        var lut = new List<byte>(Encoding.ASCII.GetBytes("mft2"));
        lut.AddRange(new byte[] { 0, 0, 0, 0, 4, 3, 2, 0 });
        for (int i = 0; i < 9; i++) lut.AddRange(U32(i % 4 == 0 ? 65536 : 0));
        lut.AddRange([.. U16(2), .. U16(2)]);
        for (int i = 0; i < 4; i++) lut.AddRange([.. U16(0), .. U16(65535)]);
        for (int c = 0; c < 2; c++)
        for (int m = 0; m < 2; m++)
        for (int y = 0; y < 2; y++)
        for (int k = 0; k < 2; k++)
        {
            double l = Math.Max(5, 100 - 45 * c - 52 * m - 11 * y - 80 * k);
            double a = Math.Clamp(-37 * c + 74 * m - 5 * y, -127, 127) * (1 - 0.7 * k);
            double b = Math.Clamp(-50 * c - 3 * m + 93 * y, -127, 127) * (1 - 0.7 * k);
            lut.AddRange([.. U16((int)Math.Round(l / 100 * 0xFF00)), .. U16((int)Math.Round((a + 128) * 256)),
                .. U16((int)Math.Round((b + 128) * 256))]);
        }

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
}
