namespace MotorPdf.Codecs.Filters;

/// <summary>
/// Growable byte buffer that enforces <see cref="DecodeLimits.MaxDecodedStreamBytes"/> and checks the
/// cancellation token every few thousand writes. Every filter writes its output through it.
/// </summary>
/// <remarks>
/// The limit counts the memory the decoding holds at once, not only its output: the pieces reserved here, the
/// final copy that <see cref="ToArray"/> makes, and what the caller keeps alive meanwhile (the input that came out
/// of an earlier filter). So the useful output is about half the limit. Up to 1 MiB the output is one array that
/// doubles. From there it grows in pieces of 1 MiB that are not copied until the end.
/// </remarks>
internal sealed class OutputBuffer
{
    private const int CheckEvery = 4096;
    private const int PieceBits = 20;
    private const int PieceSize = 1 << PieceBits;

    private readonly List<byte[]> _pieces = [];
    private byte[] _last;    // the piece being written, the last one of _pieces
    private int _used;       // bytes written in _last
    private int _length;
    private long _reserved;  // bytes of every piece
    private readonly long _limit;
    private readonly long _budget;
    private readonly CancellationToken _cancellation;
    private int _sinceCheck;

    /// <param name="limits">The limits of the decoding.</param>
    /// <param name="expectedLength">A guess of the output size, for the first piece.</param>
    /// <param name="held">Bytes the caller keeps alive while this buffer fills, counted against the limit.</param>
    public OutputBuffer(DecodeLimits limits, int expectedLength = 0, long held = 0)
    {
        _limit = limits.MaxDecodedStreamBytes;
        _budget = _limit - held;
        _cancellation = limits.Cancellation;
        _last = new byte[Math.Clamp(expectedLength, 256, PieceSize)];
        _reserved = _last.Length;
        _pieces.Add(_last);
    }

    public int Length => _length;

    public byte this[int index] => _pieces[index >> PieceBits][index & (PieceSize - 1)];

    public void Add(byte value)
    {
        if (_used == _last.Length) Grow(_length + 1L);
        _last[_used++] = value;
        _length++;
        if (++_sinceCheck >= CheckEvery) Check();
    }

    public void Add(ReadOnlySpan<byte> values)
    {
        int count = values.Length;
        long end = (long)_length + count;
        while (!values.IsEmpty)
        {
            if (_used == _last.Length) Grow(end);
            int n = Math.Min(values.Length, _last.Length - _used);
            values[..n].CopyTo(_last.AsSpan(_used));
            values = values[n..];
            _used += n;
            _length += n;
        }
        Counted(count);
    }

    public void Repeat(byte value, int count)
    {
        long end = (long)_length + count;
        for (int left = count; left > 0;)
        {
            if (_used == _last.Length) Grow(end);
            int n = Math.Min(left, _last.Length - _used);
            _last.AsSpan(_used, n).Fill(value);
            _used += n;
            _length += n;
            left -= n;
        }
        Counted(count);
    }

    /// <summary>Copies <paramref name="count"/> bytes already written at <paramref name="start"/> to the end (LZW strings).</summary>
    public void CopyFromSelf(int start, int count)
    {
        long end = (long)_length + count;
        for (int i = 0; i < count; i++)
        {
            if (_used == _last.Length) Grow(end);
            _last[_used++] = this[start + i];
            _length++;
        }
        Counted(count);
    }

    /// <summary>The output as one array. The buffer lets go of its pieces, so it is not used after this.</summary>
    public byte[] ToArray()
    {
        if (_pieces.Count == 1 && _used == _last.Length) return _last;
        var result = new byte[_length];
        int at = 0;
        foreach (var piece in _pieces)
        {
            int n = Math.Min(piece.Length, _length - at);
            piece.AsSpan(0, n).CopyTo(result.AsSpan(at));
            at += n;
        }
        _pieces.Clear();
        return result;
    }

    private void Counted(int count)
    {
        _sinceCheck += count;
        if (_sinceCheck >= CheckEvery) Check();
    }

    private void Check()
    {
        _sinceCheck = 0;
        _cancellation.ThrowIfCancellationRequested();
    }

    /// <summary>Makes room after a full <see cref="_last"/>, for an output that will be <paramref name="end"/> bytes long.</summary>
    private void Grow(long end)
    {
        if (end > Array.MaxLength)
            throw new PdfLimitException($"Decoded stream is larger than the limit of {Array.MaxLength} bytes.");
        if (_last.Length < PieceSize)
        {
            // Still one small array: it doubles, up to a full piece. The old one is alive during the copy.
            int size = (int)Math.Min(PieceSize, Math.Max(end, (long)_last.Length * 2));
            Reserve(_reserved + size, end);
            Array.Resize(ref _last, size);
            _pieces[0] = _last;
            _reserved = size;
            return;
        }
        Reserve(_reserved + PieceSize, end);
        _last = new byte[PieceSize];
        _pieces.Add(_last);
        _reserved += PieceSize;
        _used = 0;
    }

    /// <summary>Throws if holding <paramref name="reserved"/> bytes and then a final copy of <paramref name="end"/> bytes goes over the limit.</summary>
    private void Reserve(long reserved, long end)
    {
        if (reserved + end > _budget)
            throw new PdfLimitException(
                $"Decoded stream is larger than the limit of {_limit} bytes, counting the copies made while decoding.");
    }
}
