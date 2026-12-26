using static MotorPdf.Graphics.Tests.Pdf;

namespace MotorPdf.Graphics.Tests;

public class ColorSpaceTests
{
    private readonly FakeResolver _r = new();
    private readonly GraphicsFactory _f = new();

    private IColorSpace Space(PdfObject o) => _f.CreateColorSpace(o, _r);

    private static double[] Rgb(IColorSpace s, params double[] c)
    {
        var rgb = new double[3];
        s.ToRgb(c, rgb);
        return rgb;
    }

    private static void Near(double[] expected, double[] actual, double tolerance = 1e-9)
    {
        for (int i = 0; i < 3; i++) Assert.Equal(expected[i], actual[i], tolerance);
    }

    [Fact]
    public void Device_spaces_by_name_and_by_inline_abbreviation()
    {
        foreach (var (name, n) in new[] { ("DeviceGray", 1), ("G", 1), ("DeviceRGB", 3), ("RGB", 3), ("DeviceCMYK", 4), ("CMYK", 4) })
        {
            var s = Space(N(name));
            Assert.Equal(n, s.Components);
            Assert.False(s.IsPattern);
            Assert.Null(s.BaseSpace);
        }
    }

    [Fact]
    public void Device_conversions()
    {
        Near([0.25, 0.25, 0.25], Rgb(Space(N("DeviceGray")), 0.25));
        Near([0.1, 0.2, 0.3], Rgb(Space(N("DeviceRGB")), 0.1, 0.2, 0.3));
    }

    [Fact]
    public void Cmyk_follows_the_printing_approximation()
    {
        // Expected values computed by hand from the polynomial, in 0..255.
        var cmyk = Space(N("DeviceCMYK"));
        Near([1, 1, 1], Rgb(cmyk, 0, 0, 0, 0));
        Near([43.657 / 255, 46.458 / 255, 52.536 / 255], Rgb(cmyk, 0, 0, 0, 1), 0.001);  // printed black is not pure black
        Near([0, 184.544 / 255, 241.701 / 255], Rgb(cmyk, 1, 0, 0, 0), 0.001);           // cyan, red clamped at 0
        Near([251.218 / 255, 48.744 / 255, 153.257 / 255], Rgb(cmyk, 0, 1, 0, 0), 0.001); // magenta
        Near([1, 234.577 / 255, 61.451 / 255], Rgb(cmyk, 0, 0, 1, 0), 0.001);            // yellow, red clamped at 1
        Near([6.078 / 255, 6.263 / 255, 11.919 / 255], Rgb(cmyk, 1, 1, 1, 1), 0.001);
    }

    [Fact]
    public void Initial_colours_follow_the_specification()
    {
        Assert.Equal([0.0], Space(N("DeviceGray")).InitialColor.ToArray());
        Assert.Equal([0.0, 0, 0], Space(N("DeviceRGB")).InitialColor.ToArray());
        Assert.Equal([0.0, 0, 0, 1], Space(N("DeviceCMYK")).InitialColor.ToArray());
        Assert.Equal([1.0], Space(A(N("Separation"), N("Spot"), N("DeviceCMYK"), PdfNull.Instance)).InitialColor.ToArray());
    }

    [Fact]
    public void Out_of_range_missing_and_nan_components_are_clamped()
    {
        Near([1, 0, 0], Rgb(Space(N("DeviceRGB")), 7, -3, double.NaN));
        Near([0.5, 0, 0], Rgb(Space(N("DeviceRGB")), 0.5));
        Near([0, 0, 0], Rgb(Space(N("DeviceGray"))));
    }

    [Fact]
    public void Indexed_with_a_string_palette()
    {
        var s = Space(A(N("Indexed"), N("DeviceRGB"), I(2), S(255, 0, 0, 0, 255, 0, 0, 0, 255)));
        Assert.Equal(1, s.Components);
        Assert.Equal("DeviceRGB", s.BaseSpace!.Name);
        Near([1, 0, 0], Rgb(s, 0));
        Near([0, 1, 0], Rgb(s, 1));
        Near([0, 0, 1], Rgb(s, 2));
        Near([0, 0, 1], Rgb(s, 9));     // past hival: the last entry
        Near([1, 0, 0], Rgb(s, -4));    // below 0: the first entry
        Near([0, 1, 0], Rgb(s, 1.4));   // rounded to the nearest index
        Assert.Equal([0.0, 15], s.DefaultDecode(4).ToArray());
        Assert.Equal([0.0, 255], s.DefaultDecode(8).ToArray());
    }

