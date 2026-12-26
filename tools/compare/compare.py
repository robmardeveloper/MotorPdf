# Draws pages with pdftopng, Poppler and MuPDF and measures how far apart the images are.
#
#   python -I tools/compare/compare.py PDFTOPNG LIST ROOT OUTDIR [THREADS]
#   python -I tools/compare/compare.py --summary OUTDIR/results.csv
#
# PDFTOPNG is the executable built from tools/PdfToPng. LIST is one of the files in tools/compare/lists: each line is
# the number of pages to draw, the password (often empty) and the path of the PDF from ROOT, split by tabs. ROOT is the
# folder where that test suite was downloaded. OUTDIR must not exist yet: results.csv is written there.
#
# The references are drawn by other programs, which are installed apart and are not part of this repository:
# Poppler's pdftoppm (GPL) must be on the PATH, and Python needs PyMuPDF (AGPL, it brings MuPDF) and Pillow (HPND).
# This script only runs them and reads their PNG files. It does not copy code from any of them.
#
# Every page is drawn at 72 pixels per inch. Both images are cut to the common size and get a Gaussian blur of radius
# 1, so a shift of one pixel on an edge does not count. A pixel is different when the difference of the two images,
# converted to grey, is 40 or more out of 255. The distance of two images is the share of different pixels.
# A reference that fails, or that gives an image of 1x1 pixels, counts as no reference. A page whose image is larger
# than Pillow's safety limit (about 179 million pixels) is not measured and is left out like a page without reference.
import csv
import os
import shutil
import statistics
import subprocess
import sys
import tempfile
from multiprocessing import Pool

from PIL import Image, ImageChops, ImageFilter

THRESHOLD = 40
TIMEOUT = 120
FIELDS = ["file", "page", "status", "ours_vs_poppler", "ours_vs_mupdf", "poppler_vs_mupdf", "message"]


def distance(a, b):
    w, h = min(a.width, b.width), min(a.height, b.height)
    a = a.crop((0, 0, w, h)).filter(ImageFilter.GaussianBlur(1))
    b = b.crop((0, 0, w, h)).filter(ImageFilter.GaussianBlur(1))
    histogram = ImageChops.difference(a, b).convert("L").histogram()
    return sum(histogram[THRESHOLD:]) / max(1, w * h)


def load(path):
    if not os.path.exists(path):
        return None
    image = Image.open(path).convert("RGB")
    return None if image.width <= 1 and image.height <= 1 else image


def run(command):
    try:
        return subprocess.run(command, capture_output=True, timeout=TIMEOUT)
    except subprocess.TimeoutExpired:
        return None


def draw_with_mupdf(pdf, page, output, password):
    # Runs in its own process, so that a page that hangs can be stopped.
    import pymupdf
    document = pymupdf.open(pdf)
    if document.needs_pass and password:
        document.authenticate(password)
    document[page - 1].get_pixmap(dpi=72, annots=True).save(output)


def measure(task):
    pdftopng, pdf, page, password = task
    row = {"file": os.path.basename(pdf), "page": page}
    folder = tempfile.mkdtemp()
    try:
        measure_into(row, pdftopng, pdf, page, password, folder)
    except Image.DecompressionBombError as e:
        row["status"] = "too-large"
        row["message"] = str(e)[:160]
    finally:
        shutil.rmtree(folder, ignore_errors=True)
    return row


def measure_into(row, pdftopng, pdf, page, password, folder):
    extra = [password] if password else []
    ours_png = os.path.join(folder, "ours.png")
    result = run([pdftopng, pdf, str(page), ours_png, "1"] + extra)
    ours = load(ours_png) if result is not None and result.returncode == 0 else None
    if ours is None:
        row["message"] = "timeout" if result is None else (result.stderr or result.stdout).decode("utf-8", "replace").strip().replace("\n", " ")[:160]

    run(["pdftoppm", "-r", "72", "-png", "-f", str(page), "-l", str(page), "-singlefile"]
        + (["-upw", password] if password else []) + [pdf, os.path.join(folder, "poppler")])
    poppler = load(os.path.join(folder, "poppler.png"))
    run([sys.executable, "-I", os.path.abspath(__file__), "--mupdf", pdf, str(page), os.path.join(folder, "mupdf.png")] + extra)
    mupdf = load(os.path.join(folder, "mupdf.png"))

    if poppler is None and mupdf is None:
        row["status"] = "no-reference"
    elif ours is None:
        row["status"] = "failed"
    else:
        row["status"] = "drawn"
        if poppler is not None:
            row["ours_vs_poppler"] = round(distance(ours, poppler), 4)
        if mupdf is not None:
            row["ours_vs_mupdf"] = round(distance(ours, mupdf), 4)
    if poppler is not None and mupdf is not None:
        row["poppler_vs_mupdf"] = round(distance(poppler, mupdf), 4)


def summary(results):
    rows = list(csv.DictReader(open(results, encoding="utf-8")))
    with_reference = [r for r in rows if r["status"] not in ("no-reference", "too-large")]
    drawn = [r for r in with_reference if r["status"] == "drawn"]
    too_large = sum(r["status"] == "too-large" for r in rows)
    print(f"{len({r['file'] for r in rows})} files, {len(rows)} pages, {len(with_reference)} with a reference, "
          f"{len(drawn)} drawn, {len(with_reference) - len(drawn)} failed, {too_large} too large to measure")

    def values(column, source):
        return [float(r[column]) for r in source if r[column] != ""]

    closest = [min(float(r[c]) for c in ("ours_vs_poppler", "ours_vs_mupdf") if r[c] != "") for r in drawn]
    series = [("ours vs Poppler", values("ours_vs_poppler", drawn)),
              ("ours vs MuPDF", values("ours_vs_mupdf", drawn)),
              ("Poppler vs MuPDF", values("poppler_vs_mupdf", with_reference)),
              ("ours vs the closer of the two", closest)]
    for name, xs in series:
        if not xs:
            continue
        shares = "  ".join(f"<= {limit:.1%}: {sum(x <= limit for x in xs) / len(xs):.1%}" for limit in (0.001, 0.01, 0.05))
        print(f"  {name:31} {len(xs):5} pages  {shares}  median {statistics.median(xs):.4f}")


def main():
    if sys.argv[1] == "--mupdf":
        draw_with_mupdf(sys.argv[2], int(sys.argv[3]), sys.argv[4], sys.argv[5] if len(sys.argv) > 5 else None)
        return
    if sys.argv[1] == "--summary":
        summary(sys.argv[2])
        return
    pdftopng, listing, root, outdir = os.path.abspath(sys.argv[1]), sys.argv[2], sys.argv[3], sys.argv[4]
    threads = int(sys.argv[5]) if len(sys.argv) > 5 else 4
    os.makedirs(outdir, exist_ok=False)
    tasks = []
    for line in open(listing, encoding="utf-8"):
        pages, password, path = line.rstrip("\n").split("\t")
        for page in range(1, int(pages) + 1):
            tasks.append((pdftopng, os.path.join(root, path), page, password or None))
    results = os.path.join(outdir, "results.csv")
    with open(results, "w", newline="", encoding="utf-8") as f:
        writer = csv.DictWriter(f, FIELDS)
        writer.writeheader()
        with Pool(threads) as pool:
            for done, row in enumerate(pool.imap_unordered(measure, tasks, chunksize=2), 1):
                writer.writerow(row)
                f.flush()
                if done % 100 == 0:
                    print(done, "of", len(tasks), flush=True)
    summary(results)


if __name__ == "__main__":
    main()
