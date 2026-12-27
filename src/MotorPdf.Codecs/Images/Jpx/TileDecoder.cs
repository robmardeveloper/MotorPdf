namespace MotorPdf.Codecs.Images.Jpx;

/// <summary>
/// Decodes one tile: lays out its components, resolutions, sub-bands, precincts and code-blocks (annex B), reads
/// its packets in the progression order, decodes the code-blocks, and undoes the quantization, the wavelet and
/// the component transform. The result is each component's samples in the tile, before the level shift.
/// </summary>
internal sealed class TileDecoder
{
    private sealed class CodeBlock
    {
        public int X0, Y0, X1, Y1;
        public bool Included;
        public int ZeroPlanes;
        public int LBlock = 3;
        public int Passes;
        public readonly List<Segment> Segments = [];
    }

    private sealed class PrecinctBand
    {
        public int BlocksAcross, BlocksDown;
        public CodeBlock[] Blocks = [];
        public TagTree? Inclusion, ZeroPlanes;
    }

    private sealed class Band
    {
        public int Orientation; // 0 LL, 1 HL, 2 LH, 3 HH
        public int X0, Y0, X1, Y1;
        public int OffsetX, OffsetY; // where its samples go in the tile-component buffer
        public int Planes;
        public float Step;
    }

    private sealed class Resolution
    {
        public int X0, Y0, X1, Y1;
        public int PrecinctWidthExp, PrecinctHeightExp;
        public int PrecinctsAcross, PrecinctsDown;
        public Band[] Bands = [];
        public PrecinctBand[][] Precincts = []; // [precinct][band]
        public int[] NextLayer = [];
    }

    private sealed class Component
    {
        public int X0, Y0, X1, Y1;
        public required CodingStyle Coding;
        public required Quantization Quant;
        public int RoiShift;
        public Resolution[] Resolutions = [];
        public Resolution Output = null!; // the highest resolution rebuilt: the top one, or lower with a reduction
        public int[]? Ints;
        public float[]? Floats;
        public int Width => X1 - X0;
        public int Height => Y1 - Y0;
    }

    private readonly Codestream _cs;
    private readonly TileData _tile;
    private readonly DecodeLimits _limits;
    private readonly MemoryBudget _memory; // the joined tile data and the components of this tile
    private readonly int _tx0, _ty0, _tx1, _ty1;
    private readonly Component[] _comps;
    private readonly int _reduce;

    /// <param name="limits">The limits, with the memory already lowered by what the caller keeps alive meanwhile.</param>
    /// <param name="reduce">
    /// How many wavelet levels to leave undone (the resolution reduction of ISO/IEC 15444-4): each one halves the
    /// size of every component. 0 decodes the full image.
    /// </param>
    public TileDecoder(Codestream cs, int index, TileData tile, DecodeLimits limits, int reduce = 0)
    {
        _cs = cs;
        _tile = tile;
        _limits = limits;
        _memory = new MemoryBudget(limits, held: 0);
        _reduce = reduce;
        int p = index % cs.TilesAcross, q = index / cs.TilesAcross;
        _tx0 = (int)Math.Max(cs.TileOffsetX + (long)p * cs.TileWidth, cs.OffsetX);
        _ty0 = (int)Math.Max(cs.TileOffsetY + (long)q * cs.TileHeight, cs.OffsetY);
        _tx1 = (int)Math.Min(cs.TileOffsetX + (long)(p + 1) * cs.TileWidth, cs.Width);
        _ty1 = (int)Math.Min(cs.TileOffsetY + (long)(q + 1) * cs.TileHeight, cs.Height);
        _comps = new Component[cs.Components.Length];
        for (int c = 0; c < _comps.Length; c++) _comps[c] = Layout(c);
    }

    /// <summary>The tile's area on the reference grid.</summary>
    public (int X0, int Y0, int X1, int Y1) Area => (_tx0, _ty0, _tx1, _ty1);

