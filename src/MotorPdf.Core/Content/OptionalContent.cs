namespace MotorPdf.Core.Content;

/// <summary>
/// Which optional content groups (layers) are visible in the default configuration (ISO 32000-1, 8.11).
/// Groups are compared by object identity: the file caches resolved objects, so one group is one instance.
/// Anything unreadable counts as visible, so a broken /OC never hides content.
/// </summary>
internal sealed class OptionalContent
{
    private const int MaxExpressionDepth = 32;
    private const int MaxListed = 100_000;

    private readonly PdfFile _file;
    private readonly HashSet<PdfDictionary> _off = new(ReferenceEqualityComparer.Instance);

    private OptionalContent(PdfFile file) => _file = file;

    /// <summary>
    /// Reads /OCProperties /D from the catalog: BaseState, then ON and OFF, then the /AS entries of the View event, or
    /// of the Print event with <paramref name="print"/> (8.11.4.4): a group they list takes its /Usage /View /ViewState
    /// for the View category, or its /Usage /Print /PrintState for the Print category. A group whose /Intent has none of the
    /// intents of the configuration (View by default, All for every group) is left out of the calculation and does
    /// not hide anything (8.11.2.1), so a Design group does not change a normal view.
    /// </summary>
    public static OptionalContent Read(PdfFile file, bool print = false)
    {
        var oc = new OptionalContent(file);
        if (file.Root?.GetDictionary(file, "OCProperties") is not { } props) return oc;
        if (props.GetDictionary(file, "D") is not { } config) return oc;

        if (config.GetName(file, "BaseState") == "OFF")
            foreach (var group in oc.Groups(props.GetArray(file, "OCGs"))) oc._off.Add(group);
        foreach (var group in oc.Groups(config.GetArray(file, "ON"))) oc._off.Remove(group);
        foreach (var group in oc.Groups(config.GetArray(file, "OFF"))) oc._off.Add(group);
        oc.ApplyUsage(config, print ? "Print" : "View");

        var intents = oc.Intents(config);
        if (!intents.Contains("All")) oc._off.RemoveWhere(group => !oc.Intents(group).Overlaps(intents));
        return oc;
    }

    /// <summary>
    /// Applies the usage application dictionaries of /AS whose /Event is <paramref name="usageEvent"/>. Of the categories
    /// only View and Print are read: the others (Zoom, Language, User, Export) depend on the viewer and are left as they are.
    /// </summary>
    private void ApplyUsage(PdfDictionary config, string usageEvent)
    {
        if (config.GetArray(_file, "AS") is not { } applications) return;
        foreach (var item in applications.Items.Take(MaxListed))
        {
            if (_file.Resolve(item) is not PdfDictionary application || application.GetName(_file, "Event") != usageEvent) continue;
            if (application.GetArray(_file, "Category") is not { } categories) continue;
            foreach (var category in categories.Items.Take(MaxListed))
            {
                var (usageKey, stateKey) = _file.Resolve(category) switch
                {
                    PdfName { Value: "View" } => ("View", "ViewState"),
                    PdfName { Value: "Print" } => ("Print", "PrintState"),
                    _ => (null, null),
                };
                if (usageKey is null || stateKey is null) continue;
                foreach (var group in Groups(application.GetArray(_file, "OCGs")))
                {
                    var state = group.GetDictionary(_file, "Usage")?.GetDictionary(_file, usageKey)?.GetName(_file, stateKey);
                    if (state == "ON") _off.Remove(group);
                    else if (state == "OFF") _off.Add(group);
                }
            }
        }
    }

    /// <summary>The /Intent of a group or a configuration: a name or an array of names, View if missing or unreadable.</summary>
    private HashSet<string> Intents(PdfDictionary d)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        switch (_file.Resolve(d.GetRaw("Intent")))
        {
            case PdfName name:
                names.Add(name.Value);
                break;
            case PdfArray array:
                foreach (var item in array.Items.Take(MaxListed))
                    if (_file.Resolve(item) is PdfName n) names.Add(n.Value);
                break;
        }
        if (names.Count == 0) names.Add("View");
        return names;
    }

    /// <summary>True if content marked with this /OC value (an OCG or an OCMD) is drawn.</summary>
    public bool IsVisible(PdfObject? oc) => _off.Count == 0 || IsVisible(_file.Resolve(oc), 0);

    private bool IsVisible(PdfObject oc, int depth)
    {
        if (oc is not PdfDictionary d || depth > MaxExpressionDepth) return true;
        if (d.GetName(_file, "Type") != "OCMD") return !_off.Contains(d);

        if (d.GetArray(_file, "VE") is { } expression) return Evaluate(expression, depth + 1);

        var groups = _file.Resolve(d.GetRaw("OCGs")) switch
        {
            PdfDictionary single => [single],
            PdfArray array => Groups(array).ToList(),
            _ => [],
        };
        if (groups.Count == 0) return true;
        return d.GetName(_file, "P") switch
        {
            "AllOn" => groups.All(g => !_off.Contains(g)),
            "AnyOff" => groups.Any(g => _off.Contains(g)),
            "AllOff" => groups.All(g => _off.Contains(g)),
            _ => groups.Any(g => !_off.Contains(g)), // AnyOn, the default
        };
    }

    /// <summary>A visibility expression: [/And e1 e2 ...], [/Or ...], [/Not e], where each e is an OCG or an expression.</summary>
    private bool Evaluate(PdfArray expression, int depth)
    {
        if (depth > MaxExpressionDepth || expression.Count < 2) return true;
        if (_file.Resolve(expression[0]) is not PdfName op) return true;
        var operands = expression.Items.Skip(1).Take(MaxListed).Select(item => _file.Resolve(item) switch
        {
            PdfArray nested => Evaluate(nested, depth + 1),
            PdfDictionary group => !_off.Contains(group),
            _ => true,
        });
        return op.Value switch
        {
            "And" => operands.All(v => v),
            "Or" => operands.Any(v => v),
            "Not" => !operands.First(),
            _ => true,
        };
    }

    private IEnumerable<PdfDictionary> Groups(PdfArray? array)
    {
        if (array is null) yield break;
        foreach (var item in array.Items.Take(MaxListed))
            if (_file.Resolve(item) is PdfDictionary group) yield return group;
    }
}
