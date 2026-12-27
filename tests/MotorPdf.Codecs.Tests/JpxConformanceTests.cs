using System.Globalization;
using System.Text;
using MotorPdf.Codecs.Images.Jpx;

namespace MotorPdf.Codecs.Tests;

/// <summary>
/// The JPEG 2000 decoder against the conformance files of ISO/IEC 15444-4 (Rec. ITU-T T.803), measured the way that
/// standard measures it (B.2.4): each decoded component against its reference image, by the largest difference
/// (peak error) and the mean squared error, within the bounds the standard sets for each file. They cover what
/// Pillow cannot write: code-block styles, SOP and EPH markers, progression changes (POC), regions of interest,
/// packed packet headers (PPM and PPT), subsampled components, signed, 4-bit and 12-bit samples.
/// The files are not in the repository (their licence asks for that): tools/fixtures/jpx_conformance.py downloads
/// them into the folder named by MOTORPDF_JPX_CONFORMANCE. Without it these tests are skipped.
/// </summary>
public class JpxConformanceTests
{
    private const string Variable = "MOTORPDF_JPX_CONFORMANCE";

    private static string Folder()
    {
        string? folder = Environment.GetEnvironmentVariable(Variable);
        if (string.IsNullOrEmpty(folder) || !File.Exists(Path.Combine(folder, "COPYRIGHT")))
            Assert.Skip($"Skipped: the JPEG 2000 conformance files are not there. Set {Variable} to a folder and run "
                + "python -I tools/fixtures/jpx_conformance.py FOLDER to download them.");
        return folder;
    }

    /// <summary>Reads a PGX reference image: "PG ML [+|-]depth width height", then big-endian samples (B.2.6).</summary>
    private static (int Width, int Height, int[] Samples) ReadPgx(string path)
    {
        byte[] data = File.ReadAllBytes(path);
        int eol = Array.IndexOf(data, (byte)'\n');
        string[] parts = Encoding.ASCII.GetString(data, 0, eol).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        bool bigEndian = parts[1] == "ML";
        int next = 2;
        bool signed = false;
        if (parts[next] is "+" or "-") signed = parts[next++] == "-";
        else if (parts[next][0] is '+' or '-') { signed = parts[next][0] == '-'; parts[next] = parts[next][1..]; }
        int depth = int.Parse(parts[next], CultureInfo.InvariantCulture);
        int width = int.Parse(parts[next + 1], CultureInfo.InvariantCulture);
        int height = int.Parse(parts[next + 2], CultureInfo.InvariantCulture);
        int bytes = depth <= 8 ? 1 : 2, start = eol + 1;
        var samples = new int[width * height];
        for (int i = 0; i < samples.Length; i++)
        {
            int p = start + i * bytes;
            int v = bytes == 1 ? data[p] : bigEndian ? data[p] << 8 | data[p + 1] : data[p + 1] << 8 | data[p];
            if (signed && v >= 1 << (bytes * 8 - 1)) v -= 1 << (bytes * 8);
            samples[i] = v;
        }
        return (width, height, samples);
    }

    [Theory]
    // Bounds "peak:MSE" for each component with a reference image, from ISO/IEC 15444-4:2024 (Rec. ITU-T T.803
    // 02/2024), Table C.6 (class 1, profile 0) and Table C.7 (class 1, profile 1). "r1" before the bounds is the
    // table's resolution reduction: decode with that many wavelet levels left undone.
    [InlineData("p0_01", "0:0")]
    [InlineData("p0_02", "0:0")]
    [InlineData("p0_03", "0:0")]
    [InlineData("p0_04", "5:0.776 4:0.626 6:1.070")]
    [InlineData("p0_05", "2:0.319 2:0.323 2:0.317 0:0")]
    [InlineData("p0_06", "635:11287 403:6124 378:3968 0:0")]
    [InlineData("p0_07", "0:0 0:0 0:0")]
    [InlineData("p0_08", "r1 0:0 0:0 0:0")]
    [InlineData("p0_09", "0:0")]
    [InlineData("p0_10", "0:0 0:0 0:0")]
    [InlineData("p0_11", "0:0")]
    [InlineData("p0_12", "0:0")]
    [InlineData("p0_13", "0:0 0:0 0:0 0:0")]
    [InlineData("p0_14", "0:0 0:0 0:0")]
    [InlineData("p0_15", "0:0")]
    [InlineData("p0_16", "0:0")]
    [InlineData("p1_01", "0:0")]
    [InlineData("p1_02", "5:0.765 4:0.616 6:1.051")]
    [InlineData("p1_03", "2:0.311 2:0.280 1:0.267 0:0")]
    [InlineData("p1_04", "624:3080")]
    [InlineData("p1_05", "40:8.458 40:9.716 40:10.154")]
    [InlineData("p1_06", "2:0.600 2:0.600 2:0.600")]
    [InlineData("p1_07", "0:0 0:0")]
    public void Conformance_codestreams_are_within_the_bounds_of_iso_15444_4(string name, string bounds)
    {
        string folder = Folder();
        string[] limits = bounds.Split(' ');
        int reduce = 0;
        if (limits[0].StartsWith('r'))
        {
            reduce = int.Parse(limits[0][1..], CultureInfo.InvariantCulture);
            limits = limits[1..];
        }
        var components = JpxCodec.DecodeComponents(File.ReadAllBytes(Path.Combine(folder, name + ".j2k")), DecodeLimits.Default, reduce);
        var report = new StringBuilder();
        bool ok = true;
        for (int c = 0; c < limits.Length; c++)
        {
            int peakBound = int.Parse(limits[c].Split(':')[0], CultureInfo.InvariantCulture);
            double mseBound = double.Parse(limits[c].Split(':')[1], CultureInfo.InvariantCulture);
            var reference = ReadPgx(Path.Combine(folder, $"c1{name}_{c}.pgx"));
            var ours = components[c];
            Assert.Equal((reference.Width, reference.Height), (ours.Width, ours.Height));

            long peak = 0;
            double squares = 0;
            for (int i = 0; i < reference.Samples.Length; i++)
            {
                long d = Math.Abs((long)reference.Samples[i] - ours.Samples[i]);
                peak = Math.Max(peak, d);
                squares += (double)d * d;
            }
            double mse = squares / reference.Samples.Length;
            bool within = peak <= peakBound && mse <= mseBound;
            ok &= within;
            report.Append(CultureInfo.InvariantCulture,
                $" component {c}: peak {peak} (bound {peakBound}), MSE {mse:0.###} (bound {mseBound}){(within ? "" : " OVER")}.");
        }
        TestContext.Current.TestOutputHelper?.WriteLine(name + ":" + report);
        Assert.True(ok, name + ":" + report);
    }

