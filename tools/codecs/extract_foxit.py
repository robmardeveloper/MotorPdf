"""Extracts the Foxit Symbol and Dingbats fonts from PDFium sources, byte for byte.

PDFium keeps each font as a C++ array of bytes in core/fxge/fontdata/chromefontdata/Foxit*.cpp.
This script only reads the numbers of that array and writes them to a .cff file. Nothing is changed.
It checks the sha256 of each source file and of each font it writes, so a run on other sources fails.

    python -I tools/codecs/extract_foxit.py <folder with the .cpp files> src/MotorPdf.Codecs/Fonts/Substitutes

Source: https://pdfium.googlesource.com/pdfium/+/09357748654b9bcdb9eea5786aa031413f0cb50e/core/fxge/fontdata/chromefontdata
License: BSD-3-Clause, see THIRD-PARTY-NOTICES.md.
"""

import hashlib
import os
import re
import sys

# file name -> (sha256 of the .cpp, array name, output name, sha256 of the font)
FONTS = {
    "FoxitSymbol.cpp": (
        "46bcac4ed2c2cffd3f9e9d3a3c9fe69c741013ef7ee22e4f24f064c09594ac81",
        "kFoxitSymbolFontData", "FoxitSymbol.cff",
        "47967d055530e7357088a08403115425643ec2cdfd6201ba8af0fbd7116c1539"),
    "FoxitDingbats.cpp": (
        "ac6b1ad158b84801ae2a36667a95238657fb178e39416d6458350e2f01244eeb",
        "kFoxitDingbatsFontData", "FoxitDingbats.cff",
        "845c752392b6c914fb989c75a08b7792b88f542d2499042ef2889f8c814a16ed"),
}

ARRAY = re.compile(r"std::array<uint8_t,\s*(\d+)>\s+(\w+)\s*=\s*\{\{(.*?)\}\};", re.S)


def sha256(data):
    return hashlib.sha256(data).hexdigest()


def extract(path, expected_source, name, expected_font):
    with open(path, "rb") as f:
        source = f.read()
    if sha256(source) != expected_source:
        sys.exit(f"{path}: the sha256 is not the expected one")
    match = ARRAY.search(source.decode("ascii"))
    if match is None or match.group(2) != name:
        sys.exit(f"{path}: array {name} not found")
    numbers = [int(t, 16) for t in re.findall(r"0x([0-9a-fA-F]{1,2})\b", match.group(3))]
    rest = re.sub(r"0x[0-9a-fA-F]{1,2}\b|[\s,]", "", match.group(3))
    if rest:
        sys.exit(f"{path}: unexpected text in the array: {rest[:40]}")
    if len(numbers) != int(match.group(1)):
        sys.exit(f"{path}: {len(numbers)} bytes but the array declares {match.group(1)}")
    data = bytes(numbers)
    if data[:3] != b"\x01\x00\x04":
        sys.exit(f"{path}: not a CFF font")
    if sha256(data) != expected_font:
        sys.exit(f"{path}: the extracted font does not have the expected sha256")
    return data


def main():
    if len(sys.argv) != 3:
        sys.exit(__doc__)
    source_dir, out_dir = sys.argv[1], sys.argv[2]
    for file, (source_hash, name, out, font_hash) in FONTS.items():
        data = extract(os.path.join(source_dir, file), source_hash, name, font_hash)
        with open(os.path.join(out_dir, out), "wb") as f:
            f.write(data)
        print(f"{out}: {len(data)} bytes, sha256 {sha256(data)}")


if __name__ == "__main__":
    main()
