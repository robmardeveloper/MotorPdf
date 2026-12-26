namespace MotorPdf.Codecs.Filters;

/// <summary>The byte filters this project provides, ready for <see cref="EngineParts.Filters"/>.</summary>
internal static class StandardFilters
{
    public static IReadOnlyList<IStreamFilter> All { get; } =
    [
        new FlateFilter(),
        new LzwFilter(),
        new Ascii85Filter(),
        new AsciiHexFilter(),
        new RunLengthFilter(),
        new BrotliFilter(),
    ];
}