    /// <summary>Area of component <paramref name="c"/> in this tile, in that component's samples.</summary>
    public (int X0, int Y0, int X1, int Y1) ComponentArea(int c) =>
        (_comps[c].Output.X0, _comps[c].Output.Y0, _comps[c].Output.X1, _comps[c].Output.Y1);

    private static int CeilDiv(long a, long b) => (int)((a + b - 1) / b);

    private static int CeilShift(int a, int n) => n >= 31 ? (a > 0 ? 1 : 0) : (int)(((long)a + (1L << n) - 1) >> n);

    private Component Layout(int c)
    {
        var info = _cs.Components[c];
        var s = _tile.Settings;
        var comp = new Component
        {
            X0 = CeilDiv(_tx0, info.Dx), Y0 = CeilDiv(_ty0, info.Dy),
            X1 = CeilDiv(_tx1, info.Dx), Y1 = CeilDiv(_ty1, info.Dy),
            Coding = s.Coding[c], Quant = s.Quant[c], RoiShift = s.RoiShift[c],
        };
        int levels = comp.Coding.Levels;
        if (_reduce > levels) throw new PdfFormatException("JPEG 2000: the reduction is over the number of wavelet levels");
        comp.Resolutions = new Resolution[levels + 1];
        long blocks = 0;
        for (int r = 0; r <= levels; r++) comp.Resolutions[r] = LayoutResolution(comp, c, r, ref blocks);
        comp.Output = comp.Resolutions[levels - _reduce];
        return comp;
    }

    // One resolution level of a tile-component: its area, its sub-bands and its precincts.
    private Resolution LayoutResolution(Component comp, int c, int r, ref long blocks)
    {
        var coding = comp.Coding;
        int levels = coding.Levels;
        int n = levels - r;
        var res = new Resolution
        {
            X0 = CeilShift(comp.X0, n), Y0 = CeilShift(comp.Y0, n),
            X1 = CeilShift(comp.X1, n), Y1 = CeilShift(comp.Y1, n),
            PrecinctWidthExp = coding.PrecinctWidthExp[Math.Min(r, coding.PrecinctWidthExp.Length - 1)],
            PrecinctHeightExp = coding.PrecinctHeightExp[Math.Min(r, coding.PrecinctHeightExp.Length - 1)],
        };
        int ppx = res.PrecinctWidthExp, ppy = res.PrecinctHeightExp;
        if (res.X1 > res.X0 && res.Y1 > res.Y0)
        {
            res.PrecinctsAcross = CeilShift(res.X1, ppx) - (res.X0 >> ppx);
            res.PrecinctsDown = CeilShift(res.Y1, ppy) - (res.Y0 >> ppy);
        }

        // Sub-bands of this resolution and where they sit in the tile-component buffer.
        int lowW = r == 0 ? 0 : comp.Resolutions[r - 1].X1 - comp.Resolutions[r - 1].X0;
        int lowH = r == 0 ? 0 : comp.Resolutions[r - 1].Y1 - comp.Resolutions[r - 1].Y0;
        int[] orientations = r == 0 ? [0] : [1, 2, 3];
        res.Bands = new Band[orientations.Length];
        for (int b = 0; b < orientations.Length; b++)
        {
            int o = orientations[b];
            int xo = o & 1, yo = o >> 1;
            int nb = r == 0 ? levels : levels - r + 1;
            var band = res.Bands[b] = new Band
            {
                Orientation = o,
                X0 = BandEdge(comp.X0, nb, xo), Y0 = BandEdge(comp.Y0, nb, yo),
                X1 = BandEdge(comp.X1, nb, xo), Y1 = BandEdge(comp.Y1, nb, yo),
                OffsetX = xo * lowW, OffsetY = yo * lowH,
            };
            var (exponent, mantissa) = comp.Quant.Step(r == 0 ? 0 : 3 * (r - 1) + b + 1, r);
            band.Planes = comp.Quant.GuardBits + exponent - 1 + comp.RoiShift;
            int gain = o == 0 ? 0 : o == 3 ? 2 : 1;
            int range = _cs.Components[c].Precision + gain;
            band.Step = comp.Quant.Style == 0 ? 1f : (float)(Math.Pow(2, range - exponent) * (1 + mantissa / 2048.0));
        }

        LayoutPrecincts(res, coding, r, ref blocks);
        return res;
    }

