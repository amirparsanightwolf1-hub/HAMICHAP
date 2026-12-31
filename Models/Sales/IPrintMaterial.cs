namespace HamiChap_MES_ERP.Models.Sales;

public interface IPrintMaterial
{
    string? MaterialFamily { get; set; }
    // Existing specifications store the free-form stock name under PaperType.
    string PaperType { get; set; }
    decimal? MaterialThicknessMicron { get; set; }
    int? Grammage { get; set; }
}

public static class PrintMaterialFamily
{
    // Recognize existing stock names for display without rewriting the saved specification.
    public static string? Resolve(IPrintMaterial job) => job.MaterialFamily ?? (job.PaperType?.Trim() switch
    {
        null or "" => null,
        "PVC" or "pvc" or "پی وی سی" => "PVC",
        "متالایز" or "متالیک" or "Metallic" or "Metalized" or "Metallized" => "Metallic",
        "Paper" or "کاغذ" or "کاغذی" or "گلاسه" or "نیمه گلاسه" or "تحریر" or "ایندربرد" or "پشت طوسی"
            or "کرافت" or "کارتن" or "کاغذ اختصاصی" => "Paper",
        _ => "Other"
    });
}
