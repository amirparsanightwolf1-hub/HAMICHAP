using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using HamiChap_MES_ERP.Models.Sales;
using HamiChap_MES_ERP.Services;
using static HamiChap_MES_ERP.Services.JobProcessOverviewService;

namespace HamiChap_MES_ERP.Components.Pages.Production;

internal static class JobOverviewLabels
{
    private static readonly IReadOnlyDictionary<string, string> Fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["JobTitle"] = "JobTitle",
        ["ArtworkRelativePath"] = "JobOverviewCompactArtworkPath",
        ["ArtworkOriginalFileName"] = "JobOverviewCompactArtworkName",
        ["FinishedProductItemId"] = "JobOverviewCompactFinishedItem",
        ["PantoneColors"] = "RollPantoneColors",
        ["Referrer"] = "Referrer",
        ["RequiredItems"] = "RequiredItems",
        ["PaperType"] = "Material",
        ["Zinc"] = "JobBoardFieldPlateCount",
        ["PlateCount"] = "JobBoardFieldPlateCount",
        ["PrintRunSheets"] = "JobBoardFieldPrintRunSheets",
        ["SheetCount"] = "JobBoardFieldSheetCount",
        ["Cliche"] = "Cliche",
        ["PaymentMethod"] = "PaymentMethod",
        ["ProductionLocation"] = "ProductionLocation",
        ["SheetOrientation"] = "SheetOrientation",
        ["CutWidthCm"] = "CutWidthCm",
        ["CutLengthCm"] = "CutLengthCm",
        ["BeforeCutWidthCm"] = "BeforeCutWidthCm",
        ["BeforeCutLengthCm"] = "BeforeCutLengthCm",
        ["Grammage"] = "Grammage",
        ["LabelPull"] = "LabelPull",
        ["LabelWidth"] = "LabelWidth",
        ["GapBetweenLabels"] = "GapBetweenLabels",
        ["LabelQuantity"] = "LabelQuantity",
        ["ColorCount"] = "ColorCount",
        ["PrintingNotes"] = "PrintingNotes",
        ["RollDiameter"] = "RollDiameter",
        ["RollOrientation"] = "RollOrientation",
        ["HandGluing"] = "HandGluing",
        ["MachineGluing"] = "MachineGluing",
        ["MixedFrontColors"] = "MixedFrontColors",
        ["MixedBackColors"] = "MixedBackColors",
        ["FrontPantoneColors"] = "FrontPantoneColors",
        ["BackPantoneColors"] = "BackPantoneColors",
        ["FinishType"] = "FinishType",
        ["PlateProvider"] = "PlateProvider",
        ["Die"] = "Die",
        ["Code"] = "Code",
        ["OrderNumber"] = "OrderNumber"
    };

    private static readonly IReadOnlyDictionary<string, string> Stages = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["Artwork design"] = "PaperDesign",
        ["Plate making"] = "PaperLithography",
        ["Paper printing with inspector"] = "JobBoardInspectedPrint",
        ["Paper printing with inspector and cleanup"] = "JobBoardInspectedPrintClean",
        ["Paper printing"] = "JobBoardStagePaperPrinting",
        ["Paper printing and cleanup"] = "JobBoardStagePaperPrintClean",
        ["Sheet cutting"] = "JobBoardStageSheetCutting",
        ["Sheet offset printing"] = "JobBoardStageSheetPrinting",
        ["Die cutting"] = "JobBoardStageDieCutting",
        ["Cylinder coating"] = "JobBoardStageCoating",
        ["Screen printing"] = "JobBoardStageScreenPrinting",
        ["Roll offset / flexo printing"] = "JobBoardStageRollPrinting",
        ["Machine gluing"] = "MachineGluing",
        ["Roll lamination"] = "JobBoardStageRollLamination",
        ["Roll die cutting / slitting"] = "JobBoardStageRollSlitting",
        ["Roll foil stamping"] = "JobBoardStageRollFoil",
        ["یووی موضعی"] = "JobBoardStageSpotUv",
        ["یووی سیلندری"] = "JobBoardStageCylinderUv",
        ["طلاکوب"] = "JobBoardStageGoldFoil",
        ["نقره‌کوب"] = "JobBoardStageSilverFoil",
        ["رنگ فویل"] = "JobBoardStageColorFoil",
        ["برجسته"] = "JobBoardStageEmbossing",
        ["قالب"] = "JobBoardStageDieCutting",
        [SheetGluing.Service] = "JobBoardStageBoxGluing",
        [SheetJobSpecification.PackagingService] = "JobBoardStageCutPack",
        [RollFinishingServices.DelamRelamServiceValue] = "ServiceDelamRelam",
        [RollFinishingServices.LegacyDelamRelamServiceValue] = "ServiceDelamRelam"
    };

    private static readonly IReadOnlyDictionary<string, string> RollFinishingLabels = RollFinishingServices.Groups
        .SelectMany(group => group.Services)
        .ToDictionary(choice => choice.Value, choice => choice.LabelKey, StringComparer.OrdinalIgnoreCase);

    public static string Field(LocalizationService localization, string key)
    {
        if (Fields.TryGetValue(key, out var mapped))
            return localization[mapped];

        var labelKey = "JobBoardField" + key;
        var label = localization[labelKey];
        if (label != labelKey) return label;
        label = localization[key];
        return label != key ? label : Regex.Replace(key, "(?<=[a-z0-9])(?=[A-Z])", " ");
    }

    public static string StageName(string name)
    {
        var separator = name.IndexOf(" | ", StringComparison.Ordinal);
        return (separator < 0 ? name : name[(separator + 3)..]).Trim();
    }

    public static string Stage(LocalizationService localization, string name) =>
        Stages.TryGetValue(name, out var key) || RollFinishingLabels.TryGetValue(name, out key)
            ? localization[key]
            : SheetCellophane.Find(name) is { } film ? localization[film.LabelKey] : name;

    public static string State(LocalizationService localization, StageState state) => state switch
    {
        StageState.NotScheduled => localization["JobOverviewNotScheduled"],
        StageState.Untracked => localization["JobOverviewUntracked"],
        _ => localization[state.ToString()]
    };

    public static string? Machine(ProcessStage stage)
    {
        if (!string.IsNullOrWhiteSpace(stage.Machine)) return stage.Machine;
        var separator = stage.Name.IndexOf(" | ", StringComparison.Ordinal);
        return separator >= 0 && !stage.NeedsReview ? stage.Name[..separator] : null;
    }

    public static string Date(LocalizationService localization, DateTime? date, bool withTime = false) => date is DateTime value
        ? (localization.IsPersian ? Orders.ProductionCalendarPeriod.FormatDate(value) : value.ToString("yyyy-MM-dd"))
            + (withTime ? value.ToString(" HH:mm") : "")
        : "—";

    public static string Value(LocalizationService localization, JsonElement value, string key) => value.ValueKind switch
    {
        JsonValueKind.String => FormatText(localization, value.GetString() ?? "", key),
        JsonValueKind.Number when value.TryGetDecimal(out var number) => number.ToString("G29", CultureInfo.CurrentCulture),
        JsonValueKind.Number => value.GetRawText(),
        JsonValueKind.True => localization["Yes"],
        JsonValueKind.False => localization["No"],
        JsonValueKind.Array => string.Join(" · ", value.EnumerateArray().Select(x => Value(localization, x, key)).Where(x => x.Length > 0)),
        JsonValueKind.Object => string.Join(" · ", value.EnumerateObject()
            .Select(property => (property.Name, Text: Value(localization, property.Value,
                key == "ToolingProviders" ? key : property.Name)))
            .Where(x => x.Text.Length > 0)
            .Select(x => $"{Stage(localization, Field(localization, x.Name))} {x.Text}")),
        _ => "",
    };

    private static string FormatText(LocalizationService localization, string text, string field)
    {
        var resource = (field, text) switch
        {
            ("PaperCutStage", PaperPrinting.BeforePrinting or PaperPrinting.BeforeLamination or PaperPrinting.AfterLamination) => "Paper" + text,
            ("PlateProvider", "Archive") => "PaperArchive",
            ("PlateProvider", "Customer") => "PlateProviderCustomer",
            ("PlateProvider", "Press") => "PlateProviderPress",
            ("MaterialFamily", "Paper" or "PVC" or "Metallic" or "Other") => "PrintMaterial" + text,
            ("FinishType", _) => SheetFinishChoices.LocalizationKey(text),
            ("ToolingProviders" or "ToolingProvider" or "ScreenProvider", "Customer") => "Customer",
            ("ToolingProviders" or "ToolingProvider" or "ScreenProvider", "Factory") => "JobBoardFactory",
            ("Side", "Front" or "Back" or "Both") => "JobBoardValue" + text,
            ("FoilColour", "Gold" or "Silver" or "Copper" or "Holographic" or "Other") => "JobBoardValue" + text,
            ("FoilMeltType", "HotMelt" or "ColdMelt") => "JobBoardValue" + text,
            ("ToolingStatus", "New" or "Existing") => "JobBoardValue" + text,
            (SheetGluing.TypeKey, _) => SheetGluing.LabelKey(text),
            ("GluingMethod", "Manual" or "Machine") => "JobBoardValue" + text,
            ("FilmThicknessMicron", "Other") => "JobBoardValueOther",
            _ => null
        };
        if (resource is not null) return localization[resource];
        if (field is "DesignAndImposition" or "PrintingPlate" or "Die" or "FoilStamping" or "Lamination" or "DieCutSlitting" &&
            bool.TryParse(text, out var value)) return localization[value ? "Yes" : "No"];
        return field == "SelectedServices" ? Stage(localization, text) : text;
    }
}
