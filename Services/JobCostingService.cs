using System.Security.Claims;
using HamiChap_MES_ERP.Data;
using HamiChap_MES_ERP.Models.Inventory;
using HamiChap_MES_ERP.Models.Production;
using HamiChap_MES_ERP.Models.Sales;
using HamiChap_MES_ERP.Models.Sales.Enums;
using Microsoft.EntityFrameworkCore;

namespace HamiChap_MES_ERP.Services;

public sealed class JobCostingService(IDbContextFactory<ApplicationDbContext> factory, PermissionService permissions)
{
    public const string ViewPermission = "Finance.JobCosts.View";
    public const string RecordPermission = "Finance.JobCosts.Record";
    public sealed record OrderChoice(long Id, string Number, string Customer);
    public sealed record CustomerUsage(string ProductionOrder, string Item, string Lot, string Unit, decimal Quantity);
    public sealed record CostRow(string Kind, long SourceId, string ProductionOrder, string Description,
        string Unit, decimal? FixedQuantity, JobCostRevision? Latest, IReadOnlyList<JobCostRevision> History)
    {
        public bool Current(string? currency) => Latest != null && Latest.Currency == currency &&
            (!FixedQuantity.HasValue || FixedQuantity.Value == Latest.Quantity);
    }
    public sealed record Report(long OrderId, string Number, string Customer, string? Currency,
        decimal? AgreedNet, decimal? InvoicedNet, decimal? PaidNet, IReadOnlyList<CostRow> Rows,
        IReadOnlyList<CustomerUsage> CustomerMaterials, IReadOnlyList<string> Warnings, bool CanRecord)
    {
        public decimal RecordedDirectCost => Rows.Where(x => x.Current(Currency)).Sum(x => x.Latest!.Amount);
        public int MissingCosts => Rows.Count(x => !x.Current(Currency));
        public decimal? DirectContribution => Warnings.Count == 0 && MissingCosts == 0 && InvoicedNet.HasValue
            ? InvoicedNet.Value - RecordedDirectCost : null;
    }

    public async Task<List<OrderChoice>> FindOrdersAsync(string search, ClaimsPrincipal user)
    {
        await RequireViewAsync(user);
        search = (search ?? "").Trim();
        await using var db = await factory.CreateDbContextAsync();
        return await db.SalesOrders.AsNoTracking()
            .Where(x => search == "" || x.OrderNumber.Contains(search) || x.Customer.Name.Contains(search))
            .OrderByDescending(x => x.Id).Take(100)
            .Select(x => new OrderChoice(x.Id, x.OrderNumber, x.Customer.Name)).ToListAsync();
    }

    private async Task RequireViewAsync(ClaimsPrincipal user)
    {
        if (!await permissions.HasPermissionAsync(user, ViewPermission))
            throw new UnauthorizedAccessException("Job costing view permission required.");
    }

    public async Task<Report> ReadAsync(long orderId, ClaimsPrincipal user)
    {
        await RequireViewAsync(user);
        var canRecord = await permissions.HasPermissionAsync(user, RecordPermission);
        await using var db = await factory.CreateDbContextAsync();
        return await BuildAsync(db, orderId, canRecord);
    }

