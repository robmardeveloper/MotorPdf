using MotorPdf.Graphics.Color;

namespace MotorPdf.Graphics.Tests;

/// <summary>Rendering intents (8.6.5.8) choosing the table of an ICC profile.</summary>
public partial class IccProfileTests
{
    // Three tables that give three different grays for K = 0.5.
    private static byte[] PerceptualTable => Tag(CmykLut(true), "A2B0");
    private static byte[] ColorimetricTable => Tag(CmykAtoB(), "A2B0");
    private static byte[] SaturationTable => Tag(CmykLut(false, 80), "A2B0");

    private static IccProfile Only(byte[] table) => IccProfile.Parse(Profile("CMYK", "Lab ", "prtr", ("A2B0", table)), 4)!;

    private static readonly double[] HalfBlack = [0, 0, 0, 0.5];

    [Fact]
    public void Each_intent_uses_its_own_table()
    {
        var all = IccProfile.Parse(Profile("CMYK", "Lab ", "prtr",
            ("A2B0", PerceptualTable), ("A2B1", ColorimetricTable), ("A2B2", SaturationTable)), 4)!;
        int[] perceptual = Rgb(Only(PerceptualTable), HalfBlack), colorimetric = Rgb(Only(ColorimetricTable), HalfBlack),
            saturation = Rgb(Only(SaturationTable), HalfBlack);
        Assert.NotEqual(perceptual, colorimetric);
        Assert.NotEqual(saturation, colorimetric);

        Assert.Equal(RenderingIntent.RelativeColorimetric, all.Intent);
        Assert.Equal(colorimetric, Rgb(all, HalfBlack));
        Assert.Equal(perceptual, Rgb(all.ForIntent(RenderingIntent.Perceptual), HalfBlack));
        Assert.Equal(saturation, Rgb(all.ForIntent(RenderingIntent.Saturation), HalfBlack));
        Assert.Equal(colorimetric, Rgb(all.ForIntent(RenderingIntent.AbsoluteColorimetric), HalfBlack));
        Assert.Same(all, all.ForIntent(RenderingIntent.RelativeColorimetric));
        Assert.Same(all.ForIntent(RenderingIntent.Saturation), all.ForIntent(RenderingIntent.Saturation));
        Assert.Same(all, all.ForIntent(RenderingIntent.Saturation).ForIntent(RenderingIntent.RelativeColorimetric));
    }

    [Fact]
    public void A_missing_table_falls_back_to_the_perceptual_one()
    {
        var two = IccProfile.Parse(Profile("CMYK", "Lab ", "prtr", ("A2B0", PerceptualTable), ("A2B1", ColorimetricTable)), 4)!;
        Assert.Equal(Rgb(Only(PerceptualTable), HalfBlack), Rgb(two.ForIntent(RenderingIntent.Saturation), HalfBlack));

        // Only a perceptual table: every intent uses it, and no second profile is made.
        var one = Only(PerceptualTable);
        Assert.Same(one, one.ForIntent(RenderingIntent.Saturation));
        Assert.Same(one, one.ForIntent(RenderingIntent.Perceptual));
    }

    [Fact]
    public void Absolute_colorimetric_keeps_the_colour_of_the_paper()
    {
        // The media is a little darker than the reference white: 90 % of D50.
        double[] paper = [0.9642 * 0.9, 0.9, 0.8249 * 0.9];
        var data = Profile("RGB ", "XYZ ", ("rXYZ", Xyz(RedD50)), ("gXYZ", Xyz(GreenD50)), ("bXYZ", Xyz(BlueD50)),
            ("rTRC", SrgbCurve()), ("gTRC", SrgbCurve()), ("bTRC", SrgbCurve()), ("wtpt", Xyz(paper)));
        var p = IccProfile.Parse(data, 3)!;
        Near([255, 255, 255], Rgb(p, 1, 1, 1));
        // Linear 0.9 is 243 once encoded as sRGB.
        Near([243, 243, 243], Rgb(p.ForIntent(RenderingIntent.AbsoluteColorimetric), 1, 1, 1));
        Near([0, 0, 0], Rgb(p.ForIntent(RenderingIntent.AbsoluteColorimetric), 0, 0, 0));

        // With the media white at D50, or without wtpt, absolute is the same as relative.
        var plain = IccProfile.Parse(MatrixRgb(RedD50, GreenD50, BlueD50, SrgbCurve()), 3)!;
        Assert.Same(plain, plain.ForIntent(RenderingIntent.AbsoluteColorimetric));
    }

