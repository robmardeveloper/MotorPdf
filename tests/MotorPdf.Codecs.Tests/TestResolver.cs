namespace MotorPdf.Codecs.Tests;

/// <summary>A resolver for tests: everything is direct, nothing is a reference.</summary>
internal sealed class TestResolver(DecodeLimits? limits = null) : IPdfResolver
{
    public DecodeLimits Limits { get; } = limits ?? DecodeLimits.Default;
    public string? CjkFontPath { get; init; }
    public PdfObject Resolve(PdfObject? obj) => obj ?? PdfNull.Instance;
    public byte[] DecodeStream(PdfStream stream) => stream.Encoded.ToArray();

    public static PdfDictionary Dict(params (string Key, PdfObject Value)[] entries) =>
        new(entries.ToDictionary(e => PdfName.Get(e.Key), e => e.Value));

    public static PdfInteger Int(long v) => new(v);
}
