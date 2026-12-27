# pdf-arena harness

`measure.py` is our own Windows harness for measuring readers against the pdf-arena corpora (stability and
conformance). It applies the same rules as the pdf-arena harnesses, which rely on macOS signals and process groups and
do not run on Windows. The corpus is not in this repository: PDF_ARENA_ROOT is the folder it was downloaded to.

```
python -I tools/harness/measure.py ADAPTER PDF_ARENA_ROOT TMP_FOLDER RESULT.json
```

ADAPTER is the `motorpdf-adapter` executable built from `tools/CompareAdapter`. It is not called `motorpdf` because on
Windows `motorpdf.dll` and the library's `MotorPdf.dll` are the same file.

Build the adapter in Release before a run, and pass the Release executable:

```
dotnet build -c Release tools/CompareAdapter
python -I tools/harness/measure.py tools/CompareAdapter/bin/Release/net10.0/motorpdf-adapter.exe PDF_ARENA_ROOT TMP_FOLDER RESULT.json
```

The adapter gives each page 25 seconds. A Debug build draws the heaviest page of the stability corpus
(`contenidos_miles`) in about 20 seconds and goes over the limit when the machine has other work. In Release it
takes about 5 seconds, so the result does not depend on what else is running.

Each stability case ends as `survives` (it finishes, with or without an error), `crash`, `hang` or `memory`. Each
conformance test gets a verdict: `ok` when the centre of the image is close enough to the target colour, `wrong` when
it is not. Each image is deleted before its test runs. An adapter that cannot be started gives `wont_start`, one that
dies gives `crash`, and a test without a new image gives `no_output`. None of them counts as `ok`.
The script writes RESULT.json with a `summary` (adapter, seed, side and the stability, fuzz and conformance counts)
and one entry per case or test.

The script has its own tests:

```
python -I tools/harness/test_measure.py
```
