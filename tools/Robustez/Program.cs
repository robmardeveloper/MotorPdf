// Robustness pass: damages PDF files on purpose and checks that the engine stays within bounds.
//
//   robustez [--contrasena PASSWORD...] SEED CASES_PER_FILE RESULT.jsonl FOLDER_OR_PDF [FOLDER_OR_PDF...]
//   robustez --guardar SEED CASES_PER_FILE CASE OUT.pdf FOLDER_OR_PDF [FOLDER_OR_PDF...]
//
// Each file gives CASES_PER_FILE cases: case 0 is the file as it is, the others are damaged from SEED, the file name
// and the case number alone, so a run can be repeated. Every case is opened, its first pages drawn and, when the
// engine has it, their text extracted, with the default limits. An encrypted file is opened with the first that opens it
// as it is of: no password, each --contrasena, and each certificate NAME.crt with its key NAME.key (PKCS#8 PEM) in the
// same folder. Then its damaged cases use that one too, so decryption of broken data is tried. A failure is
//   - an exception that PdfDocument does not document: PdfLimitException, PdfEncryptionException,
//     OperationCanceledException of the caller's token and IOException are the allowed ones, and PdfFormatException
//     when opening,
//   - more than 10 s, or
//   - more than 1 GB of memory.
// The cases run in a child process, so a hang, a crash or too much memory is caught and the run goes on with the next
// case. Each failure is a line of RESULT.jsonl, and the console ends with them grouped by cause. --guardar writes the
// bytes of one case, to look at it.
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using MotorPdf;
using MotorPdf.Robustez;

const int PagesPerCase = 3;
const double LimitSeconds = 10;
const double KillSeconds = 15; // the engine gets until then to stop by itself with the token
const long LimitBytes = 1L << 30;

if (args.Length >= 1 && args[0] == "--trabajador") return Worker(args);
if (args.Length >= 6 && args[0] == "--guardar") return Save(args);
var passwords = new List<string>();
while (args.Length >= 2 && args[0] == "--contrasena")
{
    passwords.Add(args[1]);
    args = args[2..];
}
if (args.Length < 4 || !ulong.TryParse(args[0], CultureInfo.InvariantCulture, out ulong runSeed)
    || !int.TryParse(args[1], CultureInfo.InvariantCulture, out int casesPerFile) || casesPerFile < 1)
{
    Console.Error.WriteLine("usage: robustez [--contrasena PASSWORD...] SEED CASES_PER_FILE RESULT.jsonl FOLDER_OR_PDF [FOLDER_OR_PDF...]");
    Console.Error.WriteLine("       robustez --guardar SEED CASES_PER_FILE CASE OUT.pdf FOLDER_OR_PDF [FOLDER_OR_PDF...]");
    return 2;
}
return Parent(runSeed, casesPerFile, args[2], args[3..], passwords);

// ------------------------------------------------------------------------------------------------ the files and cases

static List<(string Path, string Name)> Files(IEnumerable<string> roots)
{
    var files = new List<(string, string)>();
    foreach (var root in roots)
    {
        if (File.Exists(root)) files.Add((Path.GetFullPath(root), Path.GetFileName(root)));
        else
        {
            string full = Path.GetFullPath(root);
            string label = new DirectoryInfo(full).Name;
            foreach (var file in Directory.EnumerateFiles(full, "*.pdf", SearchOption.AllDirectories))
                files.Add((file, label + "/" + Path.GetRelativePath(full, file).Replace('\\', '/')));
        }
    }
    files.Sort((a, b) => string.CompareOrdinal(a.Item2, b.Item2));
    return files;
}

static (byte[] Data, string What) Case(byte[] original, ulong runSeed, string name, int number) =>
    Damage.Make(original, Damage.Mix(Damage.Mix(runSeed ^ Damage.Hash(name)) + (ulong)number), number == 0);

