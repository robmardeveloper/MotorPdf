# Rendimiento

`rendimiento` draws every page of the PDF files it is given and prints one line of JSON with the time, the memory
and `pixeles`, a hash of all the pixels drawn. The options are described at the top of `Program.cs`.

## The five render hashes

A change that should not alter what is drawn must leave these five hashes as they are on main. A change that
should alter it must explain every set that moves.

| Set | File | Where it comes from |
|---|---|---|
| T.803 | `t803/T-REC-T.803-202402-I.pdf` | downloads folder, see `DESCARGAS.md` |
| T.88 | `t88/T-REC-T.88-200002.pdf` | downloads folder, see `DESCARGAS.md` |
| 5176 | `tn5176/5176.CFF.pdf` | downloads folder, see `DESCARGAS.md` |
| conforme | `out/conforme` (every PDF in it) | pdf-arena, `python3 conforme.py todos` |
| hostil | `out/hostil` (every PDF in it) | pdf-arena, `python3 hostil.py todos` |

pdf-arena is https://github.com/devruso-php-caca/pdf-arena. The values below were taken with its corpus generated at
commit `f7bdc97`. A later version of its generators may give other files and so other hashes.

Every set is drawn with the same options:

```
rendimiento --hilos 4 --escala 1.5 --vueltas 1 FILE-OR-FOLDER
```

The hash does not depend on the number of threads or on the speed of the machine, only on the pixels.

`hashes.sh` runs the five sets and prints one line each. It reads two environment variables:
`MOTORPDF_DESCARGAS`, the downloads folder, and `MOTORPDF_ARENA`, the pdf-arena clone with its corpus generated.

```
dotnet build tools/Rendimiento -c Release
MOTORPDF_DESCARGAS=... MOTORPDF_ARENA=... bash tools/Rendimiento/hashes.sh
```

The five sets take a few minutes in all.

## Values on main

Taken on main at `c4c29f9`, on Windows x64 with .NET 10. T.803 and conforme were taken again when images drawn between half and full size began to be averaged, since both have such images. T.803, T.88 and 5176 were taken again when TrueType glyphs began to be placed by their left side bearing, and conforme when upright images began to be put on whole pixels (its CMYK JPEG grows to the pixels it touches):

| Set | pixeles |
|---|---|
| T.803 | `65372ACAEFE9B8A2` |
| T.88 | `2B5C86D6BA28897F` |
| 5176 | `05FB3F49E5A8DAB4` |
| conforme | `CDDBF605DBEA6C99` |
| hostil | `8175DD9BDD3FE887` |

They have not been checked on other systems.
