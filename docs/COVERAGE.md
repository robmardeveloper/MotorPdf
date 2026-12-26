# Coverage of ISO 32000-2

This document lists the parts of ISO 32000-2:2020 (PDF 2.0) that matter for reading a file, drawing its pages and
extracting their text. Each row gives the clause of the standard, the state in MotorPdf and the test classes that
cover it.

The states are:

- **done**: implemented and tested.
- **done: ignored when drawing, as the standard allows**: the entry is accepted and does not change the page. The
  row names the clause that allows it.
- **planned (engine)**: work for the engine that is not done yet.
- **planned (viewer)**: only makes sense in an interactive viewer, not in a library that draws a page to an image.
- **planned (common readers)**: the standard does not say how it looks, and the plan is to draw it as common
  readers do.
- **out of scope for now**: not planned, with the reason.

The tests are in [tests](../tests). A row with no test class has no test of its own.

## File and syntax

| Feature | Clause | State | Tests |
|---|---|---|---|
| Lexer and objects, literal and hexadecimal strings, names with #xx | 7.2–7.3 | done | LexerAndParserTests |
| Junk where a dictionary key should be | 7.3.7 | done. Own decision: only that word or object is skipped and reading goes on with the next key. It happens with names that contain a space, such as /Arial,Unicode MS | LexerAndParserTests |
| xref tables, xref streams, hybrid files, incremental updates | 7.5 | done | FileTests |
| Object streams | 7.5.7 | done | FileTests |
| Repair of broken files (rebuild the xref, wrong lengths, missing endstream) | — | done. Without endstream the data ends at endobj, with a right /Length, a wrong one or none | FileTests |
| Page tree with inherited Resources, MediaBox, CropBox and Rotate | 7.7.3 | done. The CropBox is inherited level by level, a page can change it and it is clipped to its own MediaBox | PageTests |
| Damaged page tree: /Kids with a single reference and a /Count that does not match | 7.7.3.2 | done. The number of pages is the number found by walking the tree, not /Count. A /Kids that is a bare reference instead of an array is read as an array of one child, only if it leads to a page or a node | PageTests |
| /Root that is not a catalog, and pages found outside the tree | 7.7.2, 7.7.3.4 | done. Own decision: if /Root leads to a dictionary that is not a catalog, the file is repaired as if /Root were missing and the catalog found in the file is used | PageTests |
| CropBox, Rotate, UserUnit | 14.11, 7.7.3 | done | InterpreterTests, PdfDocumentTests |
| Streams with their data in an external file (/F, /FFilter, /FDecodeParms) | 7.3.8.2 | done, in its short form: with /F the bytes of the stream itself do not count and external files are not read, so the stream is empty. A null /F changes nothing | FileTests |
| Limits and cancellation | — | done. MaxDecodedStreamBytes (512 MiB by default) is the memory one decoding may reserve, counting its live copies, which leaves about 256 MiB of useful output. Image codecs count the same way, with their intermediate buffers. The calls of PdfDocument take a cancellation token | CompressionFilterTests, ImageMemoryTests, InterpreterTests, Jbig2Tests |
| Pages bigger than MaxImagePixels at the requested scale | — | done. A configurable limit: `PdfOpenOptions.Limits` takes a `DecodeLimits` whose `MaxImagePixels` is 100 million pixels by default. A bigger page gives PdfLimitException, and the caller can lower the scale or raise the limit | PdfDocumentTests |
| /Version in the catalog | 7.7.2 | done: ignored when drawing, as the standard allows. It only says which version of the standard the file follows, and 7.7.2 does not make it change how a page is drawn | |
| Linearized files, loaded in parts | Annex F | planned (viewer). The library gets the whole file (path, stream or memory) and reads a linearized file as a normal one. Drawing the first page before the rest arrives only makes sense in a viewer | |
| Extensions dictionary (/Extensions) | 7.12 | done: ignored when drawing, as the standard allows. 7.12 makes it information about the extensions the file uses, and what changes the page is in keys that are read | |
| Name trees, number trees, dates | 7.9.4, 7.9.6, 7.9.7 | planned (viewer). They hold destinations, attachments, page labels and JavaScript, which do not change the image of a page | |

## Filters

