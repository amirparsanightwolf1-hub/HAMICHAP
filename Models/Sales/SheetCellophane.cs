namespace HamiChap_MES_ERP.Models.Sales;

public sealed record SheetCellophane(string Base, string Finish, string Service, string LabelKey)
{
    // Service names are also the keys for side and thickness in existing job specifications.
    public static IReadOnlyList<SheetCellophane> All { get; } =
    [
        new("Water", "Opaque", "سلفون واتربیس مات", "JobBoardStageWaterMatte"),
        new("Water", "Clear", "سلفون واتربیس براق", "JobBoardStageWaterGloss"),
        new("Water", "Metallic", "سلفون واتربیس متالایز", "JobBoardStageWaterMetal"),
        new("Thermal", "Opaque", "سلفون حرارتی مات", "JobBoardStageThermalMatte"),
        new("Thermal", "Clear", "سلفون حرارتی براق", "JobBoardStageThermalGloss"),
        new("Thermal", "Metallic", "سلفون حرارتی متالایز", "JobBoardStageThermalMetal")
    ];

    public static SheetCellophane? Find(string service) => All.FirstOrDefault(x => x.Service == service);
}
