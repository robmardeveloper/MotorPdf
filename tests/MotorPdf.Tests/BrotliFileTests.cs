using System.IO.Compression;
using System.Text;

namespace MotorPdf.Tests;

/// <summary>
/// BrotliDecode is a proposed extension to PDF 2.0, not part of ISO 32000-2:2020. Files that use it compress every
/// stream with it, even the xref stream and the object stream with the catalog and the page tree.
/// </summary>
public sealed class BrotliFileTests
{
    private static byte[] Brotli(string text)
    {
        using var ms = new MemoryStream();
        using (var z = new BrotliStream(ms, CompressionLevel.Optimal)) z.Write(Encoding.Latin1.GetBytes(text));
        return ms.ToArray();
    }

    /// <summary>Catalog, pages and page in an object stream (5), contents (4) and xref stream (6), all in Brotli.</summary>
    private static byte[] File(string contents, string contentsParms = "")
    {
        string[] objects =
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 10 10] /Contents 4 0 R >>",
        ];
        var body = new StringBuilder();
        var header = new StringBuilder();
        for (int i = 0; i < objects.Length; i++)
        {
            header.Append($"{i + 1} {body.Length} ");
            body.Append(objects[i]).Append(' ');
        }

        var output = new MemoryStream();
        void Write(string s) => output.Write(Encoding.Latin1.GetBytes(s));
        var offsets = new long[7];
        void Stream(int number, string dictionary, byte[] data)
        {
            offsets[number] = output.Position;
            Write($"{number} 0 obj\n<< {dictionary} /Filter /BrotliDecode /Length {data.Length} >>\nstream\n");
            output.Write(data);
            Write("\nendstream\nendobj\n");
        }

        Write("%PDF-2.0\n");
        Stream(4, contentsParms, Brotli(contents));
        Stream(5, $"/Type /ObjStm /N 3 /First {header.Length}", Brotli(header.ToString() + body));
        long at = output.Position;
        offsets[6] = at;
        var rows = new StringBuilder();
        void Row(int type, long f2, int f3) =>
            rows.Append((char)type).Append((char)(f2 >> 24 & 0xFF)).Append((char)(f2 >> 16 & 0xFF)).Append((char)(f2 >> 8 & 0xFF))
                .Append((char)(f2 & 0xFF)).Append((char)(f3 >> 8)).Append((char)(f3 & 0xFF));
        Row(0, 0, 65535);
        for (int i = 0; i < 3; i++) Row(2, 5, i);
        Row(1, offsets[4], 0);
        Row(1, offsets[5], 0);
        Row(1, offsets[6], 0);
        Stream(6, "/Type /XRef /Size 7 /W [1 4 2] /Root 1 0 R", Brotli(rows.ToString()));
        Write($"startxref\n{at}\n%%EOF\n");
        return output.ToArray();
    }

    [Fact]
    public void A_file_with_every_stream_in_brotli_opens_and_draws()
    {
        var document = PdfDocument.Open(File("1 0 0 rg 0 0 10 10 re f").AsMemory());
        Assert.Equal(1, document.PageCount);
        Assert.Equal(new byte[] { 255, 0, 0, 255 }, PdfDocumentTests.Pixel(document.RenderPage(0), 5, 5));
    }

    [Fact]
    public void Damaged_brotli_contents_still_draw_the_page_without_an_error()
    {
        var file = File("1 0 0 rg 0 0 10 10 re f");
        // Spoil the contents stream, the first one in the file, without touching its length.
        int start = Encoding.Latin1.GetString(file).IndexOf("stream\n", StringComparison.Ordinal) + 7;
        for (int i = start; i < start + 4; i++) file[i] = 0xFF;
        var document = PdfDocument.Open(file.AsMemory());
        Assert.Equal(1, document.PageCount);
        _ = document.RenderPage(0);
    }
}
