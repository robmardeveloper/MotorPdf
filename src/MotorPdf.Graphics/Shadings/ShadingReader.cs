using MotorPdf.Graphics.Color;
using MotorPdf.Graphics.Functions;

namespace MotorPdf.Graphics.Shadings;

/// <summary>
/// Builds a shading (ISO 32000-2, 8.7.4.5) from its dictionary or stream. A shading that cannot be drawn at all
/// (unknown type, missing function or coordinates) throws <see cref="PdfFormatException"/> so Core can skip it.
/// A mesh whose data ends early keeps the triangles and patches read so far.
/// </summary>
internal static class ShadingReader
{
    /// <summary>Bounds against meshes made to exhaust memory.</summary>
    public const int MaxVertices = 1_000_000, MaxPatches = 200_000;

    /// <summary><paramref name="colorSpace"/> replaces the shading's /ColorSpace when given (a page Default space).</summary>
    public static ShadingBase Read(PdfObject? obj, IPdfResolver r, bool blackPoint = false, IColorSpace? colorSpace = null)
    {
        var (dict, stream) = r.Resolve(obj) switch
        {
            PdfStream s => (s.Dictionary, s),
            PdfDictionary d => (d, (PdfStream?)null),
            _ => throw new PdfFormatException("A shading must be a dictionary or a stream."),
        };

        long type = dict.GetInteger(r, "ShadingType") ?? throw new PdfFormatException("Shading without /ShadingType.");
        if (dict.GetRaw("ColorSpace") is not { } csObj) throw new PdfFormatException("Shading without /ColorSpace.");
        var space = colorSpace ?? ColorSpaceReader.Read(csObj, r, blackPoint: blackPoint);
        if (space.IsPattern) throw new PdfFormatException("A shading cannot use the Pattern colour space.");

        double[]? bboxNumbers = Numbers(dict, r, "BBox", 4);
        Rect? bbox = bboxNumbers is null ? null : Rect.Normalized(bboxNumbers[0], bboxNumbers[1], bboxNumbers[2], bboxNumbers[3]);
        double[]? background = Numbers(dict, r, "Background", space.Components);

        switch (type)
        {
            case 1:
            {
                var function = ReadFunction(dict, r) ?? throw new PdfFormatException("Type 1 shading without /Function.");
                double[] domain = Numbers(dict, r, "Domain", 4) ?? [0, 1, 0, 1];
                double[]? m = Numbers(dict, r, "Matrix", 6);
                var matrix = m is null ? Matrix.Identity : new Matrix(m[0], m[1], m[2], m[3], m[4], m[5]);
                return new FunctionShading(space, bbox, background, function, domain, matrix);
            }

            case 2 or 3:
            {
                var function = ReadFunction(dict, r) ?? throw new PdfFormatException($"Type {type} shading without /Function.");
                double[] coords = Numbers(dict, r, "Coords", type == 2 ? 4 : 6) ?? throw new PdfFormatException("Shading without /Coords.");
                if (type == 3 && (coords[2] < 0 || coords[5] < 0)) throw new PdfFormatException("Radial shading with a negative radius.");
                double[] domain = Numbers(dict, r, "Domain", 2) ?? [0, 1];
                bool e0 = false, e1 = false;
                if (dict.GetArray(r, "Extend") is { Count: >= 2 } ext)
                {
                    e0 = r.Resolve(ext[0]) is PdfBoolean { Value: true };
                    e1 = r.Resolve(ext[1]) is PdfBoolean { Value: true };
                }

                return new GradientShading((int)type, space, bbox, background, function, coords, domain[0], domain[1], e0, e1);
            }

            case >= 4 and <= 7:
            {
                if (stream is null) throw new PdfFormatException($"Type {type} shading must be a stream.");
                var function = ReadFunction(dict, r);
                if (function is not null && space is IndexedSpace) function = null; // not allowed together: use the indices
                var mesh = MeshReader.Read((int)type, dict, r.DecodeStream(stream), r, function is null ? space.Components : 1);
                bool antiAlias = r.Resolve(dict.GetRaw("AntiAlias")) is PdfBoolean { Value: true };
                return new MeshShading((int)type, space, bbox, background, function, mesh, antiAlias);
            }

            default:
                throw new PdfFormatException($"Unknown /ShadingType {type}.");
        }
    }