    /// <summary>Reads a binary PPM (P6, 8 bits): the reference OpenJPEG gives for the two subsampling files.</summary>
    private static (int Width, int Height, byte[] Samples) ReadPpm(string path)
    {
        byte[] data = File.ReadAllBytes(path);
        int p = 0;
        string Token()
        {
            while (char.IsWhiteSpace((char)data[p])) p++;
            int start = p;
            while (!char.IsWhiteSpace((char)data[p])) p++;
            return Encoding.ASCII.GetString(data, start, p - start);
        }
        Assert.Equal("P6", Token());
        int width = int.Parse(Token(), CultureInfo.InvariantCulture), height = int.Parse(Token(), CultureInfo.InvariantCulture);
        Assert.Equal("255", Token());
        return (width, height, data[(p + 1)..]);
    }

    private static (long Peak, double Mse) Errors(ReadOnlySpan<byte> reference, Func<int, int> ours)
    {
        long peak = 0;
        double squares = 0;
        for (int i = 0; i < reference.Length; i++)
        {
            long d = Math.Abs(reference[i] - ours(i));
            peak = Math.Max(peak, d);
            squares += (double)d * d;
        }
        return (peak, squares / reference.Length);
    }

    // The two subsampling files are not in ISO/IEC 15444-4: their reference is what OpenJPEG decodes, and the bounds
    // here are ours, not the standard's.

    [Fact]
    public void Rgb_with_every_component_at_half_size_matches_openjpeg()
    {
        // All three components are 640x512 on a 1280x1024 grid: OpenJPEG writes them at their own size.
        string folder = Folder();
        var components = JpxCodec.DecodeComponents(File.ReadAllBytes(Path.Combine(folder, "subsampling_2.jp2")), DecodeLimits.Default);
        var reference = ReadPpm(Path.Combine(folder, "subsampling_2.ppm"));
        Assert.All(components, c => Assert.Equal((reference.Width, reference.Height), (c.Width, c.Height)));
        var (peak, mse) = Errors(reference.Samples, i => components[i % 3].Samples[i / 3]);
        Assert.True(peak <= 1 && mse < 0.001, $"peak {peak}, MSE {mse:0.#####}");
    }

    [Fact]
    public void Sycc_with_chroma_at_half_size_matches_openjpeg_up_to_rounding()
    {
        // sYCC with Cb and Cr at half size in both directions, turned into RGB. OpenJPEG truncates the products of
        // the conversion where the decoder rounds them, and fills the missing chroma its own way: they differ by up
        // to 3 steps, as much as Pillow differs from OpenJPEG on the same file.
        string folder = Folder();
        var image = new JpxCodec().Decode(File.ReadAllBytes(Path.Combine(folder, "subsampling_1.jp2")), null,
            PdfDictionary.Empty, new TestResolver());
        var reference = ReadPpm(Path.Combine(folder, "subsampling_1.ppm"));
        Assert.Equal((reference.Width, reference.Height, 3, 8, ImageColorHint.Rgb),
            (image.Width, image.Height, image.Components, image.BitsPerComponent, image.ColorHint));
        var (peak, mse) = Errors(reference.Samples, i => image.Samples[i]);
        Assert.True(peak <= 3 && mse < 1.0, $"peak {peak}, MSE {mse:0.###}");
    }
}