    // Precincts of a resolution, and the code-blocks of each band inside them.
    private static void LayoutPrecincts(Resolution res, CodingStyle coding, int r, ref long blocks)
    {
        int ppx = res.PrecinctWidthExp, ppy = res.PrecinctHeightExp;
        int xcb = Math.Min(coding.BlockWidthExp, r == 0 ? ppx : Math.Max(ppx - 1, 0));
        int ycb = Math.Min(coding.BlockHeightExp, r == 0 ? ppy : Math.Max(ppy - 1, 0));
        int count = res.PrecinctsAcross * res.PrecinctsDown;
        if (count > 1 << 24) throw new PdfFormatException("JPEG 2000: too many precincts");
        res.Precincts = new PrecinctBand[count][];
        res.NextLayer = new int[count];
        int bandPpx = r == 0 ? ppx : Math.Max(ppx - 1, 0), bandPpy = r == 0 ? ppy : Math.Max(ppy - 1, 0);
        for (int k = 0; k < count; k++)
        {
            int px = (res.X0 >> ppx) + k % res.PrecinctsAcross;
            int py = (res.Y0 >> ppy) + k / res.PrecinctsAcross;
            var bands = res.Precincts[k] = new PrecinctBand[res.Bands.Length];
            for (int b = 0; b < res.Bands.Length; b++)
            {
                var band = res.Bands[b];
                long rx0 = (long)px << bandPpx, ry0 = (long)py << bandPpy;
                int x0 = (int)Math.Max(rx0, band.X0), y0 = (int)Math.Max(ry0, band.Y0);
                int x1 = (int)Math.Min(rx0 + (1L << bandPpx), band.X1), y1 = (int)Math.Min(ry0 + (1L << bandPpy), band.Y1);
                var pb = bands[b] = new PrecinctBand();
                if (x1 <= x0 || y1 <= y0) continue;
                int bx0 = x0 >> xcb, by0 = y0 >> ycb;
                pb.BlocksAcross = CeilShift(x1, xcb) - bx0;
                pb.BlocksDown = CeilShift(y1, ycb) - by0;
                blocks += (long)pb.BlocksAcross * pb.BlocksDown;
                if (blocks > 1 << 22) throw new PdfFormatException("JPEG 2000: too many code-blocks");
                pb.Blocks = new CodeBlock[pb.BlocksAcross * pb.BlocksDown];
                for (int j = 0; j < pb.BlocksDown; j++)
                for (int i = 0; i < pb.BlocksAcross; i++)
                {
                    int cx = (bx0 + i) << xcb, cy = (by0 + j) << ycb;
                    pb.Blocks[j * pb.BlocksAcross + i] = new CodeBlock
                    {
                        X0 = Math.Max(cx, x0), Y0 = Math.Max(cy, y0),
                        X1 = Math.Min(cx + (1 << xcb), x1), Y1 = Math.Min(cy + (1 << ycb), y1),
                    };
                }
                pb.Inclusion = new TagTree(pb.BlocksAcross, pb.BlocksDown);
                pb.ZeroPlanes = new TagTree(pb.BlocksAcross, pb.BlocksDown);
            }
        }
    }

    // Edge of a sub-band (B-15): the component edge moved by the band's offset and divided by 2^nb.
    private static int BandEdge(int edge, int nb, int offset)
    {
        long shifted = edge - (offset == 0 ? 0L : 1L << (nb - 1));
        if (nb >= 62) return shifted > 0 ? 1 : 0;
        long d = 1L << nb;
        return (int)(shifted >= 0 ? (shifted + d - 1) / d : -((-shifted) / d));
    }

