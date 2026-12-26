using System.Text;

namespace MotorPdf.Tests;

/// <summary>
/// Text in the reading order of the structure tree (14.7), and the /ActualText of its elements. The pages show the
/// second paragraph first: the content order is «Second» then «First», and the tree reads «First» then «Second».
/// </summary>
public sealed class StructureTextTests
{
    private static readonly string Widths = string.Join(" ", Enumerable.Repeat("500", 95));
    private static readonly string Helvetica =
        $"<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /FirstChar 32 /LastChar 126 /Widths [{Widths}] >>";

    private const string Tagged = "/StructTreeRoot 6 0 R /MarkInfo << /Marked true >>";
    private const string OnTheTree = "/StructParents 0";

    // MCID 0 is «Second», lower on the page and first in the content. MCID 1 is «First», above it.
    private const string TwoParagraphs =
        "/P << /MCID 0 >> BDC BT /F1 10 Tf 72 700 Td (Second) Tj ET EMC\n"
        + "/P << /MCID 1 >> BDC BT /F1 10 Tf 72 720 Td (First) Tj ET EMC";

    private static readonly string[] FirstThenSecond = [Root("[7 0 R 8 0 R]"), Element("1"), Element("0")];

    // ---------------------------------------------------------------- what Auto chooses

    [Fact]
    public void Auto_follows_the_tree_of_a_tagged_document()
    {
        var page = Text(Tagged, OnTheTree, TwoParagraphs, FirstThenSecond);
        Assert.Equal("First\nSecond", page.Text);
        Assert.Equal(TextOrder.Structure, page.Order);

        // The overload without options is Auto too.
        var plain = Open(Tagged, OnTheTree, TwoParagraphs, FirstThenSecond).ExtractText(0);
        Assert.Equal("First\nSecond", plain.Text);
        Assert.Equal(TextOrder.Structure, plain.Order);
    }

    [Fact]
    public void Auto_keeps_the_content_order_when_the_document_does_not_say_it_is_marked()
    {
        var page = Text("/StructTreeRoot 6 0 R", OnTheTree, TwoParagraphs, FirstThenSecond);
        Assert.Equal("Second\nFirst", page.Text);
        Assert.Equal(TextOrder.Content, page.Order);

        var marked = Text("/StructTreeRoot 6 0 R /MarkInfo << /Marked false >>", OnTheTree, TwoParagraphs, FirstThenSecond);
        Assert.Equal(TextOrder.Content, marked.Order);
    }

    [Fact]
    public void Auto_keeps_the_content_order_when_the_document_has_suspects()
    {
        var page = Text("/StructTreeRoot 6 0 R /MarkInfo << /Marked true /Suspects true >>", OnTheTree, TwoParagraphs, FirstThenSecond);
        Assert.Equal("Second\nFirst", page.Text);
        Assert.Equal(TextOrder.Content, page.Order);
    }

    [Fact]
    public void Auto_keeps_the_content_order_when_the_tree_has_less_than_half_of_the_page()
    {
        // The tree has «First» (5 glyphs) and not «Second» or the untagged line (6 + 11 glyphs).
        var content = TwoParagraphs + "\nBT /F1 10 Tf 72 680 Td (Not in tree) Tj ET";
        string[] poor = [Root("[7 0 R]"), Element("1")];
        var auto = Text(Tagged, OnTheTree, content, poor);
        Assert.Equal("Second\nFirst\nNot in tree", auto.Text);
        Assert.Equal(TextOrder.Content, auto.Order);

        // Asked for by hand, the poor tree is obeyed: what it does not have stays after the glyph before it.
        var structure = Text(Tagged, OnTheTree, content, poor, TextOrder.Structure);
        Assert.Equal(TextOrder.Structure, structure.Order);
        Assert.Equal("Second\nFirst\nNot in tree", structure.Text);
    }

