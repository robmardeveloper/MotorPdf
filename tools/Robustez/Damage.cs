using System.Text;
using System.Text.RegularExpressions;

namespace MotorPdf.Robustez;

/// <summary>
/// The ways a file is damaged. Each case comes from a 64-bit seed alone, so the same seed gives the same bytes on any
/// machine: <see cref="Random"/> with a seed always gives the same numbers.
/// </summary>
internal static partial class Damage
{
    private static readonly string[] Keys = ["/Length", "/Size", "/W", "/Index", "/Prev", "/Count", "/N", "/First"];
    private static readonly string[] HugeNumbers = ["2147483647", "2147483648", "4294967296", "99999999999999999999", "-1",
        "-2147483648", "1e308", "0"];
    private static readonly string[] HugeW = ["[2147483647 2147483647 2147483647]", "[8 8 8]", "[-1 1 1]", "[1000000 0 0]",
        "[0 0 0]", "[4 4]"];
    private static readonly string[] HugeIndex = ["[0 2147483647]", "[2147483640 100]", "[-5 10]", "[0 99999999999]",
        "[0 1 0 1 0 1 0 1]", "[1]"];

    /// <summary>The damaged bytes and what was done to them. Case 0 of each file is the file as it is.</summary>
    public static (byte[] Data, string What) Make(byte[] original, ulong seed, bool untouched)
    {
        if (untouched) return (original, "sin daño");
        var random = new Random(unchecked((int)(seed ^ (seed >> 32))));
        int steps = random.Next(10) < 8 ? 1 : 2 + random.Next(2); // mostly one damage, sometimes two or three
        var data = original;
        var what = new List<string>();
        for (int i = 0; i < steps; i++)
        {
            (data, string step) = Once(data, random);
            what.Add(step);
        }
        return (data, string.Join(" + ", what));
    }

    private static (byte[], string) Once(byte[] data, Random random)
    {
        if (data.Length == 0) return (data, "vacío");
        switch (random.Next(6))
        {
            case 0: return ChangeBytes(data, random);
            case 1:
            {
                int at = random.Next(data.Length);
                return (data[..at], $"cortado en {at}");
            }
            case 2:
            {
                int at = random.Next(data.Length), length = Math.Min(data.Length - at, 1 + random.Next(4096));
                return ([.. data[..at], .. data[(at + length)..]], $"quitados {length} bytes en {at}");
            }
            case 3:
            {
                int at = random.Next(data.Length), length = Math.Min(data.Length - at, 1 + random.Next(4096));
                int to = random.Next(data.Length + 1);
                return ([.. data[..to], .. data.AsSpan(at, length), .. data[to..]], $"repetidos {length} bytes de {at} en {to}");
            }
            case 4: return HugeNumber(data, random) ?? ChangeBytes(data, random);
            default: return Loop(data, random) ?? ChangeBytes(data, random);
        }
    }

    private static (byte[], string) ChangeBytes(byte[] data, Random random)
    {
        var copy = (byte[])data.Clone();
        int count = 1 + random.Next(32);
        for (int i = 0; i < count; i++) copy[random.Next(copy.Length)] = (byte)random.Next(256);
        return (copy, $"{count} bytes cambiados");
    }

    /// <summary>The value after one of <see cref="Keys"/> becomes a huge, negative or odd number or array.</summary>
    private static (byte[], string)? HugeNumber(byte[] data, Random random)
    {
        string text = Encoding.Latin1.GetString(data);
        var found = Keys.SelectMany(key => Regex.Matches(text, Regex.Escape(key) + @"(?![A-Za-z])").Select(m => (key, m.Index + m.Length))).ToList();
        if (found.Count == 0) return null;
        var (name, at) = found[random.Next(found.Count)];
        int start = at;
        while (start < text.Length && text[start] is ' ' or '\r' or '\n' or '\t') start++;
        int end = start;
        if (end < text.Length && text[end] == '[')
        {
            end = text.IndexOf(']', end);
            end = end < 0 ? start : end + 1;
        }
        else
        {
            while (end < text.Length && (char.IsAsciiDigit(text[end]) || text[end] is '+' or '-' or '.')) end++;
            // an indirect length, "12 0 R", is replaced whole
            var reference = IndirectTail().Match(text, end);
            if (reference.Success && reference.Index == end) end += reference.Length;
        }
        string value = name switch
        {
            "/W" => HugeW[random.Next(HugeW.Length)],
            "/Index" => HugeIndex[random.Next(HugeIndex.Length)],
            _ => HugeNumbers[random.Next(HugeNumbers.Length)],
        };
        return (Splice(data, start, end, " " + value), $"{name} {value} en {start}");
    }

