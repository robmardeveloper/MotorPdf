using MotorPdf.Graphics.Color;

namespace MotorPdf.Graphics.Tests;

/// <summary>The tables that take an image through its profile to the inks of a CMYK group.</summary>
public partial class IccProfileTests
{
    [Fact]
    public void The_cache_of_ink_tables_never_holds_more_than_its_cap()
    {
        // A hostile file can name many profiles. Each pair of profiles makes one table, and past the cap the oldest
        // is dropped, so the cache stays the same size however many pairs come.
        var press = Parsed(Press());
        double[] range = [0, 1, 0, 1, 0, 1, 0, 1];
        var tables = new List<float[]>();
        for (int i = 0; i < 3 * PressInks.Tables.Max; i++)
        {
            var table = new float[1];
            tables.Add(PressInks.Tables.Get(Parsed(Press()), press, range, () => table));
            Assert.True(PressInks.Tables.Count <= PressInks.Tables.Max, $"{PressInks.Tables.Count} tables");
        }

        // The same pair asked again finds its table without making it anew.
        var source = Parsed(Press());
        var first = PressInks.Tables.Get(source, press, range, () => new float[1]);
        Assert.Same(first, PressInks.Tables.Get(source, press, range, () => new float[1]));
    }
}
