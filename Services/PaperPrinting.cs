using HamiChap_MES_ERP.Models.Sales;

namespace HamiChap_MES_ERP.Services;

/// <summary>Phases within a print-ready sheet press reservation, in productive minutes.</summary>
public static class PaperPrinting
{
    public const string BeforePrinting = "BeforePrinting";
    public const string BeforeLamination = "BeforeLamination";
    public const string AfterLamination = "AfterLamination";

    public const string Print = "HEIDELBERG | Paper printing";
    public const string PrintAndClean = "HEIDELBERG | Paper printing and cleanup";
    public const int WashMinutes = 30;
    public const int CleanupMinutes = 30;
    public static IReadOnlyList<(string Label, int Minutes)> Preparation { get; } =
    [
        ("PaperCutPlates", 10),
        ("PaperLoadTrolley", 15),
        ("PaperReadPlates", 10),
        ("PaperMountAndTest", 20)
    ];
    public static int SetupMinutes { get; } = Preparation.Sum(x => x.Minutes);

    public static bool IsPaper(SheetJobSpecification sheet) => PrintMaterialFamily.Resolve(sheet) == "Paper";

    public static bool NeedsCleanup(SheetJobSpecification sheet, string finish, bool hasBack)
    {
        static bool Pantone(RollPantoneColor ink) => ink.Kind == SpotInk.Pantone ||
            (ink.Kind == SpotInk.Legacy && !string.IsNullOrWhiteSpace(ink.Code));
        sheet.LoadSpotColors();
        return finish.Contains("varnish", StringComparison.OrdinalIgnoreCase) ||
            sheet.FrontPantoneSwatches.Any(Pantone) || (hasBack && sheet.BackPantoneSwatches.Any(Pantone));
    }

    public static int FixedMinutes(string name) => name switch
    {
        Print => SetupMinutes + WashMinutes,
        PrintAndClean => SetupMinutes + WashMinutes + CleanupMinutes,
        _ => 0
    };

    public static int? FromTotal(string name, int total)
    {
        var fixedTime = FixedMinutes(name);
        return fixedTime > 0 && total > fixedTime ? total - fixedTime : null;
    }
}