    public async Task SaveAsync(long orderId, string kind, long sourceId, long? expectedRevisionId,
        decimal quantity, decimal rate, string reference, ClaimsPrincipal user)
    {
        await RequireViewAsync(user);
        if (!await permissions.HasPermissionAsync(user, RecordPermission))
            throw new UnauthorizedAccessException("Job costing record permission required.");
        var employee = user.FindFirstValue(ClaimTypes.NameIdentifier) ?? throw new UnauthorizedAccessException();
        reference = (reference ?? "").Trim();
        if (reference.Length is < 1 or > 500 || quantity < 0 || rate < 0 ||
            quantity > 1000000000m || rate > 1000000000000m ||
            decimal.Round(quantity, 4) != quantity || decimal.Round(rate, 4) != rate)
            throw new InvalidOperationException("Enter a documented non-negative quantity and rate (up to four decimals) and source reference.");
        await using var db = await factory.CreateDbContextAsync();
        await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
        if (!await db.Users.AnyAsync(x => x.Id == employee && x.IsActive)) throw new UnauthorizedAccessException();
        var report = await BuildAsync(db, orderId, true);
        if (!report.CanRecord || !ValidCurrency(report.Currency))
            throw new InvalidOperationException("Order is not open for documented costing or has no valid agreed currency.");
        var row = report.Rows.SingleOrDefault(x => x.Kind == kind && x.SourceId == sourceId)
            ?? throw new InvalidOperationException("Cost source is not an eligible posted consumption or operation for this order.");
        if (row.Latest?.Id != expectedRevisionId)
            throw new InvalidOperationException("A newer cost revision exists. Reload before editing.");
        if (row.FixedQuantity.HasValue && row.FixedQuantity.Value != quantity)
            throw new InvalidOperationException("Quantity must match the recorded source.");
        // Explicit zero with a documented reference is allowed (e.g., included labor).
        var amount = InvoiceVat.Round(quantity * rate, report.Currency);
        if (amount >= 10000000000000000m)
            throw new InvalidOperationException("Cost exceeds supported monetary precision.");
        db.JobCostRevisions.Add(new JobCostRevision
        {
            SalesOrderId = orderId, Kind = kind, SourceId = sourceId,
            Revision = (row.Latest?.Revision ?? 0) + 1,
            Quantity = quantity, UnitRate = rate, Amount = amount, Currency = report.Currency!,
            Reference = reference, RecordedByUserId = employee, RecordedAtUtc = DateTime.UtcNow
        });
        await db.SaveChangesAsync();
        await tx.CommitAsync();
    }

    private static bool ValidCurrency(string? value) => value is { Length: 3 } && value.All(c => c is >= 'A' and <= 'Z');

