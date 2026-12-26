using System.Buffers.Binary;

namespace MotorPdf.Codecs.Images.Jpx;

/// <summary>One image component as the SIZ marker describes it.</summary>
internal readonly record struct ComponentInfo(int Precision, bool Signed, int Dx, int Dy);

/// <summary>How the samples of one component are coded: from COD, or COC for that component (A.6.1, A.6.2).</summary>
internal sealed record CodingStyle
{
    public int Levels { get; init; }

    /// <summary>Code-block width and height exponents (2 to 10).</summary>
    public int BlockWidthExp { get; init; }
    public int BlockHeightExp { get; init; }

    /// <summary>Code-block style bits: 1 bypass, 2 reset, 4 terminate each pass, 8 vertically causal, 16 predictable termination, 32 segmentation symbols.</summary>
    public int BlockStyle { get; init; }

    /// <summary>True for the reversible 5-3 wavelet, false for the irreversible 9-7 one.</summary>
    public bool Reversible { get; init; }

    /// <summary>Precinct width and height exponents for each resolution, from 0 (lowest) to <see cref="Levels"/>.</summary>
    public required byte[] PrecinctWidthExp { get; init; }
    public required byte[] PrecinctHeightExp { get; init; }
}

/// <summary>Quantization of one component: from QCD, or QCC for that component (A.6.4, A.6.5).</summary>
internal sealed record Quantization
{
    /// <summary>0 none (reversible), 1 scalar derived, 2 scalar expounded.</summary>
    public int Style { get; init; }
    public int GuardBits { get; init; }

    /// <summary>Exponent and mantissa of each sub-band, in the order LL, then HL, LH, HH from the lowest level up.</summary>
    public required (int Exponent, int Mantissa)[] Steps { get; init; }

    /// <summary>The exponent and mantissa of sub-band <paramref name="index"/> (0 is LL) at decomposition level <paramref name="resolution"/>.</summary>
    public (int Exponent, int Mantissa) Step(int index, int resolution)
    {
        if (Style == 1)
        {
            // Derived: every sub-band takes the LL values, with the exponent lowered one per level (E-5).
            var (e, m) = Steps.Length > 0 ? Steps[0] : (0, 0);
            return (Math.Max(e - Math.Max(resolution - 1, 0), 0), m);
        }
        if (Steps.Length == 0) return (0, 0);
        return Steps[Math.Min(index, Steps.Length - 1)];
    }
}

/// <summary>One change of progression from a POC marker (A.6.6). End values are exclusive.</summary>
internal readonly record struct ProgressionChange(int ResStart, int CompStart, int LayerEnd, int ResEnd, int CompEnd, int Order);

/// <summary>Settings that hold for a whole tile: the main header ones, replaced by those in the tile's own header.</summary>
internal sealed class TileSettings
{
    public int Order;
    public int Layers;
    public bool Mct;
    public bool UsesSop;
    public bool UsesEph;
    public required CodingStyle[] Coding;
    public required Quantization[] Quant;
    public required int[] RoiShift;
    public List<ProgressionChange> Progressions = [];

    public TileSettings Clone() => new()
    {
        Order = Order,
        Layers = Layers,
        Mct = Mct,
        UsesSop = UsesSop,
        UsesEph = UsesEph,
        Coding = (CodingStyle[])Coding.Clone(),
        Quant = (Quantization[])Quant.Clone(),
        RoiShift = (int[])RoiShift.Clone(),
        Progressions = [.. Progressions],
    };
}

/// <summary>The data of one tile, gathered from all of its tile-parts.</summary>
internal sealed class TileData
{
    public required TileSettings Settings;
    public List<(int Start, int Length)> Parts = [];

    /// <summary>Packet headers moved out of the data by PPM or PPT markers, or null when they stay in the data.</summary>
    public List<byte>? PackedHeaders;
}

/// <summary>
/// Reads the markers of a JPEG 2000 codestream (ISO 15444-1, annex A): the image and tile sizes, the coding and
/// quantization settings, and where the data of each tile is. Unknown markers are skipped.
/// </summary>
internal sealed class Codestream
{
    public int Width, Height, OffsetX, OffsetY;
    public int TileWidth, TileHeight, TileOffsetX, TileOffsetY;
    public int TilesAcross, TilesDown;
    public ComponentInfo[] Components = [];
    public TileData?[] Tiles = [];
    public readonly byte[] Data;

    private TileSettings _main = null!;
    private bool _codingSeen;
    private readonly HashSet<int> _componentCoding = [];
    private readonly HashSet<int> _componentQuant = [];
    private List<byte>? _ppm;

    private Codestream(byte[] data) => Data = data;

