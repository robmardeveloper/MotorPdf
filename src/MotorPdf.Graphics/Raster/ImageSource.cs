using MotorPdf.Graphics.Color;

namespace MotorPdf.Graphics.Raster;

/// <summary>
/// An image turned into colour: premultiplied RGBA, 8 bits per channel, top row first, ready to be sampled.
/// Built from an <see cref="ImageToDraw"/>: Decode applied, colour converted, and every mask folded into the alpha.
/// </summary>
internal sealed class ImageSource
{
    private ImageSource(int width, int height, byte[] pixels, byte[]? inks = null, ImageToDraw? draw = null, IColorSpace? space = null)
    {
        Width = width;
        Height = height;
        Pixels = pixels;
        Inks = inks;
        _draw = draw;
        _space = space;
    }

    public int Width { get; }
    public int Height { get; }

    /// <summary>Width x Height x 4 bytes, premultiplied.</summary>
    public byte[] Pixels { get; }

    /// <summary>
    /// The image's own CMYK inks, Width x Height x 4 bytes premultiplied by the same alpha as <see cref="Pixels"/>, when
    /// it is drawn in a CMYK group that takes them (see <see cref="WithInks"/>). Else null.
    /// </summary>
    public byte[]? Inks { get; }

    // What the inks are made from, kept until they are needed. Null when they cannot be (stencil masks, /Matte).
    private readonly ImageToDraw? _draw;
    private readonly IColorSpace? _space;

    /// <summary>The image as colour and alpha, or null when it paints nothing (empty, or /None colorants).</summary>
    public static ImageSource? Build(ImageToDraw draw)
    {
        var img = draw.Image;
        if (img.Width <= 0 || img.Height <= 0) return null;
        int w = img.Width, h = img.Height;
        long bytes = (long)w * h * 4;
        if (bytes > Array.MaxLength) throw new PdfLimitException($"Image of {w} x {h} pixels is too large.");
        var px = new byte[bytes];

        // The soft mask at the image's size. It is needed before the colour when the image was premultiplied (/Matte).
        byte[]? soft = draw.SoftMask is { } sm ? Resample(ToAlpha(sm, draw.SoftMaskDecode, inverted: false), w, h) : null;

        if (draw.Space is null)
        {
            if (!Stencil(draw, px)) return null;
        }
        else
        {
            var space = EffectiveSpace(draw.Space, img);
            if (space is InkSpace { PaintsNothing: true }) return null;
            double[]? matte = soft is not null && draw.SoftMaskMatte is { } mt && mt.Length >= space.Components && mt.All(double.IsFinite) ? mt : null;
            Colour(draw, space, px, matte is null ? null : soft, matte);
        }

        // A /Mask finer than the image on both axes: the colour is enlarged to the mask's size (each image pixel
        // copied), so the mask keeps its sharp edges instead of being averaged into the coarse pixels.
        byte[]? ownAlpha = img.Alpha is { } own && own.Length >= w * h ? own : null;
        if (draw.Space is not null && draw.StencilMask is { } fine && fine.Width > w && fine.Height > h
            && (long)fine.Width * fine.Height <= MaxEnlargedPixels)
        {
            int fw = fine.Width, fh = fine.Height;
            px = Enlarge(px, w, h, 4, fw, fh);
            if (soft is not null) soft = Enlarge(soft, w, h, 1, fw, fh);
            if (ownAlpha is not null) ownAlpha = Enlarge(ownAlpha, w, h, 1, fw, fh);
            (w, h) = (fw, fh);
        }

        // Masks multiply the alpha. A soft mask wins over the codec's own alpha, as /SMask wins over SMaskInData.
        if (draw.Space is not null && draw.StencilMask is { } stencil)
            MultiplyAlpha(px, Resample(ToAlpha(stencil, draw.StencilMaskDecode, inverted: true), w, h));
        if (soft is not null) MultiplyAlpha(px, soft);
        else if (ownAlpha is not null) MultiplyAlpha(px, ownAlpha);

        Premultiply(px);
        return new ImageSource(w, h, px, null, draw.Space is null || soft is not null && draw.SoftMaskMatte is not null ? null : draw,
            draw.Space is null ? null : EffectiveSpace(draw.Space, img));
    }

