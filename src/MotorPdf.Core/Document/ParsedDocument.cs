using System.Security.Cryptography.X509Certificates;
namespace MotorPdf.Core;

/// <summary>
/// An open PDF: the file, the catalog and the flattened list of pages.
/// Opening repairs damaged input. It throws only for limits, cancellation, encryption, and a file with no catalog and
/// no page (PdfFormatException).
/// Once open, its pages can be drawn by several threads at once.
/// </summary>
internal sealed class ParsedDocument
{
    private readonly List<PdfPage> _pages;

    private ParsedDocument(PdfFile file, EngineParts parts, List<PdfPage> pages)
    {
        File = file;
        Parts = parts;
        _pages = pages;
    }

    public PdfFile File { get; }
    public EngineParts Parts { get; }
    public IReadOnlyList<PdfPage> Pages => _pages;

    /// <summary>Fonts and decoded images shared by the pages.</summary>
    public DocumentCaches Caches { get; } = new();

    /// <summary>
    /// Opens a document. <paramref name="password"/> is the user or owner password of an encrypted file.
    /// Without it the empty password is tried, which opens most encrypted files.
    /// <paramref name="cancellation"/> stops the opening only. <paramref name="certificate"/>, with its private key,
    /// opens files encrypted for certificates. <paramref name="privateKeyPkcs8"/>, when given, is its private key
    /// (unencrypted PKCS#8), for the keys .NET cannot keep in a certificate. It is only read.
    /// </summary>
    public static ParsedDocument Open(ReadOnlyMemory<byte> data, EngineParts parts, string? password = null,
        CancellationToken cancellation = default, X509Certificate2? certificate = null,
        byte[]? privateKeyPkcs8 = null)
    {
        using var scope = DecodeLimits.UseCancellation(cancellation);
        var file = PdfFile.Open(data, parts.Filters, parts.Limits, password, certificate, privateKeyPkcs8);
        file.CjkFontPath = parts.CjkFontPath;
        var pages = PageTree.Flatten(file);
        if (pages.Count == 0)
        {
            // Broken or missing /Pages: use every /Type /Page object in file order, as MuPDF and pdf.js do. Each still
            // inherits from the /Pages nodes above it, if its /Parent leads to any.
            foreach (var (_, dict) in file.FindObjectsOfType("Page"))
                pages.Add(PdfPage.Create(file, dict, PageTree.Inherited.FromParents(file, dict)));
        }
        // Nothing to read: no catalog, not in the trailer nor by searching the file, and no page either.
        // A catalog with no pages opens with none.
        if (file.Root is null && pages.Count == 0)
            throw new PdfFormatException("no document catalog and no page were found, not in the trailer nor by searching the file");
        return new ParsedDocument(file, parts, pages);
    }
}
