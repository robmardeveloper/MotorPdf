using System.Buffers.Binary;

namespace MotorPdf.Codecs.Images.Jpx;

/// <summary>
/// JPXDecode (PDF 7.4.9): JPEG 2000 images, either a JP2 file (boxes around the codestream) or a bare codestream.
/// The codestream gives the components. The JP2 header can turn them into channels through a palette, say which
/// channel is which colour or opacity, and say the colour space. PDF adds its own rules on top: the dictionary's
/// /ColorSpace wins over the file's, an /Indexed space means the palette is not applied, and /SMaskInData says
/// whether an opacity channel is the image's soft mask.
/// </summary>
internal sealed class JpxCodec : IImageCodec
{
    public string Name => "JPXDecode";

    /// <summary>What the JP2 header says, when there is one.</summary>
    private sealed class Header
    {
        public int? Enumerated;          // colr method 1
        public byte[]? IccProfile;       // colr method 2 or 3
        public uint[]? LabParameters;    // colr enum 14 with its own parameters: rl, ol, ra, oa, rb, ob, il
        public int[]? PaletteBits;       // pclr: bit depth of each palette column (bit 7 set: signed)
        public int[][]? Palette;         // pclr: [entry][column]
        public (int Component, int Type, int Column)[]? Mapping; // cmap: how each channel comes from a component
        public (int Channel, int Type, int Association)[]? Definitions; // cdef
    }

    /// <summary>One channel of the result: where its samples come from and what it is.</summary>
    private sealed class Channel
    {
        public int Component;
        public int[]? PaletteColumn; // null: the component's own samples
        public int Precision;
        public int Type;             // 0 colour, 1 opacity, 2 premultiplied opacity
        public int Association;      // for colour: 1, 2, 3... the colour it is. 0 when unknown
    }

