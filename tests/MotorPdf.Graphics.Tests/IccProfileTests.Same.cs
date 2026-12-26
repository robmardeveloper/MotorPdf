using MotorPdf.Graphics.Color;

namespace MotorPdf.Graphics.Tests;

public partial class IccProfileTests
{
    private static byte[] Press(int blackL = 0) => CmykLut(wide: true, blackL);

    private static IccProfile Parsed(byte[] data) => IccProfile.Parse(data, 4)!;

    [Fact]
    public void Two_streams_with_the_same_bytes_are_the_same_profile() =>
        Assert.True(Parsed(Press()).SameProfileAs(Parsed(Press())));

    [Fact]
    public void Profiles_with_different_bytes_and_no_ID_are_different() =>
        Assert.False(Parsed(Press()).SameProfileAs(Parsed(Press(blackL: 20))));

    [Fact]
    public void The_profile_ID_of_the_header_decides_when_it_is_set()
    {
        static byte[] WithId(byte[] data, byte id)
        {
            data[84] = id;
            return data;
        }

        // Different tables with the same ID count as the same profile, the same tables with different IDs do not.
        Assert.True(Parsed(WithId(Press(), 7)).SameProfileAs(Parsed(WithId(Press(blackL: 20), 7))));
        Assert.False(Parsed(WithId(Press(), 7)).SameProfileAs(Parsed(WithId(Press(), 8))));
    }

    [Fact]
    public void Intent_variants_of_one_profile_are_the_same_profile()
    {
        var data = Press();
        var perceptual = IccProfile.Parse(data, 4, RenderingIntent.Perceptual)!;
        Assert.True(perceptual.SameProfileAs(IccProfile.Parse(data, 4)!));
    }
}
