namespace MotorPdf.Core.Tests;

public class PageTests
{
    private static ParsedDocument Open(TestPdf pdf)
    {
        pdf.ClassicXref("<< /Size 100000 /Root 1 0 R >>");
        return Engine.Open(pdf.ToArray());
    }

    [Fact]
    public void Attributes_are_inherited_from_the_pages_node()
    {
        var pdf = new TestPdf();
        pdf.Object(1, "<< /Type /Catalog /Pages 2 0 R >>");
        pdf.Object(2, "<< /Type /Pages /Kids [3 0 R 4 0 R] /MediaBox [0 0 600 800] /Rotate 90 /Resources << /Font << >> >> >>");
        pdf.Object(3, "<< /Type /Page /Parent 2 0 R >>");
        pdf.Object(4, "<< /Type /Page /Parent 2 0 R /Rotate 0 /MediaBox [0 0 100 50] >>");
        var doc = Open(pdf);
        Assert.Equal(2, doc.Pages.Count);
        Assert.Equal(90, doc.Pages[0].Rotate);
        Assert.Equal((800.0, 600.0), doc.Pages[0].SizeInPoints);
        Assert.NotNull(doc.Pages[0].Resources);
        Assert.Equal((100.0, 50.0), doc.Pages[1].SizeInPoints);
    }

    [Fact]
    public void Crop_box_is_inherited_and_the_page_can_replace_it()
    {
        var pdf = new TestPdf();
        pdf.Object(1, "<< /Type /Catalog /Pages 2 0 R >>");
        pdf.Object(2, "<< /Type /Pages /Kids [3 0 R 5 0 R] /MediaBox [0 0 600 800] /CropBox [100 100 300 400] >>");
        pdf.Object(3, "<< /Type /Page /Parent 2 0 R >>");
        pdf.Object(5, "<< /Type /Pages /Parent 2 0 R /Kids [4 0 R 6 0 R] >>");
        pdf.Object(4, "<< /Type /Page /Parent 5 0 R /CropBox [0 0 50 60] >>");
        pdf.Object(6, "<< /Type /Page /Parent 5 0 R /MediaBox [0 0 150 150] >>");
        var doc = Open(pdf);
        Assert.Equal((200.0, 300.0), doc.Pages[0].SizeInPoints);
        Assert.Equal(new Rect(100, 100, 300, 400), doc.Pages[0].CropBox);
        Assert.Equal((50.0, 60.0), doc.Pages[1].SizeInPoints);
        // The inherited crop box is clipped to the page's own, smaller media box.
        Assert.Equal((50.0, 50.0), doc.Pages[2].SizeInPoints);
    }

    [Theory]
    [InlineData("/MediaBox [0 0 200 100]", 200, 100)]
    [InlineData("/MediaBox [200 100 0 0]", 200, 100)]
    [InlineData("", 612, 792)]
    [InlineData("/MediaBox [0 0 0 0]", 612, 792)]
    [InlineData("/MediaBox [0 0 abc 5]", 612, 792)]
    [InlineData("/MediaBox [0 0 200 100] /CropBox [50 0 150 100]", 100, 100)]
    [InlineData("/MediaBox [0 0 200 100] /CropBox [150 0 400 400]", 50, 100)]
    [InlineData("/MediaBox [0 0 200 100] /CropBox [300 300 400 400]", 200, 100)]
    [InlineData("/MediaBox [0 0 200 100] /Rotate 270", 100, 200)]
    [InlineData("/MediaBox [0 0 200 100] /Rotate -90", 100, 200)]
    [InlineData("/MediaBox [0 0 200 100] /Rotate 45", 200, 100)]
    [InlineData("/MediaBox [0 0 200 100] /Rotate 540", 200, 100)]
    public void Page_size(string entries, double width, double height) =>
        Assert.Equal((width, height), Assert.Single(Open(TestPdf.Simple(entries)).Pages).SizeInPoints);

    [Theory]
    [InlineData(200, 100, 1000, 1000, 500)]
    [InlineData(100, 200, 1000, 500, 1000)]
    [InlineData(612, 792, 992, 767, 992)]
    [InlineData(100000, 1, 1000, 1000, 1)]
    [InlineData(1000, 333, 100, 100, 34)]
    [InlineData(333, 1000, 100, 34, 100)]
    public void Pixel_size_keeps_the_proportion(int w, int h, int side, int pxW, int pxH) =>
        Assert.Equal((pxW, pxH), Assert.Single(Open(TestPdf.Simple($"/MediaBox [0 0 {w} {h}]")).Pages).PixelSize(side));

