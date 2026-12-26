using System.Buffers.Binary;

namespace MotorPdf.Codecs.Fonts;

/// <summary>
/// Bounds-checked big-endian reads over a font program. Any read outside the data throws
/// <see cref="PdfFormatException"/>, so a damaged table never reads past its end.
/// </summary>
internal readonly struct FontData(ReadOnlyMemory<byte> bytes)
{
    public ReadOnlyMemory<byte> Bytes { get; } = bytes;
    public int Length => Bytes.Length;

    public byte U8(int offset)
    {
        Check(offset, 1);
        return Bytes.Span[offset];
    }

    public sbyte I8(int offset) => (sbyte)U8(offset);

    public ushort U16(int offset)
    {
        Check(offset, 2);
        return BinaryPrimitives.ReadUInt16BigEndian(Bytes.Span[offset..]);
    }

    public short I16(int offset) => (short)U16(offset);

    public uint U32(int offset)
    {
        Check(offset, 4);
        return BinaryPrimitives.ReadUInt32BigEndian(Bytes.Span[offset..]);
    }

    public int I32(int offset) => (int)U32(offset);

    /// <summary>Unsigned integer of 1 to 4 bytes (CFF offsets).</summary>
    public int Offset(int offset, int size)
    {
        Check(offset, size);
        var s = Bytes.Span;
        uint v = 0;
        for (int i = 0; i < size; i++) v = (v << 8) | s[offset + i];
        if (v > int.MaxValue) throw new PdfFormatException("Font offset out of range.");
        return (int)v;
    }

    /// <summary>2.14 fixed point (TrueType composite scales).</summary>
    public double F2Dot14(int offset) => I16(offset) / 16384.0;

    public ReadOnlyMemory<byte> Slice(int offset, int length)
    {
        Check(offset, length);
        return Bytes.Slice(offset, length);
    }

    public bool Has(int offset, int length) =>
        offset >= 0 && length >= 0 && (long)offset + length <= Bytes.Length;

    private void Check(int offset, int length)
    {
        if (!Has(offset, length))
            throw new PdfFormatException($"Font data read at {offset} (+{length}) is outside the {Bytes.Length} bytes.");
    }
}

/// <summary>Writes into another sink after a transform. Used to bring every font to 1000 units per em.</summary>
internal sealed class TransformSink(IPathSink target, Matrix m) : IPathSink
{
    public void MoveTo(double x, double y) { var p = m.Transform(x, y); target.MoveTo(p.X, p.Y); }
    public void LineTo(double x, double y) { var p = m.Transform(x, y); target.LineTo(p.X, p.Y); }

    public void CubicTo(double x1, double y1, double x2, double y2, double x3, double y3)
    {
        var a = m.Transform(x1, y1);
        var b = m.Transform(x2, y2);
        var c = m.Transform(x3, y3);
        target.CubicTo(a.X, a.Y, b.X, b.Y, c.X, c.Y);
    }

    public void Close() => target.Close();
}
