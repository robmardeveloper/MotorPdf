using MotorPdf.Graphics.Color;

namespace MotorPdf.Graphics.Tests;

/// <summary>BToA tables: from the connection space back to the inks of an output profile.</summary>
public partial class IccProfileTests
{
    private static readonly double[] D50White = [0.9642, 1.0, 0.8249];

    /// <summary>XYZ under D50 of the gray with lightness <paramref name="l"/> (a and b zero).</summary>
    private static double[] GrayXyz(double l)
    {
        double fy = (l + 16) / 116, t = fy > 6.0 / 29 ? fy * fy * fy : 3 * (6.0 / 29) * (6.0 / 29) * (fy - 4.0 / 29);
        return [D50White[0] * t, D50White[1] * t, D50White[2] * t];
    }

    /// <summary>
    /// lut8 or lut16 BToA with a 2-point grid that passes its three encoded inputs to C, M and Y and gives K =
    /// <paramref name="black"/>, so each ink reads back the encoding of the PCS.
    /// </summary>
    private static byte[] InverseLegacy(bool wide, double black = 0.5, int outputs = 4)
    {
        var lut = new List<byte>(Ascii(wide ? "mft2" : "mft1"));
        lut.AddRange(new byte[4]);
        lut.AddRange(new byte[] { 3, (byte)outputs, 2, 0 });
        foreach (double v in new double[] { 1, 0, 0, 0, 1, 0, 0, 0, 1 }) lut.AddRange(S15(v));
        if (wide) { lut.AddRange(U16(2)); lut.AddRange(U16(2)); }

        void Value(double v)
        {
            if (wide) lut.AddRange(U16((int)Math.Round(v * 65535)));
            else lut.Add((byte)Math.Round(v * 255));
        }

        void Identity()
        {
            int entries = wide ? 2 : 256;
            for (int i = 0; i < entries; i++) Value(i / (entries - 1.0));
        }

        for (int i = 0; i < 3; i++) Identity();
        for (int a = 0; a < 2; a++)
        for (int b = 0; b < 2; b++)
        for (int c = 0; c < 2; c++)
        {
            double[] grid = [a, b, c, black];
            for (int o = 0; o < outputs; o++) Value(grid[o]);
        }

        for (int i = 0; i < outputs; i++) Identity();
        return lut.ToArray();
    }

    /// <summary>lutBtoAType with identity B and A curves and the same 2-point grid as <see cref="InverseLegacy"/>.</summary>
    private static byte[] InverseBtoA(double black = 0.5)
    {
        var clut = new List<byte>(new byte[] { 2, 2, 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 2, 0, 0, 0 });
        for (int a = 0; a < 2; a++)
        for (int b = 0; b < 2; b++)
        for (int c = 0; c < 2; c++)
            foreach (double v in new double[] { a, b, c, black }) clut.AddRange(U16((int)Math.Round(v * 65535)));

        byte[] identity = Curv();
        var tag = new List<byte>(Ascii("mBA "));
        tag.AddRange(new byte[4]);
        tag.AddRange(new byte[] { 3, 4, 0, 0 });
        int bAt = 32, clutAt = bAt + 3 * identity.Length, aAt = clutAt + clut.Count;
        tag.AddRange(U32(bAt)); tag.AddRange(U32(0)); tag.AddRange(U32(0)); tag.AddRange(U32(clutAt)); tag.AddRange(U32(aAt));
        for (int i = 0; i < 3; i++) tag.AddRange(identity);
        tag.AddRange(clut);
        for (int i = 0; i < 4; i++) tag.AddRange(identity);
        return tag.ToArray();
    }

    private static IccProfile Press(string pcs, params (string Sig, byte[] Data)[] inverse) =>
        IccProfile.Parse(Profile("CMYK", pcs, "prtr", [("A2B0", Tag(CmykLut(true), "A2B0")), .. inverse]), 4)!;

    private static double[] Inks(IccProfile profile, double[] xyz)
    {
        var cmyk = new double[4];
        Assert.True(profile.FromXyz(xyz, cmyk));
        return cmyk;
    }

    private static void Close(double[] expected, double[] actual)
    {
        for (int i = 0; i < expected.Length; i++)
            Assert.True(Math.Abs(expected[i] - actual[i]) < 1e-4,
                $"expected {string.Join(",", expected)}, got {string.Join(",", actual)}");
    }

