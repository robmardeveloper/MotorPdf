namespace MotorPdf.Codecs.Images;

/// <summary>
/// The memory one image decoding holds at once, checked against <see cref="DecodeLimits.MaxDecodedStreamBytes"/>
/// as the byte filters do in their output buffer. It counts the input the caller keeps alive, the copies the codec
/// makes of it, the intermediate buffers (coefficients, component planes, bitmaps, rows) while they are alive and the
/// samples it gives. Each decoding has its own, so pages decoded in parallel share nothing.
/// </summary>
internal sealed class MemoryBudget
{
    private readonly DecodeLimits _limits;

    /// <param name="limits">The limits of the decoding.</param>
    /// <param name="held">Bytes alive before the codec starts: the encoded input the caller keeps meanwhile.</param>
    public MemoryBudget(DecodeLimits limits, long held)
    {
        _limits = limits;
        Alive = held;
    }

    /// <summary>Bytes counted as alive now.</summary>
    public long Alive { get; private set; }

    public long Limit => _limits.MaxDecodedStreamBytes;

    /// <summary>The limits the budget was made with, for the pixel limit and the cancellation.</summary>
    public DecodeLimits Limits => _limits;

    /// <summary>The limits with <see cref="DecodeLimits.MaxDecodedStreamBytes"/> lowered to what is left.</summary>
    public DecodeLimits Left => _limits with { MaxDecodedStreamBytes = Limit - Alive };

    /// <summary>Counts <paramref name="bytes"/> more as alive, or throws if they do not fit.</summary>
    public void Take(long bytes, string what)
    {
        Check(bytes, what);
        Alive += bytes;
    }

    /// <summary>Gives back bytes counted by <see cref="Take"/> when their buffer is no longer used.</summary>
    public void Give(long bytes) => Alive -= bytes;

    /// <summary>Throws if <paramref name="bytes"/> more would not fit, without counting them.</summary>
    public void Check(long bytes, string what)
    {
        if (bytes < 0 || bytes > Array.MaxLength || Alive + bytes > Limit)
            throw new PdfLimitException($"{what} over the limit of {Limit} bytes, counting the copies alive while decoding");
    }
}