    /// <summary>
    /// References that go round: an object whose references all point to itself, two objects that point to each
    /// other, or a /Prev that sends the cross-reference chain back to itself.
    /// </summary>
    private static (byte[], string)? Loop(byte[] data, Random random)
    {
        string text = Encoding.Latin1.GetString(data);
        var objects = ObjectHeader().Matches(text);
        int kind = random.Next(3);
        if (kind == 2 || objects.Count < 2)
        {
            var startxref = StartXref().Matches(text);
            if (startxref.Count == 0) return null;
            string offset = startxref[^1].Groups[1].Value;
            // the last trailer, or the last cross-reference stream
            int trailer = text.LastIndexOf("trailer", StringComparison.Ordinal);
            int at = trailer >= 0 ? text.IndexOf("<<", trailer, StringComparison.Ordinal) : text.LastIndexOf("/XRef", StringComparison.Ordinal);
            if (at < 0) return null;
            at += 2;
            return (Splice(data, at, at, $" /Prev {offset} "), $"/Prev {offset} vuelve a la misma tabla");
        }
        if (kind == 0)
        {
            var target = objects[random.Next(objects.Count)];
            var (bodyStart, bodyEnd) = Body(text, target);
            string self = $"{target.Groups[1].Value} {target.Groups[2].Value} R";
            string body = Reference().Replace(text[bodyStart..bodyEnd], self);
            return (Splice(data, bodyStart, bodyEnd, body), $"todas las referencias de {self} apuntan a sí mismo");
        }
        var a = objects[random.Next(objects.Count)];
        var b = objects[random.Next(objects.Count)];
        if (a.Index == b.Index) return null;
        var first = a.Index < b.Index ? a : b;
        var second = a.Index < b.Index ? b : a;
        string firstRef = $"{first.Groups[1].Value} {first.Groups[2].Value} R", secondRef = $"{second.Groups[1].Value} {second.Groups[2].Value} R";
        // the second first, so the offsets of the first do not move
        var (s2, e2) = Body(text, second);
        var changed = Splice(data, s2, e2, Reference().Replace(text[s2..e2], firstRef));
        var (s1, e1) = Body(text, first);
        changed = Splice(changed, s1, e1, Reference().Replace(text[s1..e1], secondRef));
        return (changed, $"{firstRef} y {secondRef} apuntan uno a otro");
    }

    /// <summary>From after "N G obj" to "endobj" or, in a stream, to "stream", so the data is left as it is.</summary>
    private static (int, int) Body(string text, Match header)
    {
        int start = header.Index + header.Length;
        int end = text.IndexOf("endobj", start, StringComparison.Ordinal);
        if (end < 0) end = Math.Min(text.Length, start + 4096);
        int stream = text.IndexOf("stream", start, end - start, StringComparison.Ordinal);
        return (start, stream >= 0 ? stream : end);
    }

    private static byte[] Splice(byte[] data, int start, int end, string value) =>
        [.. data.AsSpan(0, start), .. Encoding.Latin1.GetBytes(value), .. data.AsSpan(end)];

    [GeneratedRegex(@"(\d+)\s+(\d+)\s+obj\b")]
    private static partial Regex ObjectHeader();

    [GeneratedRegex(@"\b\d+\s+\d+\s+R\b")]
    private static partial Regex Reference();

    [GeneratedRegex(@"\s+\d+\s+R\b")]
    private static partial Regex IndirectTail();

    [GeneratedRegex(@"startxref\s+(\d+)")]
    private static partial Regex StartXref();

    /// <summary>SplitMix64: mixes the run seed, the file and the case number into the seed of one case.</summary>
    public static ulong Mix(ulong value)
    {
        value += 0x9E3779B97F4A7C15;
        value = (value ^ (value >> 30)) * 0xBF58476D1CE4E5B9;
        value = (value ^ (value >> 27)) * 0x94D049BB133111EB;
        return value ^ (value >> 31);
    }

    /// <summary>FNV-1a of a name, the same on every run (string.GetHashCode is not).</summary>
    public static ulong Hash(string name)
    {
        ulong hash = 0xCBF29CE484222325;
        foreach (char c in name) hash = (hash ^ c) * 0x100000001B3;
        return hash;
    }
}