    [Fact]
    public void Indexed_with_a_stream_palette_through_a_reference()
    {
        _r.Objects[7] = Stream(D(), [0, 0, 0, 255, 128, 64]);
        var s = Space(A(N("Indexed"), N("DeviceRGB"), I(1), new PdfReference(7, 0)));
        Near([1, 128 / 255.0, 64 / 255.0], Rgb(s, 1));
    }

    [Fact]
    public void Indexed_with_a_short_palette_reads_missing_bytes_as_zero()
    {
        var s = Space(A(N("Indexed"), N("DeviceRGB"), I(3), S(255, 255, 255, 255)));
        Near([1, 1, 1], Rgb(s, 0));
        Near([1, 0, 0], Rgb(s, 1));
        Near([0, 0, 0], Rgb(s, 3));
    }

    [Fact]
    public void Indexed_with_bad_hival_or_palette_does_not_throw()
    {
        var huge = Space(A(N("Indexed"), N("DeviceGray"), I(100000), S(1, 2, 3)));
        Near([2 / 255.0, 2 / 255.0, 2 / 255.0], Rgb(huge, 1));
        var noPalette = Space(A(N("Indexed"), N("DeviceGray"), N("Oops"), PdfNull.Instance));
        Near([0, 0, 0], Rgb(noPalette, 200));
        var shortArray = Space(A(N("Indexed")));
        Assert.Equal(1, shortArray.Components);
    }

    [Fact]
    public void Indexed_over_indexed_uses_the_inner_base()
    {
        var inner = A(N("Indexed"), N("DeviceRGB"), I(0), S(1, 2, 3));
        var s = Space(A(N("Indexed"), inner, I(0), S(0)));
        Assert.Equal("DeviceRGB", s.BaseSpace!.Name);
    }

    [Fact]
    public void IccBased_uses_the_device_space_with_the_same_number_of_components()
    {
        foreach (var (n, expected) in new[] { (1, "DeviceGray"), (3, "DeviceRGB"), (4, "DeviceCMYK") })
        {
            var s = Space(A(N("ICCBased"), Stream(D(("N", I(n))), [])));
            Assert.Equal("ICCBased", s.Name);
            Assert.Equal(n, s.Components);
        }

        var cmyk = Space(A(N("ICCBased"), Stream(D(("N", I(4))), [])));
        Near(Rgb(Space(N("DeviceCMYK")), 1, 0, 0, 0), Rgb(cmyk, 1, 0, 0, 0));
        // ICC spaces start at 0 in every component, so an ICC CMYK starts white, unlike DeviceCMYK.
        Assert.Equal([0.0, 0, 0, 0], cmyk.InitialColor.ToArray());
    }

    [Fact]
    public void IccBased_honours_a_matching_alternate_and_ignores_a_wrong_one()
    {
        var gray = Space(A(N("ICCBased"), Stream(D(("N", I(1)), ("Alternate", N("DeviceGray"))), [])));
        Near([0.5, 0.5, 0.5], Rgb(gray, 0.5));

        var wrong = Space(A(N("ICCBased"), Stream(D(("N", I(3)), ("Alternate", N("DeviceCMYK"))), [])));
        Assert.Equal(3, wrong.Components);
        Near([0.1, 0.2, 0.3], Rgb(wrong, 0.1, 0.2, 0.3));
    }

    [Fact]
    public void IccBased_without_n_reads_the_profile_header()
    {
        var profile = new byte[128];
        "CMYK"u8.CopyTo(profile.AsSpan(16));
        var s = Space(A(N("ICCBased"), Stream(D(), profile)));
        Assert.Equal(4, s.Components);

        var junk = Space(A(N("ICCBased"), Stream(D(), [1, 2, 3])));
        Assert.Equal(3, junk.Components);
    }

