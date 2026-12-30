namespace HamiChap_MES_ERP.Models.Sales;

public interface IPrintMaterial
{
    string? MaterialFamily { get; set; }
    // Existing specifications store the free-form stock name under PaperType.
    string PaperType { get; set; }
    decimal? MaterialThicknessMicron { get; set; }
    int? Grammage { get; set; }
}
