using System.Text;

namespace MotorPdf.Core.Tests;

public class FileTests
{
    private const string Trailer = "<< /Size 4 /Root 1 0 R >>";

    private static void AssertOnePage(ParsedDocument doc, double width = 200, double height = 100)
    {
        var page = Assert.Single(doc.Pages);
        Assert.Equal((width, height), page.SizeInPoints);
    }

    // ------------------------------------------------------------ classic xref

    [Fact]
    public void Classic_xref_is_read_without_repair()
    {
        var pdf = TestPdf.Simple();
        pdf.ClassicXref(Trailer);
        var doc = Engine.Open(pdf.ToArray());
        AssertOnePage(doc);
        Assert.False(doc.File.WasRepaired);
        Assert.Empty(doc.File.Warnings);
    }

    [Fact]
    public void Wrong_offsets_are_corrected_by_scanning()
    {
        var pdf = TestPdf.Simple();
        pdf.ClassicXref(Trailer, (_, off) => off + 7);
        AssertOnePage(Engine.Open(pdf.ToArray()));
    }

    [Fact]
    public void Missing_xref_and_startxref_are_rebuilt_from_the_trailer()
    {
        var pdf = TestPdf.Simple();
        pdf.Raw("trailer\n" + Trailer + "\n%%EOF\n");
        var doc = Engine.Open(pdf.ToArray());
        AssertOnePage(doc);
        Assert.True(doc.File.WasRepaired);
    }

    [Fact]
    public void Without_any_trailer_the_catalog_is_found_by_type()
    {
        var doc = Engine.Open(TestPdf.Simple().ToArray());
        AssertOnePage(doc);
        Assert.True(doc.File.WasRepaired);
    }

    [Fact]
    public void Startxref_pointing_to_garbage_triggers_repair()
    {
        var pdf = TestPdf.Simple();
        pdf.Raw("trailer\n" + Trailer + "\n").StartXref(5);
        AssertOnePage(Engine.Open(pdf.ToArray()));
    }

    [Fact]
    public void Prev_pointing_to_itself_does_not_loop()
    {
        var pdf = TestPdf.Simple();
        long at = pdf.Position;
        // The section's own offset is known before writing it, so /Prev can point to it.
        pdf.ClassicXref($"<< /Size 4 /Root 1 0 R /Prev {at} >>");
        AssertOnePage(Engine.Open(pdf.ToArray()));
    }

    [Fact]
    public void Incremental_update_newest_object_wins()
    {
        var pdf = TestPdf.Simple();
        long first = pdf.ClassicXref(Trailer);
        long updated = pdf.Position;
        pdf.Raw("3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 500 50] >>\nendobj\n");
        long second = pdf.Position;
        pdf.Raw($"xref\n3 1\n{updated:D10} 00000 n \ntrailer\n<< /Size 4 /Root 1 0 R /Prev {first} >>\n").StartXref(second);
        var doc = Engine.Open(pdf.ToArray());
        AssertOnePage(doc, 500, 50);
        Assert.False(doc.File.WasRepaired);
    }

    [Fact]
    public void Subsection_wrongly_starting_at_one_is_shifted_to_zero()
    {
        var pdf = TestPdf.Simple();
        long at = pdf.Position;
        var sb = new StringBuilder("xref\n1 4\n0000000000 65535 f \n");
        for (int i = 1; i <= 3; i++) sb.Append($"{pdf.Offsets[i]:D10} 00000 n \n");
        sb.Append($"trailer\n{Trailer}\nstartxref\n{at}\n%%EOF\n");
        var doc = Engine.Open(pdf.Raw(sb.ToString()).ToArray());
        AssertOnePage(doc);
        Assert.False(doc.File.WasRepaired);
    }

    [Fact]
    public void Negative_subsection_start_is_ignored()
    {
        var pdf = TestPdf.Simple();
        long at = pdf.Position;
        var sb = new StringBuilder("xref\n-1 4\n0000000000 65535 f \n");
        for (int i = 1; i <= 3; i++) sb.Append($"{pdf.Offsets[i]:D10} 00000 n \n");
        sb.Append($"trailer\n{Trailer}\nstartxref\n{at}\n%%EOF\n");
        AssertOnePage(Engine.Open(pdf.Raw(sb.ToString()).ToArray()));
    }