static int Save(string[] args)
{
    ulong seed = ulong.Parse(args[1], CultureInfo.InvariantCulture);
    int perFile = int.Parse(args[2], CultureInfo.InvariantCulture), index = int.Parse(args[3], CultureInfo.InvariantCulture);
    var files = Files(args[5..]);
    var (path, name) = files[index / perFile];
    var (data, what) = Case(File.ReadAllBytes(path), seed, name, index % perFile);
    File.WriteAllBytes(args[4], data);
    Console.WriteLine($"{name}, caso {index % perFile}: {what}");
    return 0;
}

// ------------------------------------------------------------------------------------------------ the child process

// robustez --trabajador SEED CASES_PER_FILE FROM LIST.txt [PASSWORD...]: runs the cases from FROM to the end and writes
//   empieza N
//   acaba N <TAB> result <TAB> step <TAB> exception type <TAB> place <TAB> message <TAB> what was damaged
static int Worker(string[] args)
{
    ulong runSeed = ulong.Parse(args[1], CultureInfo.InvariantCulture);
    int perFile = int.Parse(args[2], CultureInfo.InvariantCulture), from = int.Parse(args[3], CultureInfo.InvariantCulture);
    var files = File.ReadAllLines(args[4]).Select(l => l.Split('\t')).Select(p => (Path: p[0], Name: p[1])).ToList();
    var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
    var passwords = args[5..];

    byte[]? original = null;
    PdfOpenOptions? options = null;
    int loaded = -1;
    for (int index = from; index < files.Count * perFile; index++)
    {
        int file = index / perFile;
        if (file != loaded)
        {
            original = File.ReadAllBytes(files[file].Path);
            options = OpenOptions(files[file].Path, original, passwords);
            loaded = file;
        }
        var (data, what) = Case(original!, runSeed, files[file].Name, index % perFile);
        output.WriteLine($"empieza {index}");
        string step = "abrir";
        string result;
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(LimitSeconds));
        var clock = Stopwatch.StartNew();
        try
        {
            var document = PdfDocument.Open(data, options, budget.Token);
            for (int page = 0; page < Math.Min(document.PageCount, PagesPerCase); page++)
            {
                step = $"pintar {page + 1}";
                document.RenderPage(page, null, budget.Token);
                step = $"texto {page + 1}";
                document.ExtractText(page, budget.Token);
            }
            result = clock.Elapsed.TotalSeconds > LimitSeconds ? Line("lento", step, null, what) : Line("bien", step, null, what);
        }
        catch (Exception raw)
        {
            result = raw switch
            {
                OperationCanceledException when budget.IsCancellationRequested => Line("cuelgue", step, raw, what),
                PdfLimitException or PdfEncryptionException or IOException => Line("permitida", step, raw, what),
                PdfFormatException when step == "abrir" => Line("permitida", step, raw, what),
                _ => Line("fallo", step, raw, what),
            };
        }
        output.WriteLine($"acaba {index}\t{result}");
    }
    return 0;
}

/// <summary>What opens the file as it is: nothing, a password, or a certificate with its key from the same folder.</summary>
static PdfOpenOptions? OpenOptions(string path, byte[] original, string[] passwords)
{
    var candidates = new List<Func<PdfOpenOptions>>();
    foreach (var password in passwords) candidates.Add(() => new PdfOpenOptions { Password = password });
    foreach (var crt in Directory.EnumerateFiles(Path.GetDirectoryName(path)!, "*.crt").Order(StringComparer.Ordinal))
    {
        string key = Path.ChangeExtension(crt, ".key");
        if (!File.Exists(key)) continue;
        candidates.Add(() =>
        {
            string pem = File.ReadAllText(key);
            return new PdfOpenOptions
            {
                Certificate = X509CertificateLoader.LoadCertificateFromFile(crt),
                PrivateKeyPkcs8 = Convert.FromBase64String(pem[PemEncoding.Find(pem).Base64Data]),
            };
        });
    }

    try
    {
        PdfDocument.Open(original);
        return null;
    }
    catch (PdfEncryptionException) { }
    catch (Exception) { return null; }
    foreach (var candidate in candidates)
    {
        var options = candidate();
        try
        {
            PdfDocument.Open(original, options);
            return options;
        }
        catch (Exception) { }
    }
    return null;
}

