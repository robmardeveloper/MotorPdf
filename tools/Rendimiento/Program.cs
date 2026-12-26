// Draws every page of the PDF files given and prints one line of JSON with the time, the memory and a hash of the
// pixels, so two runs (before and after a change, or in series and in parallel) can be compared.
//
//   rendimiento [--hilos N] [--escala S] [--vueltas R] [--por-pagina] [--paginas A-B] [--texto] [--repetir]
//               file-or-folder...
//
// --por-pagina (with one thread) also prints, for the last round, one line per page with its time and the bytes it
// allocated, so the slow pages can be found. --paginas draws only the pages from A to B (counting from 0).
// --asignaciones also prints the types that took the most memory, from the samples the runtime takes every 100 KB
// or so (so the figures are estimates).
//
// --texto also reads the text of each page right after drawing it, as a viewer that can search or select does, and
// prints `texto`, a hash of all the text read. --repetir draws each page a second time right after the first, as a
// viewer going back to a page does. The second drawing must give the same pixels, or the page counts as a failure.
// Neither option changes `pixeles`, which only hashes the first drawing.
//
// --hilos 1 draws one page after another. With more, the pages of each document are drawn by N threads at once, all
// on the same open document. Each round opens the documents again, and the time is the best round.
//
// MOTORPDF_FUENTES_CJK, if set, gives the CJK font for PdfOpenOptions.CjkFontPath (see DESCARGAS.md).
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.Security.Cryptography;
using System.Text.Json;
using MotorPdf;

var threads = 1;
var scale = 2.0;
var rounds = 3;
var perPage = false;
var allocations = false;
var firstPage = 0;
var lastPage = int.MaxValue;
var text = false;
var repeat = false;
var paths = new List<string>();
var openOptions = new PdfOpenOptions
{
    CjkFontPath = Environment.GetEnvironmentVariable("MOTORPDF_FUENTES_CJK") is { Length: > 0 } cjk ? cjk : null,
};
for (var i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--hilos": threads = int.Parse(args[++i]); break;
        case "--escala": scale = double.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture); break;
        case "--vueltas": rounds = int.Parse(args[++i]); break;
        case "--por-pagina": perPage = true; break;
        case "--asignaciones": allocations = true; break;
        case "--texto": text = true; break;
        case "--repetir": repeat = true; break;
        case "--paginas":
            var range = args[++i].Split('-');
            firstPage = int.Parse(range[0]);
            lastPage = int.Parse(range[^1]);
            break;
        default:
            if (Directory.Exists(args[i]))
                paths.AddRange(Directory.GetFiles(args[i], "*.pdf").Order(StringComparer.Ordinal));
            else
                paths.Add(args[i]);
            break;
    }
}

if (paths.Count == 0)
{
    Console.Error.WriteLine(
        "usage: rendimiento [--hilos N] [--escala S] [--vueltas R] [--por-pagina] [--paginas A-B] [--texto] [--repetir] " +
        "file-or-folder...");
    return 2;
}