    public DecodedImage Decode(ReadOnlySpan<byte> data, PdfDictionary? decodeParms, PdfDictionary imageDictionary, IPdfResolver resolver)
    {
        var limits = resolver.Limits;
        // Alive at once: the input the caller keeps, its copy, the codestream cut out of the boxes, the component
        // planes, the tile being decoded and at the end the samples and the opacity.
        var budget = new MemoryBudget(limits, held: data.Length);
        budget.Take(data.Length, "JPEG 2000 data");
        var bytes = data.ToArray();
        var header = new Header();
        byte[] codestream = IsCodestream(bytes, 0) ? bytes : ReadBoxes(bytes, header);
        if (!ReferenceEquals(codestream, bytes)) budget.Take(codestream.Length, "JPEG 2000 codestream");

        var cs = Codestream.Read(codestream, limits);
        int width = cs.Width - cs.OffsetX, height = cs.Height - cs.OffsetY;
        if (width <= 0 || height <= 0) throw new PdfFormatException("JPEG 2000: empty image");
        if ((long)width * height > limits.MaxImagePixels)
            throw new PdfLimitException($"JPEG 2000 image of {width}x{height} pixels is over the limit");

        var planes = DecodePlanes(cs, budget);

        bool hasColorSpace = imageDictionary.GetRaw("ColorSpace") is not null;
        bool indexed = hasColorSpace && IsIndexed(resolver.Resolve(imageDictionary.GetRaw("ColorSpace")), resolver);
        int smaskInData = (int)(imageDictionary.GetInteger(resolver, "SMaskInData") ?? 0);

        var channels = Channels(cs, header, applyPalette: !indexed);
        var colours = channels.Where(c => c.Type == 0).ToList();
        if (colours.Count == 0) throw new PdfFormatException("JPEG 2000: no colour channel");
        if (colours.All(c => c.Association > 0)) colours = [.. colours.OrderBy(c => c.Association)];
        var opacity = channels.FirstOrDefault(c => c.Type is 1 or 2);

        // With an /Indexed space the samples are palette indexes: they stay as they are, so they must fit a byte.
        int bits = indexed ? 8 : colours.Max(c => c.Precision) <= 8 ? 8 : 16;
        int count = colours.Count;
        long size = (long)width * height * count * (bits / 8);
        budget.Take(size, "JPEG 2000 samples");

        var samples = new byte[size];
        int max = bits == 8 ? 255 : 65535;
        var row = new int[width];
        var hint = hasColorSpace ? null : Hint(header, count);
        var lab = hint == ImageColorHint.Lab && header.Enumerated == 14 ? CieLab(header, colours) : default;
        for (int k = 0; k < count; k++)
        {
            limits.Cancellation.ThrowIfCancellationRequested();
            var ch = colours[k];
            int top = (1 << ch.Precision) - 1;
            // An L* with its own range or offset is moved to the 0 to 100 that PDF's Lab expects.
            bool moveL = k == 0 && lab.Range is not null && (lab.Lr != 100 || lab.Lo != 0);
            for (int y = 0; y < height; y++)
            {
                Sample(cs, planes, ch, y, row);
                for (int x = 0; x < width; x++)
                {
                    int v = indexed ? Math.Min(row[x], 255)
                        : moveL ? (int)Math.Round(Math.Clamp(lab.Lr * (row[x] - lab.Lo) / top / 100, 0, 1) * max)
                        : Scale(row[x], top, max);
                    long at = ((long)y * width + x) * count + k;
                    if (bits == 8) samples[at] = (byte)v;
                    else BinaryPrimitives.WriteUInt16BigEndian(samples.AsSpan((int)(at * 2)), (ushort)v);
                }
            }
        }

        byte[]? alpha = null;
        if (opacity is not null && smaskInData != 0 && !indexed)
        {
            budget.Take((long)width * height, "JPEG 2000 opacity");
            alpha = new byte[(long)width * height];
            int top = (1 << opacity.Precision) - 1;
            for (int y = 0; y < height; y++)
            {
                Sample(cs, planes, opacity, y, row);
                for (int x = 0; x < width; x++) alpha[(long)y * width + x] = (byte)Scale(row[x], top, 255);
            }
            if (smaskInData == 2 || opacity.Type == 2) Unpremultiply(samples, alpha, count, bits);
        }

        if (header.Enumerated is 18 or 22 && count == 3 && !indexed) YccToRgb(samples, bits);

        return new DecodedImage
        {
            Width = width,
            Height = height,
            Components = count,
            BitsPerComponent = bits,
            Samples = samples,
            ColorHint = hint,
            LabWhitePoint = lab.WhitePoint,
            LabRange = lab.Range,
            Alpha = alpha,
        };
    }

    /// <summary>
    /// The CIELab of JPX (ISO/IEC 15444-2, enumerated colour space 14) as a PDF Lab space. Each channel of
    /// precision p is v = 0 .. 2^p - 1 and L* = rl (v - ol) / (2^p - 1), a* = ra (v - oa) / (2^p - 1),
    /// b* = rb (v - ob) / (2^p - 1). Without parameters in the colour box: rl 100, ol 0, ra 170, oa 2^(p-1),
    /// rb 200, ob 2^(p-2) + 2^(p-3) and illuminant D50. As the map is linear, a* and b* become a /Range.
    /// </summary>
    private static (double[]? WhitePoint, double[]? Range, double Lr, double Lo) CieLab(Header header, List<Channel> colours)
    {
        if (colours.Count != 3) return default;
        int pa = colours[1].Precision, pb = colours[2].Precision;
        double topA = (1L << pa) - 1, topB = (1L << pb) - 1;
        var e = header.LabParameters;
        double rl = e?[0] ?? 100, ol = e?[1] ?? 0;
        double ra = e?[2] ?? 170, oa = e?[3] ?? (1L << (pa - 1));
        double rb = e?[4] ?? 200, ob = e?[5] ?? (1L << Math.Max(pb - 2, 0)) + (1L << Math.Max(pb - 3, 0));
        if (rl <= 0 || ra <= 0 || rb <= 0) return default;
        double[] white = e?[6] switch
        {
            0x00443635 => [0.9505, 1, 1.089],    // "D65"
            _ => [0.9642, 1, 0.8249],            // "D50", and any illuminant this engine does not know
        };
        double[] range = [-ra * oa / topA, ra * (topA - oa) / topA, -rb * ob / topB, rb * (topB - ob) / topB];
        return (white, range, rl, ol);
    }