    /// <summary>Reads the packets, decodes the code-blocks and rebuilds each component of the tile.</summary>
    public void Decode()
    {
        ReadPackets();
        var block = new BlockDecoder();
        for (int c = 0; c < _comps.Length; c++)
        {
            var comp = _comps[c];
            long size = (long)comp.Width * comp.Height;
            // Every component of the tile stays alive until the tile is copied into the planes.
            _memory.Take(size * 4, "JPEG 2000 tile");
            bool reversible = comp.Coding.Reversible;
            if (reversible) comp.Ints = new int[size];
            else comp.Floats = new float[size];
            foreach (var res in comp.Resolutions.AsSpan(0, comp.Resolutions.Length - _reduce))
            foreach (var precinct in res.Precincts)
            for (int b = 0; b < precinct.Length; b++)
            {
                var band = res.Bands[b];
                foreach (var cb in precinct[b].Blocks)
                {
                    if (cb.Passes == 0) continue;
                    _limits.Cancellation.ThrowIfCancellationRequested();
                    int top = band.Planes - 1 - cb.ZeroPlanes;
                    if (top < 0 || top > 30) continue;
                    int w = cb.X1 - cb.X0, h = cb.Y1 - cb.Y0;
                    block.Decode(cb.Segments, w, h, band.Orientation, comp.Coding.BlockStyle, top);
                    Store(block, comp, band, cb, w, h);
                }
            }

            // Undo the wavelet, one level at a time, from the lowest resolution up.
            for (int r = 1; r < comp.Resolutions.Length - _reduce; r++)
            {
                var res = comp.Resolutions[r];
                if (reversible) Wavelet.Inverse53(comp.Ints!, comp.Width, res.X0, res.X1, res.Y0, res.Y1);
                else Wavelet.Inverse97(comp.Floats!, comp.Width, res.X0, res.X1, res.Y0, res.Y1);
            }
        }
        if (_tile.Settings.Mct && _comps.Length >= 3) UndoComponentTransform();
    }

    private static void Store(BlockDecoder block, Component comp, Band band, CodeBlock cb, int w, int h)
    {
        int stride = comp.Width;
        int roi = comp.RoiShift;
        for (int y = 0; y < h; y++)
        {
            int row = (band.OffsetY + cb.Y0 - band.Y0 + y) * stride + band.OffsetX + cb.X0 - band.X0;
            for (int x = 0; x < w; x++)
            {
                int v = block.Value(x, y);
                if (v == 0) continue;
                int mag = Math.Abs(v);
                // Region of interest (maxshift): the large values were scaled up, the background was not.
                if (roi > 0 && mag >= 1 << (roi + 1)) mag >>= roi;
                if (comp.Ints is { } ints)
                {
                    int value = mag >> 1;
                    ints[row + x] = v < 0 ? -value : value;
                }
                else
                {
                    float value = mag * band.Step / 2;
                    comp.Floats![row + x] = v < 0 ? -value : value;
                }
            }
        }
    }

    /// <summary>The inverse component transform (annex G): RCT with the 5-3 wavelet, ICT with the 9-7 one.</summary>
    private void UndoComponentTransform()
    {
        var (a, b, c) = (_comps[0], _comps[1], _comps[2]);
        if (a.Width != b.Width || a.Width != c.Width || a.Height != b.Height || a.Height != c.Height) return;
        // With a reduction only the top-left corner holds samples, but the rest of the buffer is harmless.
        int n = a.Width * a.Height;
        if (a.Ints is { } y && b.Ints is { } u && c.Ints is { } v)
        {
            for (int i = 0; i < n; i++)
            {
                int g = y[i] - ((u[i] + v[i]) >> 2);
                int r = v[i] + g, bl = u[i] + g;
                y[i] = r;
                u[i] = g;
                v[i] = bl;
            }
        }
        else if (a.Floats is { } yf && b.Floats is { } cb && c.Floats is { } cr)
        {
            for (int i = 0; i < n; i++)
            {
                float yy = yf[i], u2 = cb[i], v2 = cr[i];
                yf[i] = yy + 1.402f * v2;
                cb[i] = yy - 0.34413f * u2 - 0.71414f * v2;
                cr[i] = yy + 1.772f * u2;
            }
        }
    }

