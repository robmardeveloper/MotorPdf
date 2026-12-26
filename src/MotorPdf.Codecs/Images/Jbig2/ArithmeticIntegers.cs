using MotorPdf.Codecs.Images.Arithmetic;

namespace MotorPdf.Codecs.Images.Jbig2;

/// <summary>
/// One integer arithmetic decoding procedure of T.88 annex A (IADH, IADW, IAEX and the others):
/// 512 contexts chosen by the bits already decoded.
/// </summary>
internal sealed class IntegerDecoder
{
    private readonly MqContexts _contexts = new(512);

    /// <summary>Decodes one value (A.2). Returns false for the out-of-band value.</summary>
    public bool TryDecode(MqDecoder mq, out int value)
    {
        int prev = 1;
        int s = Bit(mq, ref prev);
        int bits, offset;
        if (Bit(mq, ref prev) == 0) (bits, offset) = (2, 0);
        else if (Bit(mq, ref prev) == 0) (bits, offset) = (4, 4);
        else if (Bit(mq, ref prev) == 0) (bits, offset) = (6, 20);
        else if (Bit(mq, ref prev) == 0) (bits, offset) = (8, 84);
        else if (Bit(mq, ref prev) == 0) (bits, offset) = (12, 340);
        else (bits, offset) = (32, 4436);

        long v = 0;
        for (int i = 0; i < bits; i++) v = (v << 1) | (uint)Bit(mq, ref prev);
        v += offset;
        if (s == 1 && v == 0)
        {
            value = 0;
            return false;
        }
        if (v > int.MaxValue) throw new Jbig2DataException("Arithmetic-coded integer out of range");
        value = s == 1 ? -(int)v : (int)v;
        return true;
    }

    /// <summary>Decodes a value where the out-of-band value has no meaning.</summary>
    public int Decode(MqDecoder mq) =>
        TryDecode(mq, out int value) ? value : throw new Jbig2DataException("Out-of-band value where a number was expected");

    private int Bit(MqDecoder mq, ref int prev)
    {
        int d = mq.Decode(_contexts, prev);
        prev = prev < 256 ? (prev << 1) | d : (((prev << 1) | d) & 511) | 256;
        return d;
    }
}

/// <summary>The symbol ID decoding procedure IAID (A.3): a fixed number of bits, each in the context of the ones before.</summary>
internal sealed class SymbolIdDecoder
{
    /// <summary>Longest code length accepted: 2^24 symbols is far more than any real dictionary.</summary>
    public const int MaxCodeLength = 24;

    private readonly int _length;
    private readonly MqContexts _contexts;

    public SymbolIdDecoder(int codeLength)
    {
        if (codeLength > MaxCodeLength) throw new Jbig2DataException("Too many symbols");
        _length = codeLength;
        _contexts = new MqContexts(1 << codeLength);
    }

    public int Decode(MqDecoder mq)
    {
        int prev = 1;
        for (int i = 0; i < _length; i++) prev = (prev << 1) | mq.Decode(_contexts, prev);
        return prev - (1 << _length);
    }

    /// <summary>The number of bits needed to tell <paramref name="count"/> symbols apart: ceil(log2(count)).</summary>
    public static int CodeLength(long count)
    {
        int length = 0;
        while ((1L << length) < count) length++;
        return length;
    }
}