static string Line(string result, string step, Exception? e, string what)
{
    static string Clean(string? s) => (s ?? "").Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
    return string.Join('\t', result, step, e?.GetType().FullName ?? "", Clean(e is null ? "" : Place(e)), Clean(e?.Message), Clean(what));
}

/// <summary>The first method of the engine in the stack: where the exception comes from, to group the failures.</summary>
static string Place(Exception e)
{
    var frames = new StackTrace(e, fNeedFileInfo: true).GetFrames();
    foreach (var frame in frames)
    {
        var method = frame.GetMethod();
        if (method?.DeclaringType?.Namespace?.StartsWith("MotorPdf", StringComparison.Ordinal) != true) continue;
        if (method.DeclaringType.Namespace == "MotorPdf.Robustez") continue;
        string file = frame.GetFileName() is { } f ? $" ({Path.GetFileName(f)}:{frame.GetFileLineNumber()})" : "";
        return $"{method.DeclaringType.Name}.{method.Name}{file}";
    }
    return frames.FirstOrDefault()?.GetMethod() is { } first ? $"{first.DeclaringType?.Name}.{first.Name}" : "?";
}

// ------------------------------------------------------------------------------------------------ the parent process

// The worker's memory now or at its peak, or 0 if it has just exited (it can end between two reads).
static long Memory(Process worker, bool peak)
{
    try
    {
        worker.Refresh();
        return worker.HasExited ? 0 : peak ? worker.PeakWorkingSet64 : worker.WorkingSet64;
    }
    catch (InvalidOperationException)
    {
        return 0;
    }
}