    /// <summary>
    /// Writes component <paramref name="c"/> of the tile into <paramref name="plane"/>, with the level shift and
    /// clamped to the component's range. Values come out unsigned, from 0 to 2^precision - 1.
    /// </summary>
    public void CopyTo(int c, int[] plane, int planeWidth, int planeX0, int planeY0)
    {
        var comp = _comps[c];
        var info = _cs.Components[c];
        int max = (int)((1L << info.Precision) - 1);
        int shift = 1 << (info.Precision - 1);
        // Signed samples are centred on zero: moving them up by half the range gives the same result as unsigned ones.
        var area = comp.Output;
        int width = area.X1 - area.X0;
        for (int y = 0; y < area.Y1 - area.Y0; y++)
        {
            int src = y * comp.Width;
            int dst = (area.Y0 - planeY0 + y) * planeWidth + area.X0 - planeX0;
            for (int x = 0; x < width; x++)
            {
                long v = comp.Ints is { } ints ? ints[src + x] : (long)MathF.Round(comp.Floats![src + x]);
                plane[dst + x] = (int)Math.Clamp(v + shift, 0, max);
            }
        }
    }

    // ---------------------------------------------------------------- packets

    private void ReadPackets()
    {
        var s = _tile.Settings;
        int total = _tile.Parts.Sum(p => p.Length);
        _memory.Take(total, "JPEG 2000 tile data");
        var body = new byte[total];
        int at = 0;
        foreach (var (start, length) in _tile.Parts)
        {
            Array.Copy(_cs.Data, start, body, at, length);
            at += length;
        }
        var bodyBits = new HeaderBits(body, 0, body.Length);
        HeaderBits? packed = _tile.PackedHeaders is { } ph ? new HeaderBits([.. ph], 0, ph.Count) : null;

        var changes = s.Progressions.Count > 0
            ? s.Progressions
            : [new ProgressionChange(0, 0, s.Layers, 33, _comps.Length, s.Order)];
        foreach (var change in changes)
        {
            int layers = Math.Min(change.LayerEnd, s.Layers);
            int compEnd = Math.Min(change.CompEnd, _comps.Length);
            int maxRes = 0;
            for (int c = change.CompStart; c < compEnd; c++) maxRes = Math.Max(maxRes, _comps[c].Resolutions.Length);
            int resEnd = Math.Min(change.ResEnd, maxRes);
            foreach (var (l, r, c, k) in Order(change.Order, layers, change.ResStart, resEnd, change.CompStart, compEnd))
            {
                if (bodyBits.Position >= body.Length && packed is null) return; // no more data: the rest stays empty
                var res = _comps[c].Resolutions[r];
                if (res.NextLayer[k] != l) continue;
                res.NextLayer[k]++;
                ReadPacket(bodyBits, packed ?? bodyBits, _comps[c], res, k, l);
            }
        }
    }