    /// <summary>
    /// The image with an ink plane next to its colour, for a CMYK group whose press profile has BToA tables: each
    /// pixel's inks come from <paramref name="press"/> (as they are, or through the connection space), not fitted from
    /// its RGB. Made only when asked, at the image's full size, and with the same alpha as the colour, so every mask
    /// applies to both alike. The same image when its space has no exact inks there.
    /// </summary>
    public ImageSource WithInks(PressInks press)
    {
        if (Inks is not null || _draw is null || _space is null || press.ForImage(_space) is not { } convert) return this;
        var img = _draw.Image;
        var inks = InkPlane(_draw, _space, convert);
        if (Width != img.Width || Height != img.Height) inks = Enlarge(inks, img.Width, img.Height, 4, Width, Height);
        for (int o = 0; o < inks.Length; o += 4)
        {
            int a = Pixels[o + 3];
            if (a == 255) continue;
            for (int k = 0; k < 4; k++) inks[o + k] = (byte)((inks[o + k] * a + 127) / 255);
        }

        return new ImageSource(Width, Height, Pixels, inks);
    }

    /// <summary>
    /// Halves the image along the axes where it is drawn much smaller than its pixels, averaging 2 by 2,
    /// so that sampling does not skip pixels. <paramref name="xScale"/> and <paramref name="yScale"/> are device
    /// pixels per image pixel along each axis.
    /// </summary>
    public ImageSource Reduce(double xScale, double yScale)
    {
        var current = this;
        while ((xScale < 0.5 && current.Width > 1) || (yScale < 0.5 && current.Height > 1))
        {
            bool halveX = xScale < 0.5 && current.Width > 1, halveY = yScale < 0.5 && current.Height > 1;
            current = current.Halve(halveX, halveY);
            if (halveX) xScale *= 2;
            if (halveY) yScale *= 2;
        }

        return current;
    }

    private ImageSource Halve(bool halveX, bool halveY)
    {
        int w = halveX ? (Width + 1) / 2 : Width, h = halveY ? (Height + 1) / 2 : Height;
        int fx = halveX ? 2 : 1, fy = halveY ? 2 : 1;
        var dst = new byte[w * h * 4];
        var inks = Inks is null ? null : new byte[w * h * 4];
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            int r = 0, g = 0, b = 0, a = 0, count = 0;
            int c = 0, m = 0, ye = 0, k = 0;
            for (int j = 0; j < fy; j++)
            for (int i = 0; i < fx; i++)
            {
                int sx = x * fx + i, sy = y * fy + j;
                if (sx >= Width || sy >= Height) continue;
                int o = (sy * Width + sx) * 4;
                r += Pixels[o]; g += Pixels[o + 1]; b += Pixels[o + 2]; a += Pixels[o + 3];
                if (Inks is { } src) { c += src[o]; m += src[o + 1]; ye += src[o + 2]; k += src[o + 3]; }
                count++;
            }

            int d = (y * w + x) * 4, half = count / 2;
            dst[d] = (byte)((r + half) / count);
            dst[d + 1] = (byte)((g + half) / count);
            dst[d + 2] = (byte)((b + half) / count);
            dst[d + 3] = (byte)((a + half) / count);
            if (inks is not null)
            {
                inks[d] = (byte)((c + half) / count);
                inks[d + 1] = (byte)((m + half) / count);
                inks[d + 2] = (byte)((ye + half) / count);
                inks[d + 3] = (byte)((k + half) / count);
            }
        }

