using System.Security.Claims;
using HamiChap_MES_ERP.Data;
using HamiChap_MES_ERP.Models.Inventory;
using HamiChap_MES_ERP.Models.Production;
using HamiChap_MES_ERP.Models.Production.Quality;
using HamiChap_MES_ERP.Models.Shared;
using Microsoft.EntityFrameworkCore;

namespace HamiChap_MES_ERP.Services;

public sealed class ProductionQualityPostingService(
    IDbContextFactory<ApplicationDbContext> factory, PermissionService permissions)
{
    public const string PostPermission = "Production.Quality.Post";

    public async Task PostQualityResultAsync(
        long inspectionId, int productionLocationId, int finishedGoodsLocationId,
        int wasteLocationId, int reworkLocationId, ClaimsPrincipal user)
    {
        var userId = user.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(userId) || !await permissions.HasPermissionAsync(user, PostPermission))
            throw new UnauthorizedAccessException("Quality inventory posting permission is required.");

        await using var db = await factory.CreateDbContextAsync();
        await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);

        // Serialize all posting attempts for this inspection until stock and documents commit.
        var inspection = await db.QualityInspections
            .FromSqlInterpolated($"""
                SELECT * FROM [QualityInspections] WITH (UPDLOCK, HOLDLOCK)
                WHERE [Id] = {inspectionId}
                """)
            .SingleOrDefaultAsync() ?? throw new InvalidOperationException("Quality inspection not found.");

        if (await db.InventoryDocuments.AnyAsync(d =>
            d.QualityInspectionId == inspectionId && d.Status == InventoryDocumentStatus.Posted))
            return;

        ValidateInspectionForPosting(inspection);
        var order = await db.ProductionOrders.Include(x => x.SalesOrder).ThenInclude(x => x.Lines).Include(x => x.Lines)
            .SingleAsync(x => x.Id == inspection.ProductionOrderId);
        if (order.Status == ProductionOrderStatus.Cancelled)
            throw new InvalidOperationException("Cancelled orders cannot post quality results.");
        var item = await db.Items.SingleAsync(x => x.Id == inspection.ItemId && x.IsActive);
        var unitId = item.UnitId;
        var issues = await db.InventoryDocumentLines.Include(x => x.InventoryDocument)
            .Where(x => x.InventoryDocument.ProductionOrderId == order.Id &&
                x.InventoryDocument.Status == InventoryDocumentStatus.Posted &&
                x.InventoryDocument.DocumentType == InventoryDocumentType.ProductionIssue).ToListAsync();
        var customerIssues = issues.Where(x => x.CustomerId.HasValue).ToList();
        var commercialLines = await db.SalesOrderLines.AsNoTracking()
            .Where(x => x.SalesOrderId == order.SalesOrderId && x.ItemId == item.Id).ToListAsync();
        var customerProcessing = customerIssues.Count > 0 || commercialLines.Any(x => x.BillableServiceId.HasValue);
        string? batch = null;
        if (customerProcessing)
        {
            var customerId = order.SalesOrder.CustomerId;
            var expectedLocation = await db.InventoryLocations.SingleOrDefaultAsync(x =>
                x.Code == JobWorkLocation.Code(order.Id) && x.IsActive && x.Type == InventoryLocationType.Production);
            if (expectedLocation == null || expectedLocation.Id != productionLocationId ||
                issues.Any(x => x.InventoryDocument.ToLocationId != expectedLocation.Id))
                throw new InvalidOperationException("Customer processing requires the order's own production location. Reconcile legacy shared-floor issues first.");
            if (customerIssues.Any(x => x.CustomerId != customerId || x.FromCustomerId.HasValue || x.ToCustomerId.HasValue) ||
                !issues.Any(x => x.ActualConsumedQuantity > 0))
                throw new InvalidOperationException("Confirmed material consumption with valid job ownership is required.");
            if (issues.Any(x => x.ActualConsumedQuantity < 0 || x.ReturnedQuantity < 0 ||
                x.ActualConsumedQuantity + x.ReturnedQuantity != x.Quantity))
                throw new InvalidOperationException("Settle every material issue before posting final customer output.");
            if (await db.ProductionMaterialRequests.AnyAsync(x => x.ProductionOrderId == order.Id && x.Status == "Requested"))
                throw new InvalidOperationException("Open material requests must be resolved before final QC.");
            if (!await db.ProductionOperations.AnyAsync(x => x.ProductionOrderId == order.Id) ||
                await db.ProductionOperations.AnyAsync(x => x.ProductionOrderId == order.Id && x.Status != ProductionOperationStatus.Completed))
                throw new InvalidOperationException("Finish all production operations before final QC.");

            // First supported case: one finished item, one final measured output.
            // Do not recreate already recorded production or rework quantities.
            if (order.Lines.Count != 1 || order.Lines.Single().ItemId != item.Id || !item.IsFinishedProduct ||
                order.Lines.Single().UnitId != unitId || inspection.AcceptedQuantity > order.Lines.Single().PlannedQuantity)
                throw new InvalidOperationException("Customer output must match the single planned finished item and its quantity.");
            if (inspection.ReworkQuantity > 0)
                throw new InvalidOperationException("Customer rework requires a separate reinspection workflow; final receipt cannot be posted yet.");
            if (await db.InventoryDocuments.AnyAsync(x => x.ProductionOrderId == order.Id &&
                    x.Status == InventoryDocumentStatus.Posted && x.QualityInspectionId.HasValue) ||
                await db.ProductionOutputs.AnyAsync(x => x.ProductionOrderId == order.Id) ||
                order.Lines.Single().ProducedQuantity != 0)
                throw new InvalidOperationException("Output has already been recorded for this job. Do not create it again.");
            if (await db.InventoryBalances.AnyAsync(x => x.InventoryLocationId == expectedLocation.Id &&
                (x.OnHandQuantity != 0 || x.ReservedQuantity != 0)))
                throw new InvalidOperationException("Reconcile the job production location before creating finished goods.");
            if (!item.RequiresLotTracking)
            {
                // Never reinterpret historical untracked stock as a new batch.
                if (await db.InventoryTransactions.AnyAsync(x => x.ItemId == item.Id) ||
                    await db.InventoryBalances.AnyAsync(x => x.ItemId == item.Id &&
                        (x.OnHandQuantity != 0 || x.ReservedQuantity != 0)))
                    throw new InvalidOperationException("This finished item has legacy untracked stock/history. Configure a separate lot-tracked item before processing.");
                item.RequiresLotTracking = true;
                await db.SaveChangesAsync();
            }
            batch = $"FG-PO-{order.Id}-QC-{inspection.Id}";
            if (await db.InventoryLots.AnyAsync(x => x.ItemId == item.Id &&
                (x.LotNumber == batch || x.LotNumber == batch + "-REJECT")))
                throw new InvalidOperationException("The output batch already exists. Reconcile it before posting.");
        }
        var numbering = new NumberSeriesService(db);
        var posting = new InventoryPostingService(db);

        var movements = new[]
        {
            (inspection.AcceptedQuantity, finishedGoodsLocationId, InventoryDocumentType.ProductionReceipt,
                NumberSeriesType.ProductionReceipt, "Accepted by Quality Control"),
            (inspection.RejectedQuantity, wasteLocationId, InventoryDocumentType.ProductionScrap,
                NumberSeriesType.ProductionScrap, "Rejected by Quality Control"),
            (inspection.ReworkQuantity, reworkLocationId, InventoryDocumentType.MaterialTransfer,
                NumberSeriesType.MaterialTransfer, "Sent to rework by Quality Control")
        };
        foreach (var (quantity, destination, type, series, notes) in movements)
        {
            if (quantity == 0)
                continue;

            var document = new InventoryDocument
            {
                DocumentNumber = await numbering.GetNextNumberAsync(series, useTransaction: false),
                DocumentType = type,
                DocumentDate = inspection.InspectionDate,
                FromLocationId = productionLocationId,
                ToLocationId = destination,
                ProductionOrderId = inspection.ProductionOrderId,
                QualityInspectionId = inspection.Id,
                UserId = userId,
                Notes = $"QC inspection {inspection.Id}: {notes}",
                Lines = [new InventoryDocumentLine
                {
                    ItemId = inspection.ItemId, Quantity = quantity, UnitId = unitId, Notes = notes,
                    CustomerId = customerProcessing ? order.SalesOrder.CustomerId : null,
                    LotNumber = customerProcessing ? batch + (type == InventoryDocumentType.ProductionScrap ? "-REJECT" : "") : null
                }]
            };
            db.InventoryDocuments.Add(document);
            await db.SaveChangesAsync();
            await posting.PostAsync(document.Id, userId, useTransaction: false, allowCustomerProcessingOutput: customerProcessing);
        }
        if (customerProcessing)
        {
            var salesLine = order.SalesOrder.Lines.SingleOrDefault(x => x.ItemId == item.Id && x.UnitId == unitId)
                ?? throw new InvalidOperationException("Customer output must match a single sales order line.");
            if (salesLine.ProducedQuantity + inspection.AcceptedQuantity > salesLine.Quantity)
                throw new InvalidOperationException("Accepted output exceeds remaining sales order quantity.");
            salesLine.ProducedQuantity += inspection.AcceptedQuantity;
            order.Lines.Single().ProducedQuantity = inspection.AcceptedQuantity;
            db.ProductionOutputs.Add(new ProductionOutput
            {
                ProductionOrderId = order.Id, ItemId = item.Id,
                Quantity = inspection.AcceptedQuantity, WasteQuantity = inspection.RejectedQuantity,
                ProductionDate = inspection.InspectionDate, UserId = userId
            });
            order.Status = ProductionOrderStatus.QualityControl;
            await db.SaveChangesAsync();
        }
        await transaction.CommitAsync();
    }

    private static void ValidateInspectionForPosting(QualityInspection inspection)
    {
        if (inspection.Status is not (QualityInspectionStatus.Passed or QualityInspectionStatus.PartiallyPassed or QualityInspectionStatus.Failed))
            throw new InvalidOperationException("The quality inspection has not been completed.");

        if (inspection.InspectedQuantity <= 0 ||
            decimal.Round(inspection.InspectedQuantity, 3) != inspection.InspectedQuantity ||
            decimal.Round(inspection.AcceptedQuantity, 3) != inspection.AcceptedQuantity ||
            decimal.Round(inspection.RejectedQuantity, 3) != inspection.RejectedQuantity ||
            decimal.Round(inspection.ReworkQuantity, 3) != inspection.ReworkQuantity || inspection.AcceptedQuantity < 0 ||
            inspection.RejectedQuantity < 0 || inspection.ReworkQuantity < 0 ||
            inspection.AcceptedQuantity + inspection.RejectedQuantity + inspection.ReworkQuantity != inspection.InspectedQuantity)
            throw new InvalidOperationException("Accepted, rejected and rework quantities must equal the inspected quantity.");
    }
}
