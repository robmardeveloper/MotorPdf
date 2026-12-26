"""Writes the JPEG and CCITT test files of tests/MotorPdf.Codecs.Tests/Fixtures with Pillow (libjpeg and libtiff).

Each coded file comes with the samples Pillow decodes from it (*.raw), so the decoders are checked against
another implementation. CCITT data is taken from the single strip of a TIFF file.

    python -I tools/fixtures/codecs.py OUTPUT_FOLDER
"""
import io
import math
import os
import sys

from PIL import Image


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


def jpegs(out):
    im = picture(37, 23)
    cases = {
        "jpeg_gray": (im.convert("L"), {}),
        "jpeg_444": (im, {"subsampling": 0}),
        "jpeg_420": (im, {"subsampling": 2}),
        "jpeg_422": (im, {"subsampling": 1}),
        "jpeg_progresivo": (im, {"progressive": True, "subsampling": 2}),
        "jpeg_progresivo_444": (im, {"progressive": True, "subsampling": 0}),
        "jpeg_reinicio": (im, {"subsampling": 2, "restart_marker_blocks": 3}),
        "jpeg_cmyk": (im.convert("CMYK"), {}),
    }
    for name, (source, options) in cases.items():
        buf = io.BytesIO()
        source.save(buf, "JPEG", quality=90, **options)
        data = buf.getvalue()
        with open(os.path.join(out, name + ".jpg"), "wb") as f:
            f.write(data)
        decoded = Image.open(io.BytesIO(data))
        decoded.load()
        with open(os.path.join(out, name + ".raw"), "wb") as f:
            f.write(decoded.tobytes())


def bilevel(w, h):
    im = Image.new("1", (w, h), 1)
    for y in range(h):
        for x in range(w):
            black = (x - w // 2) ** 2 + (y - h // 2) ** 2 < (h // 3) ** 2  # a disc
            black ^= (x // 5 + y // 3) % 4 == 0  # stripes cut by it
            if y == 1 or x == w - 1:
                black = True  # a full black row and a full black column
            if y == h - 2:
                black = False  # a full white row
            if black:
                im.putpixel((x, y), 0)
    return im


def ccitt(out):
    # Two images: an ordinary one and a wide one whose runs need the long make-up codes (up to 2560 and more).
    images = {"": bilevel(203, 41)}
    wide = Image.new("1", (5300, 4), 1)
    for x in range(1, 2700):
        wide.putpixel((x, 1), 0)
    for x in range(3000, 5299):
        wide.putpixel((x, 2), 0)
    images["_ancho"] = wide

    modes = {
        "g4": ("group4", {}),
        "g3_1d": ("group3", {}),
        "g3_2d": ("group3", {292: 1}),
        "g3_alineado": ("group3", {292: 4}),
        "mh": ("tiff_ccitt", {}),
    }
    for suffix, im in images.items():
        # The TIFF files are MinIsBlack, so libtiff codes the pixels Pillow calls 1 as "black" runs.
        with open(os.path.join(out, f"ccitt{suffix}.raw"), "wb") as f:
            f.write(im.tobytes())
        for name, (compression, info) in modes.items():
            buf = io.BytesIO()
            im.save(buf, "TIFF", compression=compression, tiffinfo=info)
            buf.seek(0)
            tiff = Image.open(buf)
            assert tiff.tag_v2.get(262) == 1 and len(tiff.tag_v2[273]) == 1
            offset, count = tiff.tag_v2[273][0], tiff.tag_v2[279][0]
            with open(os.path.join(out, f"ccitt{suffix}_{name}.bin"), "wb") as f:
                f.write(buf.getvalue()[offset:offset + count])


def main(out):
    os.makedirs(out, exist_ok=True)
    jpegs(out)
    ccitt(out)


if __name__ == "__main__":
    main(sys.argv[1])
