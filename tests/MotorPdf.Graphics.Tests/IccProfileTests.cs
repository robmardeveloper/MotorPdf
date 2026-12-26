using MotorPdf.Graphics.Color;
using static MotorPdf.Graphics.Tests.Pdf;

namespace MotorPdf.Graphics.Tests;

/// <summary>ICC profiles built by hand, small enough to check each result on paper.</summary>
public partial class IccProfileTests
{
    // sRGB primaries adapted to D50, as the sRGB profile stores them.
    private static readonly double[] RedD50 = [0.4360747, 0.2225045, 0.0139322];
    private static readonly double[] GreenD50 = [0.3850649, 0.7168786, 0.0971045];
    private static readonly double[] BlueD50 = [0.1430804, 0.0606169, 0.7141733];

    private static int[] Rgb(IccProfile profile, params double[] c)
    {
        var rgb = new double[3];
        profile.ToRgb(c, rgb);
        return [.. rgb.Select(v => (int)Math.Round(v * 255))];
    }

    private static int[] Rgb(IColorSpace space, params double[] c)
    {
        var rgb = new double[3];
        space.ToRgb(c, rgb);
        return [.. rgb.Select(v => (int)Math.Round(v * 255))];
    }

    private static void Near(int[] expected, int[] actual, int tolerance = 1) =>
        Assert.True(expected.Zip(actual).All(p => Math.Abs(p.First - p.Second) <= tolerance),
            $"expected {string.Join(",", expected)}, got {string.Join(",", actual)}");

    // ---- Building profiles ----

    private static byte[] Profile(string space, string pcs, params (string Sig, byte[] Data)[] tags) =>
        Profile(space, pcs, "mntr", tags);

    private static byte[] Profile(string space, string pcs, string deviceClass, params (string Sig, byte[] Data)[] tags)
    {
        var data = new List<byte>(new byte[128]);
        var table = new List<byte>();
        table.AddRange(U32(tags.Length));
        int offset = 128 + 4 + 12 * tags.Length;
        var body = new List<byte>();
        foreach (var (sig, bytes) in tags)
        {
            while ((offset + body.Count) % 4 != 0) body.Add(0);
            table.AddRange(Ascii(sig));
            table.AddRange(U32(offset + body.Count));
            table.AddRange(U32(bytes.Length));
            body.AddRange(bytes);
        }

        data.AddRange(table);
        data.AddRange(body);
        var result = data.ToArray();
        U32(result.Length).CopyTo(result, 0);
        new byte[] { 2, 0x10, 0, 0 }.CopyTo(result, 8);
        Ascii(deviceClass).CopyTo(result, 12);
        Ascii(space).CopyTo(result, 16);
        Ascii(pcs).CopyTo(result, 20);
        Ascii("acsp").CopyTo(result, 36);
        return result;
    }

