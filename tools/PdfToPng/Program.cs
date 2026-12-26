// pdftopng FILE.pdf PAGE OUTPUT.png [SCALE] [PASSWORD]
//
// Draws one page (counting from 1) and writes it as a PNG. SCALE is pixels per point: 1 gives 72 pixels per inch.
// It uses only the public API of MotorPdf, and it is the program published with NativeAOT to check the engine.
// MOTORPDF_FUENTES_CJK, if set, gives the CJK font for PdfOpenOptions.CjkFontPath (see DESCARGAS.md).
using System.Globalization;
using MotorPdf;
using MotorPdf.PdfToPng;

if (args.Length < 3)
{
    Console.Error.WriteLine("usage: pdftopng FILE.pdf PAGE OUTPUT.png [SCALE] [PASSWORD]");
    return 2;
}
var ci = CultureInfo.InvariantCulture;
if (!int.TryParse(args[1], NumberStyles.Integer, ci, out int pageNumber) || pageNumber < 1)
{
    Console.Error.WriteLine("PAGE must be a number from 1");
    return 2;
}
double scale = 1;
if (args.Length > 3 && (!double.TryParse(args[3], NumberStyles.Float, ci, out scale) || !(scale > 0) || scale > 100))
{
    Console.Error.WriteLine("SCALE must be a number above 0 and up to 100");
    return 2;
}

try
{
    var document = PdfDocument.Open(args[0], new PdfOpenOptions
    {
        Password = args.Length > 4 ? args[4] : null,
        CjkFontPath = Environment.GetEnvironmentVariable("MOTORPDF_FUENTES_CJK") is { Length: > 0 } cjk ? cjk : null,
    });
    if (pageNumber > document.PageCount)
    {
        Console.Error.WriteLine($"the document has {document.PageCount} pages");
        return 1;
    }
    var size = document.GetPageSize(pageNumber - 1);
    var page = document.RenderPage(pageNumber - 1, new RenderOptions { Scale = scale });
    Png.Write(args[2], page.Width, page.Height, page.Rgba);
    Console.WriteLine(string.Format(ci, "page {0} of {1}: {2:0.##} x {3:0.##} pt, {4} x {5} px",
        pageNumber, document.PageCount, size.Width, size.Height, page.Width, page.Height));
    return 0;
}
catch (Exception ex) when (ex is PdfFormatException or PdfEncryptionException or PdfLimitException or IOException or UnauthorizedAccessException)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}