    [Fact]
    public void IccBased_range_clamps_components_and_sets_the_decode()
    {
        var s = Space(A(N("ICCBased"), Stream(D(("N", I(1)), ("Range", A(R(0.2), R(0.6)))), [])));
        Assert.Equal([0.2, 0.6], s.DefaultDecode(8).ToArray());
        Assert.Equal([0.2], s.InitialColor.ToArray());
        Near([0.6, 0.6, 0.6], Rgb(s, 0.9));
    }

    [Fact]
    public void Lab_white_and_black()
    {
        var d65 = Space(A(N("Lab"), D(("WhitePoint", A(R(0.9505), I(1), R(1.089))))));
        Assert.Equal(3, d65.Components);
        Near([1, 1, 1], Rgb(d65, 100, 0, 0), 0.01);
        Near([0, 0, 0], Rgb(d65, 0, 0, 0), 0.01);
        Assert.Equal([0.0, 100, -100, 100, -100, 100], d65.DefaultDecode(8).ToArray());

        // A D50 white point is adapted to the D65 white of sRGB: still white.
        var d50 = Space(A(N("Lab"), D(("WhitePoint", A(R(0.9642), I(1), R(0.8249))))));
        Near([1, 1, 1], Rgb(d50, 100, 0, 0), 0.01);
    }

    [Fact]
    public void Lab_reds_are_red()
    {
        var lab = Space(A(N("Lab"), D(("WhitePoint", A(R(0.9505), I(1), R(1.089))), ("Range", A(I(-128), I(127), I(-128), I(127))))));
        var rgb = Rgb(lab, 53.24, 80.09, 67.20); // sRGB pure red in Lab (D65)
        Near([1, 0, 0], rgb, 0.02);
    }

    [Fact]
    public void Pattern_spaces()
    {
        var plain = Space(N("Pattern"));
        Assert.True(plain.IsPattern);

        var uncoloured = Space(A(N("Pattern"), N("DeviceRGB")));
        Assert.True(uncoloured.IsPattern);
        Assert.Equal(3, uncoloured.Components);
        Near([0, 0, 1], Rgb(uncoloured, 0, 0, 1));
        Assert.Equal("DeviceRGB", uncoloured.BaseSpace!.Name);
        Assert.Null(plain.BaseSpace);
    }

    [Fact]
    public void Separation_keeps_its_alternate_as_base_space()
    {
        var s = Space(A(N("Separation"), N("Spot"), N("DeviceCMYK"), PdfNull.Instance));
        Assert.Equal(1, s.Components);
        Assert.Equal("DeviceCMYK", s.BaseSpace!.Name);
        var bad = Space(A(N("Separation"), N("Spot"), N("Pattern"), PdfNull.Instance));
        Assert.Null(bad.BaseSpace);
    }

    private static double SrgbEncode(double v) => 1.055 * Math.Pow(v, 1 / 2.4) - 0.055;

    private static PdfArray D65White => A(R(0.95047), I(1), R(1.08883));

    // sRGB primaries in XYZ (D65), as CalRGB's /Matrix: [XA YA ZA XB YB ZB XC YC ZC].
    private static PdfArray SrgbMatrix => A(R(0.4124564), R(0.2126729), R(0.0193339), R(0.3575761), R(0.7151522),
        R(0.1191920), R(0.1804375), R(0.0721750), R(0.9503041));

    [Fact]
    public void Cal_spaces_without_a_white_point_are_device_spaces()
    {
        Near([0.5, 0.5, 0.5], Rgb(Space(A(N("CalGray"), D())), 0.5));
        Near([0.2, 0.4, 0.6], Rgb(Space(A(N("CalRGB"), D())), 0.2, 0.4, 0.6));
        Near([0.2, 0.4, 0.6], Rgb(Space(A(N("CalRGB"), D(("WhitePoint", A(I(1), I(0), I(1)))))), 0.2, 0.4, 0.6));
    }

    [Fact]
    public void CalGray_with_gamma_1_is_linear_light()
    {
        var s = Space(A(N("CalGray"), D(("WhitePoint", D65White))));
        Assert.Equal(1, s.Components);
        double e = SrgbEncode(0.5);
        Near([e, e, e], Rgb(s, 0.5), 1e-3);
        Near([1, 1, 1], Rgb(s, 1), 1e-3);
        Near([0, 0, 0], Rgb(s, 0), 1e-9);
    }