    public static Codestream Read(byte[] data, DecodeLimits limits)
    {
        var cs = new Codestream(data);
        cs.Parse(limits);
        return cs;
    }

    private int U16(int p) => p + 2 <= Data.Length ? BinaryPrimitives.ReadUInt16BigEndian(Data.AsSpan(p)) : throw Bad("marker past the end");
    private int U8(int p) => p < Data.Length ? Data[p] : throw Bad("marker past the end");
    private long U32(int p) => p + 4 <= Data.Length ? BinaryPrimitives.ReadUInt32BigEndian(Data.AsSpan(p)) : throw Bad("marker past the end");

    private static PdfFormatException Bad(string message) => new("JPEG 2000: " + message);

    /// <summary>Markers FF30 to FF3F are reserved and have no length or body: a decoder skips them (A.1.3).</summary>
    private static bool IsBareMarker(int marker) => marker is >= 0xFF30 and <= 0xFF3F;

    private void Parse(DecodeLimits limits)
    {
        if (Data.Length < 4 || Data[0] != 0xFF || Data[1] != 0x4F) throw Bad("no SOC marker");
        int p = 2;
        bool sizSeen = false;
        // Main header: up to the first SOT.
        while (true)
        {
            if (p + 4 > Data.Length) throw Bad("the main header has no end");
            int marker = U16(p);
            if (marker == 0xFF90) break;
            if ((marker & 0xFF00) != 0xFF00) throw Bad("marker expected in the main header");
            if (IsBareMarker(marker)) { p += 2; continue; }
            int length = U16(p + 2);
            int body = p + 4, end = p + 2 + length;
            if (length < 2 || end > Data.Length) throw Bad("marker segment past the end");
            switch (marker)
            {
                case 0xFF51:
                    ReadSiz(body, end, limits);
                    sizSeen = true;
                    break;
                case 0xFF52 when sizSeen: ReadCod(_main, body, end, mainHeader: true); break;
                case 0xFF53 when sizSeen: ReadCoc(_main, body, end, mainHeader: true); break;
                case 0xFF5C when sizSeen: ReadQcd(_main, body, end, mainHeader: true); break;
                case 0xFF5D when sizSeen: ReadQcc(_main, body, end, mainHeader: true); break;
                case 0xFF5E when sizSeen: ReadRgn(_main, body, end); break;
                case 0xFF5F when sizSeen: ReadPoc(_main, body, end); break;
                case 0xFF60:
                    // PPM: Zppm, then the headers of every tile-part in order.
                    (_ppm ??= []).AddRange(Data.AsSpan(body + 1, end - body - 1).ToArray());
                    break;
            }
            p = end;
        }
        if (!sizSeen) throw Bad("no SIZ marker");

        var ppmParts = _ppm is null ? null : SplitPpm(_ppm);
        int partIndex = 0;

        // Tile-parts: SOT, the tile-part header, SOD and the data.
        while (p + 12 <= Data.Length && U16(p) == 0xFF90)
        {
            limits.Cancellation.ThrowIfCancellationRequested();
            int lsot = U16(p + 2);
            int tileIndex = U16(p + 4);
            long psot = U32(p + 6);
            int tilePart = U8(p + 10);
            int start = p;
            long partEnd = psot == 0 ? Data.Length : start + psot;
            if (partEnd > Data.Length) partEnd = Data.Length; // truncated: use what is there
            p += 2 + lsot;
            if (tileIndex >= Tiles.Length) { p = (int)partEnd; partIndex++; continue; }

            var tile = Tiles[tileIndex] ??= new TileData { Settings = _main.Clone() };
            bool first = tilePart == 0 || tile.Parts.Count == 0;
            List<byte>? ppt = null;
            while (p + 2 <= partEnd)
            {
                int marker = U16(p);
                if (marker == 0xFF93) { p += 2; break; }
                if ((marker & 0xFF00) != 0xFF00) { p = (int)partEnd; break; }
                if (IsBareMarker(marker)) { p += 2; continue; }
                if (p + 4 > partEnd) { p = (int)partEnd; break; }
                int length = U16(p + 2);
                int body = p + 4, end = p + 2 + length;
                if (length < 2 || end > partEnd) { p = (int)partEnd; break; }
                // Coding settings are only allowed in the first tile-part of a tile.
                switch (marker)
                {
                    case 0xFF52 when first: ReadCod(tile.Settings, body, end, mainHeader: false); break;
                    case 0xFF53 when first: ReadCoc(tile.Settings, body, end, mainHeader: false); break;
                    case 0xFF5C when first: ReadQcd(tile.Settings, body, end, mainHeader: false); break;
                    case 0xFF5D when first: ReadQcc(tile.Settings, body, end, mainHeader: false); break;
                    case 0xFF5E when first: ReadRgn(tile.Settings, body, end); break;
                    case 0xFF5F:
                        if (first) tile.Settings.Progressions.Clear();
                        ReadPoc(tile.Settings, body, end);
                        break;
                    case 0xFF61: (ppt ??= []).AddRange(Data.AsSpan(body + 1, end - body - 1).ToArray()); break;
                }
                p = end;
            }
            if (p < partEnd) tile.Parts.Add((p, (int)partEnd - p));
            if (ppmParts is not null)
            {
                tile.PackedHeaders ??= [];
                if (partIndex < ppmParts.Count) tile.PackedHeaders.AddRange(ppmParts[partIndex]);
            }
            else if (ppt is not null)
            {
                (tile.PackedHeaders ??= []).AddRange(ppt);
            }
            partIndex++;
            p = (int)partEnd;
            if (psot == 0) break;
        }
    }

