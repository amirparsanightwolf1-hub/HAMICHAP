using HamiChap_MES_ERP.Data;
using HamiChap_MES_ERP.Models.Inventory;
using HamiChap_MES_ERP.Models.Sales;
using HamiChap_MES_ERP.Models.Sales.Enums;
using Microsoft.EntityFrameworkCore;

namespace HamiChap_MES_ERP.Services;

// Allocations are persisted with the invoice, not guessed again after payment.
// Called in the existing serializable invoice/dispatch transaction.
public static class CustomerBatchAllocation
{
    public static async Task ValidateOrAllocateAsync(ApplicationDbContext db, SalesDelivery delivery,
        IReadOnlyList<SalesDeliveryLine> lines, bool dispatch)
    {
        if (db.Database.CurrentTransaction == null)
            throw new InvalidOperationException("Batch allocation requires a transaction.");
        var itemId = lines.First().ItemId;
        var receipts = await db.InventoryDocumentLines.AsNoTracking().Where(x =>
            x.ItemId == itemId && x.CustomerId == delivery.CustomerId && x.InventoryLotId.HasValue &&
            x.InventoryDocument.Status == InventoryDocumentStatus.Posted &&
            x.InventoryDocument.DocumentType == InventoryDocumentType.ProductionReceipt &&
            x.InventoryDocument.QualityInspectionId.HasValue &&
            x.InventoryDocument.ProductionOrder != null &&
            x.InventoryDocument.ProductionOrder.SalesOrderId == delivery.SalesOrderId)
            .GroupBy(x => x.InventoryLotId!.Value)
            .Select(g => new { LotId = g.Key, Quantity = g.Sum(x => x.Quantity) }).ToListAsync();
        var lotIds = receipts.Select(x => x.LotId).ToArray();
        var other = await db.Set<SalesDeliveryAllocation>().AsNoTracking()
            .Where(x => lotIds.Contains(x.InventoryLotId) &&
                x.SalesDeliveryLine.SalesDeliveryId != delivery.Id &&
                x.SalesDeliveryLine.SalesDelivery.CustomerId == delivery.CustomerId &&
                x.SalesDeliveryLine.SalesDelivery.Status != SalesDeliveryStatus.Cancelled &&
                db.SalesInvoices.Any(i => i.SalesDeliveryId == x.SalesDeliveryLine.SalesDeliveryId &&
                    i.Status == SalesInvoiceStatus.Issued))
            .Select(x => new { x.InventoryLotId, x.Quantity,
                x.SalesDeliveryLine.SalesDelivery.Status, x.SalesDeliveryLine.SalesDelivery.FromLocationId })
            .ToListAsync();
        var stock = await db.InventoryBalances.UsableStock(DateTime.Today).AsNoTracking()
            .Where(x => x.ItemId == itemId && x.CustomerId == delivery.CustomerId &&
                x.InventoryLocationId == delivery.FromLocationId && x.InventoryLotId.HasValue &&
                lotIds.Contains(x.InventoryLotId.Value))
            .GroupBy(x => x.InventoryLotId!.Value)
            .Select(g => new { LotId = g.Key, Quantity = g.Sum(x => x.OnHandQuantity - x.ReservedQuantity) })
            .ToListAsync();
        var available = receipts.ToDictionary(x => x.LotId, x => Math.Max(0m, Math.Min(
            x.Quantity - other.Where(a => a.InventoryLotId == x.LotId).Sum(a => a.Quantity),
            stock.Where(s => s.LotId == x.LotId).Sum(s => s.Quantity) -
                other.Where(a => a.InventoryLotId == x.LotId && a.Status == SalesDeliveryStatus.Draft &&
                    a.FromLocationId == delivery.FromLocationId).Sum(a => a.Quantity))));
        foreach (var line in lines.OrderBy(x => x.Id))
        {
            if (!dispatch)
            {
                if (line.Allocations.Count != 0)
                    throw new InvalidOperationException("Unexpected pre-existing batch allocation. Reconcile this draft.");
                var remaining = line.Quantity;
                foreach (var lotId in available.Keys.OrderBy(x => x).ToArray())
                {
                    var quantity = Math.Min(remaining, available[lotId]);
                    if (quantity <= 0) continue;
                    line.Allocations.Add(new SalesDeliveryAllocation { InventoryLotId = lotId, Quantity = quantity });
                    available[lotId] -= quantity;
                    remaining -= quantity;
                    if (remaining == 0) break;
                }
                if (remaining != 0)
                    throw new InvalidOperationException("Insufficient uncommitted customer-owned QC batch stock for this order.");
            }
            else
            {
                if (line.Allocations.Count == 0 || line.Allocations.Sum(x => x.Quantity) != line.Quantity ||
                    line.Allocations.Any(x => x.Quantity <= 0 || decimal.Round(x.Quantity, 3) != x.Quantity))
                    throw new InvalidOperationException("Shipment must match its invoiced batch allocation.");
                foreach (var allocation in line.Allocations)
                {
                    if (!available.TryGetValue(allocation.InventoryLotId, out var balance) || balance < allocation.Quantity)
                        throw new InvalidOperationException("Allocated customer batch is unavailable. Reconcile stock before dispatch.");
                    available[allocation.InventoryLotId] -= allocation.Quantity;
                }
            }
        }
    }
}