static int Parent(ulong runSeed, int perFile, string resultPath, string[] roots, List<string> passwords)
{
    var files = Files(roots);
    int total = files.Count * perFile;
    string list = Path.GetTempFileName();
    File.WriteAllLines(list, files.Select(f => f.Path + "\t" + f.Name));
    Console.WriteLine($"{files.Count} archivos, {total} casos, semilla {runSeed}");

    var failures = new List<Dictionary<string, string>>();
    var counts = new SortedDictionary<string, int>(StringComparer.Ordinal);
    using var result = new StreamWriter(resultPath, append: false, new UTF8Encoding(false));
    var clock = Stopwatch.StartNew();

    void Record(int index, string kind, string step, string type, string place, string message, string what)
    {
        string counted = kind == "permitida" ? $"permitida ({type[(type.LastIndexOf('.') + 1)..]})" : kind;
        counts[counted] = counts.GetValueOrDefault(counted) + 1;
        if (kind is "bien" or "permitida") return;
        var (_, name) = files[index / perFile];
        var entry = new Dictionary<string, string>
        {
            ["resultado"] = kind, ["archivo"] = name, ["caso"] = (index % perFile).ToString(CultureInfo.InvariantCulture),
            ["indice"] = index.ToString(CultureInfo.InvariantCulture), ["paso"] = step, ["tipo"] = type, ["lugar"] = place,
            ["mensaje"] = message, ["dano"] = what,
        };
        failures.Add(entry);
        result.WriteLine(JsonSerializer.Serialize(entry));
        result.Flush();
    }

    int next = 0;
    // A worker's peak memory includes what earlier cases left behind, so a case over the limit is run
    // again alone in a new worker, and only counts if it goes over there too.
    int confirming = -1;
    while (next < total)
    {
        var start = new ProcessStartInfo(Environment.ProcessPath!)
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
        };
        // dotnet run passes the dll: run it the same way
        if (Path.GetFileNameWithoutExtension(Environment.ProcessPath!) == "dotnet") start.ArgumentList.Add(typeof(Damage).Assembly.Location);
        foreach (var a in new[] { "--trabajador", runSeed.ToString(CultureInfo.InvariantCulture), perFile.ToString(CultureInfo.InvariantCulture),
            next.ToString(CultureInfo.InvariantCulture), list }.Concat(passwords)) start.ArgumentList.Add(a);
        using var worker = Process.Start(start)!;
        var lines = new BlockingCollection<string?>();
        var errors = new ConcurrentQueue<string>();
        worker.OutputDataReceived += (_, e) => lines.Add(e.Data);
        worker.ErrorDataReceived += (_, e) => { if (e.Data is { } d) { errors.Enqueue(d); while (errors.Count > 20) errors.TryDequeue(out string? _); } };
        worker.BeginOutputReadLine();
        worker.BeginErrorReadLine();

        int current = -1;
        var started = Stopwatch.StartNew();
        while (true)
        {
            if (!lines.TryTake(out var line, 100))
            {
                if (current < 0) continue;
                worker.Refresh();
                string? kill = started.Elapsed.TotalSeconds > KillSeconds ? "cuelgue"
                    : Memory(worker, peak: false) > LimitBytes ? "memoria" : null;
                if (kill is null) continue;
                worker.Kill(entireProcessTree: true);
                worker.WaitForExit();
                if (kill == "memoria" && current != confirming)
                {
                    next = confirming = current;
                    break;
                }
                Record(current, kill, "?", "", "", kill == "cuelgue" ? $"sin respuesta en {KillSeconds} s, aun con el token" : "más de 1 GB", What(files, perFile, runSeed, current));
                next = current + 1;
                break;
            }
            if (line is null)
            {
                // the worker ended: at the end of the cases, or because it crashed in the middle of one
                worker.WaitForExit();
                if (current >= 0)
                {
                    Record(current, "cierre", "?", $"código {worker.ExitCode}", "", string.Join(" | ", errors.Take(5)), What(files, perFile, runSeed, current));
                    next = current + 1;
                }
                else next = total;
                break;
            }
            if (line.StartsWith("empieza ", StringComparison.Ordinal))
            {
                current = int.Parse(line[8..], CultureInfo.InvariantCulture);
                started.Restart();
            }
            else if (line.StartsWith("acaba ", StringComparison.Ordinal))
            {
                var parts = line[6..].Split('\t');
                int index = int.Parse(parts[0], CultureInfo.InvariantCulture);
                current = -1;
                next = index + 1;
                worker.Refresh();
                long peak = Memory(worker, peak: true) >> 20;
                if (peak > LimitBytes >> 20)
                {
                    worker.Kill(entireProcessTree: true);
                    worker.WaitForExit();
                    if (index != confirming) next = confirming = index;
                    else Record(index, "memoria", parts[2], "", "", $"pico de {peak} MB en un proceso nuevo", parts[6]);
                    break;
                }
                if (index == confirming) confirming = -1;
                Record(index, parts[1], parts[2], parts[3], parts[4], parts[5], parts[6]);
                if (next % 200 == 0) Console.WriteLine($"  {next} de {total}, {failures.Count} fallos, {clock.Elapsed:hh\\:mm\\:ss}");
            }
        }
    }
    File.Delete(list);

    Console.WriteLine();
    Console.WriteLine($"{total} casos en {clock.Elapsed:hh\\:mm\\:ss}: " + string.Join(", ", counts.Select(c => $"{c.Key} {c.Value}")));
    Console.WriteLine();
    foreach (var group in failures.GroupBy(f => $"{f["resultado"]} | {Phase(f["paso"])} | {f["tipo"]} | {f["lugar"]}")
        .OrderByDescending(g => g.Count()))
    {
        Console.WriteLine($"{group.Count(),5}  {group.Key}");
        foreach (var f in group.Take(2))
            Console.WriteLine($"       caso {f["indice"]} ({f["archivo"]}, {f["dano"]}): {Short(f["mensaje"])}");
    }
    return 0;
}

static string Phase(string step) => step.Split(' ')[0];

static string Short(string s) => s.Length <= 160 ? s : s[..160] + "...";

static string What(List<(string Path, string Name)> files, int perFile, ulong runSeed, int index)
{
    var (path, name) = files[index / perFile];
    return Case(File.ReadAllBytes(path), runSeed, name, index % perFile).What;
}
