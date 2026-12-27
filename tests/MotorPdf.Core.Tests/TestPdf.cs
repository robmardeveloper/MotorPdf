using System.IO.Compression;
using System.Text;

namespace MotorPdf.Core.Tests;

/// <summary>
/// Builds small PDFs for tests. Objects are written in order and their offsets recorded,
/// so the xref can be written right, or wrong on purpose.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "A MemoryStream holds no unmanaged resource")]
internal sealed class TestPdf
{
    private readonly MemoryStream _out = new();
    public Dictionary<int, long> Offsets { get; } = [];

    public TestPdf(string header = "%PDF-1.7\n%âãÏÓ\n") => Raw(header);

    public long Position => _out.Position;

    public TestPdf Raw(string text) { var b = Encoding.Latin1.GetBytes(text); _out.Write(b); return this; }

    public TestPdf Raw(byte[] bytes) { _out.Write(bytes); return this; }

    public TestPdf Object(int number, string body)
    {
        Offsets[number] = _out.Position;
        return Raw($"{number} 0 obj\n{body}\nendobj\n");
    }

    public TestPdf Stream(int number, string dictionary, byte[] data)
    {
        Offsets[number] = _out.Position;
        Raw($"{number} 0 obj\n{dictionary}\nstream\n");
        Raw(data);
        return Raw("\nendstream\nendobj\n");
    }

    /// <summary>Classic xref for objects 0..max, then trailer and startxref. Returns the xref offset.</summary>
    public long ClassicXref(string trailer, Func<int, long, long>? offsetOf = null)
    {
        long at = _out.Position;
        int max = Offsets.Count == 0 ? 0 : Offsets.Keys.Max();
        var sb = new StringBuilder($"xref\n0 {max + 1}\n0000000000 65535 f \n");
        for (int i = 1; i <= max; i++)
        {
            if (Offsets.TryGetValue(i, out long off)) sb.Append($"{(offsetOf is null ? off : offsetOf(i, off)):D10} 00000 n \n");
            else sb.Append("0000000000 65535 f \n");
        }
        sb.Append($"trailer\n{trailer}\nstartxref\n{at}\n%%EOF\n");
        Raw(sb.ToString());
        return at;
    }

    public TestPdf StartXref(long offset) => Raw($"startxref\n{offset}\n%%EOF\n");

    public byte[] ToArray() => _out.ToArray();

    public static byte[] Deflate(byte[] data)
    {
        using var ms = new MemoryStream();
        using (var z = new ZLibStream(ms, CompressionLevel.Optimal)) z.Write(data);
        return ms.ToArray();
    }

    public static byte[] Brotli(byte[] data)
    {
        using var ms = new MemoryStream();
        using (var z = new BrotliStream(ms, CompressionLevel.Optimal)) z.Write(data);
        return ms.ToArray();
    }

    public static byte[] Latin1(string s) => Encoding.Latin1.GetBytes(s);

    /// <summary>A minimal valid document: catalog 1, pages 2, one page 3 with the given extra page entries.</summary>
    public static TestPdf Simple(string pageExtra = "/MediaBox [0 0 200 100]")
    {
        var pdf = new TestPdf();
        pdf.Object(1, "<< /Type /Catalog /Pages 2 0 R >>");
        pdf.Object(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        pdf.Object(3, $"<< /Type /Page /Parent 2 0 R {pageExtra} >>");
        return pdf;
    }
}

/// <summary>FlateDecode without predictors, enough for the tests (the real one belongs to Codecs).</summary>
internal sealed class TestFlate : IStreamFilter
{
    public string Name => "FlateDecode";

    public byte[] Decode(ReadOnlyMemory<byte> encoded, PdfDictionary? decodeParms, IPdfResolver resolver)
    {
        var data = encoded.Span;
        using var input = new MemoryStream(data.ToArray());
        using var z = new ZLibStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        z.CopyTo(output);
        return output.ToArray();
    }
}

/// <summary>BrotliDecode without predictors, enough for the tests (the real one belongs to Codecs).</summary>
internal sealed class TestBrotli : IStreamFilter
{
    public string Name => "BrotliDecode";

    public byte[] Decode(ReadOnlyMemory<byte> encoded, PdfDictionary? decodeParms, IPdfResolver resolver)
    {
        using var input = new MemoryStream(encoded.ToArray());
        using var z = new BrotliStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        z.CopyTo(output);
        return output.ToArray();
    }
}

internal static class Engine
{
    public static EngineParts Parts(DecodeLimits? limits = null) => new()
    {
        Filters = [new TestFlate(), new TestBrotli()],
        ImageCodecs = [],
        Fonts = null!,
        Graphics = null!,
        Limits = limits ?? DecodeLimits.Default,
    };

    public static ParsedDocument Open(byte[] data, DecodeLimits? limits = null) => ParsedDocument.Open(data, Parts(limits));

    public static ParsedDocument Open(byte[] data, string? password) => ParsedDocument.Open(data, Parts(), password);

    public static ParsedDocument Open(byte[] data, System.Security.Cryptography.X509Certificates.X509Certificate2? certificate) =>
        ParsedDocument.Open(data, Parts(), certificate: certificate);

    public static ParsedDocument Open(byte[] data, System.Security.Cryptography.X509Certificates.X509Certificate2 certificate,
        byte[] privateKeyPkcs8) => ParsedDocument.Open(data, Parts(), certificate: certificate, privateKeyPkcs8: privateKeyPkcs8);

    public static PdfFile File(byte[] data) => PdfFile.Open(data, [new TestFlate()]);
}
