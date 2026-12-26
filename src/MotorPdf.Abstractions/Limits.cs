namespace MotorPdf;

/// <summary>
/// Limits against decompression bombs, huge images and endless loops. Every decoder checks them and throws
/// <see cref="PdfLimitException"/> instead of growing without bound.
/// </summary>
/// <remarks>The defaults suit ordinary documents. Lower them to handle untrusted files with less memory.</remarks>
public sealed record DecodeLimits
{
    /// <summary>
    /// Memory that decoding one stream may reserve, in bytes. It counts the output and the copies alive at the same
    /// time (the output of the previous filter of a chain, the final copy of the output), so the largest output is
    /// about half of it. The default is 512 MiB, for an output of about 256 MiB.
    /// </summary>
    public long MaxDecodedStreamBytes { get; init; } = 512L * 1024 * 1024;

    /// <summary>Largest number of pixels of one image, and of a rendered page. The default is 100 million.</summary>
    public long MaxImagePixels { get; init; } = 100_000_000;

    /// <summary>Deepest nesting of objects, forms, patterns and glyph procedures. The default is 64.</summary>
    public int MaxNestingDepth { get; init; } = 64;

    /// <summary>
    /// Operators run on one page before drawing stops. The page keeps what was drawn so far.
    /// The default is 50 million.
    /// </summary>
    public long MaxOperatorsPerPage { get; init; } = 50_000_000;

    /// <summary>
    /// Characters taken from one page by text extraction. The text stops there and is marked as incomplete.
    /// The default is 1 million.
    /// </summary>
    public int MaxTextCharactersPerPage { get; init; } = 1_000_000;

    /// <summary>
    /// Elements read from the structure tree (14.7) to give text in its reading order. A tree with more is read up to
    /// here, and the pages it does not reach give their text in content order. The default is 1 million.
    /// </summary>
    public int MaxStructureElements { get; init; } = 1_000_000;

    /// <summary>Operations run by one call of a PostScript calculator function (type 4). The default is 100 000.</summary>
    public int MaxType4Operations { get; init; } = 100_000;

    /// <summary>
    /// Checked inside long loops, at least every few thousand iterations. Callers pass their token to the method they
    /// call. A token set here wins. Otherwise it is the token of the call running on this thread
    /// (<see cref="UseCancellation"/>), so objects kept between calls, such as fonts, check the right one.
    /// </summary>
    internal CancellationToken Cancellation
    {
        get => _cancellation.CanBeCanceled ? _cancellation : s_callCancellation.Value;
        init => _cancellation = value;
    }

    private readonly CancellationToken _cancellation;
    private static readonly AsyncLocal<CancellationToken> s_callCancellation = new();

    /// <summary>
    /// Makes <paramref name="token"/> the token of every limits object without its own, on this thread (and the tasks
    /// it starts) until the result is disposed. Each call of the engine wraps its work in one.
    /// </summary>
    internal static CancellationScope UseCancellation(CancellationToken token)
    {
        var previous = s_callCancellation.Value;
        s_callCancellation.Value = token;
        return new CancellationScope(previous);
    }

    /// <summary>Puts back the token that was in force before <see cref="UseCancellation"/>.</summary>
    internal readonly struct CancellationScope(CancellationToken previous) : IDisposable
    {
        public void Dispose() => s_callCancellation.Value = previous;
    }

    /// <summary>The default limits.</summary>
    public static DecodeLimits Default { get; } = new();
}

/// <summary>A limit of <see cref="DecodeLimits"/> was reached: the input is too big or too deep to handle.</summary>
public sealed class PdfLimitException : Exception
{
    /// <summary>Creates the exception with a message that names the limit.</summary>
    public PdfLimitException(string message) : base(message) { }
}

/// <summary>
/// The file does not have a PDF structure that can be read, not even by searching it for its objects.
/// PdfDocument.Open throws it. Damage inside a page that opened does not throw it:
/// the page keeps what could be drawn.
/// </summary>
public sealed class PdfFormatException : Exception
{
    /// <summary>Creates the exception with a message and, if there is one, the error that caused it.</summary>
    public PdfFormatException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>
/// The file is encrypted and the password given does not open it, it uses a security handler that is not supported,
/// or its encryption data is damaged.
/// </summary>
public sealed class PdfEncryptionException : Exception
{
    /// <summary>Creates the exception with a message that says which of these happened.</summary>
    public PdfEncryptionException(string message) : base(message) { }

    /// <summary>Creates the exception with a message and the error of the cryptography that caused it.</summary>
    public PdfEncryptionException(string message, Exception inner) : base(message, inner) { }
}