| Feature | Clause | State | Tests |
|---|---|---|---|
| FlateDecode and LZWDecode with PNG and TIFF predictors, EarlyChange | 7.4.4 | done. Colors takes any value from 1, as table 8 asks. A value so big that the row does not fit goes to the size limit | CompressionFilterTests |
| ASCIIHexDecode, ASCII85Decode, RunLengthDecode | 7.4.2–7.4.5 | done. Own decision: ASCIIHex and ASCII85 accept what the standard calls an error when the stream can still be read. Characters outside the alphabet are skipped and a missing end marker is accepted | SimpleFilterTests |
| BrotliDecode | — (proposed extension) | done. It is not part of ISO 32000-2:2020 but a proposed extension for PDF 2.0. It uses the Brotli decoder of .NET (System.IO.Compression), with no packages, and the same predictors and memory limit as Flate | BrotliFileTests, CompressionFilterTests, FileTests |
| A single DecodeParms dictionary with several filters | 7.3.8.2 (table 5) | planned (common readers). The standard asks for an array with one entry per filter. Today a lone dictionary with several filters is dropped and each filter runs without parameters | |
| Decoded length (/DL) | 7.3.8.2 | done: ignored when drawing, as the standard allows. 7.3.8.2 gives it as a hint to reserve memory. The size is bounded by MaxDecodedStreamBytes | |
| CCITTFaxDecode: G3 1D, G3 2D, G4, every /DecodeParms entry | 7.4.6 | done | ImageCodecTests |
| JBIG2Decode: segment headers (embedded and file organisation), page, stripes and combination operators, JBIG2Globals | 7.4.7 | done. If the stream or the Globals bring the file header, which they should not, it is skipped | Jbig2Tests |
| JBIG2Decode: generic region, MMR and arithmetic (templates 0 to 3, TPGDON, adaptive pixels, unknown length) | 7.4.7 | done | Jbig2Tests |
| JBIG2Decode: refinement region (templates 0 and 1, TPGRON, on an intermediate region or on the page) | 7.4.7 | done | Jbig2Tests |
| JBIG2Decode: symbol dictionaries (arithmetic and Huffman, refinement and aggregation, MMR or uncompressed collective bitmap, reused contexts), text regions (four corners, transposed, stripes, refined instances), standard and user Huffman tables | 7.4.7 | done | Jbig2Tests |
| JBIG2Decode: pattern dictionaries (MMR and arithmetic) and halftone regions (grey-scale image in Gray-coded bit planes, rotated grid or fractional offset, HSKIP, operators, intermediate region) | 7.4.7 | done | Jbig2Tests |
| DCTDecode: baseline and progressive, Adobe APP14, ColorTransform, CMYK | 7.4.8 | done | ImageCodecTests |
| JPXDecode: every progression order, SMaskInData, palettes, own colour spaces | 7.4.9 | done | ImageTests, JpxCodecTests, JpxConformanceTests, MqDecoderTests, PdfDocumentTests |
| Crypt | 7.4.10 | done | EncryptionTests |

## Encryption

