# Arena

`medir.py` is a copy of the Windows harness used to measure readers against the pdf-arena corpora
(stability and conformance). The corpus is not in this repository: ARENA_ROOT is the folder it was downloaded to.

```
python -I tools/arena/medir.py ADAPTER ARENA_ROOT TMP_FOLDER RESULT.json
```

ADAPTER is the `motorpdf-arena` executable built from `tools/Adaptador`. It is not called `motorpdf` because on
Windows `motorpdf.dll` and the library's `MotorPdf.dll` are the same file.

Build the adapter in Release before a run, and pass the Release executable:

```
dotnet build -c Release tools/Adaptador
python -I tools/arena/medir.py tools/Adaptador/bin/Release/net10.0/motorpdf-arena.exe ARENA_ROOT TMP_FOLDER RESULT.json
```

The adapter gives each page 25 seconds. A Debug build draws the heaviest page of the stability corpus
(`contenidos_miles`) in about 20 seconds and goes over the limit when the machine has other work. In Release it
takes about 5 seconds, so the result does not depend on what else is running.

Each image is deleted before its test runs. An adapter that cannot be started gives `no_arranca`, one that dies
gives `cierre`, and a test without a new image gives `sin_salida`. None of them counts as `bien`.
The script has its own tests:

```
python -I tools/arena/test_medir.py
```
