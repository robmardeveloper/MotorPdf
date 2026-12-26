namespace MotorPdf.Graphics.Raster;

/// <summary>
/// The current clip, as antialiased coverage per pixel. Immutable: q/Q just keep references to earlier masks.
/// Outside <see cref="Bounds"/> everything is clipped away. Inside, <see cref="Alpha"/> gives the coverage,
/// or is null when the whole box is inside (the usual page or rectangle clip, which then costs no memory).
/// </summary>
internal sealed class ClipMask
{
    private ClipMask(PixelBox bounds, byte[]? alpha)
    {
        Bounds = bounds;
        Alpha = alpha;
    }

    public PixelBox Bounds { get; }

    /// <summary>Bounds.Width x Bounds.Height values, row by row. Null means 255 everywhere inside the bounds.</summary>
    public byte[]? Alpha { get; }

    public bool IsEmpty => Bounds.IsEmpty;

    public static ClipMask Rectangle(PixelBox box) => new(box, null);

    public byte At(int x, int y)
    {
        if (!Bounds.Contains(x, y)) return 0;
        return Alpha is null ? (byte)255 : Alpha[(y - Bounds.Y0) * Bounds.Width + (x - Bounds.X0)];
    }

    /// <summary>The intersection of this clip with the path held by <paramref name="path"/>.</summary>
    public ClipMask Intersect(CoverageRasterizer path, FillRule rule)
    {
        var box = path.Bounds(Bounds);
        if (box.IsEmpty) return Rectangle(PixelBox.Empty);
        var builder = new Builder(this, box);
        path.Render(rule, box, builder);
        return new ClipMask(box, builder.Alpha);
    }

    /// <summary>The intersection with a pixel-aligned rectangle, without rasterizing.</summary>
    public ClipMask Intersect(PixelBox rectangle)
    {
        var box = Bounds.Intersect(rectangle);
        if (box.IsEmpty) return Rectangle(PixelBox.Empty);
        if (Alpha is null) return Rectangle(box);
        var alpha = new byte[box.Width * box.Height];
        for (int y = box.Y0; y < box.Y1; y++)
        {
            Array.Copy(Alpha, (y - Bounds.Y0) * Bounds.Width + (box.X0 - Bounds.X0), alpha, (y - box.Y0) * box.Width, box.Width);
        }

        return new ClipMask(box, alpha);
    }

    private sealed class Builder(ClipMask previous, PixelBox box) : ICoverageSink
    {
        public byte[] Alpha { get; } = new byte[box.Width * box.Height];

        public void Row(int y, int x, ReadOnlySpan<byte> coverage)
        {
            int offset = (y - box.Y0) * box.Width + (x - box.X0);
            for (int i = 0; i < coverage.Length; i++)
            {
                int c = coverage[i];
                if (c == 0) continue;
                int p = previous.At(x + i, y);
                Alpha[offset + i] = (byte)((c * p + 127) / 255);
            }
        }
    }
}