    /// <summary>The PPM data holds, for each tile-part in order, a 4-byte length and that many bytes of headers.</summary>
    private static List<byte[]> SplitPpm(List<byte> ppm)
    {
        var parts = new List<byte[]>();
        var data = ppm.ToArray();
        int p = 0;
        while (p + 4 <= data.Length)
        {
            long n = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(p));
            p += 4;
            int take = (int)Math.Min(n, data.Length - p);
            parts.Add(data.AsSpan(p, take).ToArray());
            p += take;
        }
        return parts;
    }

    private void ReadSiz(int p, int end, DecodeLimits limits)
    {
        Width = (int)Math.Min(U32(p + 2), int.MaxValue);
        Height = (int)Math.Min(U32(p + 6), int.MaxValue);
        OffsetX = (int)Math.Min(U32(p + 10), int.MaxValue);
        OffsetY = (int)Math.Min(U32(p + 14), int.MaxValue);
        TileWidth = (int)Math.Min(U32(p + 18), int.MaxValue);
        TileHeight = (int)Math.Min(U32(p + 22), int.MaxValue);
        TileOffsetX = (int)Math.Min(U32(p + 26), int.MaxValue);
        TileOffsetY = (int)Math.Min(U32(p + 30), int.MaxValue);
        int count = U16(p + 34);
        if (Width <= OffsetX || Height <= OffsetY || TileWidth == 0 || TileHeight == 0 || count == 0)
            throw Bad("bad image size");
        if (TileOffsetX > OffsetX || TileOffsetY > OffsetY || (long)TileOffsetX + TileWidth <= OffsetX || (long)TileOffsetY + TileHeight <= OffsetY)
            throw Bad("bad tile grid");
        if ((long)(Width - OffsetX) * (Height - OffsetY) > limits.MaxImagePixels)
            throw new PdfLimitException($"JPEG 2000 image of {Width - OffsetX}x{Height - OffsetY} pixels is over the limit");
        if (p + 36 + 3 * count > end) throw Bad("SIZ is too short");

        Components = new ComponentInfo[count];
        for (int i = 0; i < count; i++)
        {
            int ssiz = U8(p + 36 + 3 * i);
            int dx = U8(p + 37 + 3 * i), dy = U8(p + 38 + 3 * i);
            int precision = (ssiz & 0x7F) + 1;
            if (precision > 31 || dx == 0 || dy == 0) throw Bad("bad component");
            Components[i] = new ComponentInfo(precision, (ssiz & 0x80) != 0, dx, dy);
        }

        TilesAcross = (int)((Width - (long)TileOffsetX + TileWidth - 1) / TileWidth);
        TilesDown = (int)((Height - (long)TileOffsetY + TileHeight - 1) / TileHeight);
        if ((long)TilesAcross * TilesDown > 65535) throw Bad("too many tiles");
        Tiles = new TileData?[TilesAcross * TilesDown];

        var defaultCoding = new CodingStyle
        {
            Levels = 5, BlockWidthExp = 6, BlockHeightExp = 6, Reversible = true,
            PrecinctWidthExp = Enumerable.Repeat((byte)15, 33).ToArray(),
            PrecinctHeightExp = Enumerable.Repeat((byte)15, 33).ToArray(),
        };
        var defaultQuant = new Quantization { Style = 0, GuardBits = 2, Steps = [] };
        _main = new TileSettings
        {
            Layers = 1,
            Coding = Enumerable.Repeat(defaultCoding, count).ToArray(),
            Quant = Enumerable.Repeat(defaultQuant, count).ToArray(),
            RoiShift = new int[count],
        };
    }

    private int ComponentIndex(ref int p)
    {
        int c;
        if (Components.Length < 257) { c = U8(p); p += 1; }
        else { c = U16(p); p += 2; }
        return c;
    }

    private CodingStyle ReadSpcod(int p, int end, bool customPrecincts)
    {
        int levels = Math.Min(U8(p), 32);
        int xcb = (U8(p + 1) & 0xF) + 2, ycb = (U8(p + 2) & 0xF) + 2;
        if (xcb > 10 || ycb > 10 || xcb + ycb > 12) throw Bad("bad code-block size");
        int style = U8(p + 3);
        int transform = U8(p + 4);
        var pw = new byte[levels + 1];
        var ph = new byte[levels + 1];
        for (int r = 0; r <= levels; r++)
        {
            if (customPrecincts && p + 5 + r < end)
            {
                int v = U8(p + 5 + r);
                pw[r] = (byte)(v & 0xF);
                ph[r] = (byte)(v >> 4);
            }
            else
            {
                pw[r] = 15;
                ph[r] = 15;
            }
        }
        return new CodingStyle
        {
            Levels = levels, BlockWidthExp = xcb, BlockHeightExp = ycb, BlockStyle = style,
            Reversible = transform == 1, PrecinctWidthExp = pw, PrecinctHeightExp = ph,
        };
    }

    private void ReadCod(TileSettings s, int p, int end, bool mainHeader)
    {
        int scod = U8(p);
        s.Order = U8(p + 1);
        s.Layers = Math.Max(U16(p + 2), 1);
        s.Mct = U8(p + 4) != 0;
        s.UsesSop = (scod & 2) != 0;
        s.UsesEph = (scod & 4) != 0;
        var coding = ReadSpcod(p + 5, end, (scod & 1) != 0);
        for (int c = 0; c < s.Coding.Length; c++)
        {
            // A COC in the main header wins over the main COD. In a tile header, the tile COD wins over both.
            if (mainHeader && _componentCoding.Contains(c)) continue;
            s.Coding[c] = coding;
        }
        if (mainHeader) _codingSeen = true;
    }

    private void ReadCoc(TileSettings s, int p, int end, bool mainHeader)
    {
        int c = ComponentIndex(ref p);
        if (c >= s.Coding.Length) return;
        int scoc = U8(p);
        s.Coding[c] = ReadSpcod(p + 1, end, (scoc & 1) != 0);
        if (mainHeader) _componentCoding.Add(c);
    }

    private Quantization ReadQuant(int p, int end)
    {
        int sq = U8(p);
        int style = sq & 0x1F, guard = sq >> 5;
        var steps = new List<(int, int)>();
        p++;
        if (style == 0)
        {
            for (; p < end; p++) steps.Add((U8(p) >> 3, 0));
        }
        else
        {
            for (; p + 1 < end; p += 2)
            {
                int v = U16(p);
                steps.Add((v >> 11, v & 0x7FF));
                if (style == 1) break;
            }
        }
        return new Quantization { Style = style, GuardBits = guard, Steps = [.. steps] };
    }

    private void ReadQcd(TileSettings s, int p, int end, bool mainHeader)
    {
        var q = ReadQuant(p, end);
        for (int c = 0; c < s.Quant.Length; c++)
        {
            if (mainHeader && _componentQuant.Contains(c)) continue;
            s.Quant[c] = q;
        }
    }

    private void ReadQcc(TileSettings s, int p, int end, bool mainHeader)
    {
        int c = ComponentIndex(ref p);
        if (c >= s.Quant.Length) return;
        s.Quant[c] = ReadQuant(p, end);
        if (mainHeader) _componentQuant.Add(c);
    }

    private void ReadRgn(TileSettings s, int p, int end)
    {
        int c = ComponentIndex(ref p);
        if (c >= s.RoiShift.Length || p + 1 >= end) return;
        if (U8(p) == 0) s.RoiShift[c] = U8(p + 1);
    }

    private void ReadPoc(TileSettings s, int p, int end)
    {
        int compBytes = Components.Length < 257 ? 1 : 2;
        int entry = 5 + 2 * compBytes;
        while (p + entry <= end)
        {
            int rs = U8(p);
            int cs = compBytes == 1 ? U8(p + 1) : U16(p + 1);
            int q = p + 1 + compBytes;
            int le = U16(q);
            int re = U8(q + 2);
            int ce = compBytes == 1 ? U8(q + 3) : U16(q + 3);
            if (ce == 0) ce = compBytes == 1 ? 256 : 16384;
            int order = U8(q + 3 + compBytes);
            s.Progressions.Add(new ProgressionChange(rs, cs, le, re, ce, order));
            p += entry;
        }
    }

    /// <summary>True when the main header had a COD marker. Without it the file is broken, but the defaults are used.</summary>
    public bool HasCoding => _codingSeen;
}
