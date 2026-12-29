namespace HamiChap_MES_ERP.Models.Sales;

public static class SheetFinishChoices
{
    // Values are stored in FinishType and used for production routing.
    public static IReadOnlyList<(string Value, string LocalizationKey)> All { get; } =
    [
        ("Hybrid Fine", "FinishHybridFine"),
        ("Hybrid Medium", "FinishHybridMedium"),
        ("Hybrid Coarse", "FinishHybridCoarse"),
        ("Opaque varnish", "FinishOpaqueVarnish"),
        ("Clear varnish", "FinishClearVarnish")
    ];

    public static string? LocalizationKey(string? value) =>
        value == "Hybrid" ? "FinishHybrid" : All.FirstOrDefault(choice => choice.Value == value).LocalizationKey;
}