    [Fact]
    public void Huge_subsection_count_reads_only_the_entries_present()
    {
        var pdf = TestPdf.Simple();
        long at = pdf.Position;
        var sb = new StringBuilder("xref\n0 2147483647\n0000000000 65535 f \n");
        for (int i = 1; i <= 3; i++) sb.Append($"{pdf.Offsets[i]:D10} 00000 n \n");
        sb.Append($"trailer\n{Trailer}\nstartxref\n{at}\n%%EOF\n");
        var doc = Engine.Open(pdf.Raw(sb.ToString()).ToArray());
        AssertOnePage(doc);
        Assert.Equal(4, doc.File.XrefCount);
    }

    [Theory]
    [InlineData("")]
    [InlineData("%PDF-1.4\n")]
    [InlineData("not a pdf at all")]
    public void Bytes_with_no_catalog_throw_a_format_exception(string text)
    {
        Assert.Throws<PdfFormatException>(() => Engine.Open(Encoding.Latin1.GetBytes(text)));
    }

    [Fact]
    public void Pages_without_a_catalog_still_open()
    {
        var doc = Engine.Open(Encoding.Latin1.GetBytes("1 0 obj << /Type /Page /MediaBox [0 0 10 10] >> endobj\n"));
        Assert.Single(doc.Pages);
    }

    [Fact]
    public void A_catalog_whose_page_tree_is_missing_opens_with_no_pages()
    {
        var doc = Engine.Open(Encoding.Latin1.GetBytes("%PDF-1.4\n1 0 obj << /Type /Catalog /Pages 2 0 R"));
        Assert.Empty(doc.Pages);
    }

    // ------------------------------------------------------------ xref streams and object streams

    /// <summary>Rows of an xref stream with /W [1 4 2].</summary>
    private static byte[] Rows(params (int Type, long F2, int F3)[] rows)
    {
        var data = new byte[rows.Length * 7];
        for (int r = 0; r < rows.Length; r++)
        {
            data[r * 7] = (byte)rows[r].Type;
            for (int i = 0; i < 4; i++) data[r * 7 + 1 + i] = (byte)(rows[r].F2 >> (8 * (3 - i)));
            data[r * 7 + 5] = (byte)(rows[r].F3 >> 8);
            data[r * 7 + 6] = (byte)rows[r].F3;
        }
        return data;
    }

