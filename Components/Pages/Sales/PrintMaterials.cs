using HamiChap_MES_ERP.Models.Sales;
using HamiChap_MES_ERP.Services;

namespace HamiChap_MES_ERP.Components.Pages.Sales;

internal static class PrintMaterials
{
    public static readonly string[] Families = ["Paper", "PVC", "Metallic", "Other"];

    // Recognize existing stock names for display without rewriting the saved specification.
    public static string? Family(IPrintMaterial job) => job.MaterialFamily ?? (job.PaperType?.Trim() switch
    {
        null or "" => null,
        "PVC" or "pvc" or "پی وی سی" => "PVC",
        "متالایز" or "متالیک" or "Metallic" or "Metalized" or "Metallized" => "Metallic",
        "Paper" or "کاغذ" or "کاغذی" or "گلاسه" or "نیمه گلاسه" or "تحریر" or "ایندربرد" or "پشت طوسی"
            or "کرافت" or "کارتن" or "کاغذ اختصاصی" => "Paper",
        _ => "Other"
    });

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
