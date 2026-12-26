namespace MotorPdf.Codecs.Images.Jpx;

/// <summary>
/// Raw bits of the passes that the selective arithmetic coding bypass leaves uncoded (D.6). After a 0xFF byte
/// the next byte holds only seven bits. Past the end it reads ones, which the coder never relies on.
/// </summary>
internal sealed class RawBitReader
{
    private byte[] _data = [];
    private int _pos;
    private int _end;
    private int _byte;
    private int _bits;
    private bool _afterFF;

    public void Start(byte[] data, int start, int length)
    {
        _data = data;
        _pos = start;
        _end = start + length;
        _bits = 0;
        _afterFF = false;
    }

    public int Bit()
    {
        if (_bits == 0)
        {
            _byte = _pos < _end ? _data[_pos] : 0xFF;
            _pos++;
            _bits = _afterFF ? 7 : 8;
            _afterFF = _byte == 0xFF;
        }
        _bits--;
        return (_byte >> _bits) & 1;
    }
}