    private static bool IsCodestream(byte[] b, int p) => p + 1 < b.Length && b[p] == 0xFF && b[p + 1] == 0x4F;

    private static bool IsIndexed(PdfObject space, IPdfResolver resolver) => space switch
    {
        PdfName n => n.Value is "Indexed" or "I",
        PdfArray { Count: > 0 } a => resolver.Resolve(a[0]) is PdfName { Value: "Indexed" or "I" },
        _ => false,
    };

    private static int Scale(int v, int top, int max) =>
        top == max ? v : top <= 0 ? 0 : (int)(((long)v * max * 2 + top) / (2L * top));

    // ---------------------------------------------------------------- JP2 boxes

    /// <summary>Reads the JP2 boxes: the header into <paramref name="header"/>, and returns the codestream.</summary>
    private static byte[] ReadBoxes(byte[] data, Header header)
    {
        byte[]? codestream = null;
        foreach (var (type, start, end) in Boxes(data, 0, data.Length))
        {
            if (type == "jp2h") ReadHeaderBox(data, start, end, header);
            else if (type == "jp2c" && codestream is null) codestream = data[start..end];
        }
        if (codestream is not null) return codestream;
        // Some writers put the codestream with no box, or a box with a wrong length: look for SOC followed by SIZ.
        for (int i = 0; i + 3 < data.Length; i++)
            if (data[i] == 0xFF && data[i + 1] == 0x4F && data[i + 2] == 0xFF && data[i + 3] == 0x51) return data[i..];
        throw new PdfFormatException("JPEG 2000: no codestream");
    }

