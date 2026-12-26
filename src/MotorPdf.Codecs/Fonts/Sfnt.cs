using System.Text;

namespace MotorPdf.Codecs.Fonts;

/// <summary>
/// The table directory of an sfnt font (TrueType "\0\1\0\0" or "true", OpenType "OTTO", or the first font of a
/// "ttcf" collection). Fonts embedded in PDF often lack tables or have wrong lengths, so a table whose length runs
/// past the end is cut to what is there instead of rejected.
/// </summary>
internal sealed class Sfnt
{
    private readonly Dictionary<string, (int Offset, int Length)> _tables = new(StringComparer.Ordinal);

    public FontData Data { get; }
    public bool IsCff => _tables.ContainsKey("CFF ");

    private Sfnt(FontData data) => Data = data;

    public static Sfnt Parse(ReadOnlyMemory<byte> bytes)
    {
        var data = new FontData(bytes);
        var sfnt = new Sfnt(data);
        int start = 0;
        uint tag = data.U32(0);
        if (tag == 0x74746366) // "ttcf": use the first font
            start = data.I32(12);

        int numTables = data.U16(start + 4);
        for (int i = 0; i < numTables; i++)
        {
            int rec = start + 12 + i * 16;
            if (!data.Has(rec, 16)) break;
            string name = Encoding.ASCII.GetString(data.Slice(rec, 4).Span);
            long offset = data.U32(rec + 8);
            long length = data.U32(rec + 12);
            if (offset >= data.Length) continue;
            length = Math.Min(length, data.Length - offset);
            sfnt._tables.TryAdd(name, ((int)offset, (int)length));
        }
        if (sfnt._tables.Count == 0) throw new PdfFormatException("Font has no tables.");
        return sfnt;
    }

    public bool TryGet(string tag, out int offset, out int length)
    {
        if (_tables.TryGetValue(tag, out var t)) { offset = t.Offset; length = t.Length; return true; }
        offset = length = 0;
        return false;
    }

    public FontData? Table(string tag) =>
        TryGet(tag, out int offset, out int length) ? new FontData(Data.Slice(offset, length)) : null;
}
