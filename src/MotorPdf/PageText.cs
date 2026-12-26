namespace MotorPdf;

/// <summary>The text of a page, as <see cref="PdfDocument.ExtractText(int, TextExtractionOptions, CancellationToken)"/> gives it.</summary>
public sealed class PageText
{
    internal PageText(string text, IReadOnlyList<TextChar> chars, bool isComplete, TextOrder order)
    {
        Text = text;
        Chars = chars;
        IsComplete = isComplete;
        Order = order;
    }

    /// <summary>
    /// The order the text is in: <see cref="TextOrder.Content"/> or <see cref="TextOrder.Structure"/>, never
    /// <see cref="TextOrder.Auto"/>.
    /// </summary>
    public TextOrder Order { get; }

    /// <summary>
    /// The text in the order the page shows it, one line of the page per line of text. Spaces between words that the
    /// file leaves out (it moves the next word instead) are put back.
    /// </summary>
    public string Text { get; }

    /// <summary>
    /// Every character of <see cref="Text"/>, in the same order: each one says where it sits on the page.
    /// Together they spell <see cref="Text"/> exactly.
    /// </summary>
    public IReadOnlyList<TextChar> Chars { get; }

    /// <summary>
    /// False when a limit cut the page short: <see cref="DecodeLimits.MaxTextCharactersPerPage"/> or
    /// <see cref="DecodeLimits.MaxOperatorsPerPage"/>. The text is then the part read before the limit.
    /// </summary>
    public bool IsComplete { get; }
}

/// <summary>One character of a page's text: a glyph, or a space or line break that follows from where the glyphs are.</summary>
/// <param name="Text">
/// The character. It can be more than one letter (a ligature such as «fi» gives two), or U+FFFD when the font gives
/// no way to know which character a glyph is.
/// </param>
/// <param name="Index">Where <paramref name="Text"/> starts in <see cref="PageText.Text"/>.</param>
/// <param name="Bounds">
/// The box of the glyph in points, on the page as it is shown (after /Rotate), with the origin at the top left, so it
/// matches the image of <see cref="PdfDocument.RenderPage(int, RenderOptions?, CancellationToken)"/> scaled by
/// <see cref="RenderOptions.Scale"/>. It goes from the descent to the ascent of the font. For an added space it is
/// the gap, and for an added line break, an empty box at the end of the line.
/// </param>
/// <param name="FontSize">The font size as it ends up on the page, in points.</param>
/// <param name="FontName">The name of the font without the subset prefix (ABCDEF+), or an empty string.</param>
/// <param name="Invisible">The glyph is in the file but not painted (render mode 3 or 7), as in scanned pages with a text layer.</param>
/// <param name="Added">A space or line break that is not on the page as a glyph.</param>
public readonly record struct TextChar(string Text, int Index, TextBounds Bounds, double FontSize, string FontName, bool Invisible, bool Added);

/// <summary>A box on the page in points, with the origin at the top left and y going down.</summary>
/// <param name="Left">The left side.</param>
/// <param name="Top">The top side.</param>
/// <param name="Right">The right side.</param>
/// <param name="Bottom">The bottom side.</param>
public readonly record struct TextBounds(double Left, double Top, double Right, double Bottom)
{
    /// <summary>The width, Right - Left.</summary>
    public double Width => Right - Left;

    /// <summary>The height, Bottom - Top.</summary>
    public double Height => Bottom - Top;
}

/// <summary>The order in which <see cref="PdfDocument.ExtractText(int, TextExtractionOptions, CancellationToken)"/> gives the text.</summary>
public enum TextOrder
{
    /// <summary>
    /// The structure tree when the document is tagged and the tree is trusted for the page: /MarkInfo says /Marked
    /// true and not /Suspects true, the page has /StructParents, and the tree reaches at least half of its glyphs that
    /// are not artifacts.
    /// Otherwise the content order.
    /// </summary>
    Auto,

    /// <summary>The order the content shows the glyphs in, which for most files is the reading order.</summary>
    Content,

    /// <summary>
    /// The reading order of the structure tree (14.7), even when the tree is poor. Untagged content stays right after
    /// the glyph that comes before it in the content. Artifacts, such as running heads and page numbers, go at the end
    /// of the page (see <see cref="TextExtractionOptions.Artifacts"/>). A page the tree says nothing about keeps the
    /// content order.
    /// </summary>
    Structure,
}

/// <summary>How <see cref="PdfDocument.ExtractText(int, TextExtractionOptions, CancellationToken)"/> reads the text.</summary>
public sealed class TextExtractionOptions
{
    internal static TextExtractionOptions Default { get; } = new();

    /// <summary>The order of the text. The default is <see cref="TextOrder.Auto"/>.</summary>
    public TextOrder Order { get; init; } = TextOrder.Auto;

    /// <summary>
    /// Whether the text of the visible annotations comes too, such as what is filled in the form fields: the text of
    /// the same appearances that rendering draws, including the ones made for fields and annotations that have none.
    /// Hidden annotations, those with NoView, those of unknown types with Invisible, those in a hidden layer and pop-ups
    /// are left out. Each one starts a line of its own, after the page content in the order of /Annots. The default
    /// is true.
    /// </summary>
    public bool Annotations { get; init; } = true;

    /// <summary>
    /// Whether the artifacts come too: the content marked as /Artifact (14.8.2.2), such as running heads, footers, page
    /// numbers and watermarks, and also layout and background text, and in PDF 2.0 what the structure tree puts under
    /// an Artifact element. Every type of artifact is treated alike, and false leaves them all out, in every order. In
    /// structure order they come at the end of the page, after the content and the annotations, in the order of the
    /// content. In content order they stay where they are. The default is true.
    /// </summary>
    public bool Artifacts { get; init; } = true;

    /// <summary>
    /// Whether the expansion of an abbreviation (/E, 14.9.5) replaces it, so that "Dr." comes as "Doctor". It works
    /// like an /ActualText, in the properties of marked content and in the elements of the structure tree, in every
    /// order: its text goes where the first replaced character was, with a box that covers them all. An /ActualText
    /// in the same place wins, the outermost replacement wins, and an empty /E replaces nothing. The default is false,
    /// so the text is what the page shows.
    /// </summary>
    public bool ExpandAbbreviations { get; init; }
}