    private static IPdfFunction? ReadFunction(PdfDictionary dict, IPdfResolver r) =>
        dict.GetRaw("Function") is { } f && r.Resolve(f) is not PdfNull ? FunctionReader.ReadOneOrMany(f, r) : null;

    /// <summary>At least <paramref name="count"/> finite numbers, or null.</summary>
    internal static double[]? Numbers(PdfDictionary dict, IPdfResolver r, string key, int count)
    {
        if (dict.GetArray(r, key) is not { } a || a.Count < count) return null;
        var result = new double[count];
        for (int i = 0; i < count; i++)
        {
            switch (r.Resolve(a[i]))
            {
                case PdfInteger n: result[i] = n.Value; break;
                case PdfReal x when double.IsFinite(x.Value): result[i] = x.Value; break;
                default: return null;
            }
        }

        return result;
    }
}

/// <summary>Reads the vertices and patches of types 4 to 7 from their packed bits.</summary>
internal static class MeshReader
{
    public static MeshData Read(int type, PdfDictionary dict, byte[] data, IPdfResolver r, int valueCount)
    {
        int coordBits = (int)(dict.GetInteger(r, "BitsPerCoordinate") ?? 0);
        int compBits = (int)(dict.GetInteger(r, "BitsPerComponent") ?? 0);
        int flagBits = (int)(dict.GetInteger(r, "BitsPerFlag") ?? 8);
        if (coordBits is not (1 or 2 or 4 or 8 or 12 or 16 or 24 or 32)) throw new PdfFormatException("Bad /BitsPerCoordinate.");
        if (compBits is not (1 or 2 or 4 or 8 or 12 or 16)) throw new PdfFormatException("Bad /BitsPerComponent.");
        if (type != 5 && flagBits is not (2 or 4 or 8)) throw new PdfFormatException("Bad /BitsPerFlag.");
        double[] decode = ShadingReader.Numbers(dict, r, "Decode", 4 + 2 * valueCount)
            ?? throw new PdfFormatException("Mesh shading without a usable /Decode.");

        var mesh = new MeshData { ValueCount = valueCount };
        var bits = new BitReader(data);
        var reader = new VertexReader(bits, coordBits, compBits, decode, valueCount);
        var cancel = r.Limits.Cancellation;

        switch (type)
        {
            case 4: FreeForm(mesh, bits, reader, flagBits, cancel); break;
            case 5:
            {
                long perRow = dict.GetInteger(r, "VerticesPerRow") ?? 0;
                if (perRow < 2) throw new PdfFormatException("Lattice shading with /VerticesPerRow under 2.");
                Lattice(mesh, reader, (int)Math.Min(perRow, ShadingReader.MaxVertices), cancel);
                break;
            }

            default: Patches(mesh, bits, reader, flagBits, type == 7, cancel); break;
        }

        mesh.Seal();
        return mesh;
    }

    /// <summary>
    /// Type 4. Flag 0 starts a new triangle with this vertex and the next two. Flag 1 makes a triangle with the last
    /// two vertices (a strip), flag 2 with the first and the last (a fan). Every vertex starts on a byte.
    /// </summary>
    private static void FreeForm(MeshData mesh, BitReader bits, VertexReader reader, int flagBits, CancellationToken cancel)
    {
        int a = -1, b = -1, c = -1;
        int pending = 0; // vertices still needed to finish a triangle started with flag 0
        while (bits.Has(flagBits) && mesh.PointsList.Count / 2 < ShadingReader.MaxVertices)
        {
            int flag = (int)bits.Read(flagBits);
            if (!reader.TryAdd(mesh)) break;
            bits.Align();
            int v = mesh.PointsList.Count / 2 - 1;
            if ((v & 4095) == 0) cancel.ThrowIfCancellationRequested();

            if (pending > 0)
            {
                if (pending == 2) b = v;
                else
                {
                    c = v;
                    mesh.Triangles.Add((a, b, c));
                }

                pending--;
                continue;
            }

            switch (flag)
            {
                case 0:
                    a = v;
                    pending = 2;
                    break;
                case 1 when c >= 0:
                    (a, b, c) = (b, c, v);
                    mesh.Triangles.Add((a, b, c));
                    break;
                case 2 when c >= 0:
                    (b, c) = (c, v);
                    mesh.Triangles.Add((a, b, c));
                    break;
                default:
                    return; // a bad flag, or a strip before any triangle: keep what was read
            }
        }
    }