    [Fact]
    public void Lut16_reads_lab_with_the_version_2_encoding()
    {
        // Version 2 16-bit Lab: L 100 at 0xFF00 and a, b 0 at 0x8000, so L 50 is 0x7F80 of 0xFFFF.
        var inks = Inks(Press("Lab ", ("B2A1", InverseLegacy(wide: true))), GrayXyz(50));
        Close([0x7F80 / 65535.0, 0x8000 / 65535.0, 0x8000 / 65535.0, 0.5], inks);
    }

    [Fact]
    public void LutBtoA_and_lut8_read_lab_with_the_version_4_encoding()
    {
        // Version 4: L 0..100 and a, b −128..127 over 0..1, so L 50 is 0.5 and a 0 is 128/255.
        double[] expected = [0.5, 128 / 255.0, 128 / 255.0, 0.5];
        Close(expected, Inks(Press("Lab ", ("B2A1", InverseBtoA())), GrayXyz(50)));
        var lut8 = Inks(Press("Lab ", ("B2A1", InverseLegacy(wide: false))), GrayXyz(50));
        for (int i = 0; i < 4; i++) Assert.True(Math.Abs(expected[i] - lut8[i]) < 1 / 255.0, $"ink {i}: {lut8[i]}");
    }

    [Fact]
    public void An_xyz_connection_space_is_read_as_1_15_numbers()
    {
        // XYZ in a lut: 1.0 at 0x8000 of 0xFFFF, so each value comes out at about half.
        double[] xyz = [0.5, 0.25, 0.125];
        double half = 32768 / 65535.0;
        Close([0.5 * half, 0.25 * half, 0.125 * half, 0.5], Inks(Press("XYZ ", ("B2A1", InverseLegacy(wide: true))), xyz));
        Close([0.5 * half, 0.25 * half, 0.125 * half, 0.25], Inks(Press("XYZ ", ("B2A0", InverseBtoA(0.25))), xyz));
    }

    [Fact]
    public void Each_intent_uses_its_own_inverse_and_falls_back_to_B2A0()
    {
        var both = Press("Lab ", ("B2A0", InverseLegacy(true, black: 0.25)), ("B2A1", InverseLegacy(true, black: 0.75)));
        var gray = GrayXyz(50);
        Assert.Equal(0.75, Inks(both, gray)[3], 4);
        Assert.Equal(0.25, Inks(both.ForIntent(RenderingIntent.Perceptual), gray)[3], 4);
        Assert.Equal(0.25, Inks(both.ForIntent(RenderingIntent.Saturation), gray)[3], 4);
        Assert.Equal(0.75, Inks(both.ForIntent(RenderingIntent.Perceptual).ForIntent(RenderingIntent.RelativeColorimetric), gray)[3], 4);

        var onlyPerceptual = Press("Lab ", ("B2A0", InverseLegacy(true, black: 0.25)));
        Assert.Equal(0.25, Inks(onlyPerceptual, gray)[3], 4);

        // A table that does not give four inks is passed over for B2A0.
        var broken = Press("Lab ", ("B2A0", InverseLegacy(true, black: 0.25)), ("B2A1", InverseLegacy(true, outputs: 3)));
        Assert.Equal(0.25, Inks(broken, gray)[3], 4);
    }

    [Fact]
    public void Without_a_BToA_table_there_is_no_inverse()
    {
        var plain = Press("Lab ");
        Assert.False(plain.HasInverse);
        var cmyk = new double[] { 9, 9, 9, 9 };
        Assert.False(plain.FromXyz(GrayXyz(50), cmyk));
        Assert.Equal([9.0, 9, 9, 9], cmyk);
        Assert.False(Press("Lab ", ("B2A1", InverseLegacy(true, outputs: 3))).HasInverse);
    }

    [Fact]
    public void Srgb_white_and_black_go_to_D50_white_and_zero()
    {
        var xyz = new double[3];
        IccProfile.SrgbToXyz(1, 1, 1, xyz);
        Close(D50White, xyz);
        IccProfile.SrgbToXyz(0, 0, 0, xyz);
        Close([0, 0, 0], xyz);
    }
}
