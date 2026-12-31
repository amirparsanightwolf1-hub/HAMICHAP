using HamiChap_MES_ERP.Models.Sales;

namespace HamiChap_MES_ERP.Services;

/// <summary>Prepress and Heidelberg timings for paper sheets, in productive minutes.</summary>
public static class PaperPrinting
{
    public const string BeforePrinting = "BeforePrinting";
    public const string BeforeLamination = "BeforeLamination";
    public const string AfterLamination = "AfterLamination";

    public const string Design = "DESIGN | Artwork design";
    public const string Lithography = "LITHOGRAPHY | Plate making";
    public const int DesignMinutes = 60;
    public const int MinutesPerPlate = 10;

    public const string Print = "HEIDELBERG | Paper printing";
    public const string PrintAndClean = "HEIDELBERG | Paper printing and cleanup";
    public const string InspectedPrint = "HEIDELBERG | Paper printing with inspector";
    public const string InspectedPrintAndClean = "HEIDELBERG | Paper printing with inspector and cleanup";
    public const int WashMinutes = 30;
    public const int CleanupMinutes = 30;
    public static string OperationName(bool inspector, bool cleanup) => (inspector, cleanup) switch
    {
        (true, true) => InspectedPrintAndClean,
        (true, false) => InspectedPrint,
        (false, true) => PrintAndClean,
        _ => Print
    };

    public static bool IncludesCleanup(string name) => name is PrintAndClean or InspectedPrintAndClean;

    public static IEnumerable<(string Label, int Minutes)> Preparation(string name)
    {
        yield return ("PaperCutPlates", 10);
        yield return ("PaperLoadTrolley", 15);
        yield return ("PaperReadPlates", 10);
        yield return name is InspectedPrint or InspectedPrintAndClean
            ? ("PaperInspectedTest", 60) : ("PaperMountAndTest", 20);
    }

    public static bool IsPaper(SheetJobSpecification sheet) => PrintMaterialFamily.Resolve(sheet) == "Paper";

    public static bool NeedsCleanup(SheetJobSpecification sheet, string finish, bool hasBack)
    {
        static bool Pantone(RollPantoneColor ink) => ink.Kind == SpotInk.Pantone ||
            (ink.Kind == SpotInk.Legacy && !string.IsNullOrWhiteSpace(ink.Code));
        sheet.LoadSpotColors();
        return finish.Contains("varnish", StringComparison.OrdinalIgnoreCase) ||
            sheet.FrontPantoneSwatches.Any(Pantone) || (hasBack && sheet.BackPantoneSwatches.Any(Pantone));
    }

    public static int FixedMinutes(string name) =>
        name is Print or PrintAndClean or InspectedPrint or InspectedPrintAndClean
            ? Preparation(name).Sum(x => x.Minutes) + WashMinutes + (IncludesCleanup(name) ? CleanupMinutes : 0)
            : 0;

    public static int? FromTotal(string name, int total)
    {
        var fixedTime = FixedMinutes(name);
        return fixedTime > 0 && total > fixedTime ? total - fixedTime : null;
    }
}