    /// <summary>The packets of a progression, as (layer, resolution, component, precinct), in the order of B.12.</summary>
    private IEnumerable<(int L, int R, int C, int K)> Order(int order, int layers, int r0, int r1, int c0, int c1)
    {
        switch (order)
        {
            case 0: // LRCP
                for (int l = 0; l < layers; l++)
                for (int r = r0; r < r1; r++)
                for (int c = c0; c < c1; c++)
                    if (r < _comps[c].Resolutions.Length)
                        for (int k = 0; k < _comps[c].Resolutions[r].Precincts.Length; k++) yield return (l, r, c, k);
                break;
            case 1: // RLCP
                for (int r = r0; r < r1; r++)
                for (int l = 0; l < layers; l++)
                for (int c = c0; c < c1; c++)
                    if (r < _comps[c].Resolutions.Length)
                        for (int k = 0; k < _comps[c].Resolutions[r].Precincts.Length; k++) yield return (l, r, c, k);
                break;
            case 2: // RPCL
                for (int r = r0; r < r1; r++)
                    foreach (var (y, x) in Positions(c0, c1, r, r + 1))
                    for (int c = c0; c < c1; c++)
                        if (PrecinctAt(c, r, x, y) is int k)
                            for (int l = 0; l < layers; l++) yield return (l, r, c, k);
                break;
            case 3: // PCRL
                foreach (var (y, x) in Positions(c0, c1, r0, r1))
                for (int c = c0; c < c1; c++)
                for (int r = r0; r < r1; r++)
                    if (PrecinctAt(c, r, x, y) is int k)
                        for (int l = 0; l < layers; l++) yield return (l, r, c, k);
                break;
            case 4: // CPRL
                for (int c = c0; c < c1; c++)
                    foreach (var (y, x) in Positions(c, c + 1, r0, r1))
                    for (int r = r0; r < r1; r++)
                        if (PrecinctAt(c, r, x, y) is int k)
                            for (int l = 0; l < layers; l++) yield return (l, r, c, k);
                break;
        }
    }

    /// <summary>
    /// The points of the tile, row by row, where a precinct of the given components and resolutions may start:
    /// the steps are the smallest precinct size seen on the reference grid.
    /// </summary>
    private IEnumerable<(int Y, int X)> Positions(int c0, int c1, int r0, int r1)
    {
        long stepX = long.MaxValue, stepY = long.MaxValue;
        for (int c = c0; c < c1; c++)
        {
            var comp = _comps[c];
            for (int r = r0; r < Math.Min(r1, comp.Resolutions.Length); r++)
            {
                var res = comp.Resolutions[r];
                int n = comp.Resolutions.Length - 1 - r;
                stepX = Math.Min(stepX, (long)_cs.Components[c].Dx << Math.Min(res.PrecinctWidthExp + n, 40));
                stepY = Math.Min(stepY, (long)_cs.Components[c].Dy << Math.Min(res.PrecinctHeightExp + n, 40));
            }
        }
        if (stepX == long.MaxValue) yield break;
        for (long y = _ty0; y < _ty1; y += stepY - y % stepY)
        for (long x = _tx0; x < _tx1; x += stepX - x % stepX)
            yield return ((int)y, (int)x);
    }

    /// <summary>The precinct of component <paramref name="c"/> at resolution <paramref name="r"/> that starts at (x, y), if any.</summary>
    private int? PrecinctAt(int c, int r, int x, int y)
    {
        var comp = _comps[c];
        if (r >= comp.Resolutions.Length) return null;
        var res = comp.Resolutions[r];
        if (res.Precincts.Length == 0) return null;
        int n = comp.Resolutions.Length - 1 - r;
        var info = _cs.Components[c];
        int ppx = res.PrecinctWidthExp, ppy = res.PrecinctHeightExp;
        long gridX = (long)info.Dx << Math.Min(ppx + n, 40), gridY = (long)info.Dy << Math.Min(ppy + n, 40);
        bool startsX = x % gridX == 0 || x == _tx0 && (((long)res.X0 << n) % (1L << Math.Min(ppx + n, 40))) != 0;
        bool startsY = y % gridY == 0 || y == _ty0 && (((long)res.Y0 << n) % (1L << Math.Min(ppy + n, 40))) != 0;
        if (!startsX || !startsY) return null;
        int px = (int)((CeilDiv(x, (long)info.Dx << n) >> ppx) - (res.X0 >> ppx));
        int py = (int)((CeilDiv(y, (long)info.Dy << n) >> ppy) - (res.Y0 >> ppy));
        if (px < 0 || py < 0 || px >= res.PrecinctsAcross || py >= res.PrecinctsDown) return null;
        return py * res.PrecinctsAcross + px;
    }