    [Fact]
    public void Cycle_in_kids_is_broken()
    {
        // 2 -> [3, 2 (cycle), 4], 4 -> [2 (cycle), 3]: page 3 is reached twice through different paths.
        var pdf = new TestPdf();
        pdf.Object(1, "<< /Type /Catalog /Pages 2 0 R >>");
        pdf.Object(2, "<< /Type /Pages /Kids [3 0 R 2 0 R 4 0 R] >>");
        pdf.Object(3, "<< /Type /Page /MediaBox [0 0 10 10] >>");
        pdf.Object(4, "<< /Type /Pages /Kids [2 0 R 3 0 R] >>");
        Assert.Equal(2, Open(pdf).Pages.Count);
    }

    [Fact]
    public void Repeated_leaf_counts_every_time()
    {
        var pdf = new TestPdf();
        pdf.Object(1, "<< /Type /Catalog /Pages 2 0 R >>");
        pdf.Object(2, "<< /Type /Pages /Kids [3 0 R 3 0 R 3 0 R] /Count 3 >>");
        pdf.Object(3, "<< /Type /Page /MediaBox [0 0 10 10] >>");
        Assert.Equal(3, Open(pdf).Pages.Count);
    }

    [Theory]
    [InlineData("/Type /Page")]                // a page that says what it is
    [InlineData("/Tzpe /Page /Parent 2 0 R")] // a damaged /Type, but its /Parent is the node that lists it
    public void A_single_reference_in_kids_is_read_as_one_kid(string pageEntries)
    {
        var pdf = new TestPdf();
        pdf.Object(1, "<< /Type /Catalog /Pages 2 0 R >>");
        pdf.Object(2, "<< /Type /Pages /Kids 3 0 R /Count 1 >>");
        pdf.Object(3, $"<< {pageEntries} /MediaBox [0 0 10 10] >>");
        Assert.Single(Open(pdf).Pages);
    }

    [Fact]
    public void A_single_reference_in_kids_to_a_pages_node_is_followed()
    {
        var pdf = new TestPdf();
        pdf.Object(1, "<< /Type /Catalog /Pages 2 0 R >>");
        pdf.Object(2, "<< /Type /Pages /Kids 4 0 R /Count 2 >>");
        pdf.Object(4, "<< /Type /Pages /Kids [3 0 R 3 0 R] >>");
        pdf.Object(3, "<< /Type /Page /MediaBox [0 0 10 10] >>");
        Assert.Equal(2, Open(pdf).Pages.Count);
    }

    [Theory]
    [InlineData("<< /Length 0 >>")]                     // a dictionary that is neither a page nor a node
    [InlineData("<< /Tzpe /Page /Parent 5 0 R >>")]     // its /Parent is another node
    public void A_single_reference_in_kids_to_anything_else_is_ignored(string body)
    {
        var pdf = new TestPdf();
        pdf.Object(1, "<< /Type /Catalog /Pages 2 0 R >>");
        pdf.Object(2, "<< /Type /Pages /Kids 3 0 R /Count 1 >>");
        pdf.Object(3, body);
        pdf.Object(5, "<< /Type /Pages /Kids [] >>");
        Assert.Empty(Open(pdf).Pages);
    }

    [Fact]
    public void A_single_reference_in_kids_to_its_own_node_is_a_cycle()
    {
        var pdf = new TestPdf();
        pdf.Object(1, "<< /Type /Catalog /Pages 2 0 R >>");
        pdf.Object(2, "<< /Type /Pages /Kids 2 0 R /Count 1 >>");
        Assert.Empty(Open(pdf).Pages);
    }

    [Fact]
    public void Pages_are_counted_as_found_and_not_from_Count()
    {
        var pdf = new TestPdf();
        pdf.Object(1, "<< /Type /Catalog /Pages 2 0 R >>");
        pdf.Object(2, "<< /Type /Pages /Kids [3 0 R] /Count 2 >>");
        pdf.Object(3, "<< /Type /Page /MediaBox [0 0 10 10] >>");
        Assert.Single(Open(pdf).Pages);
    }

