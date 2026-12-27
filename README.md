# MotorPdf

MotorPdf reads PDF files and draws their pages as images. It is written from scratch in C# for .NET 10, following
ISO 32000-2 (PDF 2.0). There is no other PDF reader underneath: the parser, the filters, the fonts, the colour
spaces, the transparency model and the rasterizer are all part of this repository. It uses only the .NET base
library, with no NuGet packages, and its libraries are marked as compatible with NativeAOT.

It can also extract the text of a page, with the position of each character.

## Use

Build it with the .NET 10 SDK:

```
dotnet build -c Release
```

The library has one entry point, `PdfDocument`:

```csharp
using MotorPdf;

var document = PdfDocument.Open("file.pdf");
var page = document.RenderPage(0, new RenderOptions { Scale = 2 });
// page.Rgba holds page.Width * page.Height pixels, 4 bytes each (RGBA)
string text = document.ExtractText(0).Text;
```

`Scale` is pixels per point, so 1 gives 72 pixels per inch and 2 gives 144. `PdfOpenOptions` takes a password or a
certificate for encrypted files and the limits for damaged or hostile ones.

`tools/PdfToPng` is a small program built only on that public API. It draws one page (counting from 1) to a PNG:

```
dotnet run -c Release --project tools/PdfToPng -- file.pdf 1 page.png 2
```

## How it was measured

Every page was drawn at 72 pixels per inch by MotorPdf, by Poppler (`pdftoppm` 24.08.0) and by MuPDF 1.26.12, on
commit 477f403. Both images of a pair get a one-pixel blur, and a pixel counts as different when the difference of the
two images, converted to grey, is 40 or more out of 255. The distance between two images is the share of different
pixels. Up to five pages were drawn per file. Pages that neither Poppler nor MuPDF can draw are left out, and so is one
page of the pdf.js suite (`issue19517.pdf`) whose image is too large for the comparison script. MotorPdf drew every
page that was left.

| Test files | Files | Pages | Drawn | Within 1% of Poppler | Within 1% of MuPDF | Within 1% of the closer | Within 0.1% of the closer | Poppler and MuPDF within 1% |
|---|---|---|---|---|---|---|---|---|
| pdf.js test suite (`test/pdfs`, v6.5.438) | 1077 | 1273 | 1273 | 76.4% | 92.5% | 94.7% | 90.3% | 69.2% |
| pypdf sample files (`py-pdf/sample-files`) | 41 | 77 | 77 | 87.0% | 98.7% | 98.7% | 97.4% | 87.0% |
| PDFium test files (`pdfium_tests`, `fx` folders) | 406 | 469 | 469 | 86.8% | 97.4% | 99.6% | 90.6% | 84.6% |

"The closer" is whichever of the two references is nearer for that page. Each share counts only the pages where that
reference could draw. The last column is there for scale: the two references disagree with each other more often than
MotorPdf disagrees with the closer one.

The script is in [tools/compare](tools/compare), with the list of files of each suite. The test files are not in this
repository and are downloaded apart. Poppler's `pdftoppm`, PyMuPDF (which brings MuPDF, under AGPL) and Pillow are
installed apart too: the script only runs them and reads their images.

## Known limits

[docs/COVERAGE.md](docs/COVERAGE.md) lists every part of ISO 32000-2 that matters for reading and drawing, with its
state and its tests. What is not done yet is marked there as planned, with the reason. XFA forms are out of scope for
now, and entries the standard lets a reader ignore are ignored when drawing.

[docs/DECISIONS.md](docs/DECISIONS.md) lists the few places where the code leaves out an analyzer rule or the limit
of 100 lines per function, and why.

## Licence

MotorPdf is under the MIT licence, see [LICENSE](LICENSE). It contains no code from other projects. Some published
data tables, a few numeric coefficients and some substitute fonts are compiled in. Each one is listed with its
source and its licence in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
