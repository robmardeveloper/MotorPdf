"""Writes the JPEG 2000 test files of tests/MotorPdf.Codecs.Tests/Fixtures with Pillow (OpenJPEG).

Each coded file comes with the samples OpenJPEG decodes from it (*.raw), so the decoder is checked against
another implementation. *_rN.raw are decoded with N wavelet levels left undone: width and height (16 bits,
big-endian) and then the samples. Pillow cannot write a palette, channel definitions of its own or sYCC: those files are
made by wrapping a codestream from Pillow in JP2 boxes written here, and their *.raw is worked out here.

    python -I tools/fixtures/jpx.py OUTPUT_FOLDER
"""
import io
import math
import os
import struct
import sys

from PIL import Image

W, H = 45, 29


def picture(w, h):
    """Smooth colour with a few edges, so both the low and the high frequencies are used."""
    im = Image.new("RGB", (w, h))
    for y in range(h):
        for x in range(w):
            r = int(127 + 120 * math.sin(x / 7.0))
            g = int(255 * y / (h - 1))
            b = 200 if (x // 9 + y // 9) % 2 else 60
            im.putpixel((x, y), (r, g, b))
    return im


def with_alpha(im):
    a = Image.new("L", im.size)
    for y in range(im.size[1]):
        for x in range(im.size[0]):
            a.putpixel((x, y), (x * 255 // (im.size[0] - 1)) if y % 8 < 6 else 255)
    out = im.copy()
    out.putalpha(a)
    return out


def deep(w, h):
    """16-bit grey with values over the whole range."""
    im = Image.new("I;16", (w, h))
    for y in range(h):
        for x in range(w):
            im.putpixel((x, y), (x * 1400 + y * 900 + (x * y * 37) % 3000) % 65536)
    return im


def encode(im, **options):
    buf = io.BytesIO()
    im.save(buf, "JPEG2000", **options)
    return buf.getvalue()


def write(out, name, data, raw):
    with open(os.path.join(out, name), "wb") as f:
        f.write(data)
    with open(os.path.join(out, os.path.splitext(name)[0] + ".raw"), "wb") as f:
        f.write(raw)


def pillow_cases(out):
    rgb = picture(W, H)
    grey = rgb.convert("L")
    cases = {
        "jpx_gris.j2k": (grey, {"no_jp2": True}),
        "jpx_rgb.jp2": (rgb, {"mct": 1}),
        "jpx_rgb_sin_mct.jp2": (rgb, {"mct": 0}),
        "jpx_rgb_irreversible.jp2": (rgb, {"irreversible": True, "mct": 1}),
        "jpx_gris_irreversible.j2k": (grey, {"irreversible": True, "no_jp2": True}),
        "jpx_rlcp.jp2": (rgb, {"progression": "RLCP", "quality_mode": "rates", "quality_layers": [20, 8, 1]}),
        "jpx_rpcl.jp2": (rgb, {"progression": "RPCL", "precinct_size": (32, 32)}),
        "jpx_pcrl.jp2": (rgb, {"mct": 1, "progression": "PCRL", "precinct_size": (16, 16)}),
        "jpx_cprl.jp2": (rgb, {"progression": "CPRL", "precinct_size": (32, 32), "num_resolutions": 4}),
        "jpx_capas.jp2": (rgb, {"mct": 1, "quality_mode": "rates", "quality_layers": [30, 10, 3]}),
        "jpx_capas_irreversible.jp2": (rgb, {"irreversible": True, "mct": 1, "quality_mode": "rates", "quality_layers": [30, 10]}),
        "jpx_teselas.jp2": (rgb, {"tile_size": (16, 16)}),
        "jpx_teselas_desplazadas.j2k": (rgb, {"tile_size": (20, 12), "tile_offset": (3, 5), "offset": (7, 9), "no_jp2": True}),
        "jpx_bloques_pequenos.jp2": (rgb, {"codeblock_size": (4, 8), "num_resolutions": 3}),
        "jpx_sin_ondicula.jp2": (rgb, {"num_resolutions": 1}),
        "jpx_gris_alfa.jp2": (with_alpha(grey.convert("RGB")).convert("LA"), {}),
        "jpx_rgba.jp2": (with_alpha(rgb), {"mct": 1}),
        "jpx_16bits.j2k": (deep(W, H), {"no_jp2": True}),
        "jpx_16bits_irreversible.j2k": (deep(W, H), {"no_jp2": True, "irreversible": True}),
    }
    for name, (source, options) in cases.items():
        data = encode(source, **options)
        decoded = Image.open(io.BytesIO(data))
        decoded.load()
        raw = decoded.tobytes()
        if decoded.mode == "I;16":
            # Pillow keeps 16-bit grey little-endian. The decoder gives big-endian samples, as PDF does.
            raw = b"".join(struct.pack(">H", v) for v in struct.unpack("<%dH" % (len(raw) // 2), raw))
        write(out, name, data, raw)

    # The same files decoded with wavelet levels left undone (the resolution reduction of ISO/IEC 15444-4).
    # Pillow 12.1 fails to reduce by 2 levels and to reduce files with an image offset, so only these are here.
    for name, reduce in (("jpx_rgb.jp2", 1), ("jpx_teselas.jp2", 1), ("jpx_rgb_irreversible.jp2", 1)):
        with open(os.path.join(out, name), "rb") as f:
            decoded = Image.open(io.BytesIO(f.read()))
        decoded.reduce = reduce
        decoded.load()
        with open(os.path.join(out, "%s_r%d.raw" % (os.path.splitext(name)[0], reduce)), "wb") as f:
            f.write(struct.pack(">HH", *decoded.size) + decoded.tobytes())


# ---------------------------------------------------------------- JP2 boxes written here

def box(kind, body):
    return struct.pack(">I", 8 + len(body)) + kind + body


def jp2(codestream, width, height, components, bits, header_boxes):
    ihdr = box(b"ihdr", struct.pack(">IIHBBBB", height, width, components, bits - 1, 7, 0, 0))
    return (box(b"jP  ", b"\r\n\x87\n")
            + box(b"ftyp", b"jp2 " + struct.pack(">I", 0) + b"jp2 ")
            + box(b"jp2h", ihdr + b"".join(header_boxes))
            + box(b"jp2c", codestream))


def colr(enum):
    return box(b"colr", struct.pack(">BBBI", 1, 0, 0, enum))


def crafted_cases(out):
    rgb = picture(W, H)

    # A palette of 12 colours, and an image of indexes into it.
    palette = [((i * 53) % 256, (i * 97 + 40) % 256, (255 - i * 21) % 256) for i in range(12)]
    index = Image.new("L", (W, H))
    for y in range(H):
        for x in range(W):
            index.putpixel((x, y), (x // 4 + y // 5) % len(palette))
    cs = encode(index, no_jp2=True)
    pclr = box(b"pclr", struct.pack(">HB", len(palette), 3) + bytes([7, 7, 7]) + b"".join(bytes(c) for c in palette))
    cmap = box(b"cmap", b"".join(struct.pack(">HBB", 0, 1, col) for col in range(3)))
    data = jp2(cs, W, H, 1, 8, [colr(16), pclr, cmap])
    write(out, "jpx_paleta.jp2", data, b"".join(bytes(palette[v]) for v in index.tobytes()))
    # The same file read as /Indexed in PDF gives the indexes themselves.
    with open(os.path.join(out, "jpx_paleta_indices.raw"), "wb") as f:
        f.write(index.tobytes())

    # Channels stored blue, green, red: the channel definitions put them back in order.
    b, g, r = rgb.split()[2], rgb.split()[1], rgb.split()[0]
    bgr = Image.merge("RGB", (b, g, r))
    cs = encode(bgr, no_jp2=True, mct=0)
    cdef = box(b"cdef", struct.pack(">H", 3) + b"".join(struct.pack(">HHH", i, 0, 3 - i) for i in range(3)))
    write(out, "jpx_canales_bgr.jp2", jp2(cs, W, H, 3, 8, [colr(16), cdef]), rgb.tobytes())

    # Colours premultiplied by their opacity (channel type 2): the decoder divides them back.
    rgba = with_alpha(rgb)
    pre = Image.new("RGBA", rgba.size)
    expected = bytearray()
    for y in range(H):
        for x in range(W):
            r_, g_, b_, a_ = rgba.getpixel((x, y))
            p = tuple((v * a_ + 127) // 255 for v in (r_, g_, b_)) + (a_,)
            pre.putpixel((x, y), p)
            expected += bytes(min(255, (v * 255 + a_ // 2) // a_) if a_ not in (0, 255) else v for v in p[:3])
            expected.append(a_)
    cs = encode(pre, no_jp2=True, mct=0)
    cdef = box(b"cdef", struct.pack(">H", 4) + b"".join(struct.pack(">HHH", i, 0, i + 1) for i in range(3))
               + struct.pack(">HHH", 3, 2, 0))
    write(out, "jpx_premultiplicado.jp2", jp2(cs, W, H, 4, 8, [colr(16), cdef]), bytes(expected))

    # sYCC: the file holds Y, Cb and Cr. The decoder turns them into RGB.
    ycc = Image.new("RGB", (W, H))
    for y in range(H):
        for x in range(W):
            r_, g_, b_ = rgb.getpixel((x, y))
            yy = 0.299 * r_ + 0.587 * g_ + 0.114 * b_
            cb = 128 + (b_ - yy) / 1.772
            cr = 128 + (r_ - yy) / 1.402
            ycc.putpixel((x, y), tuple(int(min(255, max(0, round(v)))) for v in (yy, cb, cr)))
    cs = encode(ycc, no_jp2=True, mct=0)
    expected = bytearray()
    for (yy, cb, cr) in (ycc.getpixel((x, y)) for y in range(H) for x in range(W)):
        for v in (yy + 1.402 * (cr - 128), yy - 0.344136 * (cb - 128) - 0.714136 * (cr - 128), yy + 1.772 * (cb - 128)):
            expected.append(int(min(255, max(0, round(v)))))
    write(out, "jpx_sycc.jp2", jp2(cs, W, H, 3, 8, [colr(18)]), bytes(expected))

    # CIELab (enumerated colour space 14). Without parameters the samples stay as they are: the decoder only says
    # which Lab range they cover (L* 0 to 100, a* -85.33 to 84.67, b* -75.29 to 124.71 at 8 bits).
    cs = encode(rgb, no_jp2=True, mct=0)
    write(out, "jpx_lab.jp2", jp2(cs, W, H, 3, 8, [colr(14)]), rgb.tobytes())
    # With its own parameters rl, ol, ra, oa, rb, ob and illuminant D65: L* = 80 (v - 10) / 255 is moved to the
    # 0 to 100 of PDF's Lab, and a* and b* keep their samples with another range.
    lab = box(b"colr", struct.pack(">BBBI", 1, 0, 0, 14) + struct.pack(">7I", 80, 10, 150, 100, 180, 60, 0x00443635))
    expected = bytearray(rgb.tobytes())
    for i in range(0, len(expected), 3):
        expected[i] = round(min(1, max(0, 80.0 * (expected[i] - 10) / 255 / 100)) * 255)
    write(out, "jpx_lab_parametros.jp2", jp2(cs, W, H, 3, 8, [lab]), bytes(expected))


def main(out):
    os.makedirs(out, exist_ok=True)
    pillow_cases(out)
    crafted_cases(out)


if __name__ == "__main__":
    main(sys.argv[1])
