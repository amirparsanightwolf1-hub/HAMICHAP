using HamiChap_MES_ERP.Models.Sales;
using HamiChap_MES_ERP.Services;

namespace HamiChap_MES_ERP.Components.Pages.Sales;

internal static class PrintMaterials
{
    public static readonly string[] Families = ["Paper", "PVC", "Metallic", "Other"];

    public static string? Family(IPrintMaterial job) => PrintMaterialFamily.Resolve(job);

    public static string Describe(IPrintMaterial job, LocalizationService l)
    {
        var family = Family(job);
        var grade = job.PaperType?.Trim();
        if (family is null || (family == "Other" && !string.IsNullOrEmpty(grade))) return grade ?? "";
        var label = l["PrintMaterial" + family];
        return string.IsNullOrEmpty(grade) || grade == label || string.Equals(grade, family, StringComparison.OrdinalIgnoreCase)
            ? label : $"{label} · {grade}";
    }
}
