using System.Globalization;
using System.Text.Json;

namespace MotorPdf.Robustez;

/// <summary>The results of a run: how many cases ended each way, and each failure, written to RESULT.jsonl as it comes.</summary>
internal sealed class Tally(StreamWriter result)
{
    private readonly List<Dictionary<string, string>> _failures = [];
    private readonly SortedDictionary<string, int> _counts = new(StringComparer.Ordinal);

    public int Failures => _failures.Count;

    public void Add(string file, int caseNumber, int index, string kind, string step, string type, string place, string message,
        string what)
    {
        string counted = kind == "permitida" ? $"permitida ({type[(type.LastIndexOf('.') + 1)..]})" : kind;
        _counts[counted] = _counts.GetValueOrDefault(counted) + 1;
        if (kind is "bien" or "permitida") return;
        var entry = new Dictionary<string, string>
        {
            ["resultado"] = kind, ["archivo"] = file, ["caso"] = caseNumber.ToString(CultureInfo.InvariantCulture),
            ["indice"] = index.ToString(CultureInfo.InvariantCulture), ["paso"] = step, ["tipo"] = type, ["lugar"] = place,
            ["mensaje"] = message, ["dano"] = what,
        };
        _failures.Add(entry);
        result.WriteLine(JsonSerializer.Serialize(entry));
        result.Flush();
    }

    /// <summary>The counts, then the failures grouped by cause, the largest group first, with two examples each.</summary>
    public void Print(int total, TimeSpan elapsed)
    {
        Console.WriteLine();
        Console.WriteLine($"{total} casos en {elapsed:hh\\:mm\\:ss}: " + string.Join(", ", _counts.Select(c => $"{c.Key} {c.Value}")));
        Console.WriteLine();
        foreach (var group in _failures.GroupBy(f => $"{f["resultado"]} | {Phase(f["paso"])} | {f["tipo"]} | {f["lugar"]}")
            .OrderByDescending(g => g.Count()))
        {
            Console.WriteLine($"{group.Count(),5}  {group.Key}");
            foreach (var f in group.Take(2))
                Console.WriteLine($"       caso {f["indice"]} ({f["archivo"]}, {f["dano"]}): {Short(f["mensaje"])}");
        }
    }

    private static string Phase(string step) => step.Split(' ')[0];

    private static string Short(string s) => s.Length <= 160 ? s : s[..160] + "...";
}
