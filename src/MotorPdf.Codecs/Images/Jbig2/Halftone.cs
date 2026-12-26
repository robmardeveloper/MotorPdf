using System.Buffers.Binary;
using MotorPdf.Codecs.Images.Arithmetic;

namespace MotorPdf.Codecs.Images.Jbig2;

/// <summary>The pattern dictionary segment (T.88, 7.4.4) and its decoding procedure (6.7).</summary>
internal static class PatternDictionary
{
    /// <summary>The patterns HDPATS[0] to HDPATS[GRAYMAX], all of the same size.</summary>
    public static Jbig2Bitmap[] Decode(Jbig2Segment s, Jbig2Budget budget, DecodeLimits limits)
    {
        var d = s.Data;
        if (d.Length < 7) throw new Jbig2DataException("Pattern dictionary segment is too short");
        int flags = d[0];
        bool mmr = (flags & 1) != 0;
        int template = (flags >> 1) & 3;
        int width = d[1], height = d[2];
        uint grayMax = BinaryPrimitives.ReadUInt32BigEndian(d[3..]);
        if (width == 0 || height == 0) throw new Jbig2DataException("Patterns with no size");
        long count = (long)grayMax + 1;
        // The collective bitmap holds every pattern side by side (6.7.5, step 1).
        Jbig2Bitmap.CheckSize(count * width, height, budget.Left);
        int total = (int)(count * width);

        Jbig2Bitmap collective;
        if (mmr)
        {
            // All the data after the header is one MMR block, so its length is known (6.2.6).
            collective = GenericRegion.DecodeMmr(d[7..], total, height, limits.Cancellation, out _);
        }
        else
        {
            // Table 27: the first adaptive pixel looks at the same place in the previous pattern.
            var mq = new MqDecoder();
            mq.Start(s.Source, s.Start + 7, d.Length - 7);
            ReadOnlySpan<int> at = [-width, 0, -3, -1, 2, -2, -2, -2];
            collective = GenericRegion.DecodeArithmetic(mq, new MqContexts(GenericRegion.ContextCount),
                total, height, template, false, at, null, limits.Cancellation);
        }

        var patterns = new Jbig2Bitmap[count];
        for (int gray = 0; gray < patterns.Length; gray++)
        {
            limits.Cancellation.ThrowIfCancellationRequested();
            patterns[gray] = collective.Crop(gray * width, 0, width, height);
            budget.Add(patterns[gray]);
        }
        return patterns;
    }
}

/// <summary>
/// The halftone region segment (T.88, 7.4.5), its decoding procedure (6.6) and the gray-scale image
/// it carries (annex C).
/// </summary>
internal static class HalftoneRegion
{
    /// <summary>Size of the halftone header after the region segment information field.</summary>
    public const int HeaderLength = 21;

    /// <param name="pos">Where the halftone flags start, just after the region segment information field.</param>
    public static Jbig2Bitmap Decode(Jbig2Segment s, int pos, int width, int height, Jbig2Bitmap[] patterns, DecodeLimits limits)
    {
        var d = s.Data;
        if (d.Length < pos + HeaderLength) throw new Jbig2DataException("Halftone region segment is too short");
        if (patterns.Length == 0) throw new Jbig2DataException("Halftone region with no patterns");
        int flags = d[pos];
        bool mmr = (flags & 1) != 0;
        int template = (flags >> 1) & 3;
        bool enableSkip = !mmr && (flags & 8) != 0;
        int op = (flags >> 4) & 7;
        var combination = op > 4 ? CombinationOperator.Or : (CombinationOperator)op;
        int defaultPixel = flags >> 7;
        uint gridWidth = BinaryPrimitives.ReadUInt32BigEndian(d[(pos + 1)..]);
        uint gridHeight = BinaryPrimitives.ReadUInt32BigEndian(d[(pos + 5)..]);
        int gridX = BinaryPrimitives.ReadInt32BigEndian(d[(pos + 9)..]);
        int gridY = BinaryPrimitives.ReadInt32BigEndian(d[(pos + 13)..]);
        int stepX = BinaryPrimitives.ReadUInt16BigEndian(d[(pos + 17)..]);
        int stepY = BinaryPrimitives.ReadUInt16BigEndian(d[(pos + 19)..]);
        pos += HeaderLength;
        Jbig2Bitmap.CheckSize(gridWidth, gridHeight, limits);
        var grid = new Grid((int)gridWidth, (int)gridHeight, gridX, gridY, stepX, stepY,
            patterns[0].Width, patterns[0].Height, width, height);

        Jbig2Bitmap.CheckSize(width, height, limits);
        var region = new Jbig2Bitmap(width, height);
        region.Fill(defaultPixel);

        // HSKIP (6.6.5.1): grid cells whose pattern would fall wholly outside the region are not coded.
        Jbig2Bitmap? skip = null;
        if (enableSkip)
        {
            skip = new Jbig2Bitmap(grid.Width, grid.Height);
            for (int mg = 0; mg < grid.Height; mg++)
                for (int ng = 0; ng < grid.Width; ng++)
                    if (grid.Outside(ng, mg)) skip.Set(ng, mg, 1);
        }

        // HBPP: enough bits for every pattern index (6.6.5, step 3).
        int bitsPerValue = 0;
        while ((1L << bitsPerValue) < patterns.Length) bitsPerValue++;
        // The planes live together with the region and the skip bitmap.
        var left = Jbig2Budget.Less(limits, region.Data.Length + (skip?.Data.Length ?? 0));
        var planes = GrayScale(s, pos, mmr, template, grid.Width, grid.Height, bitsPerValue, skip, left);

        // Rendering (6.6.5.2). Values over GRAYMAX break the rule of 7.4.5; they take the last pattern.
        long work = 0;
        for (int mg = 0; mg < grid.Height; mg++)
        {
            limits.Cancellation.ThrowIfCancellationRequested();
            for (int ng = 0; ng < grid.Width; ng++)
            {
                if (grid.Outside(ng, mg)) continue;
                uint value = 0;
                for (int j = 0; j < planes.Length; j++) value |= (uint)planes[j].Get(ng, mg) << j;
                var pattern = patterns[Math.Min(value, (uint)patterns.Length - 1)];
                // Patterns may overlap, so the work is bounded apart from the size of the region.
                work += (long)pattern.Width * pattern.Height + 1;
                if (work > 4 * limits.MaxImagePixels) throw new PdfLimitException("JBIG2 halftone region draws too many patterns");
                var (x, y) = grid.Position(ng, mg);
                region.Compose(pattern, (int)x, (int)y, combination);
            }
        }
        return region;
    }