    private static byte[] DoublingTree(int levels, string leaf)
    {
        // Each level lists the next one twice, so the tree unfolds into 2^levels leaves.
        var pdf = new TestPdf();
        pdf.Object(1, "<< /Type /Catalog /Pages 2 0 R >>");
        for (int i = 2; i < levels + 2; i++) pdf.Object(i, $"<< /Type /Pages /Kids [{i + 1} 0 R {i + 1} 0 R] >>");
        pdf.Object(levels + 2, leaf);
        pdf.ClassicXref("<< /Size 100 /Root 1 0 R >>");
        return pdf.ToArray();
    }

    [Fact]
    public void Page_bomb_stops_at_the_page_cap()
    {
        var file = Engine.File(DoublingTree(40, "<< /Type /Page /MediaBox [0 0 10 10] >>"));
        Assert.Equal(1000, PageTree.Flatten(file, maxPages: 1000).Count);
    }

    [Fact]
    public void Node_bomb_without_pages_stops_at_the_visit_cap()
    {
        var file = Engine.File(DoublingTree(40, "<< /Type /Pages /Kids [] >>"));
        Assert.Empty(PageTree.Flatten(file, maxVisits: 10_000));
    }

    [Fact]
    public void Very_deep_page_tree_does_not_overflow_the_stack()
    {
        const int depth = 50_000;
        var pdf = new TestPdf();
        pdf.Object(1, "<< /Type /Catalog /Pages 2 0 R >>");
        for (int i = 2; i < depth + 2; i++) pdf.Object(i, $"<< /Type /Pages /Kids [{i + 1} 0 R] /Count 1 >>");
        pdf.Object(depth + 2, "<< /Type /Page /MediaBox [0 0 10 20] >>");
        Assert.Equal((10.0, 20.0), Assert.Single(Open(pdf).Pages).SizeInPoints);
    }

    [Fact]
    public void Kids_without_type_are_still_walked()
    {
        var pdf = new TestPdf();
        pdf.Object(1, "<< /Type /Catalog /Pages 2 0 R >>");
        pdf.Object(2, "<< /Kids [3 0 R 4 0 R] >>");
        pdf.Object(3, "<< /MediaBox [0 0 10 10] >>");
        pdf.Object(4, "<< /Type /Page /MediaBox [0 0 20 20] >>");
        Assert.Equal(2, Open(pdf).Pages.Count);
    }

    [Fact]
    public void Broken_page_tree_falls_back_to_page_objects()
    {
        var pdf = new TestPdf();
        pdf.Object(1, "<< /Type /Catalog /Pages 9 0 R >>");
        pdf.Object(3, "<< /Type /Page /MediaBox [0 0 10 10] >>");
        pdf.Object(4, "<< /Type /Page /MediaBox [0 0 20 20] >>");
        var doc = Open(pdf);
        Assert.Equal(2, doc.Pages.Count);
        Assert.Equal((20.0, 20.0), doc.Pages[1].SizeInPoints);
    }

    [Fact]
    public void Root_that_is_not_a_catalog_is_replaced_by_the_catalog_in_the_file()
    {
        // A damaged table whose /Root points at the /Info dictionary, as in pdf.js issue9418.
        var pdf = new TestPdf();
        pdf.Object(1, "<< /Producer (x) /CreationDate (D:20180130101459Z) >>");
        pdf.Object(2, "<< /Type /Catalog /Pages 3 0 R >>");
        pdf.Object(3, "<< /Type /Pages /Kids [4 0 R] /Count 1 /MediaBox [0 0 300 200] /Resources << /Font << >> >> >>");
        pdf.Object(4, "<< /Type /Page /Parent 3 0 R >>");
        pdf.ClassicXref("<< /Size 5 /Root 1 0 R /Info 1 0 R >>");
        var doc = Engine.Open(pdf.ToArray());
        Assert.True(doc.File.WasRepaired);
        Assert.Equal("Catalog", Assert.IsType<PdfName>(doc.File.Root!.GetRaw("Type")).Value);
        var page = Assert.Single(doc.Pages);
        Assert.Equal((300.0, 200.0), page.SizeInPoints);
        Assert.NotNull(page.Resources);
    }