    [Fact]
    public void CalGray_with_gamma_2_2_is_close_to_device_gray()
    {
        var s = Space(A(N("CalGray"), D(("WhitePoint", D65White), ("Gamma", R(2.2)))));
        Near([0.5, 0.5, 0.5], Rgb(s, 0.5), 0.01);
    }

    [Fact]
    public void CalGray_under_D50_stays_neutral()
    {
        var s = Space(A(N("CalGray"), D(("WhitePoint", A(R(0.9642), I(1), R(0.8249))), ("Gamma", R(2.2)))));
        Near([1, 1, 1], Rgb(s, 1), 2e-3);
        var mid = Rgb(s, 0.5);
        Assert.InRange(mid[0] - mid[2], -2e-3, 2e-3);
        Assert.InRange(mid[1] - mid[2], -2e-3, 2e-3);
    }

    [Fact]
    public void CalRGB_with_the_srgb_matrix_gives_srgb()
    {
        var s = Space(A(N("CalRGB"), D(("WhitePoint", D65White), ("Matrix", SrgbMatrix))));
        Assert.Equal(3, s.Components);
        Near([1, 0, 0], Rgb(s, 1, 0, 0), 2e-3);
        Near([0, 1, 0], Rgb(s, 0, 1, 0), 2e-3);
        Near([0, 0, 1], Rgb(s, 0, 0, 1), 2e-3);
        double e = SrgbEncode(0.5);
        Near([e, e, e], Rgb(s, 0.5, 0.5, 0.5), 2e-3);
    }

    [Fact]
    public void CalRGB_applies_each_gamma()
    {
        var s = Space(A(N("CalRGB"), D(("WhitePoint", D65White), ("Matrix", SrgbMatrix), ("Gamma", A(I(1), I(2), R(-3))))));
        // The negative gamma is ignored and counts as 1.
        Near([SrgbEncode(0.5), SrgbEncode(0.25), SrgbEncode(0.5)], Rgb(s, 0.5, 0.5, 0.5), 2e-3);
    }

    [Fact]
    public void CalRGB_with_a_broken_matrix_uses_the_identity()
    {
        var broken = Space(A(N("CalRGB"), D(("WhitePoint", D65White), ("Matrix", A(I(1), I(2))))));
        var identity = Space(A(N("CalRGB"), D(("WhitePoint", D65White), ("Matrix", A(I(1), I(0), I(0), I(0), I(1), I(0), I(0), I(0), I(1))))));
        Near(Rgb(identity, 0.3, 0.6, 0.9), Rgb(broken, 0.3, 0.6, 0.9));
    }

    [Fact]
    public void DeviceN_takes_its_component_count_from_the_names()
    {
        var s = Space(A(N("DeviceN"), A(N("Cyan"), N("Spot")), N("DeviceCMYK"), PdfNull.Instance));
        Assert.Equal(2, s.Components);
        Assert.Equal("DeviceCMYK", s.BaseSpace!.Name);
    }

    [Fact]
    public void Unknown_or_broken_objects_fall_back_to_gray()
    {
        Assert.Equal(1, Space(N("NoSuchSpace")).Components);
        Assert.Equal(1, Space(A()).Components);
        Assert.Equal(1, Space(I(5)).Components);
        Assert.Equal(1, Space(A(N("Weird"), I(3))).Components);
        Assert.Equal(1, Space(new PdfReference(99, 0)).Components);
    }

    [Fact]
    public void Cyclic_references_do_not_hang()
    {
        // 1 0 obj [/Indexed 1 0 R 0 <00>]: the base is the space itself.
        _r.Objects[1] = A(N("Indexed"), new PdfReference(1, 0), I(0), S(0));
        var s = Space(new PdfReference(1, 0));
        Assert.Equal(1, s.Components);

        _r.Objects[2] = A(N("Pattern"), new PdfReference(2, 0));
        Assert.True(Space(new PdfReference(2, 0)).IsPattern);
    }

    [Fact]
    public void Same_object_gives_the_same_space()
    {
        var obj = A(N("Indexed"), N("DeviceRGB"), I(0), S(1, 2, 3));
        Assert.Same(Space(obj), Space(obj));
    }
}
