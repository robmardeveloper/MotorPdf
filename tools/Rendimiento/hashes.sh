#!/usr/bin/env bash
# Prints the pixel hash of the five reference sets, one line each, to compare a change with main.
# See README.md in this folder for where the files come from and the values of main.
#
#   MOTORPDF_DESCARGAS  folder with the downloads of DESCARGAS.md (t803, t88 and tn5176 inside)
#   MOTORPDF_ARENA      clone of pdf-arena after "python3 conforme.py todos" and "python3 hostil.py todos"
#
# Build first: dotnet build tools/Rendimiento -c Release
set -eu
here=$(cd "$(dirname "$0")" && pwd)
exe="$here/bin/Release/net10.0/rendimiento"
if [ -f "$exe.exe" ]; then exe="$exe.exe"; fi
: "${MOTORPDF_DESCARGAS:?set it to the downloads folder}"
: "${MOTORPDF_ARENA:?set it to the pdf-arena clone}"

run() {
  printf '%s %s\n' "$1" "$("$exe" --hilos 4 --escala 1.5 --vueltas 1 "$2" | grep -o '"pixeles":"[0-9A-F]*"')"
}

run T.803 "$MOTORPDF_DESCARGAS/t803/T-REC-T.803-202402-I.pdf"
run T.88 "$MOTORPDF_DESCARGAS/t88/T-REC-T.88-200002.pdf"
run 5176 "$MOTORPDF_DESCARGAS/tn5176/5176.CFF.pdf"
run conforme "$MOTORPDF_ARENA/out/conforme"
run hostil "$MOTORPDF_ARENA/out/hostil"
