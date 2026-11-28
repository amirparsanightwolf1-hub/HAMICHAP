using HamiChap_MES_ERP.Models.Shared;

namespace HamiChap_MES_ERP.Models.Sales;

// Append-only, documented direct cost allocation; not a general ledger or a stock valuation layer.
public class JobCostRevision : BaseEntity
{
    public long Id { get; set; }
    public long SalesOrderId { get; set; }
    public string Kind { get; set; } = "";
    public long SourceId { get; set; }
    public int Revision { get; set; }
    public decimal Quantity { get; set; }
    public decimal UnitRate { get; set; }
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "";
    public string Reference { get; set; } = "";
    public string RecordedByUserId { get; set; } = "";
    public DateTime RecordedAtUtc { get; set; }
}
