namespace MotorPdf.Core;

/// <summary>
/// The output intent (14.11.5) whose profile says what the document's DeviceCMYK means: the PDF/X one, or failing
/// that the PDF/A one. Other subtypes, such as PDF/E, are not used. PDF 2.0 also lets a page have its own
/// /OutputIntents (14.11.5 in ISO 32000-2), which then wins over the document's.
/// </summary>
internal static class OutputIntent
{
    private static readonly string[] Subtypes = ["GTS_PDFX", "GTS_PDFA1"];

    /// <summary>
    /// The /DestOutputProfile stream of the chosen intent in <paramref name="owner"/>'s /OutputIntents (the catalog or a
    /// page), or null when there is none. Whether the profile is a usable CMYK one is for the graphics part to say.
    /// </summary>
    public static PdfStream? Profile(PdfFile file, PdfDictionary? owner)
    {
        if (owner?.GetArray(file, "OutputIntents") is not { } intents) return null;
        foreach (var subtype in Subtypes)
        {
            for (int i = 0; i < intents.Count; i++)
            {
                if (file.Resolve(intents[i]) is not PdfDictionary intent || intent.GetName(file, "S") != subtype) continue;
                // The first intent of the subtype decides, with or without a profile.
                return file.Resolve(intent.GetRaw("DestOutputProfile")) as PdfStream;
            }
        }
        return null;
    }

    /// <summary>
    /// Whether the catalog has an output intent of subtype GTS_PDFX, with or without a profile: the document says it
    /// is meant for print, so overprint is shown as a printer would by default.
    /// </summary>
    public static bool IsPdfX(PdfFile file)
    {
        if (file.Root?.GetArray(file, "OutputIntents") is not { } intents) return false;
        for (int i = 0; i < intents.Count; i++)
            if (file.Resolve(intents[i]) is PdfDictionary intent && intent.GetName(file, "S") == "GTS_PDFX") return true;
        return false;
    }
}