    /// <summary>Object stream 10 holding catalog 1, pages 2 and page 3 (300 x 400), Flate compressed.</summary>
    private static TestPdf WithObjectStream()
    {
        string[] objects =
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 400] >>",
        ];
        var body = new StringBuilder();
        var header = new StringBuilder();
        for (int i = 0; i < objects.Length; i++)
        {
            header.Append($"{i + 1} {body.Length} ");
            body.Append(objects[i]).Append(' ');
        }
        var data = TestPdf.Deflate(TestPdf.Latin1(header.ToString() + body));
        var pdf = new TestPdf();
        pdf.Stream(10, $"<< /Type /ObjStm /N 3 /First {header.Length} /Filter /FlateDecode /Length {data.Length} >>", data);
        return pdf;
    }

    [Fact]
    public void Xref_stream_with_object_stream()
    {
        var pdf = WithObjectStream();
        long at = pdf.Position;
        var rows = Rows((0, 0, 65535), (2, 10, 0), (2, 10, 1), (2, 10, 2), (0, 0, 0), (0, 0, 0), (0, 0, 0), (0, 0, 0),
            (0, 0, 0), (0, 0, 0), (1, pdf.Offsets[10], 0), (1, at, 0));
        pdf.Stream(11, $"<< /Type /XRef /Size 12 /W [1 4 2] /Root 1 0 R /Length {rows.Length} >>", rows).StartXref(at);
        var doc = Engine.Open(pdf.ToArray());
        AssertOnePage(doc, 300, 400);
        Assert.False(doc.File.WasRepaired);
    }

    [Fact]
    public void Xref_stream_and_object_stream_in_brotli()
    {
        // BrotliDecode is a proposed extension to PDF 2.0. Files that use it compress everything with it, even the
        // xref stream and the object stream that holds the catalog and the page tree.
        string[] objects =
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 400] >>",
        ];
        var body = new StringBuilder();
        var header = new StringBuilder();
        for (int i = 0; i < objects.Length; i++)
        {
            header.Append($"{i + 1} {body.Length} ");
            body.Append(objects[i]).Append(' ');
        }
        var data = TestPdf.Brotli(TestPdf.Latin1(header.ToString() + body));
        var pdf = new TestPdf("%PDF-2.0\n");
        pdf.Stream(10, $"<< /Type /ObjStm /N 3 /First {header.Length} /Filter /BrotliDecode /Length {data.Length} >>", data);
        long at = pdf.Position;
        var rows = TestPdf.Brotli(Rows((0, 0, 65535), (2, 10, 0), (2, 10, 1), (2, 10, 2), (0, 0, 0), (0, 0, 0), (0, 0, 0),
            (0, 0, 0), (0, 0, 0), (0, 0, 0), (1, pdf.Offsets[10], 0), (1, at, 0)));
        pdf.Stream(11, $"<< /Type /XRef /Size 12 /W [1 4 2] /Root 1 0 R /Filter /BrotliDecode /Length {rows.Length} >>", rows)
            .StartXref(at);
        var doc = Engine.Open(pdf.ToArray());
        AssertOnePage(doc, 300, 400);
        Assert.False(doc.File.WasRepaired);
    }

    [Fact]
    public void Object_stream_found_by_repair_when_there_is_no_xref()
    {
        var pdf = WithObjectStream();
        var doc = Engine.Open(pdf.ToArray());
        AssertOnePage(doc, 300, 400);
        Assert.True(doc.File.WasRepaired);
    }

    [Fact]
    public void Xref_stream_index_larger_than_the_data_is_bounded()
    {
        var pdf = WithObjectStream();
        long at = pdf.Position;
        var rows = Rows((0, 0, 65535), (2, 10, 0), (2, 10, 1), (2, 10, 2), (0, 0, 0), (0, 0, 0), (0, 0, 0), (0, 0, 0),
            (0, 0, 0), (0, 0, 0), (1, pdf.Offsets[10], 0), (1, at, 0));
        pdf.Stream(11, $"<< /Type /XRef /Size 2147483648 /Index [0 2147483648] /W [1 4 2] /Root 1 0 R /Length {rows.Length} >>", rows)
            .StartXref(at);
        AssertOnePage(Engine.Open(pdf.ToArray()), 300, 400);
    }

    [Fact]
    public void Xref_stream_index_that_overflows_is_skipped()
    {
        var pdf = WithObjectStream();
        long at = pdf.Position;
        var rows = Rows((1, 999, 0), (1, 999, 0), (0, 0, 65535), (2, 10, 0), (2, 10, 1), (2, 10, 2), (0, 0, 0), (0, 0, 0), (0, 0, 0),
            (0, 0, 0), (0, 0, 0), (0, 0, 0), (1, pdf.Offsets[10], 0), (1, at, 0));
        pdf.Stream(11, $"<< /Type /XRef /Size 12 /Index [9223372036854775807 2 0 12] /W [1 4 2] /Root 1 0 R /Length {rows.Length} >>", rows)
            .StartXref(at);
        var doc = Engine.Open(pdf.ToArray());
        AssertOnePage(doc, 300, 400);
        Assert.False(doc.File.WasRepaired);
    }

    [Fact]
    public void Xref_stream_pointing_to_itself_with_prev_and_xrefstm_does_not_loop()
    {
        var pdf = WithObjectStream();
        long at = pdf.Position;
        var rows = Rows((0, 0, 65535), (2, 10, 0), (2, 10, 1), (2, 10, 2), (0, 0, 0), (0, 0, 0), (0, 0, 0), (0, 0, 0),
            (0, 0, 0), (0, 0, 0), (1, pdf.Offsets[10], 0), (1, at, 0));
        pdf.Stream(11, $"<< /Type /XRef /Size 12 /W [1 4 2] /Root 1 0 R /Prev {at} /XRefStm {at} /Length {rows.Length} >>", rows)
            .StartXref(at);
        AssertOnePage(Engine.Open(pdf.ToArray()), 300, 400);
    }

    [Fact]
    public void Hybrid_file_takes_hidden_objects_from_xrefstm()
    {
        var pdf = WithObjectStream();
        long streamAt = pdf.Position;
        var rows = Rows((2, 10, 0), (2, 10, 1), (2, 10, 2));
        pdf.Stream(11, $"<< /Type /XRef /Size 12 /Index [1 3] /W [1 4 2] /Length {rows.Length} >>", rows);
        // The classic table marks objects 1 to 3 as free, as hybrid files do.
        pdf.ClassicXref($"<< /Size 12 /Root 1 0 R /XRefStm {streamAt} >>");
        var doc = Engine.Open(pdf.ToArray());
        AssertOnePage(doc, 300, 400);
        Assert.False(doc.File.WasRepaired);
    }

    // ------------------------------------------------------------ streams and references

    private static PdfFile FileWithObjects(params (int Number, string Body)[] objects)
    {
        var pdf = TestPdf.Simple();
        foreach (var (n, body) in objects) pdf.Object(n, body);
        pdf.ClassicXref("<< /Size 20 /Root 1 0 R >>");
        return Engine.File(pdf.ToArray());
    }

    private static string StreamBytes(PdfFile file, int number) =>
        Encoding.Latin1.GetString(file.DecodeStream(Assert.IsType<PdfStream>(file.GetObject(number))));

    [Theory]
    [InlineData("<< /Length 5 >>")]
    [InlineData("<< /Length 2 >>")]
    [InlineData("<< /Length 2147483648 >>")]
    [InlineData("<< /Length -3 >>")]
    [InlineData("<< /Length 4 0 R >>")]
    [InlineData("<< >>")]
    public void Stream_length_is_checked_against_endstream(string dict)
    {
        var file = FileWithObjects((4, dict + "\nstream\nhello\nendstream"));
        Assert.Equal("hello", StreamBytes(file, 4));
    }

    [Theory]
    [InlineData("<< /Length 5 /F (datos.bin) >>")]
    [InlineData("<< /Length 5 /F << /Type /Filespec /F (datos.bin) >> /FFilter /FlateDecode >>")]
    [InlineData("<< /Length 5 /F (datos.bin) /Filter /FlateDecode >>")] // the filter is not run on the bytes here
    public void A_stream_whose_data_is_in_an_external_file_is_empty(string dict)
    {
        var file = FileWithObjects((4, dict + "\nstream\nhello\nendstream"));
        Assert.Equal("", StreamBytes(file, 4));
    }

    [Fact]
    public void A_null_external_file_leaves_the_stream_as_it_is()
    {
        var file = FileWithObjects((4, "<< /Length 5 /F null >>\nstream\nhello\nendstream"));
        Assert.Equal("hello", StreamBytes(file, 4));
    }

    [Theory]
    [InlineData("<< /Length 5 >>")]
    [InlineData("<< /Length 99 >>")]
    [InlineData("<< >>")]
    public void Missing_endstream_stops_at_endobj(string dict)
    {
        var file = FileWithObjects((4, dict + "\nstream\nhello"), (5, "(next)"));
        Assert.Equal("hello", StreamBytes(file, 4));
        Assert.Equal("next", Encoding.Latin1.GetString(Assert.IsType<PdfString>(file.GetObject(5)).Bytes.ToArray()));
    }

    [Fact]
    public void Indirect_length_is_followed()
    {
        var file = FileWithObjects((4, "<< /Length 5 0 R >>\nstream\nab\ncd\nendstream"), (5, "5"));
        Assert.Equal("ab\ncd", StreamBytes(file, 4));
    }

    [Fact]
    public void Circular_references_resolve_to_null()
    {
        var file = FileWithObjects((5, "6 0 R"), (6, "5 0 R"), (7, "7 0 R"));
        Assert.Same(PdfNull.Instance, file.Resolve(new PdfReference(5, 0)));
        Assert.Same(PdfNull.Instance, file.Resolve(new PdfReference(7, 0)));
        Assert.Same(PdfNull.Instance, file.Resolve(new PdfReference(99, 0)));
    }

    [Fact]
    public void Abbreviated_filter_names_are_expanded()
    {
        var data = TestPdf.Deflate(TestPdf.Latin1("compressed"));
        var pdf = TestPdf.Simple();
        pdf.Stream(4, $"<< /Filter [/Fl] /Length {data.Length} >>", data);
        pdf.ClassicXref("<< /Size 5 /Root 1 0 R >>");
        Assert.Equal("compressed", StreamBytes(Engine.File(pdf.ToArray()), 4));
    }

    [Fact]
    public void Unknown_filter_is_a_format_error()
    {
        var file = FileWithObjects((4, "<< /Filter /Nope /Length 2 >>\nstream\nab\nendstream"));
        Assert.Throws<PdfFormatException>(() => file.DecodeStream(Assert.IsType<PdfStream>(file.GetObject(4))));
    }

    [Fact]
    public void Image_codecs_are_left_to_the_image_code()
    {
        var file = FileWithObjects((4, "<< /Filter /DCTDecode /Length 2 >>\nstream\nab\nendstream"));
        Assert.Equal("ab", StreamBytes(file, 4));
    }
}