    private static IEnumerable<(string Type, int Start, int End)> Boxes(byte[] data, int start, int end)
    {
        int p = start;
        while (p + 8 <= end)
        {
            long length = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(p));
            string type = System.Text.Encoding.ASCII.GetString(data, p + 4, 4);
            int body = p + 8;
            if (length == 1)
            {
                if (p + 16 > end) yield break;
                length = (long)BinaryPrimitives.ReadUInt64BigEndian(data.AsSpan(p + 8));
                body = p + 16;
            }
            long boxEnd = length == 0 ? end : p + length;
            if (length != 0 && length < body - p) yield break;
            if (boxEnd > end) boxEnd = end; // truncated: take what is there
            yield return (type, body, (int)boxEnd);
            p = (int)boxEnd;
        }
    }

    private static void ReadHeaderBox(byte[] data, int start, int end, Header header)
    {
        foreach (var (type, s, e) in Boxes(data, start, end))
        {
            var box = data.AsSpan(s, e - s);
            switch (type)
            {
                case "colr" when box.Length >= 3 && header.Enumerated is null && header.IccProfile is null:
                    int method = box[0];
                    if (method == 1 && box.Length >= 7)
                    {
                        header.Enumerated = (int)BinaryPrimitives.ReadUInt32BigEndian(box[3..]);
                        if (header.Enumerated == 14 && box.Length >= 7 + 28)
                        {
                            var lab = new uint[7];
                            for (int i = 0; i < 7; i++) lab[i] = BinaryPrimitives.ReadUInt32BigEndian(box[(7 + 4 * i)..]);
                            header.LabParameters = lab;
                        }
                    }
                    else if (method is 2 or 3) header.IccProfile = box[3..].ToArray();
                    break;
                case "pclr" when box.Length >= 3:
                    ReadPalette(box, header);
                    break;
                case "cmap":
                    var map = new (int, int, int)[box.Length / 4];
                    for (int i = 0; i < map.Length; i++)
                        map[i] = (BinaryPrimitives.ReadUInt16BigEndian(box[(4 * i)..]), box[4 * i + 2], box[4 * i + 3]);
                    header.Mapping = map;
                    break;
                case "cdef" when box.Length >= 2:
                    int n = Math.Min(BinaryPrimitives.ReadUInt16BigEndian(box), (box.Length - 2) / 6);
                    var defs = new (int, int, int)[n];
                    for (int i = 0; i < n; i++)
                    {
                        var d = box[(2 + 6 * i)..];
                        defs[i] = (BinaryPrimitives.ReadUInt16BigEndian(d), BinaryPrimitives.ReadUInt16BigEndian(d[2..]),
                            BinaryPrimitives.ReadUInt16BigEndian(d[4..]));
                    }
                    header.Definitions = defs;
                    break;
            }
        }
    }

    private static void ReadPalette(ReadOnlySpan<byte> box, Header header)
    {
        int entries = Math.Min((int)BinaryPrimitives.ReadUInt16BigEndian(box), 1024);
        int columns = box[2];
        if (columns == 0 || box.Length < 3 + columns) return;
        var bits = box.Slice(3, columns).ToArray().Select(b => (int)b).ToArray();
        var palette = new int[entries][];
        int p = 3 + columns;
        for (int e = 0; e < entries; e++)
        {
            palette[e] = new int[columns];
            for (int c = 0; c < columns; c++)
            {
                int depth = (bits[c] & 0x7F) + 1;
                int width = (depth + 7) / 8;
                if (p + width > box.Length) return;
                long v = 0;
                for (int i = 0; i < width; i++) v = (v << 8) | box[p + i];
                p += width;
                if ((bits[c] & 0x80) != 0)
                {
                    // Signed entries: sign-extend, then move to the unsigned range like the codestream samples.
                    long half = 1L << (depth - 1);
                    if ((v & half) != 0) v -= 1L << depth;
                    v += half;
                }
                palette[e][c] = (int)Math.Clamp(v, 0, (1L << Math.Min(depth, 30)) - 1);
            }
        }
        header.PaletteBits = bits;
        header.Palette = palette;
    }

    // ---------------------------------------------------------------- channels

    private static List<Channel> Channels(Codestream cs, Header header, bool applyPalette)
    {
        var channels = new List<Channel>();
        if (applyPalette && header.Palette is { } palette && header.PaletteBits is { } bits && header.Mapping is { } mapping)
        {
            foreach (var (component, type, column) in mapping)
            {
                if (component >= cs.Components.Length) throw new PdfFormatException("JPEG 2000: the channel map names a missing component");
                if (type == 1 && column < bits.Length)
                {
                    var values = new int[palette.Length];
                    for (int e = 0; e < values.Length; e++) values[e] = palette[e][column];
                    channels.Add(new Channel { Component = component, PaletteColumn = values, Precision = Math.Min((bits[column] & 0x7F) + 1, 16) });
                }
                else channels.Add(new Channel { Component = component, Precision = Math.Min(cs.Components[component].Precision, 16) });
            }
        }
        else if (!applyPalette && header.Palette is not null && header.Mapping is { Length: > 0 } indexMapping)
        {
            // The PDF says /Indexed: the palette indexes are the samples. They are the mapped component.
            int component = Math.Min(indexMapping[0].Component, cs.Components.Length - 1);
            channels.Add(new Channel { Component = component, Precision = Math.Min(cs.Components[component].Precision, 16) });
            return channels;
        }
        else
        {
            for (int c = 0; c < cs.Components.Length; c++)
                channels.Add(new Channel { Component = c, Precision = Math.Min(cs.Components[c].Precision, 16) });
        }

        if (header.Definitions is { } defs)
        {
            foreach (var (index, type, association) in defs)
            {
                if (index >= channels.Count) continue;
                channels[index].Type = type is 1 or 2 ? type : type == 0 ? 0 : 3; // 3: not a colour, not used
                channels[index].Association = association is > 0 and < 65535 ? association : 0;
                // An opacity channel tied to one colour only is not a soft mask PDF can use.
                if (type is 1 or 2 && association != 0) channels[index].Type = 3;
            }
        }
        return channels;
    }

    /// <summary>Row <paramref name="y"/> of a channel at full image size: subsampled components repeat their samples.</summary>
    private static void Sample(Codestream cs, int[][] planes, Channel ch, int y, int[] row)
    {
        var info = cs.Components[ch.Component];
        var plane = planes[ch.Component];
        int planeX0 = CeilDiv(cs.OffsetX, info.Dx), planeY0 = CeilDiv(cs.OffsetY, info.Dy);
        int planeW = CeilDiv(cs.Width, info.Dx) - planeX0, planeH = CeilDiv(cs.Height, info.Dy) - planeY0;
        int sy = Math.Clamp((cs.OffsetY + y) / info.Dy - planeY0, 0, planeH - 1);
        int rowStart = sy * planeW;
        for (int x = 0; x < row.Length; x++)
        {
            int sx = info.Dx == 1 ? x : Math.Clamp((cs.OffsetX + x) / info.Dx - planeX0, 0, planeW - 1);
            int v = plane[rowStart + sx];
            if (ch.PaletteColumn is { } column) v = column[Math.Clamp(v, 0, column.Length - 1)];
            row[x] = v;
        }
    }

    private static int CeilDiv(long a, long b) => (int)((a + b - 1) / b);

    /// <summary>
    /// The decoded components before any palette, colour conversion or upsampling, each at its own size and with
    /// the codestream's own values (signed ones back below zero). This is what ISO/IEC 15444-4 compares with its
    /// reference images, so the conformance tests use it.
    /// </summary>
    /// <param name="reduce">Wavelet levels left undone: each one halves the size (see <see cref="TileDecoder"/>).</param>
    internal static (int Width, int Height, int Precision, bool Signed, int[] Samples)[] DecodeComponents(
        byte[] data, DecodeLimits limits, int reduce = 0)
    {
        var budget = new MemoryBudget(limits, held: data.Length);
        byte[] codestream = IsCodestream(data, 0) ? data : ReadBoxes(data, new Header());
        if (!ReferenceEquals(codestream, data)) budget.Take(codestream.Length, "JPEG 2000 codestream");
        var cs = Codestream.Read(codestream, limits);
        var planes = DecodePlanes(cs, budget, reduce);
        var result = new (int, int, int, bool, int[])[planes.Length];
        for (int c = 0; c < planes.Length; c++)
        {
            var info = cs.Components[c];
            var (x0, y0, w, h) = PlaneArea(cs, info, reduce);
            if (info.Signed)
            {
                int half = 1 << (info.Precision - 1);
                for (int i = 0; i < planes[c].Length; i++) planes[c][i] -= half;
            }
            result[c] = (w, h, info.Precision, info.Signed, planes[c]);
        }
        return result;
    }

    /// <summary>Decodes every tile into one plane per component, each at that component's own size.</summary>
    private static int[][] DecodePlanes(Codestream cs, MemoryBudget budget, int reduce = 0)
    {
        var limits = budget.Limits;
        var planes = new int[cs.Components.Length][];
        for (int c = 0; c < planes.Length; c++)
        {
            var (_, _, w, h) = PlaneArea(cs, cs.Components[c], reduce);
            if (w <= 0 || h <= 0) throw new PdfFormatException("JPEG 2000: empty component");
            if ((long)w * h > Array.MaxLength) throw new PdfLimitException("JPEG 2000 components over the size limit");
            budget.Take((long)w * h * 4, "JPEG 2000 components");
            planes[c] = new int[(long)w * h];
        }
        for (int t = 0; t < cs.Tiles.Length; t++)
        {
            if (cs.Tiles[t] is not { } tile) continue;
            limits.Cancellation.ThrowIfCancellationRequested();
            // A tile lives together with the planes and the rest the budget counts, and goes before the next one.
            var decoder = new TileDecoder(cs, t, tile, budget.Left, reduce);
            decoder.Decode();
            for (int c = 0; c < planes.Length; c++)
            {
                var (x0, y0, w, _) = PlaneArea(cs, cs.Components[c], reduce);
                decoder.CopyTo(c, planes[c], w, x0, y0);
            }
        }
        return planes;
    }

    /// <summary>
    /// Where a component sits, in its own samples: the image area divided by its subsampling and, with a reduction
    /// of r levels, by 2^r, rounding up (B-2 and B-14).
    /// </summary>
    private static (int X0, int Y0, int Width, int Height) PlaneArea(Codestream cs, ComponentInfo info, int reduce)
    {
        long d = 1L << reduce;
        int x0 = CeilDiv(CeilDiv(cs.OffsetX, info.Dx), d), y0 = CeilDiv(CeilDiv(cs.OffsetY, info.Dy), d);
        int x1 = CeilDiv(CeilDiv(cs.Width, info.Dx), d), y1 = CeilDiv(CeilDiv(cs.Height, info.Dy), d);
        return (x0, y0, x1 - x0, y1 - y0);
    }

    // ---------------------------------------------------------------- colour

    private static ImageColorHint? Hint(Header header, int count)
    {
        ImageColorHint? fromFile = header.Enumerated switch
        {
            16 or 18 or 20 or 21 or 22 => ImageColorHint.Rgb,
            17 => ImageColorHint.Gray,
            12 => ImageColorHint.Cmyk,
            14 => ImageColorHint.Lab,
            _ => null,
        };
        if (fromFile is null && header.IccProfile is { Length: >= 20 } icc)
        {
            fromFile = System.Text.Encoding.ASCII.GetString(icc, 16, 4) switch
            {
                "GRAY" => ImageColorHint.Gray,
                "RGB " => ImageColorHint.Rgb,
                "CMYK" => ImageColorHint.Cmyk,
                "Lab " => ImageColorHint.Lab,
                _ => null,
            };
        }
        int expected = fromFile switch { ImageColorHint.Gray => 1, ImageColorHint.Cmyk => 4, null => 0, _ => 3 };
        if (fromFile is not null && expected == count) return fromFile;
        return count switch { 1 => ImageColorHint.Gray, 3 => ImageColorHint.Rgb, 4 => ImageColorHint.Cmyk, _ => null };
    }

    /// <summary>sYCC to sRGB (IEC 61966-2-1 annex F): the chroma channels are centred on half the range.</summary>
    private static void YccToRgb(byte[] samples, int bits)
    {
        int max = bits == 8 ? 255 : 65535;
        double half = (max + 1) / 2.0;
        int step = bits / 8;
        for (int i = 0; i + 3 * step <= samples.Length; i += 3 * step)
        {
            double y = Read(i), cb = Read(i + step) - half, cr = Read(i + 2 * step) - half;
            Write(i, y + 1.402 * cr);
            Write(i + step, y - 0.344136 * cb - 0.714136 * cr);
            Write(i + 2 * step, y + 1.772 * cb);
        }

        double Read(int at) => bits == 8 ? samples[at] : BinaryPrimitives.ReadUInt16BigEndian(samples.AsSpan(at));
        void Write(int at, double v)
        {
            int value = (int)Math.Clamp(Math.Round(v), 0, max);
            if (bits == 8) samples[at] = (byte)value;
            else BinaryPrimitives.WriteUInt16BigEndian(samples.AsSpan(at), (ushort)value);
        }
    }

    /// <summary>Colours stored multiplied by their opacity: divide them back (where the opacity is not zero).</summary>
    private static void Unpremultiply(byte[] samples, byte[] alpha, int count, int bits)
    {
        int step = bits / 8, max = bits == 8 ? 255 : 65535;
        for (long p = 0; p < alpha.Length; p++)
        {
            int a = alpha[p];
            if (a == 0 || a == 255) continue;
            for (int k = 0; k < count; k++)
            {
                int at = (int)((p * count + k) * step);
                int v = bits == 8 ? samples[at] : BinaryPrimitives.ReadUInt16BigEndian(samples.AsSpan(at));
                int u = Math.Min(max, (v * 255 + a / 2) / a);
                if (bits == 8) samples[at] = (byte)u;
                else BinaryPrimitives.WriteUInt16BigEndian(samples.AsSpan(at), (ushort)u);
            }
        }
    }
}
