namespace HamiChap_MES_ERP.Models.Sales;

public static class SheetFinishChoices
{
    // Values are stored in FinishType and used for production routing.
    public static IReadOnlyList<(string Value, string LocalizationKey)> All { get; } =
    [
        ("Hybrid Fine", "FinishHybridFine"),
        ("Hybrid Medium", "FinishHybridMedium"),
        ("Hybrid Coarse", "FinishHybridCoarse"),
        ("Opaque varnish Iranian", "FinishOpaqueVarnishIranian"),
        ("Opaque varnish Foreign", "FinishOpaqueVarnishForeign"),
        ("Clear varnish Iranian", "FinishClearVarnishIranian"),
        ("Clear varnish Foreign", "FinishClearVarnishForeign")
    ];

    // Older requests have no grade or origin. Preserve them until a new finish is chosen.
    public static string? LegacyLocalizationKey(string? value) => value switch
    {
        "Hybrid" => "FinishHybrid",
        "Opaque varnish" => "FinishOpaqueVarnish",
        "Clear varnish" => "FinishClearVarnish",
        _ => null
    };

    public static string? LocalizationKey(string? value) =>
        LegacyLocalizationKey(value) ?? All.FirstOrDefault(choice => choice.Value == value).LocalizationKey;
}
