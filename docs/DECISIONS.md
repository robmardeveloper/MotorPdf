# Decisions

The code follows the recommended .NET analyzers, functions of at most 100 lines and no duplicated or unused code.
These are the places where a rule is left out on purpose, and why.

## Analyzer rules

| What is left | Why | Where |
|---|---|---|
| CA1707, underscores in names | Test names follow the xUnit habit of words joined by underscores | `tests/**` (.editorconfig) |
| CA1861, constant arrays as arguments | Test data reads better inline, and speed does not matter in a test | `tests/**` (.editorconfig) |
| CA1859, use the concrete type | The interface is the design there: branches of a factory that returns any colour space or ICC transform, views handed out as `IColorSpace`, a read-only table | whole repository (.editorconfig) |
| CA5350 and CA5351, weak or broken cryptography | PDF security handlers and public-key encryption need MD5, RC4, DES, triple DES, RC2 and SHA-1 to open old files. They only read, never protect new data | `src/MotorPdf.Core/Parsing/Security`, `PublicKeyEncryptionTests.cs` (.editorconfig) |
| CA2208, argument name | The wrong value is the `Scale` option, so that is the name to report, and callers catch `ArgumentOutOfRangeException` | `RenderOptions.PixelSizeFor` (pragma) |
| CA1001, type owning a disposable field | The field is a `MemoryStream`, which holds no unmanaged resource | `TestPdf` in the Core tests |

## Functions over 100 lines

| What is left | Why | Where |
|---|---|---|
| `PostScriptFunction.Execute`, 201 lines | One `switch` over the operators of a calculator function, run for every sample. Each case is two or three lines, and moving them out would add a call per operator in the hottest loop | `src/MotorPdf.Graphics/Functions/PostScriptFunction.cs` |
| `Type2Charstring.Execute`, 170 lines | The same shape: one `switch` over the operators of a CFF glyph program. The cases share the stack and the current point, so splitting them means passing that state around | `src/MotorPdf.Codecs/Fonts/Type2Charstring.cs` |
