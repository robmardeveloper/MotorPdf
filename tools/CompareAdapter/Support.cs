using System.Text;
using System.Text.Json.Serialization;

namespace MotorPdf.CompareAdapter;

/// <summary>Source-generated JSON, so the adapter stays trimming and NativeAOT friendly.</summary>
[JsonSerializable(typeof(string))]
internal sealed partial class AdapterJson : JsonSerializerContext;

internal static class Ppm
{
    /// <summary>Binary PPM (P6), RGB, with any transparency composited over white.</summary>
    public static void Write(string path, int width, int height, byte[] rgba)
    {
        var rgb = new byte[width * height * 3];
        for (int i = 0, j = 0; i + 3 < rgba.Length && j + 2 < rgb.Length; i += 4, j += 3)
        {
            int alpha = rgba[i + 3];
            for (int c = 0; c < 3; c++) rgb[j + c] = (byte)((rgba[i + c] * alpha + 255 * (255 - alpha) + 127) / 255);
        }
        using var f = File.Create(path);
        f.Write(Encoding.ASCII.GetBytes($"P6\n{width} {height}\n255\n"));
        f.Write(rgb);
    }
}
