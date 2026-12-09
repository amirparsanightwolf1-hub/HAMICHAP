using HamiChap_MES_ERP.Data;
using HamiChap_MES_ERP.Models.Inventory;
using HamiChap_MES_ERP.Models.Production;
using Microsoft.EntityFrameworkCore;

namespace HamiChap_MES_ERP.Services;

// A logical, order-specific sublocation on the production floor. It can contain
// both company and customer stock; ownership is still held on each balance.
public static class JobWorkLocation
{
    public const string Prefix = "PROD-JOB-";
    public static string Code(long orderId) => Prefix + orderId.ToString(System.Globalization.CultureInfo.InvariantCulture);

    // Caller must hold a serializable transaction, including the stock movement.
    public static async Task<InventoryLocation> GetOrCreateAsync(ApplicationDbContext db, ProductionOrder order)
    {
        var code = Code(order.Id);
        var location = await db.InventoryLocations.SingleOrDefaultAsync(x => x.Code == code);
        if (location == null)
        {
            location = new InventoryLocation
            {
                Code = code, Name = "Production / " + order.OrderNumber,
                Type = InventoryLocationType.Production, IsActive = true
            };
            db.InventoryLocations.Add(location);
            await db.SaveChangesAsync();
        }
        if (!location.IsActive || location.Type != InventoryLocationType.Production || location.CustomerId.HasValue)
            throw new InvalidOperationException("The job production location is invalid or inactive.");
        return location;
    }
}