    [Fact]
    public void Root_without_type_but_with_pages_is_still_the_catalog()
    {
        var pdf = new TestPdf();
        pdf.Object(1, "<< /Pages 2 0 R >>");
        pdf.Object(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        pdf.Object(3, "<< /Type /Page /MediaBox [0 0 10 10] >>");
        var doc = Open(pdf);
        Assert.False(doc.File.WasRepaired);
        Assert.Single(doc.Pages);
    }

    [Fact]
    public void Root_that_is_not_a_catalog_with_no_catalog_in_the_file_still_opens_its_pages()
    {
        var pdf = new TestPdf();
        pdf.Object(1, "<< /Producer (x) >>");
        pdf.Object(3, "<< /Type /Page /MediaBox [0 0 10 10] >>");
        var doc = Open(pdf);
        Assert.Single(doc.Pages);
    }

    [Fact]
    public void Page_found_outside_the_tree_inherits_from_its_parents()
    {
        // /Pages points nowhere, so the pages are found by their /Type, and they still inherit through /Parent (7.7.3.4).
        var pdf = new TestPdf();
        pdf.Object(1, "<< /Type /Catalog /Pages 9 0 R >>");
        pdf.Object(2, "<< /Type /Pages /Kids [5 0 R] /MediaBox [0 0 600 800] /Rotate 90 /Resources << /Font << >> >> >>");
        pdf.Object(5, "<< /Type /Pages /Parent 2 0 R /Kids [3 0 R] /CropBox [0 0 300 400] >>");
        pdf.Object(3, "<< /Type /Page /Parent 5 0 R >>");
        pdf.Object(4, "<< /Type /Page /Parent 5 0 R /MediaBox [0 0 100 50] /CropBox [0 0 100 50] /Rotate 0 >>");
        var doc = Open(pdf);
        Assert.Equal(2, doc.Pages.Count);
        Assert.Equal(90, doc.Pages[0].Rotate);
        Assert.Equal((400.0, 300.0), doc.Pages[0].SizeInPoints);
        Assert.NotNull(doc.Pages[0].Resources);
        Assert.Equal(0, doc.Pages[1].Rotate);
        Assert.Equal((100.0, 50.0), doc.Pages[1].SizeInPoints);
        Assert.NotNull(doc.Pages[1].Resources);
    }

    [Theory]
    [InlineData("<< /Type /Catalog /Pages 9 0 R /MediaBox [0 0 600 800] /Resources << >> >>")] // not a /Pages node
    [InlineData("<< /Type /Page /MediaBox [0 0 600 800] /Resources << >> >>")]
    public void Page_found_outside_the_tree_inherits_only_from_pages_nodes(string parent)
    {
        var pdf = new TestPdf();
        pdf.Object(1, "<< /Type /Catalog /Pages 9 0 R >>");
        pdf.Object(2, parent.Replace("/Type /Page ", "/Type /Page /Parent 2 0 R "));
        pdf.Object(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 10 10] >>");
        var page = Open(pdf).Pages[^1];
        Assert.Equal((10.0, 10.0), page.SizeInPoints);
        Assert.Null(page.Resources);
    }

    [Fact]
    public void Page_found_outside_the_tree_with_a_cycle_of_parents_stops()
    {
        var pdf = new TestPdf();
        pdf.Object(1, "<< /Type /Catalog /Pages 9 0 R >>");
        pdf.Object(2, "<< /Type /Pages /Parent 5 0 R /MediaBox [0 0 30 30] >>");
        pdf.Object(5, "<< /Type /Pages /Parent 2 0 R /Rotate 180 >>");
        pdf.Object(3, "<< /Type /Page /Parent 2 0 R >>");
        var page = Assert.Single(Open(pdf).Pages);
        Assert.Equal((30.0, 30.0), page.SizeInPoints);
        Assert.Equal(180, page.Rotate);
    }

    [Fact]
    public void Cancellation_is_honoured()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var pdf = TestPdf.Simple();
        var limits = DecodeLimits.Default with { Cancellation = cts.Token };
        Assert.ThrowsAny<OperationCanceledException>(() => Engine.Open(pdf.ToArray(), limits));
    }
}
