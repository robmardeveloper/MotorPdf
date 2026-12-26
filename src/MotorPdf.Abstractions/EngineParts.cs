namespace MotorPdf;

/// <summary>
/// The pieces Core needs from the other two projects. The adapter (or any app) builds this once and passes it to Core.
/// Core references only this project, so each team can build and test its part alone.
/// </summary>
internal sealed class EngineParts
{
    public required IReadOnlyList<IStreamFilter> Filters { get; init; }
    public required IReadOnlyList<IImageCodec> ImageCodecs { get; init; }
    public required IFontFactory Fonts { get; init; }
    public required IGraphicsFactory Graphics { get; init; }
    public DecodeLimits Limits { get; init; } = DecodeLimits.Default;
    public string? CjkFontPath { get; init; }
}
