#!/usr/bin/env bash
# Prints the pixel hash of the five reference sets, one line each, to compare a change with main.
# See README.md in this folder for where the files come from and the values of main.
#
#   MOTORPDF_DOWNLOADS  folder with the downloads of DOWNLOADS.md (t803, t88 and tn5176 inside)
#   MOTORPDF_PDF_ARENA  clone of pdf-arena after "python3 conforme.py todos" and "python3 hostil.py todos"
#
# Build first: dotnet build tools/Benchmark -c Release
set -eu
here=$(cd "$(dirname "$0")" && pwd)
exe="$here/bin/Release/net10.0/benchmark"
if [ -f "$exe.exe" ]; then exe="$exe.exe"; fi
: "${MOTORPDF_DOWNLOADS:?set it to the downloads folder}"
: "${MOTORPDF_PDF_ARENA:?set it to the pdf-arena clone}"

run() {
  printf '%s %s\n' "$1" "$("$exe" --threads 4 --scale 1.5 --rounds 1 "$2" | grep -o '"pixels":"[0-9A-F]*"')"
}

run T.803 "$MOTORPDF_DOWNLOADS/t803/T-REC-T.803-202402-I.pdf"
run T.88 "$MOTORPDF_DOWNLOADS/t88/T-REC-T.88-200002.pdf"
run 5176 "$MOTORPDF_DOWNLOADS/tn5176/5176.CFF.pdf"
run conforme "$MOTORPDF_PDF_ARENA/out/conforme"
run hostil "$MOTORPDF_PDF_ARENA/out/hostil"