    [Fact]
    public void Auto_keeps_the_content_order_on_a_page_without_StructParents()
    {
        var page = Text(Tagged, "", TwoParagraphs, FirstThenSecond);
        Assert.Equal("Second\nFirst", page.Text);
        Assert.Equal(TextOrder.Content, page.Order);
    }

    [Fact]
    public void Content_order_is_kept_when_asked_for()
    {
        var page = Text(Tagged, OnTheTree, TwoParagraphs, FirstThenSecond, TextOrder.Content);
        Assert.Equal("Second\nFirst", page.Text);
        Assert.Equal(TextOrder.Content, page.Order);
    }

    [Fact]
    public void Structure_follows_the_tree_even_when_the_document_does_not_say_it_is_marked()
    {
        var page = Text("/StructTreeRoot 6 0 R", "", TwoParagraphs, FirstThenSecond, TextOrder.Structure);
        Assert.Equal("First\nSecond", page.Text);
        Assert.Equal(TextOrder.Structure, page.Order);
    }

    [Fact]
    public void Structure_on_a_page_the_tree_does_not_have_gives_the_content_order()
    {
        // The elements point to another page.
        string[] elsewhere = [Root("[7 0 R 8 0 R]"), Element("1", page: "9 0 R"), Element("0", page: "9 0 R"), "<< /Type /Page >>"];
        var page = Text(Tagged, OnTheTree, TwoParagraphs, elsewhere, TextOrder.Structure);
        Assert.Equal("Second\nFirst", page.Text);
        Assert.Equal(TextOrder.Content, page.Order);

        var untagged = Text("", "", TwoParagraphs, [Helvetica], TextOrder.Structure);
        Assert.Equal(TextOrder.Content, untagged.Order);
    }

    [Fact]
    public void Default_options_and_a_default_token_need_no_cast()
    {
        var document = Open(Tagged, OnTheTree, TwoParagraphs, FirstThenSecond);
        // Both overloads take two arguments: default goes to the one without options, null to the one with them.
        Assert.Equal(TextOrder.Structure, document.ExtractText(0, default).Order);
        Assert.Equal(TextOrder.Structure, document.ExtractText(0, null).Order);
        Assert.Equal(TextOrder.Structure, document.ExtractText(0, new TextExtractionOptions()).Order);
        Assert.Equal(TextOrder.Auto, new TextExtractionOptions().Order);
    }

    // ---------------------------------------------------------------- what the tree does not have

    [Fact]
    public void Untagged_text_that_is_not_an_artifact_stays_after_the_glyph_before_it()
    {
        var content = TwoParagraphs + "\nBT /F1 10 Tf 72 760 Td (Loose) Tj ET";
        var page = Text(Tagged, OnTheTree, content, FirstThenSecond, TextOrder.Structure);
        Assert.Equal("First\nLoose\nSecond", page.Text);
    }

    // ---------------------------------------------------------------- artifacts (14.8.2.2)

    // A running head shown after «First» in the content: the tree never has it.
    private const string Head = "\n/Artifact << /Type /Pagination /Subtype /Header >> BDC BT /F1 10 Tf 72 760 Td (Head) Tj ET EMC";

    [Fact]
    public void An_artifact_goes_at_the_end_of_the_page_in_structure_order()
    {
        var page = Text(Tagged, OnTheTree, TwoParagraphs + Head, FirstThenSecond);
        Assert.Equal(TextOrder.Structure, page.Order);
        Assert.Equal("First\nSecond\nHead", page.Text);
    }

    [Fact]
    public void An_artifact_stays_where_it_is_in_content_order()
    {
        var page = Text(Tagged, OnTheTree, TwoParagraphs + Head, FirstThenSecond, TextOrder.Content);
        Assert.Equal("Second\nFirst\nHead", page.Text);
    }

