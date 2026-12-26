using MotorPdf.Codecs.Fonts.CMaps;

namespace MotorPdf.Codecs.Fonts;

/// <summary>
/// Builds <see cref="IPdfFont"/> objects from /Font dictionaries. Never throws for a broken font:
/// anything that fails falls back to a font that keeps the widths and draws nothing,
/// until the substitute fonts arrive. Only cancellation is passed on.
/// </summary>
internal sealed class PdfFontFactory : IFontFactory
{
    public IPdfFont Create(PdfDictionary fontDictionary, IPdfResolver resolver)
    {
        try
        {
            return Build(fontDictionary, resolver, loadProgram: true);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            return SafeFallback(fontDictionary, resolver);
        }
    }

    private static IPdfFont SafeFallback(PdfDictionary fontDictionary, IPdfResolver resolver)
    {
        try
        {
            return Build(fontDictionary, resolver, loadProgram: false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            return Subtype(fontDictionary, resolver) == "Type0" ? Type0Font.Empty : SimpleFont.Empty;
        }
    }

    private static IPdfFont Build(PdfDictionary font, IPdfResolver r, bool loadProgram) => Subtype(font, r) switch
    {
        "Type0" => Type0Font.Create(font, r, loadProgram),
        "Type3" => Type3Font.Create(font, r, loadProgram),
        _ => loadProgram ? SimpleFont.Create(font, r) : SimpleFont.CreateWithoutProgram(font, r),
    };

    private static string? Subtype(PdfDictionary font, IPdfResolver r)
    {
        try
        {
            return font.GetName(r, "Subtype");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            return null;
        }
    }

    // ---- shared helpers for the font classes ----

    /// <summary>The decoded bytes of a stream entry, or null when it is missing or cannot be decoded.</summary>
    internal static byte[]? StreamBytes(PdfDictionary dictionary, IPdfResolver resolver, string key, out PdfStream? stream)
    {
        stream = resolver.Resolve(dictionary.GetRaw(key)) as PdfStream;
        if (stream is null) return null;
        try
        {
            return resolver.DecodeStream(stream);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>The /ToUnicode CMap, or null when it is missing or broken.</summary>
    internal static CMap? ReadToUnicode(PdfDictionary fontDictionary, IPdfResolver resolver)
    {
        var bytes = StreamBytes(fontDictionary, resolver, "ToUnicode", out _);
        if (bytes is null) return null;
        try
        {
            var map = CMap.Parse(bytes, resolver.Limits);
            return map.HasText ? map : null;
        }
        catch (PdfLimitException)
        {
            return null;
        }
    }

    /// <summary>A number from an array item, or null.</summary>
    internal static double? Number(IPdfResolver resolver, PdfObject item) => resolver.Resolve(item) switch
    {
        PdfInteger i => i.Value,
        PdfReal r when double.IsFinite(r.Value) => r.Value,
        _ => null,
    };
}