        return new ImageSource(w, h, dst, inks);
    }

    // ---- Colour ----

    /// <summary>
    /// The codec's colour hint wins over /ColorSpace. If the samples still have another number of components,
    /// the device space with that number is used, as viewers do.
    /// </summary>
    private static IColorSpace EffectiveSpace(IColorSpace space, DecodedImage img)
    {
        if (img.ColorHint is { } hint)
        {
            space = hint switch
            {
                // Core may already give the DeviceGray of a PDF/X document, the black ink of its output intent. Keep it.
                ImageColorHint.Gray => space as GrayAsBlack ?? (IColorSpace)DeviceGray.Instance,
                ImageColorHint.Rgb => DeviceRgb.Instance,
                // Core may already give the DeviceCMYK of an output intent. Keep it.
                ImageColorHint.Cmyk => space as DeviceCmyk ?? DeviceCmyk.Instance,
                _ => space.Name == "Lab" ? space
                    : new LabSpace(img.LabWhitePoint ?? [0.9642, 1, 0.8249], img.LabRange ?? [-128, 127, -128, 127]),
            };
        }

        if (space.Components != img.Components) space = ColorSpaceReader.ByComponents(img.Components) ?? space;
        return space;
    }

    /// <param name="softAlpha">With <paramref name="matte"/>: the soft mask at the image's size.</param>
    /// <param name="matte">
    /// The /Matte colour of a premultiplied image. Each component is first un-premultiplied in the image's own space,
    /// c = m + (c' - m) / alpha, and kept inside its decode range.
    /// </param>
    private static void Colour(ImageToDraw draw, IColorSpace space, byte[] px, byte[]? softAlpha, double[]? matte)
    {
        var img = draw.Image;
        int w = img.Width, h = img.Height, bpc = Bits(img.BitsPerComponent);
        int stored = Math.Max(1, img.Components); // components per pixel in the samples
        int n = Math.Min(stored, space.Components); // components the space reads
        var reader = new SampleReader(img.Samples, w, stored, bpc);
        double max = bpc == 16 ? 65535 : (1 << bpc) - 1;

        var decode = Decode(draw, space, bpc);
        int[]? key = draw.ColorKeyMask is { } k && k.Length >= 2 * stored ? k : null;
        var raw = new int[stored];
        var last = new int[stored];
        bool haveLast = false;
        int lastAlpha = 255;
        var comps = new double[space.Components];
        var rgb = new double[3];
        byte lr = 0, lg = 0, lb = 0;

        // One component with few bits: a table of every possible sample (gray, Indexed, Separation).
        byte[]? table = stored == 1 && bpc <= 8 && matte is null ? Table(space, decode, bpc, max) : null;
        bool plainRgb = matte is null && space is DeviceRgb && bpc == 8 && stored == 3 && decode.SequenceEqual(new double[] { 0, 1, 0, 1, 0, 1 });

        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            int o = (y * w + x) * 4;
            reader.Read(x, y, raw);
            px[o + 3] = 255;
            if (key is not null && InKey(raw, key)) { px[o + 3] = 0; continue; }

            if (table is not null)
            {
                int t = raw[0] * 3;
                (px[o], px[o + 1], px[o + 2]) = (table[t], table[t + 1], table[t + 2]);
                continue;
            }

            if (plainRgb)
            {
                (px[o], px[o + 1], px[o + 2]) = ((byte)raw[0], (byte)raw[1], (byte)raw[2]);
                continue;
            }

            // Neighbouring pixels are often equal: keep the last conversion. With a matte the alpha counts too.
            int alpha = softAlpha is null ? 255 : softAlpha[y * w + x];
            if (!haveLast || alpha != lastAlpha || !raw.AsSpan().SequenceEqual(last))
            {
                for (int i = 0; i < comps.Length; i++)
                    comps[i] = i < n ? decode[2 * i] + raw[i] * (decode[2 * i + 1] - decode[2 * i]) / max : 0;
                if (matte is not null && alpha > 0)
                {
                    for (int i = 0; i < comps.Length; i++)
                    {
                        double lo = Math.Min(decode[2 * i], decode[2 * i + 1]), hi = Math.Max(decode[2 * i], decode[2 * i + 1]);
                        comps[i] = Math.Clamp(matte[i] + (comps[i] - matte[i]) * 255 / alpha, lo, hi);
                    }
                }

                rgb[0] = rgb[1] = rgb[2] = 0;
                space.ToRgb(comps, rgb);
                (lr, lg, lb) = (ToByte(rgb[0]), ToByte(rgb[1]), ToByte(rgb[2]));
                raw.CopyTo(last, 0);
                lastAlpha = alpha;
                haveLast = true;
            }

            (px[o], px[o + 1], px[o + 2]) = (lr, lg, lb);
        }
    }

    /// <summary>Decode: from the image if it has two numbers per component, else the space's default.</summary>
    private static double[] Decode(ImageToDraw draw, IColorSpace space, int bpc)
    {
        var decode = new double[2 * space.Components];
        var deflt = space.DefaultDecode(bpc);
        for (int i = 0; i < decode.Length; i++) decode[i] = i < deflt.Length ? deflt[i] : i % 2;
        if (draw.Decode is { } d && d.Length >= 2 * space.Components && d.All(double.IsFinite)) d.AsSpan(0, decode.Length).CopyTo(decode);
        return decode;
    }

    /// <summary>The straight inks of every pixel at the image's size, read like <see cref="Colour"/> reads the colour.</summary>
    private static byte[] InkPlane(ImageToDraw draw, IColorSpace space, PressInks.ImageInks convert)
    {
        var img = draw.Image;
        int w = img.Width, h = img.Height, bpc = Bits(img.BitsPerComponent);
        int stored = Math.Max(1, img.Components);
        int n = Math.Min(stored, space.Components);
        var reader = new SampleReader(img.Samples, w, stored, bpc);
        double max = bpc == 16 ? 65535 : (1 << bpc) - 1;
        var decode = Decode(draw, space, bpc);
        var plane = new byte[(long)w * h * 4];
        var raw = new int[stored];
        var last = new int[stored];
        bool haveLast = false;
        var comps = new double[space.Components];
        var cmyk = new double[4];
        byte c = 0, m = 0, y0 = 0, k = 0;

        // One component with few bits (Indexed, gray): every possible sample converted once.
        byte[]? table = null;
        if (stored == 1 && bpc <= 8)
        {
            table = new byte[(1 << bpc) * 4];
            for (int v = 0; v < 1 << bpc; v++)
            {
                comps[0] = decode[0] + v * (decode[1] - decode[0]) / max;
                convert.Convert(comps, cmyk);
                for (int i = 0; i < 4; i++) table[v * 4 + i] = ToByte(cmyk[i]);
            }
        }

        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            int o = (y * w + x) * 4;
            reader.Read(x, y, raw);
            if (table is not null)
            {
                int t = raw[0] * 4;
                (plane[o], plane[o + 1], plane[o + 2], plane[o + 3]) = (table[t], table[t + 1], table[t + 2], table[t + 3]);
                continue;
            }

            if (!haveLast || !raw.AsSpan().SequenceEqual(last))
            {
                for (int i = 0; i < comps.Length; i++)
                    comps[i] = i < n ? decode[2 * i] + raw[i] * (decode[2 * i + 1] - decode[2 * i]) / max : 0;
                convert.Convert(comps, cmyk);
                (c, m, y0, k) = (ToByte(cmyk[0]), ToByte(cmyk[1]), ToByte(cmyk[2]), ToByte(cmyk[3]));
                raw.CopyTo(last, 0);
                haveLast = true;
            }

            (plane[o], plane[o + 1], plane[o + 2], plane[o + 3]) = (c, m, y0, k);
        }

        return plane;
    }

    private static byte[] Table(IColorSpace space, double[] decode, int bpc, double max)
    {
        int size = 1 << bpc;
        var table = new byte[size * 3];
        var comps = new double[space.Components];
        var rgb = new double[3];
        for (int v = 0; v < size; v++)
        {
            comps[0] = decode[0] + v * (decode[1] - decode[0]) / max;
            rgb[0] = rgb[1] = rgb[2] = 0;
            space.ToRgb(comps, rgb);
            (table[v * 3], table[v * 3 + 1], table[v * 3 + 2]) = (ToByte(rgb[0]), ToByte(rgb[1]), ToByte(rgb[2]));
        }

        return table;
    }

    /// <summary>Colour-key masking: the pixel is hidden when every component falls inside its range (raw sample values).</summary>
    private static bool InKey(int[] raw, int[] key)
    {
        for (int i = 0; i < raw.Length; i++)
            if (raw[i] < key[2 * i] || raw[i] > key[2 * i + 1]) return false;
        return true;
    }

    /// <summary>
    /// A stencil mask (ImageMask true): the current fill colour where the sample is 0, nothing where it is 1.
    /// /Decode [1 0] swaps the two. False when there is nothing to paint.
    /// </summary>
    private static bool Stencil(ImageToDraw draw, byte[] px)
    {
        var paint = draw.StencilPaint ?? new SolidPaint(DeviceGray.Instance, [0]);
        if (paint.Space is InkSpace { PaintsNothing: true }) return false;
        var rgb = new double[3];
        paint.Space.ToRgb(paint.Components, rgb);
        byte r = ToByte(rgb[0]), g = ToByte(rgb[1]), b = ToByte(rgb[2]);
        bool inverted = draw.Decode is { Length: >= 2 } d && d[0] > d[1];

        var img = draw.Image;
        var reader = new SampleReader(img.Samples, img.Width, 1, Bits(img.BitsPerComponent));
        var raw = new int[1];
        for (int y = 0; y < img.Height; y++)
        for (int x = 0; x < img.Width; x++)
        {
            reader.Read(x, y, raw);
            bool paints = (raw[0] == 0) != inverted;
            int o = (y * img.Width + x) * 4;
            (px[o], px[o + 1], px[o + 2], px[o + 3]) = (r, g, b, paints ? (byte)255 : (byte)0);
        }

        return true;
    }

    // ---- Masks ----

    /// <summary>
    /// A mask image as 8-bit alpha at its own size, after its own /Decode (null for [0 1]). For a /Mask image a decoded
    /// 1 hides the pixel, so it is inverted. A soft mask's decoded gray level is the alpha.
    /// </summary>
    private static (byte[] Alpha, int Width, int Height) ToAlpha(DecodedImage mask, double[]? decode, bool inverted)
    {
        double d0 = 0, d1 = 1;
        if (decode is { Length: >= 2 } d && double.IsFinite(d[0]) && double.IsFinite(d[1])) (d0, d1) = (d[0], d[1]);
        int w = Math.Max(0, mask.Width), h = Math.Max(0, mask.Height), bpc = Bits(mask.BitsPerComponent);
        var reader = new SampleReader(mask.Samples, w, Math.Max(1, mask.Components), bpc);
        double max = bpc == 16 ? 65535 : (1 << bpc) - 1;
        var alpha = new byte[w * h];
        var raw = new int[Math.Max(1, mask.Components)];
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            reader.Read(x, y, raw);
            double v = Math.Clamp(d0 + raw[0] * (d1 - d0) / max, 0, 1);
            alpha[y * w + x] = (byte)Math.Round((inverted ? 1 - v : v) * 255);
        }

        return (alpha, w, h);
    }

    /// <summary>
    /// A mask of any size brought to the image's size. A larger mask is averaged over each image pixel, so a fine
    /// mask over a coarse image still gives soft edges. A smaller one is read at the nearest sample.
    /// An empty mask hides nothing.
    /// </summary>
    private static byte[] Resample((byte[] Alpha, int Width, int Height) mask, int w, int h)
    {
        var (m, mw, mh) = mask;
        var result = new byte[w * h];
        if (mw <= 0 || mh <= 0)
        {
            Array.Fill(result, (byte)255);
            return result;
        }

        if (mw == w && mh == h) return m;
        for (int y = 0; y < h; y++)
        {
            int y0 = (int)((long)y * mh / h), y1 = Math.Max(y0 + 1, (int)((long)(y + 1) * mh / h));
            for (int x = 0; x < w; x++)
            {
                int x0 = (int)((long)x * mw / w), x1 = Math.Max(x0 + 1, (int)((long)(x + 1) * mw / w));
                long sum = 0;
                for (int j = y0; j < y1; j++)
                for (int i = x0; i < x1; i++)
                    sum += m[j * mw + i];
                long count = (long)(y1 - y0) * (x1 - x0);
                result[y * w + x] = (byte)((sum + count / 2) / count);
            }
        }

        return result;
    }

    /// <summary>Up to this many pixels an image is enlarged to the size of a finer /Mask. Above, the mask is averaged.</summary>
    private const long MaxEnlargedPixels = 16L * 1024 * 1024;

    /// <summary>Enlarges <paramref name="channels"/>-byte pixels from w x h to tw x th, each target taking the nearest source pixel.</summary>
    private static byte[] Enlarge(byte[] src, int w, int h, int channels, int tw, int th)
    {
        var dst = new byte[(long)tw * th * channels];
        var columns = new int[tw];
        for (int x = 0; x < tw; x++) columns[x] = (int)((long)x * w / tw) * channels;
        for (int y = 0; y < th; y++)
        {
            int row = (int)((long)y * h / th) * w * channels;
            long o = (long)y * tw * channels;
            for (int x = 0; x < tw; x++, o += channels)
                for (int c = 0; c < channels; c++) dst[o + c] = src[row + columns[x] + c];
        }

        return dst;
    }

    private static void MultiplyAlpha(byte[] px, byte[] alpha)
    {
        for (int i = 0, o = 3; o < px.Length; i++, o += 4) px[o] = (byte)((px[o] * alpha[i] + 127) / 255);
    }

    private static void Premultiply(byte[] px)
    {
        for (int o = 0; o < px.Length; o += 4)
        {
            int a = px[o + 3];
            if (a == 255) continue;
            px[o] = (byte)((px[o] * a + 127) / 255);
            px[o + 1] = (byte)((px[o + 1] * a + 127) / 255);
            px[o + 2] = (byte)((px[o + 2] * a + 127) / 255);
        }
    }

    /// <summary>The bits per component the codecs may hand over: 1, 2, 4, 8 or 16. Anything else is read as 8.</summary>
    private static int Bits(int bpc) => bpc is 1 or 2 or 4 or 8 or 16 ? bpc : 8;

    private static byte ToByte(double v) => double.IsFinite(v) ? (byte)Math.Round(Math.Clamp(v, 0, 1) * 255) : (byte)0;

    /// <summary>Reads packed samples. Rows start on a byte. Samples past the end of the data read as 0.</summary>
    private readonly struct SampleReader(byte[] data, int width, int components, int bpc)
    {
        private readonly long _rowBytes = ((long)width * components * bpc + 7) / 8;

        public void Read(int x, int y, int[] into)
        {
            long bit = (long)x * components * bpc;
            long row = y * _rowBytes;
            for (int c = 0; c < into.Length; c++, bit += bpc)
            {
                if (c >= components) { into[c] = 0; continue; }
                long at = row + (bit >> 3);
                if (bpc == 8) into[c] = at < data.Length ? data[at] : 0;
                else if (bpc == 16) into[c] = at + 1 < data.Length ? data[at] << 8 | data[at + 1] : 0;
                else
                {
                    int shift = 8 - (int)(bit & 7) - bpc;
                    into[c] = at < data.Length ? (data[at] >> shift) & ((1 << bpc) - 1) : 0;
                }
            }
        }
    }
}