    private static async Task<Report> BuildAsync(ApplicationDbContext db, long orderId, bool canRecord)
    {
        var order = await db.SalesOrders.AsNoTracking().Include(x => x.Customer)
            .Include(x => x.Lines).Include(x => x.Quotation).ThenInclude(x => x.Lines)
            .SingleOrDefaultAsync(x => x.Id == orderId) ?? throw new InvalidOperationException("Sales order not found.");
        var currency = order.Quotation.CurrencyCode;
        var warnings = new List<string>();
        var validCurrency = ValidCurrency(currency);
        var accepted = order.Quotation.Status == QuotationStatus.Accepted;
        if (!validCurrency || !accepted) warnings.Add("Accepted quotation currency or status is missing.");
        if (order.Status == SalesOrderStatus.Cancelled) warnings.Add("Order is cancelled.");
        var invoiceRows = await db.SalesInvoices.AsNoTracking().Include(x => x.Lines)
            .Where(x => x.SalesOrderId == orderId && x.Status == SalesInvoiceStatus.Issued).ToListAsync();
        bool validInvoices = validCurrency && invoiceRows.All(x => x.CurrencyCode == currency &&
            x.CustomerId == order.CustomerId && x.QuotationId == order.QuotationId &&
            x.Lines.Count > 0 && x.Lines.Sum(l => l.LineTotal) == x.Subtotal);
        if (!validInvoices) warnings.Add("Invoice currency, customer, or totals do not match the order.");
        decimal? agreed = accepted && validCurrency ? InvoiceVat.Subtotal(order.Quotation) : null;
        decimal? billed = validInvoices ? invoiceRows.Sum(x => x.Subtotal) : null;
        decimal? paid = validInvoices ? invoiceRows.Where(x => x.PaidAtUtc.HasValue && !string.IsNullOrWhiteSpace(x.PaidByUserId)).Sum(x => x.Subtotal) : null;
        var allInvoiceLines = invoiceRows.SelectMany(x => x.Lines).ToList();
        if (order.Quotation.Lines.Count == 0 || order.Quotation.Lines.Any(l =>
            allInvoiceLines.Where(i => i.QuotationLineId == l.Id).Sum(i => i.Quantity) != l.Quantity) || billed != agreed)
            warnings.Add("Not all agreed service quantities and net amounts have been invoiced.");
        if (order.Lines.Count == 0 || order.Lines.Any(x => x.DeliveredQuantity != x.Quantity))
            warnings.Add("Physical delivery is incomplete.");
        var orders = await db.ProductionOrders.AsNoTracking().Where(x => x.SalesOrderId == orderId).ToListAsync();
        var ids = orders.Select(x => x.Id).ToArray();
        var numbers = orders.ToDictionary(x => x.Id, x => x.OrderNumber);
        var activeIds = orders.Where(x => x.Status != ProductionOrderStatus.Cancelled).Select(x => x.Id).ToArray();
        if (activeIds.Length == 0) warnings.Add("No active production order.");
        var ops = await db.ProductionOperations.AsNoTracking().Where(x => ids.Contains(x.ProductionOrderId)).ToListAsync();
        if (activeIds.Any(id => !ops.Any(x => x.ProductionOrderId == id && x.Status != ProductionOperationStatus.Cancelled)) ||
            ops.Any(x => x.Status != ProductionOperationStatus.Completed && x.Status != ProductionOperationStatus.Cancelled))
            warnings.Add("Production operations are incomplete.");
        var posted = await db.InventoryDocumentLines.AsNoTracking()
            .Include(x => x.InventoryDocument).Include(x => x.Item).Include(x => x.Unit).Include(x => x.InventoryLot)
            .Where(x => x.InventoryDocument.ProductionOrderId.HasValue &&
                ids.Contains(x.InventoryDocument.ProductionOrderId.Value) &&
                x.InventoryDocument.Status == InventoryDocumentStatus.Posted &&
                (x.InventoryDocument.DocumentType == InventoryDocumentType.ProductionIssue ||
                 x.InventoryDocument.DocumentType == InventoryDocumentType.ProductionConsumption ||
                 x.InventoryDocument.DocumentType == InventoryDocumentType.ProductionReceipt)).ToListAsync();
        var issues = posted.Where(x => x.InventoryDocument.DocumentType == InventoryDocumentType.ProductionIssue).ToList();
        var consumption = posted.Where(x => x.InventoryDocument.DocumentType == InventoryDocumentType.ProductionConsumption).ToList();
        if (issues.Any(x => x.Quantity != x.ActualConsumedQuantity + x.ReturnedQuantity) ||
            await db.ProductionMaterialRequests.AnyAsync(x => ids.Contains(x.ProductionOrderId) && x.Status == "Requested"))
            warnings.Add("Material issues or requests are unsettled.");
        // Reconcile by job/item/owner/lot/unit, not legacy issue-linked consumption rows.
        var issuedUsed = issues.GroupBy(x => (x.InventoryDocument.ProductionOrderId, x.ItemId, x.CustomerId, x.InventoryLotId, x.UnitId))
            .ToDictionary(g => g.Key, g => g.Sum(x => x.ActualConsumedQuantity));
        var actualUsed = consumption.GroupBy(x => (x.InventoryDocument.ProductionOrderId, x.ItemId, x.CustomerId, x.InventoryLotId, x.UnitId))
            .ToDictionary(g => g.Key, g => g.Sum(x => x.Quantity));
        if (issuedUsed.Keys.Union(actualUsed.Keys).Any(k => issuedUsed.GetValueOrDefault(k) != actualUsed.GetValueOrDefault(k)) ||
            posted.Any(x => x.FromCustomerId.HasValue || x.ToCustomerId.HasValue) ||
            consumption.Any(x => x.CustomerId.HasValue && x.CustomerId != order.CustomerId))
            warnings.Add("Legacy or inconsistent material usage needs reconciliation before contribution is shown.");
        if (activeIds.Any(id => !posted.Any(x => x.InventoryDocument.ProductionOrderId == id &&
            x.InventoryDocument.DocumentType == InventoryDocumentType.ProductionReceipt &&
            x.InventoryDocument.QualityInspectionId.HasValue)))
            warnings.Add("Final accepted QC output is missing.");

        var history = await db.JobCostRevisions.AsNoTracking().Where(x => x.SalesOrderId == orderId).ToListAsync();
        var bySource = history.ToLookup(x => (x.Kind, x.SourceId));
        var rows = new List<CostRow>();
        void Add(string kind, long id, long productionId, string label, string unit, decimal? fixedQty)
        {
            var revisions = bySource[(kind, id)].OrderByDescending(x => x.Revision).ToList();
            rows.Add(new CostRow(kind, id, numbers[productionId], label, unit, fixedQty, revisions.FirstOrDefault(), revisions));
        }
        foreach (var line in consumption.Where(x => !x.CustomerId.HasValue && !x.FromCustomerId.HasValue && !x.ToCustomerId.HasValue))
            Add("Material", line.Id, line.InventoryDocument.ProductionOrderId!.Value,
                line.Item.Name + " · " + (line.InventoryLot?.LotNumber ?? "—") + " · " + line.InventoryDocument.DocumentNumber,
                line.Unit.Symbol, line.Quantity);
        var opIds = ops.Select(x => x.Id).ToArray();
        var events = await db.ProductionOperationEvents.AsNoTracking().Where(x => opIds.Contains(x.ProductionOperationId)).ToListAsync();
        var eventGroups = events.ToLookup(x => x.ProductionOperationId);
        foreach (var op in ops.Where(x => x.Status == ProductionOperationStatus.Completed ||
            x.Status == ProductionOperationStatus.Cancelled && eventGroups[x.Id].Any(e => e.EventType == "Started")))
        {
            if (op.IsOutsourced)
                Add("Outsource", op.Id, op.ProductionOrderId, op.Name, "charge", 1m);
            else
            {
                var hours = RecordedHours(eventGroups[op.Id]);
                Add("Machine", op.Id, op.ProductionOrderId, op.Name, "hours", hours);
                Add("Labor", op.Id, op.ProductionOrderId, op.Name, "person-hours", null);
            }
        }
        if (ops.Any(x => x.Status == ProductionOperationStatus.Cancelled) || orders.Any(x => x.Status == ProductionOrderStatus.Cancelled))
            warnings.Add("Cancelled production stages/orders may have unrecorded costs; review before closure.");
        if (history.Any(x => !rows.Any(r => r.Kind == x.Kind && r.SourceId == x.SourceId)))
            warnings.Add("Cost history has a source no longer eligible; reconcile before closure.");
        var customer = consumption.Where(x => x.CustomerId == order.CustomerId && !x.FromCustomerId.HasValue && !x.ToCustomerId.HasValue)
            .Select(x => new CustomerUsage(numbers[x.InventoryDocument.ProductionOrderId!.Value], x.Item.Name,
                x.InventoryLot?.LotNumber ?? "—", x.Unit.Symbol, x.Quantity)).ToList();
        return new Report(orderId, order.OrderNumber, order.Customer.Name, currency, agreed, billed, paid, rows, customer,
            warnings, canRecord && accepted && validCurrency && order.Status != SalesOrderStatus.Cancelled);
    }

    // Closed, paired active intervals only; never use elapsed wall-clock time or planned hours.
    public static decimal? RecordedHours(IEnumerable<ProductionOperationEvent> source)
    {
        DateTime? start = null;
        long ticks = 0;
        bool finished = false, started = false;
        foreach (var e in source.OrderBy(x => x.OccurredAtUtc).ThenBy(x => x.Id))
        {
            if (e.EventType is "Started" or "Resumed")
            {
                if (start.HasValue || finished || (e.EventType == "Started" && started) || (e.EventType == "Resumed" && !started)) return null;
                start = e.OccurredAtUtc; started = true;
            }
            else if (e.EventType is "Paused" or "Finished")
            {
                if (!start.HasValue || e.OccurredAtUtc < start.Value || finished) return null;
                ticks += (e.OccurredAtUtc - start.Value).Ticks;
                start = null;
                finished = e.EventType == "Finished";
            }
        }
        return started && finished && !start.HasValue ? decimal.Round((decimal)ticks / TimeSpan.TicksPerHour, 4) : null;
    }
}