    /// <summary>Type 5: rows of vertices, each pair of neighbouring rows cut into two triangles per cell.</summary>
    private static void Lattice(MeshData mesh, VertexReader reader, int perRow, CancellationToken cancel)
    {
        while (mesh.PointsList.Count / 2 < ShadingReader.MaxVertices && reader.TryAdd(mesh))
            if ((mesh.PointsList.Count & 8191) == 0) cancel.ThrowIfCancellationRequested();

        int rows = mesh.PointsList.Count / 2 / perRow;
        for (int row = 0; row + 1 < rows; row++)
        for (int col = 0; col + 1 < perRow; col++)
        {
            int v00 = row * perRow + col, v01 = v00 + 1, v10 = v00 + perRow, v11 = v10 + 1;
            mesh.Triangles.Add((v00, v01, v10));
            mesh.Triangles.Add((v01, v11, v10));
        }
    }

    // Where each control point read from the stream goes, as i*4+j for Pij. The first four are the shared edge.
    private static readonly int[] CoonsOrder = [0, 1, 2, 3, 7, 11, 15, 14, 13, 12, 8, 4];
    private static readonly int[] TensorExtra = [5, 6, 10, 9]; // P11 P12 P22 P21

    /// <summary>
    /// Types 6 and 7. With flag 0 a patch brings all its points and four colours. With flags 1, 2 and 3 it shares an
    /// edge with the previous patch: the first four points and two colours are taken from that patch.
    /// </summary>
    private static void Patches(MeshData mesh, BitReader bits, VertexReader reader, int flagBits, bool tensor, CancellationToken cancel)
    {
        int n = mesh.ValueCount;
        Patch? previous = null;
        var point = new double[2];
        var value = new double[n];

        while (bits.Has(flagBits) && mesh.Patches.Count < ShadingReader.MaxPatches)
        {
            if ((mesh.Patches.Count & 1023) == 0) cancel.ThrowIfCancellationRequested();
            int flag = (int)bits.Read(flagBits);
            if (flag > 3 || (flag != 0 && previous is null)) return;

            var pts = new double[32];
            var vals = new double[4 * n]; // c00, c03, c33, c30
            int firstRead = 0, firstColour = 0;
            if (flag != 0)
            {
                var p = previous!;
                // The shared edge, in the new patch's order P00 P01 P02 P03, and the two shared corner colours.
                int[] edge = flag switch
                {
                    1 => [3, 7, 11, 15],   // P03 P13 P23 P33
                    2 => [15, 14, 13, 12], // P33 P32 P31 P30
                    _ => [12, 8, 4, 0],    // P30 P20 P10 P00
                };
                (int c0, int c1) = flag switch { 1 => (1, 2), 2 => (2, 3), _ => (3, 0) };
                for (int k = 0; k < 4; k++)
                {
                    pts[2 * CoonsOrder[k]] = p.Points[2 * edge[k]];
                    pts[2 * CoonsOrder[k] + 1] = p.Points[2 * edge[k] + 1];
                }

                Array.Copy(p.Values, c0 * n, vals, 0, n);
                Array.Copy(p.Values, c1 * n, vals, n, n);
                firstRead = 4;
                firstColour = 2;
            }

            bool complete = true;
            for (int k = firstRead; k < 12 + (tensor ? 4 : 0) && complete; k++)
            {
                int at = k < 12 ? CoonsOrder[k] : TensorExtra[k - 12];
                complete = reader.TryPoint(point);
                (pts[2 * at], pts[2 * at + 1]) = (point[0], point[1]);
            }

            for (int c = firstColour; c < 4 && complete; c++)
            {
                complete = reader.TryValues(value);
                value.CopyTo(vals, c * n);
            }

            if (!complete) return;
            bits.Align();
            if (!tensor) CoonsInterior(pts);
            previous = new Patch(pts, vals);
            mesh.Patches.Add(previous);
        }
    }

