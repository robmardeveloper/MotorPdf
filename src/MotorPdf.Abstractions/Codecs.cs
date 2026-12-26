namespace MotorPdf;

// Contracts implemented by Codecs: the stream filters and image decoders. They take bytes and give bytes or pixels.
// They never see the file, only the stream they are given.

/// <summary>
/// A byte-to-byte filter: FlateDecode, LZWDecode, ASCII85Decode, ASCIIHexDecode, RunLengthDecode.
/// Core chains them when a stream lists several filters.
/// </summary>
internal interface IStreamFilter
{
    /// <summary>Filter name as written in the file, for example "FlateDecode". Abbreviations ("Fl") are mapped by Core.</summary>
    string Name { get; }

    /// <summary>
    /// Decodes <paramref name="data"/>. Truncated or damaged input returns what could be decoded so far
    /// (as most readers do) instead of throwing. Output larger than the limits throws <see cref="PdfLimitException"/>.
    /// </summary>
    /// <remarks>The bytes are given as memory so a filter can read them in place, without a copy.</remarks>
    byte[] Decode(ReadOnlyMemory<byte> data, PdfDictionary? decodeParms, IPdfResolver resolver);
}

/// <summary>Image samples after decoding, before any colour conversion.</summary>
internal sealed class DecodedImage
{
    public required int Width { get; init; }
    public required int Height { get; init; }

    /// <summary>Components per pixel in <see cref="Samples"/> (1 gray, 3 RGB, 4 CMYK, or N for other spaces).</summary>
    public required int Components { get; init; }

    /// <summary>Bits per component in <see cref="Samples"/>: 1, 2, 4, 8 or 16. Rows are padded to whole bytes.</summary>
    public required int BitsPerComponent { get; init; }

    public required byte[] Samples { get; init; }

    /// <summary>
    /// Colour space carried by the codec itself (JPX colour box, Adobe JPEG transform already undone).
    /// Null means: use the image dictionary's /ColorSpace.
    /// </summary>
    public ImageColorHint? ColorHint { get; init; }

    /// <summary>
    /// With <see cref="ImageColorHint.Lab"/>: the /WhitePoint and /Range of the Lab space the samples are in, as in
    /// a PDF [/Lab dict] (L* is 0 to 100 over the full sample range). Null means D50 and [-128 127 -128 127].
    /// </summary>
    public double[]? LabWhitePoint { get; init; }

    /// <inheritdoc cref="LabWhitePoint"/>
    public double[]? LabRange { get; init; }

    /// <summary>Alpha channel from the codec itself (JPX with SMaskInData), 8 bits, Width*Height bytes.</summary>
    public byte[]? Alpha { get; init; }
}

internal enum ImageColorHint { Gray, Rgb, Cmyk, Lab }

/// <summary>
/// The codecs that turn the last filter of an image stream into samples:
/// DCTDecode (JPEG), JPXDecode (JPEG 2000), JBIG2Decode, CCITTFaxDecode.
/// Core applies the earlier byte filters first and calls this one last.
/// </summary>
internal interface IImageCodec
{
    string Name { get; }

    /// <param name="data">Bytes after the previous filters in the chain.</param>
    /// <param name="decodeParms">The /DecodeParms entry for this filter, or null.</param>
    /// <param name="imageDictionary">The whole image dictionary (Width, Height, BitsPerComponent, Decode...).</param>
    /// <param name="resolver">Resolves references in the dictionaries and gives the limits to check.</param>
    DecodedImage Decode(ReadOnlySpan<byte> data, PdfDictionary? decodeParms, PdfDictionary imageDictionary, IPdfResolver resolver);
}