    [Theory]
    [InlineData("Structure", "First\nSecond")]
    [InlineData("Content", "Second\nFirst")]
    public void Without_artifacts_none_comes_in_either_order(string order, string expected)
    {
        // BMC and BDC, an artifact nested inside tagged content, and tagged content nested inside an artifact.
        var content = TwoParagraphs.Replace("(First) Tj ET", "(First) Tj ET /Artifact BMC BT /F1 10 Tf 72 740 Td (Inner) Tj ET EMC",
                StringComparison.Ordinal)
            + Head + "\n/Artifact BMC /Span << /MCID 5 >> BDC BT /F1 10 Tf 72 40 Td (Foot) Tj ET EMC EMC";
        var options = new TextExtractionOptions { Order = Enum.Parse<TextOrder>(order), Artifacts = false };
        var page = Open(Tagged, OnTheTree, content, FirstThenSecond).ExtractText(0, options);
        Assert.Equal(expected, page.Text);

        var all = Open(Tagged, OnTheTree, content, FirstThenSecond).ExtractText(0, new TextExtractionOptions { Order = options.Order });
        Assert.Equal(order == "Structure" ? "First\nSecond\nInner\nHead\nFoot" : "Second\nFirst\nInner\nHead\nFoot", all.Text);
    }

    [Fact]
    public void Auto_does_not_count_artifacts_against_the_tree()
    {
        // The tree has 11 glyphs and the artifacts 32: without them, it has the whole page.
        var content = TwoParagraphs + "\n/Artifact BMC BT /F1 10 Tf 72 40 Td (Printed on paper of a nice colour) Tj ET EMC";
        var page = Text(Tagged, OnTheTree, content, FirstThenSecond);
        Assert.Equal(TextOrder.Structure, page.Order);
        Assert.Equal("First\nSecond\nPrinted on paper of a nice colour", page.Text);
    }

