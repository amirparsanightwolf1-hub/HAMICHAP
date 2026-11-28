using HamiChap_MES_ERP.Models.Shared;

namespace HamiChap_MES_ERP.Models.Sales;

// A commercial service, deliberately not an inventory Item.
public class BillableService : BaseEntity
{
    public int Id { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public string PersianName { get; set; } = "";
    public bool IsActive { get; set; } = true;

    public string Label(bool persian) => persian && !string.IsNullOrWhiteSpace(PersianName) ? PersianName : Name;
}