    /// <summary>
    /// The gray-scale image decoding procedure (annex C). Returns the bitplanes GSPLANES[0] to GSPLANES[GSBPP - 1],
    /// already Gray-decoded, so that a value is the sum of its bits times 2 to the plane number.
    /// </summary>
    public static Jbig2Bitmap[] GrayScale(Jbig2Segment s, int pos, bool mmr, int template, int width, int height,
        int bitsPerValue, Jbig2Bitmap? skip, DecodeLimits limits)
    {
        var planes = new Jbig2Bitmap[bitsPerValue];
        if (bitsPerValue == 0) return planes;
        if ((long)bitsPerValue * ((width + 7) >> 3) * height > limits.MaxDecodedStreamBytes)
            throw new PdfLimitException("JBIG2 gray-scale image takes more memory than the limit");
        var d = s.Data;
        MqDecoder? mq = null;
        MqContexts? contexts = null;
        if (!mmr)
        {
            // One arithmetic decoder and one set of contexts serve every bitplane (table C.4).
            mq = new MqDecoder();
            mq.Start(s.Source, s.Start + Math.Min(pos, d.Length), Math.Max(0, d.Length - pos));
            contexts = new MqContexts(GenericRegion.ContextCount);
        }

        for (int j = bitsPerValue - 1; j >= 0; j--)
        {
            if (mmr)
            {
                // The length of each bitplane is not known, so each ends with EOFB on a byte boundary (6.2.6).
                pos = Math.Min(pos, d.Length);
                planes[j] = GenericRegion.DecodeMmr(d[pos..], width, height, limits.Cancellation, out int consumed);
                pos += consumed;
            }
            else
            {
                planes[j] = GenericRegion.DecodeArithmetic(mq!, contexts!, width, height, template, false,
                    GenericRegion.NominalAt(template), skip, limits.Cancellation);
            }

            // Each coded plane holds its true value XORed with the next more significant one (C.5, step 3 b).
            if (j < bitsPerValue - 1)
            {
                var coded = planes[j].Data;
                var above = planes[j + 1].Data;
                for (int i = 0; i < coded.Length; i++) coded[i] ^= above[i];
            }
        }
        return planes;
    }

    /// <summary>The halftone grid: where the pattern of each gray-scale value goes (figure 24).</summary>
    private readonly record struct Grid(int Width, int Height, int X, int Y, int StepX, int StepY,
        int PatternWidth, int PatternHeight, int RegionWidth, int RegionHeight)
    {
        /// <summary>The upper left pixel of the pattern at (<paramref name="ng"/>, <paramref name="mg"/>), with 8 fraction bits dropped.</summary>
        public (long X, long Y) Position(int ng, int mg) =>
            (((long)X + (long)mg * StepY + (long)ng * StepX) >> 8, ((long)Y + (long)mg * StepX - (long)ng * StepY) >> 8);

        /// <summary>True when the pattern would not touch any pixel of the region (6.6.5.1, step ii).</summary>
        public bool Outside(int ng, int mg)
        {
            var (x, y) = Position(ng, mg);
            return x + PatternWidth <= 0 || x >= RegionWidth || y + PatternHeight <= 0 || y >= RegionHeight;
        }
    }
}
