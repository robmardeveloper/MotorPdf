// Adapter for the pdf-arena protocol:
//
//   motorpdf-adapter FILE.pdf LONG_SIDE_PX PREFIX PAGE [PAGE...]
//
// Opens the PDF once and renders each page with its longer side at LONG_SIDE_PX into PREFIX_pN.ppm.
// One JSON line per step goes to standard output. Errors are caught per page and reported: the process ends with 1,
// it never crashes. The keys of the JSON lines (paso, paginas, error...) are the ones pdf-arena expects.
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using MotorPdf;
using MotorPdf.CompareAdapter;

// pdf-arena kills a run after 30 s (conformance) or 45 s (stability). Stopping a little earlier turns a hang into
// a reported error.
const int TimeBudgetSeconds = 25;
// Bigger than the default 1 MB, as a second line of defence behind the nesting limits.
const int StackBytes = 256 * 1024 * 1024;

int exitCode = 2;
var worker = new Thread(() => exitCode = Run(args), StackBytes);
worker.Start();
worker.Join();
return exitCode;

static int Run(string[] args)
{
    if (args.Length < 4)
    {
        Console.Error.WriteLine("usage: motorpdf-adapter FILE LONG_SIDE_PX PREFIX PAGE [PAGE...]");
        return 2;
    }
    var ci = CultureInfo.InvariantCulture;
    string path = args[0], prefix = args[2];
    if (!int.TryParse(args[1], NumberStyles.Integer, ci, out int longSide) || longSide < 1 || longSide > 20_000)
    {
        Console.Error.WriteLine("LONG_SIDE_PX must be between 1 and 20000");
        return 2;
    }
    var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
    void Emit(string json) => output.WriteLine(json);

    var version = typeof(Ppm).Assembly.GetName().Version?.ToString(3) ?? "?";
    Emit($"{{\"paso\":\"motor\",\"nombre\":\"MotorPdf\",\"version\":{Json(version)}}}");

    using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(TimeBudgetSeconds));

    PdfDocument doc;
    var clock = Stopwatch.StartNew();
    try
    {
        doc = PdfDocument.Open(path, cancellationToken: budget.Token);
    }
    catch (Exception ex)
    {
        Emit($"{{\"paso\":\"abrir\",\"error\":{Json(Describe(ex))}}}");
        return 1;
    }
    Emit(string.Format(ci, "{{\"paso\":\"abrir\",\"s\":{0:0.000000},\"paginas\":{1}}}", clock.Elapsed.TotalSeconds, doc.PageCount));

    var options = new RenderOptions { LongSide = longSide };
    int failures = 0;
    foreach (var a in args.Skip(3))
    {
        int n = int.TryParse(a, NumberStyles.Integer, ci, out var x) ? x : 0;
        if (n < 1 || n > doc.PageCount)
        {
            Emit($"{{\"paso\":\"pagina\",\"n\":{n},\"error\":\"the page does not exist\"}}");
            failures++;
            continue;
        }
        clock.Restart();
        try
        {
            var (wpt, hpt) = doc.GetPageSize(n - 1);
            var page = doc.RenderPage(n - 1, options, budget.Token);
            var (w, h, rgba) = (page.Width, page.Height, page.Rgba);
            double seconds = clock.Elapsed.TotalSeconds;
            Emit(string.Format(ci, "{{\"paso\":\"pagina\",\"n\":{0},\"s\":{1:0.000000},\"pt\":[{2:0.000},{3:0.000}],\"px\":[{4},{5}]}}",
                n, seconds, wpt, hpt, w, h));
            try { Ppm.Write($"{prefix}_p{n}.ppm", w, h, rgba); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        catch (Exception ex)
        {
            Emit($"{{\"paso\":\"pagina\",\"n\":{n},\"error\":{Json(Describe(ex))}}}");
            failures++;
        }
    }
    return failures > 0 ? 1 : 0;
}

static string Json(string s) => JsonSerializer.Serialize(s, AdapterJson.Default.String);

static string Describe(Exception ex) => $"{ex.GetType().Name}: {ex.Message}";