var options = new RenderOptions { Scale = scale };
using var sampler = allocations ? new AllocationSampler() : null;
var files = paths.Select(File.ReadAllBytes).ToList();
var best = double.MaxValue;
var times = new List<double>();
long allocated = 0;
var pages = 0;
var failures = 0;
string hash = "";
string textHash = "";
var pageLines = new List<string>();
for (var round = 0; round < rounds; round++)
{
    GC.Collect();
    GC.WaitForPendingFinalizers();
    var allocatedBefore = GC.GetTotalAllocatedBytes(precise: true);
    var clock = Stopwatch.StartNew();
    var hashes = new List<byte[]>();
    var textHashes = new List<byte[]>();
    pages = 0;
    failures = 0;
    pageLines.Clear();
    foreach (var data in files)
    {
        PdfDocument document;
        try
        {
            document = PdfDocument.Open(data, openOptions);
        }
        catch (Exception)
        {
            failures++;
            continue;
        }

        var from = Math.Min(firstPage, document.PageCount);
        var results = new byte[Math.Max(0, Math.Min(lastPage, document.PageCount - 1) + 1 - from)][];
        var texts = new byte[results.Length][];
        void Draw(int index)
        {
            try
            {
                results[index] = SHA256.HashData(document.RenderPage(from + index, options).Rgba);
                if (repeat && !SHA256.HashData(document.RenderPage(from + index, options).Rgba).AsSpan().SequenceEqual(results[index]))
                    Interlocked.Increment(ref failures);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                results[index] = SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(exception.GetType().Name));
                Interlocked.Increment(ref failures);
            }

            if (!text) return;
            try
            {
                texts[index] = SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(document.ExtractText(from + index).Text));
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                texts[index] = SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(exception.GetType().Name));
                Interlocked.Increment(ref failures);
            }
        }

        if (threads == 1)
        {
            for (var index = 0; index < results.Length; index++)
            {
                var pageClock = Stopwatch.StartNew();
                var pageBytes = GC.GetAllocatedBytesForCurrentThread();
                Draw(index);
                if (perPage)
                {
                    pageLines.Add(JsonSerializer.Serialize(new Dictionary<string, object>
                    {
                        ["pagina"] = from + index,
                        ["ms"] = Math.Round(pageClock.Elapsed.TotalMilliseconds),
                        ["mb_reservados"] = (GC.GetAllocatedBytesForCurrentThread() - pageBytes) / (1 << 20),
                    }));
                }
            }
        }
        else
        {
            Parallel.For(0, results.Length, new ParallelOptions { MaxDegreeOfParallelism = threads }, Draw);
        }

        hashes.AddRange(results);
        if (text) textHashes.AddRange(texts);
        pages += results.Length;
    }

    clock.Stop();
    best = Math.Min(best, clock.Elapsed.TotalMilliseconds);
    times.Add(clock.Elapsed.TotalMilliseconds);
    allocated = GC.GetTotalAllocatedBytes(precise: true) - allocatedBefore;
    hash = Convert.ToHexString(SHA256.HashData(hashes.SelectMany(h => h).ToArray()))[..16];
    textHash = Convert.ToHexString(SHA256.HashData(textHashes.SelectMany(h => h).ToArray()))[..16];
}

foreach (var line in pageLines)
    Console.WriteLine(line);

if (sampler is not null)
{
    foreach (var (type, bytes) in sampler.Top(15))
        Console.WriteLine(JsonSerializer.Serialize(new Dictionary<string, object> { ["tipo"] = type, ["mb"] = bytes / (1 << 20) }));
}

using var process = Process.GetCurrentProcess();
var summary = new Dictionary<string, object>
{
    ["archivos"] = files.Count,
    ["paginas"] = pages,
    ["fallos"] = failures,
    ["hilos"] = threads,
    ["escala"] = scale,
    ["ms"] = Math.Round(best),
    ["ms_mediana"] = Math.Round(times.Order().ElementAt(times.Count / 2)),
    ["ms_vueltas"] = times.Select(t => Math.Round(t)).ToArray(),
    ["mb_reservados"] = allocated / (1 << 20),
    ["mb_pico"] = process.PeakWorkingSet64 / (1 << 20),
    ["pixeles"] = hash,
};
if (text) summary["texto"] = textHash;
if (repeat) summary["repetir"] = true;
Console.WriteLine(JsonSerializer.Serialize(summary));
return 0;

/// <summary>Adds up the runtime's allocation samples (one event about every 100 KB) by type.</summary>
internal sealed class AllocationSampler : EventListener
{
    private readonly ConcurrentDictionary<string, long> _bytes = new();

    protected override void OnEventSourceCreated(EventSource source)
    {
        if (source.Name == "Microsoft-Windows-DotNETRuntime")
            EnableEvents(source, EventLevel.Verbose, (EventKeywords)0x1);
    }

    protected override void OnEventWritten(EventWrittenEventArgs data)
    {
        if (!data.EventName!.StartsWith("GCAllocationTick", StringComparison.Ordinal) || data.PayloadNames is null) return;
        var type = data.Payload![data.PayloadNames.IndexOf("TypeName")] as string ?? "?";
        var amount = Convert.ToInt64(data.Payload[data.PayloadNames.IndexOf("AllocationAmount64")]);
        _bytes.AddOrUpdate(type, amount, (_, total) => total + amount);
    }

    public IEnumerable<(string Type, long Bytes)> Top(int count) =>
        _bytes.OrderByDescending(pair => pair.Value).Take(count).Select(pair => (pair.Key, pair.Value));
}