    private static byte[] Ascii(string s) => System.Text.Encoding.ASCII.GetBytes(s);
    private static byte[] U32(long v) => [(byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v];
    private static byte[] U16(int v) => [(byte)(v >> 8), (byte)v];
    private static byte[] S15(double v) => U32((int)Math.Round(v * 65536));

    private static byte[] Xyz(double[] v) => [.. Ascii("XYZ "), 0, 0, 0, 0, .. S15(v[0]), .. S15(v[1]), .. S15(v[2])];

    /// <summary>curveType: no entries is the identity, one is a gamma, more are a table.</summary>
    private static byte[] Curv(params int[] entries) => [.. Ascii("curv"), 0, 0, 0, 0, .. U32(entries.Length), .. entries.SelectMany(U16)];

    private static byte[] Gamma(double g) => Curv((int)Math.Round(g * 256));

    private static byte[] Para(int function, params double[] p) =>
        [.. Ascii("para"), 0, 0, 0, 0, .. U16(function), 0, 0, .. p.SelectMany(S15)];

    /// <summary>The sRGB curve as parametric function 3.</summary>
    private static byte[] SrgbCurve() => Para(3, 2.4, 1 / 1.055, 0.055 / 1.055, 1 / 12.92, 0.04045);

    private static byte[] MatrixRgb(double[] r, double[] g, double[] b, byte[] curve) => Profile("RGB ", "XYZ ",
        ("rXYZ", Xyz(r)), ("gXYZ", Xyz(g)), ("bXYZ", Xyz(b)), ("rTRC", curve), ("gTRC", curve), ("bTRC", curve));

    /// <summary>
    /// CMYK to Lab over a 2-point grid: L falls from 100 to <paramref name="blackL"/> with K, cyan pulls a and b to
    /// −40 and −30 and full black alone has b <paramref name="blackB"/>. Encoded as lut16 (16-bit Lab of version 2,
    /// 100 at 0xFF00) or lut8.
    /// </summary>
    private static byte[] CmykLut(bool wide, double blackL = 0, double blackB = 0)
    {
        var lut = new List<byte>();
        lut.AddRange(Ascii(wide ? "mft2" : "mft1"));
        lut.AddRange(new byte[4]);
        lut.AddRange(new byte[] { 4, 3, 2, 0 });
        foreach (double v in new double[] { 1, 0, 0, 0, 1, 0, 0, 0, 1 }) lut.AddRange(S15(v));
        if (wide) { lut.AddRange(U16(2)); lut.AddRange(U16(2)); }

        int entries = wide ? 2 : 256;
        void Identity()
        {
            for (int i = 0; i < entries; i++)
            {
                if (wide) lut.AddRange(U16(i == 0 ? 0 : 65535));
                else lut.Add((byte)i);
            }
        }

        for (int i = 0; i < 4; i++) Identity();
        for (int c = 0; c < 2; c++)
        for (int m = 0; m < 2; m++)
        for (int y = 0; y < 2; y++)
        for (int k = 0; k < 2; k++)
        {
            double l = k == 1 ? blackL : 100, a = c == 1 ? -40 : 0, b = c == 1 ? -30 : k == 1 ? blackB : 0;
            if (wide)
            {
                lut.AddRange(U16((int)Math.Round(l / 100 * 0xFF00)));
                lut.AddRange(U16((int)Math.Round((a + 128) * 256)));
                lut.AddRange(U16((int)Math.Round((b + 128) * 256)));
            }
            else
            {
                lut.Add((byte)Math.Round(l / 100 * 255));
                lut.Add((byte)Math.Round(a + 128));
                lut.Add((byte)Math.Round(b + 128));
            }
        }

        for (int i = 0; i < 3; i++) Identity();
        return Profile("CMYK", "Lab ", "prtr", ("A2B0", lut.ToArray()));
    }

    /// <summary>lutAtoB from CMYK to Lab: A curves with gamma 2, then the same grid as <see cref="CmykLut"/> in 8 bits.</summary>
    private static byte[] CmykAtoB()
    {
        var clut = new List<byte>();
        clut.AddRange(new byte[] { 2, 2, 2, 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0 });
        for (int c = 0; c < 2; c++)
        for (int m = 0; m < 2; m++)
        for (int y = 0; y < 2; y++)
        for (int k = 0; k < 2; k++)
            clut.AddRange(new byte[] { (byte)(k == 1 ? 0 : 255), (byte)(c == 1 ? 88 : 128), (byte)(c == 1 ? 98 : 128) });

        byte[] identity = Curv();
        byte[] aCurve = Para(0, 2.0);
        var tag = new List<byte>(Ascii("mAB "));
        tag.AddRange(new byte[4]);
        tag.AddRange(new byte[] { 4, 3, 0, 0 });
        int bAt = 32, clutAt = bAt + 3 * identity.Length, aAt = clutAt + clut.Count;
        while (aAt % 4 != 0) aAt++;
        tag.AddRange(U32(bAt)); tag.AddRange(U32(0)); tag.AddRange(U32(0)); tag.AddRange(U32(clutAt)); tag.AddRange(U32(aAt));
        for (int i = 0; i < 3; i++) tag.AddRange(identity);
        tag.AddRange(clut);
        while (tag.Count < aAt) tag.Add(0);
        for (int i = 0; i < 4; i++)
        {
            tag.AddRange(aCurve);
            while (tag.Count % 4 != 0) tag.Add(0);
        }

        return Profile("CMYK", "Lab ", "prtr", ("A2B0", tag.ToArray()));
    }

    // ---- Matrix and curves ----

    [Fact]
    public void An_srgb_matrix_profile_gives_back_srgb()
    {
        var p = IccProfile.Parse(MatrixRgb(RedD50, GreenD50, BlueD50, SrgbCurve()), 3)!;
        Near([255, 0, 0], Rgb(p, 1, 0, 0));
        Near([0, 255, 0], Rgb(p, 0, 1, 0));
        Near([0, 0, 255], Rgb(p, 0, 0, 1));
        Near([128, 128, 128], Rgb(p, 0.5, 0.5, 0.5));
        Near([255, 255, 255], Rgb(p, 1, 1, 1));
        Near([0, 0, 0], Rgb(p, 0, 0, 0));
    }

    [Fact]
    public void The_matrix_columns_decide_the_colour()
    {
        // Red and green primaries swapped: the first component now shows green.
        var p = IccProfile.Parse(MatrixRgb(GreenD50, RedD50, BlueD50, SrgbCurve()), 3)!;
        Near([0, 255, 0], Rgb(p, 1, 0, 0));
        Near([255, 0, 0], Rgb(p, 0, 1, 0));
    }

    [Fact]
    public void Curves_by_table_gamma_and_identity()
    {
        // Linear curves: 0.5 is half the light, which sRGB encodes as 188.
        Near([188, 188, 188], Rgb(IccProfile.Parse(MatrixRgb(RedD50, GreenD50, BlueD50, Curv()), 3)!, 0.5, 0.5, 0.5));
        Near([188, 188, 188], Rgb(IccProfile.Parse(MatrixRgb(RedD50, GreenD50, BlueD50, Curv(0, 65535)), 3)!, 0.5, 0.5, 0.5));
        // Gamma 2.2 against the sRGB curve: almost the same mid gray.
        Near([128, 128, 128], Rgb(IccProfile.Parse(MatrixRgb(RedD50, GreenD50, BlueD50, Gamma(2.2)), 3)!, 0.5, 0.5, 0.5), 2);
    }

    [Theory]
    [InlineData(0, new[] { 2.0 }, 0.25)]
    [InlineData(1, new[] { 1.0, 2.0, -0.5 }, 0.5)]           // (2x − 0.5), zero below x = 0.25
    [InlineData(2, new[] { 1.0, 2.0, -0.5, 0.1 }, 0.6)]
    [InlineData(3, new[] { 1.0, 1.0, 0.0, 0.5, 0.9 }, 0.25)]  // below d the line c·x
    [InlineData(4, new[] { 1.0, 1.0, 0.0, 0.5, 0.9, 0.2, 0.05 }, 0.3)]
    public void Parametric_curves_follow_the_five_functions(int function, double[] parameters, double expectedY)
    {
        var p = IccProfile.Parse(Profile("GRAY", "XYZ ", ("kTRC", Para(function, parameters))), 1)!;
        var rgb = new double[3];
        p.ToRgb([0.5], rgb);
        double linear = rgb[1] <= 0.04045 ? rgb[1] / 12.92 : Math.Pow((rgb[1] + 0.055) / 1.055, 2.4);
        Assert.Equal(expectedY, linear, 0.003);
    }

    [Fact]
    public void A_gray_profile_scales_the_white_point()
    {
        var xyz = IccProfile.Parse(Profile("GRAY", "XYZ ", ("kTRC", Curv())), 1)!;
        Near([188, 188, 188], Rgb(xyz, 0.5));
        Near([255, 255, 255], Rgb(xyz, 1));
        var lab = IccProfile.Parse(Profile("GRAY", "Lab ", ("kTRC", Curv())), 1)!;
        Near([188, 188, 188], Rgb(lab, 0.5));
    }

    // ---- Tables ----

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Lut8_and_lut16_interpolate_the_grid(bool wide)
    {
        var p = IccProfile.Parse(CmykLut(wide), 4)!;
        Near([255, 255, 255], Rgb(p, 0, 0, 0, 0));
        Near([0, 0, 0], Rgb(p, 0, 0, 0, 1));
        // Half K: L 50, a neutral gray of luminance 0.184, which sRGB encodes as 119.
        Near([119, 119, 119], Rgb(p, 0, 0, 0, 0.5));
        // The grid ignores M and Y, so they change nothing.
        Assert.Equal(Rgb(p, 0, 0, 0, 0.5), Rgb(p, 0, 1, 1, 0.5));
        // L 100, a −40, b −30 is beyond sRGB: green and blue clip at 255 and red drops.
        Near([97, 255, 255], Rgb(p, 1, 0, 0, 0), 2);
    }

    [Fact]
    public void Lut_atob_applies_the_a_curves_before_the_grid()
    {
        var p = IccProfile.Parse(CmykAtoB(), 4)!;
        Near([255, 255, 255], Rgb(p, 0, 0, 0, 0));
        // K 0.5 through gamma 2 is 0.25, so L is 75 and the gray is 184 (without the curve it would be 119).
        Near([184, 184, 184], Rgb(p, 0, 0, 0, 0.5));
        // L 100, a −40, b −30 is beyond sRGB: green and blue clip at 255 and red drops.
        Near([97, 255, 255], Rgb(p, 1, 0, 0, 0), 2);
    }

    [Fact]
    public void The_sampled_grid_stays_close_to_the_exact_chain()
    {
        // The gamma 2 of the A curves bends the chain more than real printing profiles do, which makes this a hard case.
        var rnd = new Random(7);
        var p = IccProfile.Parse(CmykAtoB(), 4)!;
        double[] grid = new double[3], exact = new double[3], c = new double[4];
        double worst = 0, sum = 0;
        const int samples = 5000;
        for (int n = 0; n < samples; n++)
        {
            for (int i = 0; i < 4; i++) c[i] = rnd.NextDouble();
            p.ToRgb(c, grid);
            p.ToRgbExact(c, exact);
            for (int i = 0; i < 3; i++)
            {
                double d = Math.Abs(grid[i] - exact[i]) * 255;
                worst = Math.Max(worst, d);
                sum += d;
            }
        }

        Assert.InRange(worst, 0, 3);
        Assert.InRange(sum / (3 * samples), 0, 0.3);
    }

    [Fact]
    public void Lut_atob_without_a_grid_uses_the_matrix()
    {
        // RGB to XYZ with only B curves, M curves and a matrix whose offsets make every colour the D50 white.
        byte[] identity = Curv();
        int bAt = 32, matrixAt = bAt + 3 * identity.Length, mAt = matrixAt + 48;
        var tag = new List<byte>(Ascii("mAB "));
        tag.AddRange(new byte[4]);
        tag.AddRange(new byte[] { 3, 3, 0, 0 });
        tag.AddRange(U32(bAt)); tag.AddRange(U32(matrixAt)); tag.AddRange(U32(mAt)); tag.AddRange(U32(0)); tag.AddRange(U32(0));
        for (int i = 0; i < 3; i++) tag.AddRange(identity);
        double scale = 32768.0 / 65535;
        foreach (double v in new[] { 0, 0, 0, 0, 0, 0, 0, 0, 0, 0.9642 * scale, 1.0 * scale, 0.8249 * scale }) tag.AddRange(S15(v));
        for (int i = 0; i < 3; i++) tag.AddRange(identity);

        var p = IccProfile.Parse(Profile("RGB ", "XYZ ", ("A2B0", tag.ToArray())), 3)!;
        Near([255, 255, 255], Rgb(p, 0, 0, 0));
    }

    [Fact]
    public void The_colorimetric_table_wins_over_the_perceptual_one()
    {
        var perceptual = CmykLut(true);
        var both = IccProfile.Parse(Profile("CMYK", "Lab ", "prtr",
            ("A2B0", Tag(perceptual, "A2B0")), ("A2B1", Tag(CmykAtoB(), "A2B0"))), 4)!;
        Near([184, 184, 184], Rgb(both, 0, 0, 0, 0.5));
    }

    /// <summary>The bytes of one tag of a profile built here.</summary>
    private static byte[] Tag(byte[] profile, string sig)
    {
        int count = (int)ReadU32(profile, 128);
        for (int i = 0; i < count; i++)
        {
            int at = 132 + 12 * i;
            if (System.Text.Encoding.ASCII.GetString(profile, at, 4) == sig)
                return profile.AsSpan((int)ReadU32(profile, at + 4), (int)ReadU32(profile, at + 8)).ToArray();
        }

        throw new InvalidOperationException(sig);
    }

    private static long ReadU32(byte[] b, int at) => (long)b[at] << 24 | (long)b[at + 1] << 16 | (long)b[at + 2] << 8 | b[at + 3];

    // ---- What cannot be used ----

    [Fact]
    public void Broken_or_unsuitable_profiles_are_refused()
    {
        var good = MatrixRgb(RedD50, GreenD50, BlueD50, SrgbCurve());
        Assert.NotNull(IccProfile.Parse(good, 3));
        Assert.Null(IccProfile.Parse(good, 4));                              // wrong number of components
        Assert.Null(IccProfile.Parse(good[..200], 3));                       // cut short
        Assert.Null(IccProfile.Parse([], 3));
        var noSignature = (byte[])good.Clone();
        noSignature[36] = (byte)'x';
        Assert.Null(IccProfile.Parse(noSignature, 3));
        Assert.Null(IccProfile.Parse(Profile("RGB ", "XYZ ", "link", ("A2B0", Tag(CmykLut(true), "A2B0"))), 3));
        Assert.Null(IccProfile.Parse(Profile("RGB ", "XYZ ", ("rXYZ", Xyz(RedD50))), 3));   // tags missing
        Assert.Null(IccProfile.Parse(Profile("Lab ", "XYZ ", ("A2B0", Tag(CmykLut(true), "A2B0"))), 3));
        Assert.Null(IccProfile.Parse(Profile("GRAY", "XYZ ", ("kTRC", Para(7, 1.0))), 1)); // unknown function
        Assert.Null(IccProfile.Parse(Profile("GRAY", "XYZ ", ("kTRC", [.. Ascii("curv"), 0, 0, 0, 0, .. U32(1000)])), 1));
    }

    [Fact]
    public void A_huge_grid_is_refused_without_reading_it()
    {
        var lut = Tag(CmykLut(true), "A2B0");
        lut[10] = 255; // 255^4 points
        Assert.Null(IccProfile.Parse(Profile("CMYK", "Lab ", ("A2B0", lut)), 4));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_table_that_cannot_be_used_leaves_the_matrix(bool broken)
    {
        // A CMYK table in an RGB profile, or an RGB table cut short: either way the swapped matrix decides.
        var table = Tag(CmykLut(true), "A2B0");
        if (broken)
        {
            table[8] = 3;
            table = table[..60];
        }

        var p = IccProfile.Parse(Profile("RGB ", "XYZ ", ("A2B0", table),
            ("rXYZ", Xyz(GreenD50)), ("gXYZ", Xyz(RedD50)), ("bXYZ", Xyz(BlueD50)),
            ("rTRC", SrgbCurve()), ("gTRC", SrgbCurve()), ("bTRC", SrgbCurve())), 3)!;
        Near([0, 255, 0], Rgb(p, 1, 0, 0));
    }

    // ---- Through the PDF colour space ----

    [Fact]
    public void IccBased_space_uses_the_profile_and_falls_back_to_the_alternate()
    {
        var r = new FakeResolver();
        var f = new GraphicsFactory();
        var swapped = MatrixRgb(GreenD50, RedD50, BlueD50, SrgbCurve());
        var space = (IccBasedSpace)f.CreateColorSpace(A(N("ICCBased"), Stream(D(("N", I(3))), swapped)), r);
        Assert.True(space.UsesProfile);
        Near([0, 255, 0], Rgb(space, 1, 0, 0));

        var junk = (IccBasedSpace)f.CreateColorSpace(A(N("ICCBased"), Stream(D(("N", I(3))), [1, 2, 3])), r);
        Assert.False(junk.UsesProfile);
        Near([255, 0, 0], Rgb(junk, 1, 0, 0));

        // A profile for another number of components is ignored.
        var wrong = (IccBasedSpace)f.CreateColorSpace(A(N("ICCBased"), Stream(D(("N", I(4))), swapped)), r);
        Assert.False(wrong.UsesProfile);
    }

    [Fact]
    public void IccBased_range_clamps_before_the_profile()
    {
        var r = new FakeResolver();
        var space = new GraphicsFactory().CreateColorSpace(
            A(N("ICCBased"), Stream(D(("N", I(1)), ("Range", A(R(0), R(0.5)))), Profile("GRAY", "XYZ ", ("kTRC", Curv())))), r);
        Near([188, 188, 188], Rgb(space, 0.9));
    }

    [Fact]
    public void One_profile_stream_shared_by_two_spaces()
    {
        var r = new FakeResolver();
        var f = new GraphicsFactory();
        var stream = Stream(D(("N", I(3))), MatrixRgb(GreenD50, RedD50, BlueD50, SrgbCurve()));
        var first = f.CreateColorSpace(A(N("ICCBased"), stream), r);
        var second = f.CreateColorSpace(A(N("ICCBased"), stream), r);
        Assert.NotSame(first, second);
        Near(Rgb(first, 1, 0, 0), Rgb(second, 1, 0, 0), 0);
    }

    // ---- Black point compensation ----

    [Fact]
    public void Black_point_compensation_takes_a_gray_black_to_black()
    {
        // Black ink alone at L = 20 is a dark gray: Y = 0.0298, about 48 in sRGB.
        var plain = IccProfile.Parse(CmykLut(true, 20), 4)!;
        Near([48, 48, 48], Rgb(plain, 0, 0, 0, 1), 2);

        var compensated = plain.WithBlackPointCompensation();
        Assert.NotSame(plain, compensated);
        Assert.Same(compensated, plain.WithBlackPointCompensation());
        Assert.Same(compensated, compensated.WithBlackPointCompensation());
        Near([0, 0, 0], Rgb(compensated, 0, 0, 0, 1));
        Near([255, 255, 255], Rgb(compensated, 0, 0, 0, 0));

        // In between, the tones get darker but keep their order.
        int half = Rgb(plain, 0, 0, 0, 0.5)[0], halfCompensated = Rgb(compensated, 0, 0, 0, 0.5)[0];
        Assert.InRange(halfCompensated, 0, half - 5);
        Assert.True(halfCompensated > 0);
        var exact = new double[3];
        compensated.ToRgbExact([0, 0, 0, 1], exact);
        Assert.All(exact, v => Assert.True(v < 0.01));
    }

    [Fact]
    public void Black_point_compensation_leaves_a_true_black_alone()
    {
        var srgb = IccProfile.Parse(MatrixRgb(RedD50, GreenD50, BlueD50, SrgbCurve()), 3)!;
        Assert.Same(srgb, srgb.WithBlackPointCompensation());
        var cmyk = IccProfile.Parse(CmykLut(true), 4)!;
        Assert.Same(cmyk, cmyk.WithBlackPointCompensation());
    }

    [Fact]
    public void The_factory_applies_black_point_compensation_only_when_asked()
    {
        var r = new FakeResolver();
        var stream = Stream(D(("N", I(4))), CmykLut(true, 20));
        var plain = new GraphicsFactory().CreateColorSpace(A(N("ICCBased"), stream), r);
        var compensated = new GraphicsFactory { BlackPointCompensation = true }.CreateColorSpace(A(N("ICCBased"), stream), r);
        Assert.True(Rgb(plain, 0, 0, 0, 1)[0] > 40);
        Near([0, 0, 0], Rgb(compensated, 0, 0, 0, 1), 2);
    }
}