    [Fact]
    public void An_artifact_inside_a_form_is_an_artifact()
    {
        // The tree reads the page's sequence 1, which draws the form, before «Page».
        var form = FormStream("/Artifact BMC BT /F1 10 Tf 72 680 Td (Form) Tj ET EMC");
        string[] tree = [Root("[7 0 R 8 0 R]"), Element("1"), Element("0")];
        foreach (var order in new[] { TextOrder.Structure, TextOrder.Content })
        {
            var text = FormDocument(form, tree).ExtractText(0, new TextExtractionOptions { Order = order });
            Assert.Equal("Page\nForm", text.Text);
            var without = FormDocument(form, tree).ExtractText(0, new TextExtractionOptions { Order = order, Artifacts = false });
            Assert.Equal("Page", without.Text);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("/RoleMap << /Decoration /Furniture /Furniture /Artifact >>")]
    public void An_Artifact_element_of_PDF_2_makes_its_content_an_artifact(string roleMap)
    {
        // The tree reads «First» first, but under an Artifact element (or a type the role map makes one).
        string type = roleMap.Length == 0 ? "/Artifact" : "/Decoration";
        string[] tree =
        [
            $"<< /Type /StructTreeRoot /K [7 0 R 8 0 R] {roleMap} >>",
            $"<< /Type /StructElem /S {type} /P 6 0 R /Pg 3 0 R /K 1 >>",
            Element("0"),
        ];
        var pdf = Pdf.PagesWithCatalog(Tagged, [$"/MediaBox [0 0 400 800] /Resources << /Font << /F1 5 0 R >> >> {OnTheTree}"],
            [TwoParagraphs], [Helvetica, .. tree]);
        Encoding.ASCII.GetBytes("%PDF-2.0").CopyTo(pdf, 0);
        var document = PdfDocument.Open(pdf.AsMemory());

        var auto = document.ExtractText(0);
        Assert.Equal(TextOrder.Structure, auto.Order);
        Assert.Equal("Second\nFirst", auto.Text);
        Assert.Equal("Second", document.ExtractText(0, new TextExtractionOptions { Artifacts = false }).Text);
        Assert.Equal("Second", document.ExtractText(0, new TextExtractionOptions { Order = TextOrder.Content, Artifacts = false }).Text);
    }

    [Fact]
    public void Untagged_text_before_any_tagged_text_stays_first()
    {
        var content = "BT /F1 10 Tf 72 760 Td (Head) Tj ET\n" + TwoParagraphs;
        var page = Text(Tagged, OnTheTree, content, FirstThenSecond);
        Assert.Equal(TextOrder.Structure, page.Order);
        Assert.Equal("Head\nFirst\nSecond", page.Text);
    }

    // ---------------------------------------------------------------- ActualText of the tree

    [Fact]
    public void ActualText_of_an_element_replaces_its_content_in_any_order()
    {
        string[] tree = [Root("[7 0 R 8 0 R]"), Element("1"), Element("0", extra: "/ActualText (E=mc2)")];
        foreach (var order in new[] { TextOrder.Auto, TextOrder.Content, TextOrder.Structure })
        {
            var page = Text(Tagged, OnTheTree, TwoParagraphs, tree, order);
            Assert.Contains("E=mc2", page.Text, StringComparison.Ordinal);
            Assert.DoesNotContain("Second", page.Text, StringComparison.Ordinal);
        }

        var text = Text(Tagged, OnTheTree, TwoParagraphs, tree);
        Assert.Equal("First\nE=mc2", text.Text);
        // It sits where «Second» was: from 72 to 102 on the baseline at 800 - 700.
        var first = text.Chars.Single(c => c.Text == "E=mc2");
        Assert.Equal(72, first.Bounds.Left, 6);
        Assert.Equal(102, first.Bounds.Right, 6);
    }

    [Fact]
    public void ActualText_of_an_element_wins_over_the_ActualText_inside_it()
    {
        var content = "/P << /MCID 0 /ActualText (inner) >> BDC BT /F1 10 Tf 72 700 Td (Second) Tj ET EMC\n"
            + "/P << /MCID 1 >> BDC BT /F1 10 Tf 72 720 Td (First) Tj ET EMC";
        string[] tree = [Root("[7 0 R 8 0 R]"), Element("1"), Element("0", extra: "/ActualText (outer)")];
        Assert.Equal("First\nouter", Text(Tagged, OnTheTree, content, tree).Text);

        // Without the tree's ActualText the one in the content counts.
        Assert.Equal("First\ninner", Text(Tagged, OnTheTree, content, FirstThenSecond).Text);
    }

    [Fact]
    public void The_outermost_ActualText_in_the_tree_wins()
    {
        // 7 has the text and a kid 8 with its own text, which has MCID 0.
        string[] tree =
        [
            Root("[7 0 R 9 0 R]"), Element("8 0 R", extra: "/ActualText (outer)"), Element("0", extra: "/ActualText (inner)"),
            Element("1"),
        ];
        Assert.Equal("outer\nFirst", Text(Tagged, OnTheTree, TwoParagraphs, tree, TextOrder.Structure).Text);
    }

    [Fact]
    public void One_ActualText_over_several_sequences_gives_its_text_once()
    {
        string[] tree = [Root("[7 0 R]"), Element("[1 0]", extra: "/ActualText (Both)")];
        var page = Text(Tagged, OnTheTree, TwoParagraphs, tree);
        Assert.Equal("Both", page.Text);
    }

    [Fact]
    public void An_empty_ActualText_in_the_tree_takes_the_content_out()
    {
        string[] tree = [Root("[7 0 R 8 0 R]"), Element("1"), Element("0", extra: "/ActualText ()")];
        Assert.Equal("First", Text(Tagged, OnTheTree, TwoParagraphs, tree).Text);
    }

    // ---------------------------------------------------------------- expansion of abbreviations (/E) in the tree

    [Fact]
    public void E_of_an_element_replaces_its_content_in_any_order_only_when_asked()
    {
        string[] tree = [Root("[7 0 R 8 0 R]"), Element("1"), Element("0", extra: "/E (Expanded)")];
        Assert.Equal("First\nSecond", Text(Tagged, OnTheTree, TwoParagraphs, tree).Text);
        Assert.Equal("First\nSecond", Expanded(TwoParagraphs, tree, TextOrder.Structure, false).Text);

        Assert.Equal("First\nExpanded", Expanded(TwoParagraphs, tree, TextOrder.Structure).Text);
        Assert.Equal("Expanded\nFirst", Expanded(TwoParagraphs, tree, TextOrder.Content).Text);
        Assert.Equal("First\nExpanded", Expanded(TwoParagraphs, tree, TextOrder.Auto).Text);

        // It sits where «Second» was.
        var expansion = Expanded(TwoParagraphs, tree, TextOrder.Structure).Chars.Single(c => c.Text == "Expanded");
        Assert.Equal(72, expansion.Bounds.Left, 6);
        Assert.Equal(102, expansion.Bounds.Right, 6);
    }

    [Fact]
    public void ActualText_of_an_element_wins_over_its_E()
    {
        string[] tree = [Root("[7 0 R 8 0 R]"), Element("1"), Element("0", extra: "/E (Expanded) /ActualText (Actual)")];
        Assert.Equal("First\nActual", Expanded(TwoParagraphs, tree, TextOrder.Structure).Text);
    }

    [Fact]
    public void Only_the_outermost_of_E_and_ActualText_in_the_tree_counts()
    {
        // 7 has an /E and a kid 8 with an ActualText, which has MCID 0.
        string[] tree =
        [
            Root("[7 0 R 9 0 R]"), Element("8 0 R", extra: "/E (outer)"), Element("0", extra: "/ActualText (inner)"),
            Element("1"),
        ];
        Assert.Equal("outer\nFirst", Expanded(TwoParagraphs, tree, TextOrder.Structure).Text);
        // Without the option the /E is not there, and the ActualText inside counts.
        Assert.Equal("inner\nFirst", Expanded(TwoParagraphs, tree, TextOrder.Structure, false).Text);

        // An /E inside an ActualText is already replaced.
        string[] inside =
        [
            Root("[7 0 R 9 0 R]"), Element("8 0 R", extra: "/ActualText (outer)"), Element("0", extra: "/E (inner)"),
            Element("1"),
        ];
        Assert.Equal("outer\nFirst", Expanded(TwoParagraphs, inside, TextOrder.Structure).Text);
    }

    [Fact]
    public void An_empty_E_in_the_tree_keeps_the_content()
    {
        string[] tree = [Root("[7 0 R 8 0 R]"), Element("1"), Element("0", extra: "/E ()")];
        Assert.Equal("First\nSecond", Expanded(TwoParagraphs, tree, TextOrder.Structure).Text);
    }

    [Fact]
    public void E_in_the_content_of_a_tagged_page_is_expanded_in_structure_order()
    {
        var content = "/P << /MCID 0 /E (Expanded) >> BDC BT /F1 10 Tf 72 700 Td (Second) Tj ET EMC\n"
            + "/P << /MCID 1 >> BDC BT /F1 10 Tf 72 720 Td (First) Tj ET EMC";
        Assert.Equal("First\nExpanded", Expanded(content, FirstThenSecond, TextOrder.Structure).Text);
        Assert.Equal("First\nSecond", Expanded(content, FirstThenSecond, TextOrder.Structure, false).Text);
    }

    private static PageText Expanded(string content, string[] tree, TextOrder order, bool expand = true) =>
        Open(Tagged, OnTheTree, content, tree).ExtractText(0, new TextExtractionOptions { Order = order, ExpandAbbreviations = expand });

    [Fact]
    public void ActualText_of_a_figure_goes_where_its_image_is()
    {
        var content = TwoParagraphs
            + "\n/Figure << /MCID 2 >> BDC q 50 0 0 20 100 600 cm BI /W 1 /H 1 /CS /G /BPC 8 /F /AHx ID 00> EI Q EMC";
        string[] tree = [Root("[7 0 R 8 0 R 9 0 R]"), Element("1"), Element("0"), Element("2", extra: "/ActualText (Fig)")];
        var page = Text(Tagged, OnTheTree, content, tree);
        Assert.Equal("First\nSecond\nFig", page.Text);
        var figure = page.Chars.Single(c => c.Text == "Fig");
        Assert.Equal(new TextBounds(100, 180, 150, 200), Round(figure.Bounds));
    }

    [Fact]
    public void ActualText_across_two_pages_goes_on_the_first()
    {
        // 1 catalog, 2 pages, 3 and 5 the pages, 4 and 6 their content, 7 the font, 8 the root, 9 the element.
        const string resources = "/MediaBox [0 0 400 800] /Resources << /Font << /F1 7 0 R >> >>";
        var pdf = Pdf.PagesWithCatalog("/StructTreeRoot 8 0 R /MarkInfo << /Marked true >>",
            [resources + " /StructParents 0", resources + " /StructParents 1"],
            ["/P << /MCID 0 >> BDC BT /F1 10 Tf 72 700 Td (Start) Tj ET EMC", "/P << /MCID 0 >> BDC BT /F1 10 Tf 72 700 Td (End) Tj ET EMC"],
            Helvetica, "<< /Type /StructTreeRoot /K 9 0 R >>",
            "<< /Type /StructElem /S /P /P 8 0 R /K [<< /Type /MCR /Pg 3 0 R /MCID 0 >> << /Type /MCR /Pg 5 0 R /MCID 0 >>] /ActualText (Whole) >>");
        var document = PdfDocument.Open(pdf.AsMemory());
        Assert.Equal("Whole", document.ExtractText(0).Text);
        Assert.Equal("", document.ExtractText(1).Text);
    }

    // ---------------------------------------------------------------- broken trees

    [Fact]
    public void A_tree_that_loops_is_read_once()
    {
        // 8 lists 7 as its kid, and 7 lists 8.
        string[] tree = [Root("[7 0 R 8 0 R]"), Element("[1 8 0 R]"), Element("[0 7 0 R]")];
        var page = Text(Tagged, OnTheTree, TwoParagraphs, tree);
        Assert.Equal("First\nSecond", page.Text);
        Assert.Equal(TextOrder.Structure, page.Order);
    }

    [Theory]
    [InlineData("<< /Type /StructTreeRoot /K 99 0 R >>")]
    [InlineData("<< /Type /StructTreeRoot /K /Nothing >>")]
    [InlineData("<< /Type /StructTreeRoot /K [(text) 3.5 -1 true null] >>")]
    [InlineData("(not a dictionary)")]
    public void A_broken_tree_gives_the_content_order(string root)
    {
        var page = Text(Tagged, OnTheTree, TwoParagraphs, [root, Element("1"), Element("0")]);
        Assert.Equal("Second\nFirst", page.Text);
        Assert.Equal(TextOrder.Content, page.Order);
    }

    [Fact]
    public void MaxStructureElements_stops_reading_the_tree()
    {
        string[] tree = [Root("[7 0 R 8 0 R]"), Element("1"), Element("0", extra: "/ActualText (Z)")];
        Assert.Equal("First\nZ", Text(Tagged, OnTheTree, TwoParagraphs, tree).Text);

        // With one element, the second one and its ActualText are not read, and the tree has too little for Auto.
        var cut = Text(Tagged, OnTheTree, TwoParagraphs, tree, limits: new DecodeLimits { MaxStructureElements = 1 });
        Assert.Equal("Second\nFirst", cut.Text);
        Assert.Equal(TextOrder.Content, cut.Order);
    }

    // ---------------------------------------------------------------- sequences inside forms (MCR with /Stm)

    // The page shows «Page» as MCID 0, then draws the form 9 inside its MCID 1. The form shows «Form» as its own MCID 0.
    private const string PageAndForm =
        "/P << /MCID 0 >> BDC BT /F1 10 Tf 72 720 Td (Page) Tj ET EMC /P << /MCID 1 >> BDC /Fm Do EMC";

    private static readonly string Form = FormStream("/P << /MCID 0 >> BDC BT /F1 10 Tf 72 680 Td (Form) Tj ET EMC");

    private const string FormMark = "<< /Type /MCR /Pg 3 0 R /Stm 9 0 R /MCID 0 >>";

    [Theory]
    [InlineData("[7 0 R 8 0 R]", "Form#Page")]
    [InlineData("[8 0 R 7 0 R]", "Page#Form")]
    public void A_sequence_inside_a_form_goes_where_its_mcr_is(string order, string expected)
    {
        var text = FormText(Root(order), Element(FormMark), Element("[0 1]"));
        Assert.Equal(expected.Replace('#', '\n'), text.Text);
    }

    [Fact]
    public void Without_an_mcr_for_the_form_its_content_keeps_the_sequence_of_the_page_around_it()
    {
        var text = FormText(Root("[7 0 R 8 0 R]"), Element("1"), Element("0"));
        Assert.Equal("Form\nPage", text.Text);
    }

    [Fact]
    public void The_actual_text_of_an_element_replaces_its_sequence_inside_a_form()
    {
        var text = FormText(Root("[7 0 R 8 0 R]"), Element(FormMark, extra: "/ActualText (Replaced)"), Element("[0 1]"));
        Assert.Equal("Replaced\nPage", text.Text);
    }

    // ---------------------------------------------------------------- helpers

    private static string FormStream(string data) =>
        $"<< /Type /XObject /Subtype /Form /BBox [0 0 400 800] /Resources << /Font << /F1 5 0 R >> >> /Length {data.Length} >>\nstream\n{data}\nendstream";

    /// <summary>The page of <see cref="PageAndForm"/> with the tree in objects 6 to 8 and the form as object 9.</summary>
    private static PageText FormText(params string[] tree) =>
        FormDocument(Form, tree).ExtractText(0, new TextExtractionOptions { Order = TextOrder.Structure });

    /// <summary>The page of <see cref="PageAndForm"/> with the tree from object 6 and <paramref name="form"/> after it.</summary>
    private static PdfDocument FormDocument(string form, params string[] tree)
    {
        var pdf = Pdf.PagesWithCatalog(Tagged,
            ["/MediaBox [0 0 400 800] /Resources << /Font << /F1 5 0 R >> /XObject << /Fm 9 0 R >> >> /StructParents 0"],
            [PageAndForm], [Helvetica, .. tree, form]);
        return PdfDocument.Open(pdf.AsMemory());
    }

    // 1 catalog, 2 pages, 3 the page, 4 its content, 5 the font, 6 the root of the tree, 7 and on the elements.
    private static string Root(string kids) => $"<< /Type /StructTreeRoot /K {kids} >>";

    private static string Element(string kids, string page = "3 0 R", string extra = "") =>
        $"<< /Type /StructElem /S /P /P 6 0 R /Pg {page} /K {kids} {extra}>>";

    private static PdfDocument Open(string catalog, string pageEntries, string content, string[] objects, DecodeLimits? limits = null)
    {
        var pdf = Pdf.PagesWithCatalog(catalog, [$"/MediaBox [0 0 400 800] /Resources << /Font << /F1 5 0 R >> >> {pageEntries}"],
            [content], [Helvetica, .. objects]);
        return PdfDocument.Open(pdf.AsMemory(), new PdfOpenOptions { Limits = limits });
    }

    private static PageText Text(string catalog, string pageEntries, string content, string[] objects, TextOrder? order = null,
        DecodeLimits? limits = null)
    {
        var document = Open(catalog, pageEntries, content, objects, limits);
        var text = order is { } o ? document.ExtractText(0, new TextExtractionOptions { Order = o }) : document.ExtractText(0);
        var spelled = new StringBuilder();
        foreach (var c in text.Chars)
        {
            Assert.Equal(spelled.Length, c.Index);
            spelled.Append(c.Text);
        }

        Assert.Equal(text.Text, spelled.ToString());
        return text;
    }

    private static TextBounds Round(TextBounds b) =>
        new(Math.Round(b.Left, 6), Math.Round(b.Top, 6), Math.Round(b.Right, 6), Math.Round(b.Bottom, 6));
}
