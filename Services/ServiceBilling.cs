using HamiChap_MES_ERP.Data;
using HamiChap_MES_ERP.Models.Sales;
using Microsoft.EntityFrameworkCore;

namespace HamiChap_MES_ERP.Services;

public static class ServiceBilling
{
    // One agreed service (or bundle) per physical output unit in this phase.
    public static void ValidateSnapshot(QuotationLine line, bool required)
    {
        if (!required && !line.BillableServiceId.HasValue && string.IsNullOrWhiteSpace(line.ServiceDescription))
            return; // historical product-priced quotation
        if (line.BillableServiceId is not > 0 ||
            string.IsNullOrWhiteSpace(line.ServiceDescription) || line.ServiceDescription.Trim().Length > 400)
            throw new InvalidOperationException("Choose a billable service and enter its agreed description (up to 400 characters).");
    }

    public static async Task ValidateForQuotationAsync(ApplicationDbContext db, Quotation quote)
    {
        foreach (var line in quote.Lines) ValidateSnapshot(line, required: true);
        var ids = quote.Lines.Select(x => x.BillableServiceId!.Value).Distinct().ToArray();
        var valid = await db.BillableServices.AsNoTracking().CountAsync(x => ids.Contains(x.Id) && x.IsActive);
        if (valid != ids.Length)
            throw new InvalidOperationException("A selected billing service is missing or inactive. Select an active service before sending.");
    }
}