    [Fact]
    public void Spaces_built_on_a_profile_convert_with_the_intent()
    {
        var data = Profile("CMYK", "Lab ", "prtr", ("A2B0", PerceptualTable), ("A2B1", ColorimetricTable));
        var icc = new IccBasedSpace(DeviceCmyk.Instance, [0, 1, 0, 1, 0, 1, 0, 1], IccProfile.Parse(data, 4));
        var perceptual = icc.ForIntent(RenderingIntent.Perceptual);
        Assert.NotSame(icc, perceptual);
        Assert.Same(perceptual, icc.ForIntent(RenderingIntent.Perceptual));
        Assert.Same(icc, icc.ForIntent(RenderingIntent.RelativeColorimetric));
        int[] expected = Rgb(Only(PerceptualTable), HalfBlack);
        Assert.Equal(expected, Rgb(perceptual, HalfBlack));

        // An Indexed palette, a Separation and a Pattern on top of it follow.
        var indexed = new IndexedSpace(icc, 0, [0, 0, 0, 128]);
        Assert.Equal(Rgb(new IndexedSpace(perceptual, 0, [0, 0, 0, 128]), 0), Rgb(indexed.ForIntent(RenderingIntent.Perceptual), 0));
        Assert.NotEqual(Rgb(indexed, 0), Rgb(indexed.ForIntent(RenderingIntent.Perceptual), 0));
        var ink = new InkSpace("Separation", 1, icc, new BlackTint(), ["Spot"]);
        Assert.Equal(expected, Rgb(ink.ForIntent(RenderingIntent.Perceptual), 0.5));
        var pattern = new PatternSpace(icc);
        Assert.Same(perceptual, pattern.ForIntent(RenderingIntent.Perceptual).BaseSpace);

        // Device spaces and spaces without a usable profile have no tables to choose from.
        Assert.Same(DeviceCmyk.Instance, DeviceCmyk.Instance.ForIntent(RenderingIntent.Perceptual));
        var noProfile = new IccBasedSpace(DeviceCmyk.Instance, [0, 1, 0, 1, 0, 1, 0, 1]);
        Assert.Same(noProfile, noProfile.ForIntent(RenderingIntent.Saturation));
        var bare = new InkSpace("Separation", 1, null, null, ["Spot"]);
        Assert.Same(bare, bare.ForIntent(RenderingIntent.Perceptual));
    }

    [Fact]
    public void Black_point_compensation_follows_the_space_to_every_intent()
    {
        // The perceptual table has a dark gray for black (L = 20), the colorimetric one a true black.
        var data = Profile("CMYK", "Lab ", "prtr", ("A2B0", Tag(CmykLut(true, 20), "A2B0")), ("A2B1", ColorimetricTable));
        var icc = new IccBasedSpace(DeviceCmyk.Instance, [0, 1, 0, 1, 0, 1, 0, 1], IccProfile.Parse(data, 4), blackPoint: true);
        Near([0, 0, 0], Rgb(icc.ForIntent(RenderingIntent.Perceptual), 0, 0, 0, 1));
        var without = new IccBasedSpace(DeviceCmyk.Instance, [0, 1, 0, 1, 0, 1, 0, 1], IccProfile.Parse(data, 4));
        Assert.True(Rgb(without.ForIntent(RenderingIntent.Perceptual), 0, 0, 0, 1)[0] > 20);
    }

    /// <summary>Tint t to CMYK (0, 0, 0, t).</summary>
    private sealed class BlackTint : IPdfFunction
    {
        public int Inputs => 1;
        public int Outputs => 4;
        public void Evaluate(ReadOnlySpan<double> input, Span<double> output)
        {
            output[..3].Clear();
            output[3] = input[0];
        }
    }
}