    /// <summary>The four inner points that make a Coons patch a tensor-product patch (ISO 32000-2, 8.7.4.5.8).</summary>
    private static void CoonsInterior(double[] p)
    {
        for (int k = 0; k < 2; k++)
        {
            double P(int i, int j) => p[2 * (i * 4 + j) + k];
            double p11 = (-4 * P(0, 0) + 6 * (P(0, 1) + P(1, 0)) - 2 * (P(0, 3) + P(3, 0)) + 3 * (P(3, 1) + P(1, 3)) - P(3, 3)) / 9;
            double p12 = (-4 * P(0, 3) + 6 * (P(0, 2) + P(1, 3)) - 2 * (P(0, 0) + P(3, 3)) + 3 * (P(3, 2) + P(1, 0)) - P(3, 0)) / 9;
            double p21 = (-4 * P(3, 0) + 6 * (P(3, 1) + P(2, 0)) - 2 * (P(3, 3) + P(0, 0)) + 3 * (P(0, 1) + P(2, 3)) - P(0, 3)) / 9;
            double p22 = (-4 * P(3, 3) + 6 * (P(3, 2) + P(2, 3)) - 2 * (P(3, 0) + P(0, 3)) + 3 * (P(0, 2) + P(2, 0)) - P(0, 0)) / 9;
            p[2 * 5 + k] = p11;
            p[2 * 6 + k] = p12;
            p[2 * 9 + k] = p21;
            p[2 * 10 + k] = p22;
        }
    }

    /// <summary>One vertex: x, y and its values, each mapped through /Decode.</summary>
    private sealed class VertexReader(BitReader bits, int coordBits, int compBits, double[] decode, int n)
    {
        private readonly double _coordMax = coordBits == 32 ? uint.MaxValue : (1L << coordBits) - 1;
        private readonly double _compMax = (1 << compBits) - 1;
        private readonly double[] _point = new double[2];
        private readonly double[] _values = new double[n];

        public bool TryPoint(double[] into)
        {
            if (!bits.Has(2 * coordBits)) return false;
            into[0] = decode[0] + bits.Read(coordBits) * (decode[1] - decode[0]) / _coordMax;
            into[1] = decode[2] + bits.Read(coordBits) * (decode[3] - decode[2]) / _coordMax;
            return true;
        }

        public bool TryValues(double[] into)
        {
            if (!bits.Has(n * compBits)) return false;
            for (int i = 0; i < n; i++)
                into[i] = decode[4 + 2 * i] + bits.Read(compBits) * (decode[5 + 2 * i] - decode[4 + 2 * i]) / _compMax;
            return true;
        }

        /// <summary>Reads a whole vertex into the mesh, or returns false when the data ends.</summary>
        public bool TryAdd(MeshData mesh)
        {
            if (!TryPoint(_point) || !TryValues(_values)) return false;
            mesh.PointsList.Add(_point[0]);
            mesh.PointsList.Add(_point[1]);
            mesh.ValuesList.AddRange(_values);
            return true;
        }
    }

    /// <summary>Reads big-endian bit fields of up to 32 bits.</summary>
    private sealed class BitReader(byte[] data)
    {
        private long _bit;

        public bool Has(int count) => _bit + count <= (long)data.Length * 8;

        public uint Read(int count)
        {
            ulong v = 0;
            for (int i = 0; i < count; i++, _bit++)
                v = (v << 1) | (uint)((data[_bit >> 3] >> (7 - (int)(_bit & 7))) & 1);
            return (uint)v;
        }

        public void Align() => _bit = (_bit + 7) & ~7L;
    }
}
