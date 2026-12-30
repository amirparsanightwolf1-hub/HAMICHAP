namespace HamiChap_MES_ERP.Models.Sales;

public static class SheetGluing
{
    public const string Service = "جعبه‌چسبانی";
    public const string TypeKey = "GluingType";
    public static IReadOnlyList<string> Types { get; } = ["LockBottom", "EdgeGluing"];

    public static string? LabelKey(string? type) =>
        type is not null && Types.Contains(type) ? "JobBoardValue" + type : null;

    public static string? ReadType(Dictionary<string, Dictionary<string, string>> details) =>
        details.GetValueOrDefault(Service)?.GetValueOrDefault(TypeKey);

    // A previous manual/machine choice cannot tell us the box construction.
    public static void SetType(SheetJobSpecification sheet, string type)
    {
        if (!sheet.SelectedServices.Contains(Service) || !Types.Contains(type)) return;
        if (!sheet.FinishingDetails.TryGetValue(Service, out var details))
            sheet.FinishingDetails[Service] = details = new();
        details["GluingMethod"] = "Machine";
        details[TypeKey] = type;
    }
}