    private void ReadPacket(HeaderBits body, HeaderBits header, Component comp, Resolution res, int k, int layer)
    {
        var s = _tile.Settings;
        if (s.UsesSop) body.SkipMarker(0xFF91, 6);
        var contributions = new List<(Segment Segment, int Passes, int Length)>();
        if (header.Bit() != 0)
        {
            int style = comp.Coding.BlockStyle;
            foreach (var pb in res.Precincts[k])
            {
                for (int j = 0; j < pb.BlocksDown; j++)
                for (int i = 0; i < pb.BlocksAcross; i++)
                {
                    var cb = pb.Blocks[j * pb.BlocksAcross + i];
                    bool included = cb.Included ? header.Bit() != 0 : pb.Inclusion!.Below(header, i, j, layer + 1);
                    if (!included) continue;
                    if (!cb.Included)
                    {
                        cb.ZeroPlanes = pb.ZeroPlanes!.Value(header, i, j);
                        cb.Included = true;
                    }
                    int passes = ReadPassCount(header);
                    while (header.Bit() != 0)
                    {
                        cb.LBlock++;
                        if (cb.LBlock > 32) break;
                    }
                    // The new passes fill the open segment, then new ones. Each length has Lblock + log2(passes) bits.
                    while (passes > 0)
                    {
                        Segment seg;
                        int room;
                        var last = cb.Segments.Count > 0 ? cb.Segments[^1] : null;
                        int lastMax = last is null ? 0 : MaxPasses(style, cb.Passes - last.Passes);
                        if (last is not null && last.Passes < lastMax)
                        {
                            seg = last;
                            room = lastMax - last.Passes;
                        }
                        else
                        {
                            seg = new Segment();
                            cb.Segments.Add(seg);
                            room = MaxPasses(style, cb.Passes);
                        }
                        int take = Math.Min(passes, room);
                        int bits = cb.LBlock + Log2(take);
                        int length = bits > 31 ? int.MaxValue : header.Bits(bits);
                        contributions.Add((seg, take, length));
                        seg.Passes += take; // counted now so that the next segment starts at the right pass
                        cb.Passes += take;
                        passes -= take;
                    }
                }
            }
        }
        header.Align();
        if (s.UsesEph) header.SkipMarker(0xFF92, 2);

        foreach (var (seg, _, length) in contributions)
        {
            int available = Math.Max(0, Math.Min(length, body.End - body.Position));
            if (available > 0) seg.Bytes.AddRange(body.Data.AsSpan(body.Position, available).ToArray());
            body.Position += available;
        }
    }

    /// <summary>Most passes a segment that starts at pass <paramref name="firstPass"/> can hold, by the code-block style.</summary>
    private static int MaxPasses(int style, int firstPass)
    {
        if ((style & BlockDecoder.TermAll) != 0) return 1;
        if ((style & BlockDecoder.Bypass) == 0) return int.MaxValue;
        // Bypass: the first ten passes are one arithmetic segment. Then each significance and refinement pair is
        // a raw segment and each cleanup pass an arithmetic one.
        if (firstPass < 10) return 10 - firstPass;
        return (firstPass - 10) % 3 == 0 ? 2 : (firstPass - 10) % 3 == 1 ? 1 : 1;
    }

    private static int Log2(int v) => 31 - System.Numerics.BitOperations.LeadingZeroCount((uint)v);

    /// <summary>The number of new passes (table B.4).</summary>
    private static int ReadPassCount(HeaderBits h)
    {
        if (h.Bit() == 0) return 1;
        if (h.Bit() == 0) return 2;
        int v = h.Bits(2);
        if (v < 3) return 3 + v;
        v = h.Bits(5);
        if (v < 31) return 6 + v;
        return 37 + h.Bits(7);
    }
}