| Feature | Clause | State | Tests |
|---|---|---|---|
| Standard security handler R2–R6, RC4 and AES-128/256, empty password | 7.6 | done. V4 crypt filters with a name of their own (such as RC4CF in /CF, used by /StrF or by /Crypt in a stream) are read | EncryptionTests |
| Opening with a user or owner password given by the caller | 7.6.4 | done. In AES-256 the password goes in UTF-8 without SASLprep (see below) | EncryptionTests |
| Only the embedded files encrypted (/StmF and /StrF Identity, /EFF with a filter) | 7.6.6 | done. Own decision: the document opens without the password whatever /AuthEvent says, because nothing else encrypted has to be read. The same with the public-key handler and no certificate | EmbeddedFileEncryptionTests |
| Public-key handler with RSA certificates (adbe.pkcs7.s4 and s5, RC4, AES-128 and AES-256, PKCS#1 v1.5 and OAEP) | 7.6.5 | done. The CMS envelope is read with System.Formats.Asn1 from .NET, with no packages. The certificate goes in PdfOpenOptions.Certificate | PublicKeyEncryptionTests |
| Public key with elliptic-curve recipients P-256, P-384 and P-521 (KeyAgreeRecipientInfo, ephemeral-static ECDH, X9.63 KDF with SHA-1 to SHA-512, AES Key Wrap) | 7.6.5 | done. With ECDiffieHellman from .NET. The KDF and the RFC 3394 unwrap are written in the engine | PublicKeyEncryptionTests |
| Public key with X25519 and X448 (RFC 8418: ephemeral-static agreement, X9.63 KDF, AES Key Wrap) | 7.6.5 | done. .NET does not bring them, so the RFC 7748 Montgomery ladder is in the engine (with BigInteger, with no constant-time guarantee, because it only decrypts with the user's own key) | MontgomeryTests, PublicKeyEncryptionTests |
| Public key with compressed points and an originator with a static key | 7.6.5 | done. A compressed point (0x02 or 0x03 and the X) is completed with the square root modulo p, which is a power when p mod 4 = 3 (P-256, P-384 and P-521). With a static key the sender's certificate is looked up in originatorInfo | PublicKeyEncryptionTests |
| Private key apart, in plain PEM or in PKCS#8 encrypted with a password | 7.6.5 | done. PdfOpenOptions.PrivateKeyPem takes the text of the key file, with PRIVATE KEY, ENCRYPTED PRIVATE KEY, RSA PRIVATE KEY or EC PRIVATE KEY. The first key block is used, even if the certificate comes first. PrivateKeyPassword opens the encrypted one | PdfDocumentTests, PrivateKeyPemTests |
| SASLprep of AES-256 passwords | 7.6.4.3.3 | planned (engine). It needs NFKC normalisation, which .NET does not do with invariant globalisation, so the engine would need its own tables. It only matters for passwords with characters that change when normalised | |
| Unencrypted wrapper document (PDF 2.0, the encrypted document goes as an embedded file) | 7.6.7 | planned (engine). Today the wrapper opens, and it is a normal PDF | |

## Graphics state and paths

| Feature | Clause | State | Tests |
|---|---|---|---|
| q/Q, cm, full ExtGState | 8.4 | done. gs sets LW, LC, LJ, ML and D, and q/Q restores them. A state that does not exist changes nothing. Alpha, blending, overprint and transfer have their own rows below | InterpreterTests |
| Paths, nonzero and even-odd filling, clipping | 8.5 | done. f and b with nonzero, f*, B* and b* with even-odd. W and W* clip after the path is painted | ClipTests, DeviceTests, FillTests, InterpreterTests |
| Clipping with an upright rectangle | 8.5.4 | done. A clip whose path is a rectangle with horizontal and vertical sides on the device (W or W*, also turned a quarter turn) clips to whole pixels, without antialiasing | ClipTests |
| Stroke: width, caps, joins, miter limit, dashes, zero-width strokes | 8.4.3 | done. w, J, j, M and d reach the stroke. Values out of range are corrected (width as an absolute value, caps and joins to 0..2, miter at least 1, an all-zero dash as a solid line). Width 0 is the thinnest line, one pixel | InterpreterTests, StrokeTests |
| Stroke adjustment (SA) | 10.7.5 | done. With SA on and a matrix that only scales both axes the same, flips or turns by right angles, the width is rounded to whole pixels and horizontal and vertical segments move less than half a pixel to cover whole rows or columns | InterpreterTests, StrokeAdjustTests |
| Flatness (FL, i) | 10.7.2 | done: ignored when drawing, as the standard allows. 10.7.2 leaves the precision of curves to the device. Curves are always flattened into straight segments less than 0.05 device pixels away from the curve | |
| Smoothness (SM) | 10.7.3 | done: ignored when drawing, as the standard allows. 10.7.3 leaves the precision of shadings to the device. Meshes (types 4 to 7) are computed at each pixel, and axial and radial shadings read the colour from a table of 1024 colours of the function | |
| Overprint (OP, op, OPM) | 8.6.7 | done. Simulated when RenderOptions.SimulateOverprint asks for it, and by default only in PDF/X documents. Inside a group that blends in CMYK (also the page group) the inks are kept apart | DeviceColourTests, InterpreterTests, PdfDocumentTests |
| Spot ink planes in CMYK groups (overprint simulation) | 8.6.7, 8.6.6.4, 11.7.4 | done. With simulation on, each spot ink painted inside a group that blends in CMYK (also the page) has a plane of its own, one byte per pixel, like the four process inks | IccProfileTests, SpotInkTests |
| Transfer functions (TR, TR2) | 10.5, 11.7.5.2 | done. TR2 wins over TR, Identity and Default remove the function, and with four functions the red, green and blue ones are used. They apply to the colour of each object only when the object is fully opaque, as 11.7.5.2 asks: alpha 1, Normal or Compatible blending, no soft mask and no image /SMask, in every group that contains it | DeviceColourTests, InterpreterTests |
| BG, UCR, halftones | 10.3, 10.6 | done: ignored when drawing, as the standard allows. 10.3 and 10.6 make them device-dependent: they only serve to go from RGB to CMYK or to screen on a printer, and the page is RGB. They are accepted without failing | InterpreterTests |
| Rendering intent (RI, ri) | 8.6.5.8 | done. ri and RI in gs set the intent, q/Q restores it and an unknown name is RelativeColorimetric. It reaches fill and stroke colours, uncoloured patterns, shadings and images, which can ask for their own with /I | IccProfileTests, InterpreterTests |
| Black point compensation (UseBlackPtComp in the ExtGState, PDF 2.0) | 8.6.5.9 | done. Compensation is on by default in every ICC conversion (embedded profiles and the PDF/X output profile). RenderOptions.BlackPointCompensation = false turns it off for the page. /UseBlackPtComp /ON or /OFF in the ExtGState turns it on or off for what is painted next, /Default goes back to the page's and Q restores it | BlackPointTests, PdfDocumentTests |

## Colour

| Feature | Clause | State | Tests |
|---|---|---|---|
| DeviceGray, DeviceRGB, DeviceCMYK | 8.6.4 | done. The abbreviations G, RGB and CMYK only belong to inline images: in cs and CS they are names like any other, so a ColorSpace resource with that name is the space they choose (8.6.8). Without that resource they choose their own space | ColorSpaceNameTests, ColorSpaceTests |
| CalGray, CalRGB, Lab | 8.6.5 | done. To sRGB through XYZ with Bradford. Inside a CMYK group with inverse tables they go to the inks through the connection space, like a colour with a profile | ColorSpaceTests |
| ICCBased: read the profile (matrix/TRC and LUT) or fall back to /Alternate or N | 8.6.5.5 | done. ICC v2 and v4 profiles are read (matrix and curves, grayTRC, lut8, lut16 and lutAtoB with an XYZ or Lab PCS) and go to sRGB through D50 with Bradford. The table of the rendering intent is used, and A2B1 by default | ColorSpaceTests, IccProfileTests, PdfDocumentTests |
| Indexed, Pattern, Separation, DeviceN (NChannel included) | 8.6.6 | done | ColorSpaceTests, TintSpaceTests |
| DefaultGray, DefaultRGB, DefaultCMYK | 8.6.5.6 | done. They replace the device space in cs, rg, g, k, images and shadings (with sh and as a pattern). One with another number of components is ignored | InterpreterTests, ShadingTests |
| Output intents: DeviceCMYK to the screen through the document's CMYK profile | 14.11.5, 8.6.5.7 | done. If the catalog has a GTS_PDFX intent (or else GTS_PDFA1) with a CMYK output profile, DeviceCMYK without DefaultCMYK goes to RGB through that profile instead of the simple formula. Only the first intent of the chosen type counts | OutputIntentTests |
| Nested device spaces: DefaultGray, DefaultRGB, DefaultCMYK and the output intent also inside another space | 8.6.5.6, 14.11.5 | done. The base of Indexed, the alternate of Separation and DeviceN and the space under an uncoloured pattern, when they are DeviceGray, DeviceRGB or DeviceCMYK, are worth the same as that device space chosen on its own | OutputIntentTests |
| DeviceGray as the black ink of the output profile in PDF/X | 14.11.5, 10.4.2 | done. In a document with a GTS_PDFX intent whose output profile is CMYK, DeviceGray without DefaultGray is the black ink (K = 1 − grey, C = M = Y = 0) of that profile, following the grey to CMYK rule of 10.4.2 | OutputIntentTests |
| Output intents: the rest | 14.11.5, 8.6.5.6 | planned (engine). The backdrop rebuilt when a process ink overprints outside a CMYK group still uses the simple formula instead of the profile | |
| Functions of type 0, 2, 3 and 4 | 7.10 | done | FunctionTests |

## Patterns and shadings

| Feature | Clause | State | Tests |
|---|---|---|---|
| Shadings 1–7 with sh and as a pattern | 8.7.4.5 | done. /BBox clips the shading in its own space and, in a shading pattern, also the /Background: nothing is painted outside the box (8.7.4.5.1) | ShadingTests |
| Smoothed outer edge in meshes, AntiAlias flag | 8.7.4.5 | done. With /AntiAlias true each pixel of a mesh (types 4 to 7) is tested at 4 × 4 points and its coverage is the union of the points hit, so the outer edge is smooth and the edges between triangles leave no seam | ShadingTests |
| Coloured and uncoloured tiling patterns, PaintType, TilingType, XStep/YStep | 8.7.3 | done. The cell is drawn once per page at device resolution and repeated. The three TilingType values are treated the same: the step stays exact and the cell may stretch by less than a pixel | TilingTests |
| Pending clip and fill rule with a tiling pattern | 8.5.4, 8.7.3.1 | done. The cell is drawn with its own state, so neither the pending clip (W, W*) nor the even-odd rule of the filling path gets into it, and the pending clip is applied after the fill, as with a plain colour | PatternPendingStateTests |
| Starting state of the cell of a pattern used in a form | 8.7.3.1 | done. The cell of a tiling pattern used in a form starts with the state the form had when it started, as the standard asks, but only with what does not composite: colours, line style and text state | PatternStartStateTests |

## Transparency

| Feature | Clause | State | Tests |
|---|---|---|---|
| CA, ca, AIS | 11.3.7 | done. With AIS the opacity and the mask count as shape | ClipTests, DeviceTests, InterpreterTests, ShadingTests, TransparencyTests |
| The 16 blend modes, separable and non-separable | 11.3.5 | done. Blending happens in sRGB, or in CMYK inside a CMYK group (see the groups row) | TransparencyTests |
| Luminosity and alpha soft masks, BC and TR | 11.6.5 | done. Each mask is painted once per page | TransparencyTests |
| Isolated and non-isolated groups, knockout, group colour space | 11.4, 11.6.6 | done. Inside a knockout group an object with opacity 0 also counts: where it has shape it brings back the group's initial backdrop and removes what earlier objects painted (11.4.6.4) | CieInCmykGroupTests, IccCmykInGroupTests, IccProfileTests, KnockoutSoftMaskTests, TransparencyTests |
| Soft mask inside a knockout group | 11.4.6, 11.6.4.3 | done. Without /AIS the soft mask is opacity, so a later object knocks out the earlier one entirely and shows with the mask's opacity. With /AIS true it is shape and knocks out only that part | KnockoutSoftMaskTests |
| Page group | 11.6.7 | done. The isolated group opens with its CS over the CropBox and is composited over white | InterpreterTests, TransparencyTests |

## Text

| Feature | Clause | State | Tests |
|---|---|---|---|
| Text operators and state: Tc, Tw, Tz, TL, Ts, TJ with adjustments | 9.3–9.4 | done. Tc after each glyph, Tw only after a one-byte space, Tz narrows the glyph, the advance and the TJ adjustments, TL with T*, the single and double quote operators (which set Tw and Tc), TD sets the leading, Ts raises without moving the line | InterpreterTests |
| Tr modes 0–7, clipping ones (4–7) included | 9.3.6 | done. Each mode fills, strokes or does nothing as the table says, the clipping modes gather the glyphs of the whole text object and clip at ET, and a mode out of range goes to the closest one | InterpreterTests |
| Vertical writing | 9.7.4.3 | done. The glyph is placed from its vertical origin, advances downwards with Tc added, Tz does not change the advance and the TJ numbers move the next glyph down | InterpreterTests |
| Text knockout (TK): text with alpha or blending goes in a non-isolated knockout group between BT and ET | 9.3.8 | done | InterpreterTests |
| Text extraction from a page: Unicode text, lines, spaces and API | 9.10 | done. PdfDocument.ExtractText gives the text and each character with its box in points on the page as it is seen (after /Rotate, origin at the top left), its size and its font without the subset prefix | TextExtractionTests |
| Text extraction: rotated text, vertical writing, ActualText and optional content | 9.10, 14.9.4, 8.11 | done. Lines follow the writing direction of each glyph, whatever the rotation, and a change of direction starts another line. In vertical writing the text goes down each column. The ActualText of a BDC replaces what it marks | TextExtractionTests |
| Text extraction: reading order and ActualText of the structure tree | 14.7, 14.9.4 | done. TextExtractionOptions.Order is Auto (the default), Content or Structure, and PageText.Order says which order was used. Auto follows the tree only if /MarkInfo says /Marked true and not /Suspects true | StructureTextTests, TextExtractionTests |
| Text extraction: form sequences and object references of the structure tree | 14.7.5.2, 14.7.5.3 | done. An MCR with /Stm brings into the tree order the text of the sequence with that MCID inside that form's own content, and its element can replace it with its /ActualText | AnnotationTextTests, StructureTextTests |
| Text extraction: artifacts | 14.8.2.2 | done. What goes in a BMC or BDC sequence tagged /Artifact, at any depth, also inside forms and annotation appearances, is an artifact (headers, footers, page numbers, watermarks) | AnnotationTextTests, StructureTextTests |
| Text extraction: abbreviation expansion (/E) | 14.9.5 | done. With TextExtractionOptions.ExpandAbbreviations (off by default, so the text is what is seen) /E replaces what it marks, like an ActualText, in a BDC and in a structure element, in any order | StructureTextTests, TextExtractionTests |
| Text extraction: what is left of the structure tree | 14.7 | planned (engine). Attributes and element types do not reach the API yet | |
| Text extraction: columns | 9.10 | planned (engine). Text comes out in content order, or in structure tree order, without reordering columns | |
| Text extraction: annotations | 12.5 | done. TextExtractionOptions.Annotations (on by default) adds the text of the same appearances RenderPage draws, also the ones generated for fields and annotations without /AP | AnnotationTextTests |
| Text extraction: comb fields and real filled forms | 12.7.4.3 | done. In a comb text field (Comb with MaxLen, without Multiline, Password or FileSelect, table 228) each character goes in its box and the gap between boxes does not become a space | AnnotationTextTests |
| Text extraction: clipped text inside an appearance | 12.5.5 | planned (engine). As in page content, text that the clip hides still comes out | |

## Fonts

| Feature | Clause | State | Tests |
|---|---|---|---|
| Simple TrueType, cmap rules for symbolic and non-symbolic fonts | 9.6.5 | done | SimpleFontTests, TrueTypeFontTests |
| Name to code for the (1,0) cmap of a non-symbolic TrueType with the Mac OS encoding of table 115: Euro at 219 and apple at 240 | 9.6.5.4, table 115 | done. Own decision: currency stays at 219, which the table no longer lists, so that an old font finds its glyph | SimpleFontTests |
| Simple font encodings: StandardEncoding, WinAnsiEncoding, MacRomanEncoding and MacExpertEncoding, by name or as /BaseEncoding, with /Differences on top of each | 9.6.5.1, 9.6.5.2, Annex D | done. The four tables of Annex D. MacExpertEncoding is read from table D.4 of ISO 32000-1 and checked to have the same 165 glyphs as the CFF Expert set | EncodingSelectionTests, EncodingTests |
| How the glyph of a code is found in an embedded simple font | 9.6.5, 9.6.6.4 | done, with own decisions. In CFF and Type1 the glyph is looked up by the encoding name and, if it is not there, by the font's own encoding with the code | SimpleFontTests, TrueTypeFontTests |
| Names of the TrueType post table | 9.6.5.4 | done | PostAndOpenTypeTests |
| Simple and CID CFF | 9.6.3, 9.7.4 | done | CffFontTests, PostAndOpenTypeTests, SimpleFontTests, Type0FontTests |
| CFF rmoveto, hmoveto and vmoveto with extra operands | 9.6.3 (Type 2, Adobe TN 5177) | done. Own decision: after removing the width, the move uses the last operands, the ones the operator takes from the stack | CffFontTests |
| OpenType (FontFile3/OpenType) with CFF or TrueType inside | 9.9 | done | EncodingTests, PostAndOpenTypeTests |
| Type1 with eexec, PFB and hexadecimal, flex and seac | 9.6.2 | done. An entry of the private part that ends early does not swallow the word after it | Type1FontTests |
| Multiple Master instances (MMType1) | 9.6.2.3 | done. Read as a Type1: the standard says the embedded program is a normal Type1 (a snapshot of the instance) | |
| CFF2 inside OpenType | 9.9 | planned (engine). The PDF standard does not name it and it needs another outline reader (CFF2 changes the charstring format and adds variations) | |
| Type0 with CIDFontType0 and 2, CIDToGIDMap, W, W2, DW, DW2 | 9.7 | done | Type0FontTests |
| W and W2 with overlapping or unordered ranges | 9.7.4.3 | done. Every range counts, in any order. Own choice, the standard does not say: if two ranges give a different value to the same CID, the first one wins | Type0FontTests |
| Non-embedded CIDFont of a non-CJK collection, with ToUnicode | 9.7.4.2, 9.8.3 | done. Own decision: drawn with the same substitute outlines as non-embedded simple fonts, chosen by BaseFont and Flags. The glyph comes from the ToUnicode text of each code and the width always from W and DW | Type0FontTests |
| Characters the TeX Gyre substitute does not have (Cyrillic, Greek) in a non-embedded CIDFont | 9.8.3 | done. Own decision: they come from Liberation Sans 2.1.5, regular or bold as the substitute, which goes as an unmodified fallback under the SIL OFL licence. It only steps in when TeX Gyre lacks the character | Type0FontTests |
| ToUnicode of a Type0 that is a CID CMap (the name Identity-H or the Identity-H resource stream) | 9.10.3 | done. Own heuristic, the standard does not say: the CID it gives to each code is taken as its UCS-2 character, for the text and to choose the substitute's glyph. CID 0 is no character | Type0FontTests |
| Non-embedded CIDFontType2 without ToUnicode and with CIDToGIDMap Identity | 9.7.4.2, 9.8.3 | done. Own heuristic, the standard does not say: with CIDToGIDMap Identity the CID is the glyph number in the font of whoever wrote the PDF, and the usual TrueType fonts share the order of their first 258 glyphs | Type0FontTests |
| Bold of a non-embedded CIDFont | 9.8.3 | done. As in simple fonts, the substitute is bold if the ForceBold flag says so, if /FontWeight of the descriptor is 600 or more, or if the name contains Bold, Black, Heavy, Semibold or Demi | SubstituteFontsTests, Type0FontTests |
| Non-embedded CIDFont without ToUnicode (except the case two rows above), of an own non-CJK collection | 9.7.4.2, 9.8.3 | planned (engine). Today the text is not drawn, it only advances: without ToUnicode there is no way to know which character each CID of an own collection is | Type0FontTests |
| Non-embedded CIDFont of a CJK collection (Adobe-Japan1, GB1, CNS1, Korea1 and KR) | 9.7.4.2, 9.8.3 | done, with a font the caller gives. Own decision: the engine does not carry a CJK font (Noto Sans CJK weighs about 95 MB). PdfOpenOptions.CjkFontPath takes the path of NotoSansCJK.ttc or of a folder with its separate faces (.otf) | CjkFontPageTests, CjkFontTests, Type0FontTests |
| Finding the code of a letter in an untested long-code CMap | 9.7.6.2 | planned (engine). When a field value is written with a composite font, one and two byte codes are tried, and four candidates for three and four byte codes. Other long CMaps are not | |
| Embedded CMaps and Adobe named CMaps | 9.7.5 | done | CMapTests, Type0FontTests |
| usecmap and /UseCMap: the used CMap only gives what the own one lacks, so an inherited single code does not hide an own range | 9.7.5.4 | done | CMapTests |
| Undefined characters: notdefchar and notdefrange, codes with no mapping or whose CID has no glyph, and invalid codes | 9.7.6.3 | done. An invalid code takes the length of the range with the longest partial match and only uses the notdef mappings. With none, CID 0. Own decision: if the CID of the code has no glyph, the glyph of its notdef is drawn but the advance is still the one of the CID of the code | CMapTests, PostAndOpenTypeTests |
| Type3 | 9.6.4 | done | Type3FontTests |
| Resources of Type3 glyphs | 9.6.5, 7.8.3 | done. First the /Resources of the glyph stream, then the font's. Without either, the page's (inherited through the tree) and, if a name is not there, the ones in force where the glyph is shown | InterpreterTests |
| The 14 standard fonts: Adobe metrics (widths, flags, own encoding of Symbol and ZapfDingbats), alternative names (Arial, TimesNewRoman, CourierNew) and ZapfDingbats text | 9.6.2.2 | done | StandardFontTests |
| .notdef in the Differences of a non-embedded standard font, such as [32 /.notdef] | 9.6.2.2, 9.6.5.1 | done. Own decision, as common readers do: nothing is drawn but the width the font has at that code is advanced, so the space still separates words | SimpleFontTests |
| Non-embedded simple font without any width (no /Widths and no /MissingWidth) that is not standard, such as a lone Tahoma | 9.6.2.2 | done. Own decision, as common readers do: it takes the AFM widths of the standard font that replaces it (Helvetica, Times or Courier by name and flags). If there is /MissingWidth, /MissingWidth rules | SimpleFontTests, StandardFontTests |
| Substitute outlines to draw the 14 standard fonts and non-embedded simple fonts | 9.6.2.2, 9.8 | done. TeX Gyre Heros, Termes and Cursor for Helvetica, Times and Courier, substitute Symbol and Dingbats fonts (see THIRD-PARTY-NOTICES.md), and the closest face (fixed, serif or sans, bold and italic) for the rest. Widths still come from /Widths or the AFM files. Own decision: bold also comes from the name (Bold, Black, Heavy, Semibold or Demi) | SubstituteFontTests, SubstituteFontsTests |
| Non-embedded simple font with a width smaller than the substitute glyph's, such as Arial Narrow drawn with Helvetica | 9.6.2.2, 9.8.3 | done. Own decision, as common readers do: the glyph is narrowed sideways to the /Widths width so that it does not step on the next one. It is only narrowed, never widened, and a width of 0 leaves the glyph as it is. Not done with the 14 standard fonts | SimpleFontTests |
| ToUnicode, glyph names and reverse uniXXXX | 9.10 | done | CMapTests, CidToUnicodeTests, EncodingTests, SimpleFontTests, Type0FontTests |
| Text of symbolic TrueType fonts without encoding, ToUnicode or post names | 9.10.2 | done. The code is read as WinAnsi when the (1,0) cmap gives it the same glyph that is drawn | PostAndOpenTypeTests |
| Position of each TrueType glyph by its left side bearing (lsb in hmtx) | 9.9 | done. The glyph origin is at its xMin minus the lsb, so if the two differ the outline moves by the difference. It applies to simple fonts and to CIDFontType2. Bit 1 of head.flags is not checked | SimpleFontTests, TrueTypeFontTests, Type0FontTests |
| Broken TrueType: unordered loca table or indexToLocFormat other than 0 or 1 | 9.9 | done. Own decision: a glyph whose next loca entry is smaller than its own runs to the end of glyf, and an unknown format is decided by the size of loca | TrueTypeFontTests |
| Broken cmap subtables: offset outside the table or inside the record list, unknown format, or a cmap that gives no glyph to any code | 9.6.5 | done. Own decision: a subtable that points outside or into the records is dropped, and a simple TrueType whose cmap gives no glyph to any of the 256 codes is treated as not embedded | SimpleFontTests, TrueTypeFontTests |
| Simple TrueType with only a Unicode cmap (platform 0) | 9.6.5.4 | done. Own decision: the standard only names (3,1), (3,0) and (1,0). Without (3,1), platform 0 stands in for (3,1) when looking up by glyph name, and at the end the code is looked up in it as it is | SimpleFontTests |
| OpenType with non-CID CFF in a CIDFontType0 | 9.7.4.2 | done. Without a CID charset the CID is the glyph number. Own decision: if the ToUnicode text looked up in the font's Unicode cmap contradicts that number in more codes than it confirms it, the glyph comes from the text | PostAndOpenTypeTests |

## Images and XObjects

| Feature | Clause | State | Tests |
|---|---|---|---|
| 1, 2, 4, 8 and 16 bits, Decode, Interpolate | 8.9.5 | done. When an image is reduced to less than half it is averaged 2 by 2 and then read with bilinear interpolation | ImageTests |
| Image edges on whole pixels | 8.9.5 | done. An upright image (no rotation or skew, flipped or not, or turned a quarter turn either way) is placed on whole pixels | AntialiasingTests, ImageTests, InterpreterTests |
| Masks: stencil, /Mask image and colour, SMask with Decode and Matte | 8.9.6, 11.6.5.3 | done | ImageTests |
| Masks outside the standard and fine masks: grey /Mask without /ImageMask, stencil filled with a pattern, /Mask finer than the image | 8.9.6.2, 8.9.6.3 | done | ImageTests, InterpreterTests |
| The image's own mask against the soft mask of the graphics state | 11.6.4.3 | done. An image with /SMask, or with /Mask as an image or a colour range, is painted without the soft mask of the graphics state, as the standard asks. A stencil (/ImageMask) still takes it | ImageOwnMaskTests |
| Inline images BI/ID/EI | 8.9.7 | done. In their /ColorSpace the abbreviations G, RGB, CMYK and I are the device space (or Indexed) even if there is a resource with that name | ColorSpaceNameTests, InterpreterTests |
| Forms with Matrix and BBox, group forms | 8.10 | done. A form with /Group /S /Transparency opens a group with its BBox, I, K and CS, and the current opacity, blending and mask. Inside, it starts opaque and in Normal | InterpreterTests |
| Reference XObjects and PostScript XObjects | 8.10.4, 8.8.2 | done: ignored when drawing, as the standard allows. 8.10.4 lets a reader draw the proxy form instead of the referenced page, and 8.8.2 lets it ignore PostScript XObjects | |
| Alternate images (/Alternates) and OPI | 8.9.5.4, 14.11.7 | done: ignored when drawing, as the standard allows. The main image is always drawn, and /Alternates and /OPI are not read | |

## Optional content and annotations

| Feature | Clause | State | Tests |
|---|---|---|---|
| Hidden layers in BDC, XObjects and annotations, OCMD with P and VE, /Intent | 8.11 | done. A group whose /Intent has none of the configuration's intents (View if it says nothing, All for all) is left out of the computation and hides nothing | InterpreterTests |
| Marked-content sequences within their stream: an EMC does not close a sequence opened outside its stream (a form or a Type3 glyph), and the end of the stream closes the ones it left open | 14.6 | done | TextExtractionTests |
| Appearances /AP /N, /AS, Hidden and NoView flags | 12.5 | done. /AS chooses the appearance in a state dictionary. Without /AS, in a check box or a radio button the field's V rules, inherited through /Parent (12.7.4.2.3), and otherwise nothing is drawn. Hidden and NoView hide it on screen | InterpreterTests |
| Annotations start with the initial graphics state | 12.5.5 | done. The page content is painted inside its own saved state, so a clip left outside q..Q does not cut the annotations | InterpreterTests |
| NoRotate flag, and Text always as NoRotate | 12.5.3, 12.5.6.4 | done. On a page with /Rotate the appearance is turned back around the top left corner of /Rect, so it stays upright and that corner does not move. On screen, in print and in text extraction | InterpreterTests |
| NoZoom flag | 12.5.3 | planned (viewer). The standard asks that the annotation keep its size when the view is zoomed. In the library the scale is the resolution of the output image, as in print, not a zoom | InterpreterTests |
| Invisible flag | 12.5.3 | done. An annotation of a type that is in neither ISO 32000-1 nor 32000-2 is neither drawn nor read if it has the flag. Without it, its /AP is drawn. In the standard's types the flag changes nothing | InterpreterTests |
| Annotations without an appearance: Square, Circle, Line, PolyLine, Polygon, Ink, Highlight, Underline, StrikeOut and Squiggly | 12.5.6 | done. Without /AP, or with an unusable one, they are drawn from C, IC, BS or Border (width and dashes), RD, L with LE, LL, LLE and LLO, Vertices, InkList, QuadPoints and CA. A valid /AP always rules | InterpreterTests |
| FreeText without an appearance | 12.5.6.6 | done. Without /AP, Contents is written at the top of the inner box of RD, broken at spaces and line breaks, clipped to the inside of the border and aligned by Q. Font, size and colour come from DA | InterpreterTests |
| Text fields, combo boxes and list boxes without an appearance or with NeedAppearances | 12.7.3.3, 12.7.4.3, 12.7.4.4 | done. Without /AP a new one is made with the background (MK BG), the border (MK BC with BS or Border) and the value. With NeedAppearances the file's /AP is kept and only its /Tx BMC ... EMC section is rewritten, as the standard says | FieldFontTests, InterpreterTests |
| Rotation and scale of a Tm in DA | 12.7.3.3 | planned (engine). The standard only says a Tm in DA changes the position of the text, and the engine places the text with a Tm of its own | |
| Check boxes, radio buttons and push buttons without an appearance | 12.7.4.2 | done. Without /AP a new one is made with the MK background and border (round in a radio button) and, if it is on, its MK /CA mark in the centre. A push button shows its MK /CA caption in the centre with the DA font | InterpreterTests |
| Watermark with /FixedPrint when printing | 12.5.6.22 | done. Only when printing, a Watermark annotation with /FixedPrint moves by its Matrix and then by H and V times the width and height of the CropBox. Own decision: it applies on top of the normal placement in Rect, so an empty /FixedPrint changes nothing | InterpreterTests |
| Text, Stamp, FileAttachment and Sound without an appearance | 12.5.6 | planned (common readers). The standard only gives the names of their icons (Note, Comment, Approved, PushPin and the rest), not their drawing | |
| Caret without an appearance | 12.5.6.11 | planned (common readers). The standard does not say what the sign looks like, it only gives RD and Sy | |
| Redact, Screen, Movie, 3D, PrinterMark, TrapNet and Watermark without an appearance | 12.5.6 | planned (common readers). None of them has a drawing defined without /AP | |
| Link without an appearance | 12.5.6.5, 12.5.4 | done. Its border is drawn inside Rect in colour C. Width and dashes come from BS, else from Border, and with neither the width is 1. The first two numbers of Border round the corners | InterpreterTests |
| BS /S /B and /I in a Link | 12.5.4 | planned (common readers). The standard describes them for fields (raised or sunken). In a Link they are drawn as a plain line of their width | InterpreterTests |
| Popup | 12.5.6 | planned (viewer). A Popup is never drawn on the page | |
| Signatures without an appearance | 12.7.5.5 | planned (common readers). A signature without /AP has no fixed look | |
| What only serves when interacting | 12.5.3, 12.7.4.2 | planned (viewer). The library draws pages and has no mouse or editing. The rollover and down captions of a push button (MK RC and AC), the ToggleNoView and LockedContents flags, the highlighting mode of a widget (/H) and Open change nothing | |
| Pattern colour in DA | 12.7.3.3 | planned (common readers). The DA text colour is read only as grey, RGB, CMYK or a colour space with cs and sc or scn. A pattern colour is dropped and the text stays black, as with a DA without colour | |
| Down and rollover icons of a push button (MK RI and IX) | 12.5.6.19 (table 189) | planned (viewer). Only the normal appearance is painted, so only MK /I counts | |
| Rotate in FreeText | 12.5.6.6 | planned (engine). A FreeText without /AP does not turn its text with Rotate | |
| /Path in Polygon, PolyLine and Ink (PDF 2.0) | 12.5.6.7 | planned (engine). They are drawn with Vertices or InkList, and /Path with curves is not read | |
| Rich text: another font for the letters the chosen one lacks | 12.7.4.3 | planned (engine). The standard asks to look for a font that has the letter, which needs the system fonts, and the engine only uses the fonts of the PDF and its substitutes. The letter comes out as with DA | |
| Rich text: font-stretch | 12.7.3.4 (table 225) | planned (engine). It needs the narrow or wide variant of each font, and the substitutes do not have it. The text shows with the normal width | |
| Rich text: line-height and XFA properties (margin-top, margin-bottom, text-valign, xfa-spacerun) | 12.7.3.4 | planned (common readers). They are not in table 225 of the standard, they come from XFA | |
| XFA forms | 12.7.9 | out of scope for now, decision pending: deprecated in PDF 2.0. A form that only brings XFA shows the page the PDF itself carries, which is usually a notice | |

## Library

| Feature | State | Tests |
|---|---|---|
| Public API: open (file, stream, password), page count, sizes, draw to RGBA at a scale | done. Project MotorPdf, class PdfDocument. The rest of the engine is internal | PdfDocumentTests |
| Threads: calling the same document from several threads is safe | done, in parallel. Objects already read are looked up without a lock and loading a new one takes it, so each object is read once. Each call carries its own cancellation token, seen only by its thread | PdfDocumentTests |
| Overprint simulation (SimulateOverprint option) | done. RenderOptions.SimulateOverprint is an OverprintSimulation. Auto, the default, turns it on only when the catalog has a GTS_PDFX output intent (14.11.5) | OutputIntentTests, PdfDocumentTests |
| Drawing for screen or for paper (Usage option) | done. RenderOptions.Usage, View by default. Print changes the Print flag of annotations, /Usage /Print of layers, /AS entries with PrintState and FixedPrint of watermarks. Text extraction always follows the View rule | PdfDocumentTests |
| Image size in pixels (Scale and LongSide options) | done. A side that is not a whole number of pixels is rounded up, so that the edge of the page stays inside the image, with a margin of a thousandth of a pixel: 132.001 gives 132 and 132.0011 gives 133 | PageTests, PdfDocumentTests |
| Drawing without antialiasing (Antialiasing option) | done. RenderOptions.Antialiasing, true by default. With false a pixel is painted whole if it would have any coverage with antialiasing, and not painted otherwise | AntialiasingTests, PdfDocumentTests |
| Font and image caches, several pages at once | done. Each document keeps its fonts already read and its images already decoded (these up to 64 MiB, dropping first the ones unused for longest). Inline images are not kept | DocumentCachesTests, PdfDocumentTests |
| Repeated clips and glyph outlines | done. Each page keeps the clips it has computed (up to 32 MiB and 64 clips, dropping first the ones unused for longest), keyed so that a clip found gives the same mask as computing it. Each font keeps its glyph outlines (up to 2 MiB per font) | ClipCacheTests, GlyphCacheTests, InterpreterTests |
| Continuous integration (.github/workflows/pruebas.yml): every test on Linux and Windows with the JPEG 2000 conformance files | done. The job passes on GitHub on ubuntu-latest and windows-latest | |
| NativeAOT checked with a real publish | done. `tools/PdfToPng` (PublishAot) builds without trimming or AOT warnings, and `.github/workflows/aot.yml` publishes it on windows-latest and runs it on a fixture. The job passes on GitHub | |
