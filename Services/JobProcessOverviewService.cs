using System.Text.Json;
using HamiChap_MES_ERP.Data;
using HamiChap_MES_ERP.Models.Production;
using HamiChap_MES_ERP.Models.Sales.Enums;
using Microsoft.EntityFrameworkCore;

namespace HamiChap_MES_ERP.Services;

/// <summary>
/// Read-only, job-first production overview. Inferred routing is deliberately
/// distinguished from verified operation progress: ProductionOperation rows
/// belong to a production ORDER and currently have no SalesRequestId.
/// </summary>
public static class JobProcessOverviewService
{
    public enum StageState
    {
        NotScheduled,
        Untracked,
        Pending,
        Ready,
        Running,
        Completed,
        Cancelled
    }

    public sealed record ProcessStage(
        int Sequence,
        string Name,
        StageState State,
        string? Machine,
        DateTime? PlannedStart,
        DateTime? PlannedEnd,
        bool NeedsReview);

    public sealed class JobRow
    {
        public long RequestId { get; init; }
        public string RequestNumber { get; init; } = "";
        public string Title { get; init; } = "";
        public string Customer { get; init; } = "";
        public SalesJobType JobType { get; init; }
        public SalesRequestStatus RequestStatus { get; init; }
        public DateTime RequestDate { get; init; }
        public DateTime? RequestedDeliveryDate { get; init; }
        public string RequestNotes { get; init; } = "";
        public string RequestItems { get; init; } = "";
        public decimal? Quantity { get; init; }
        public long? QuotationId { get; init; }
        public string? QuotationNumber { get; init; }
        public long? SalesOrderId { get; init; }
        public string? SalesOrderNumber { get; init; }
        public long? ProductionOrderId { get; init; }
        public string? ProductionOrderNumber { get; init; }
        public ProductionOrderStatus? ProductionStatus { get; init; }
        public DateTime? PlannedStart { get; init; }
        public DateTime? PlannedEnd { get; init; }
        public DateTime? ActualStart { get; init; }
        public DateTime? ActualEnd { get; init; }
        public string ProductionNotes { get; init; } = "";
        // Every saved specification field is retained as a compact table column,
        // including type-specific and future fields that are not in the card view.
        public IReadOnlyDictionary<string, JsonElement> SpecificationValues { get; init; }
            = new Dictionary<string, JsonElement>();
        public IReadOnlyList<ProcessStage> Stages { get; init; } = Array.Empty<ProcessStage>();
        public bool SharedProductionRoute { get; init; }
        public bool InvalidSpecifications { get; init; }
        public bool UsingRecordedOperations { get; init; }
        /// <summary>Verified stage completion percentage, or null if operations
        /// cannot be attributed safely to this individual job.</summary>
        public int? JobProgressPercent { get; init; }
        /// <summary>Production-order-wide progress (never presented as per-job).</summary>
        public int? SharedOrderProgressPercent { get; init; }
        /// <summary>Actual produced quantity for this job, only when the
        /// quotation line is traceable and its product is unique in the order.</summary>
        public decimal? ProducedQuantity { get; init; }
        public decimal? OrderedQuantity { get; init; }
        public int? QuantityProgressPercent { get; init; }
        public bool IsProductionComplete => ProductionStatus == ProductionOrderStatus.Completed ||
            (UsingRecordedOperations && JobProgressPercent == 100);
        public bool IsProductionActive => ProductionStatus is ProductionOrderStatus.InProduction or
            ProductionOrderStatus.ReadyToStart or ProductionOrderStatus.QualityControl;
        public bool IsPastDue(DateTime today) => RequestedDeliveryDate is DateTime dueDate &&
            dueDate.Date < today.Date && RequestStatus != SalesRequestStatus.Cancelled &&
            ProductionStatus != ProductionOrderStatus.Cancelled && !IsProductionComplete;
        public int CompletedStages => Stages.Count(x => x.State == StageState.Completed);
        public int ActiveStages => Stages.Count(x => x.State != StageState.Cancelled);
        public string EditUrl => $"/sales/requests/{(JobType == SalesJobType.Roll ? "roll" : "sheet")}/edit/{RequestId}";
        public string ProofUrl => $"/sales/requests/proof/{RequestId}";
    }

    public static async Task<IReadOnlyList<JobRow>> LoadAsync(
        IDbContextFactory<ApplicationDbContext> dbFactory,
        string? search = null,
        SalesJobType? jobType = null,
        long? requestId = null,
        CancellationToken cancellationToken = default,
        DateTime? requestFrom = null,
        DateTime? requestTo = null,
        DateTime? deliveryFrom = null,
        DateTime? deliveryTo = null)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);

        var query = db.SalesRequests.AsNoTracking()
            .Include(r => r.Customer)
            .Include(r => r.Lines).ThenInclude(line => line.Item)
            .Include(r => r.Lines).ThenInclude(line => line.Unit)
            .AsQueryable();
        if (requestId.HasValue)
        {
            query = query.Where(r => r.Id == requestId.Value);
        }
        else
        {
            if (jobType.HasValue)
                query = query.Where(r => r.JobType == jobType.Value);
            if (!string.IsNullOrWhiteSpace(search))
            {
                var term = search.Trim();
                var matchingOrderQuotes = db.SalesOrders.Where(order => order.OrderNumber.Contains(term) ||
                    db.ProductionOrders.Any(production => production.SalesOrderId == order.Id &&
                        production.OrderNumber.Contains(term))).Select(order => order.QuotationId);
                var matchingQuotes = db.Quotations.Where(quote => quote.QuotationNumber.Contains(term) ||
                    matchingOrderQuotes.Contains(quote.Id));
                query = query.Where(r =>
                    r.RequestNumber.Contains(term) ||
                    r.Customer.Name.Contains(term) ||
                    r.JobSpecificationJson.Contains(term) ||
                    matchingQuotes.Any(quote => quote.SalesRequestId == r.Id ||
                        quote.Lines.Any(line => line.SourceRequestId == r.Id)));
            }
        }

        // Apply date filters before the recent-results limit. Both endpoints
        // include their entire calendar day, and missing delivery dates are
        // excluded only when the employee filters by delivery date.
        if (requestFrom is DateTime rf)
        {
            var from = rf.Date;
            query = query.Where(r => r.RequestDate >= from);
        }
        if (requestTo is DateTime rt && rt.Date < DateTime.MaxValue.Date)
        {
            var until = rt.Date.AddDays(1);
            query = query.Where(r => r.RequestDate < until);
        }
        if (deliveryFrom is DateTime df)
        {
            var from = df.Date;
            query = query.Where(r => r.RequestedDeliveryDate.HasValue && r.RequestedDeliveryDate.Value >= from);
        }
        if (deliveryTo is DateTime dt)
        {
            if (dt.Date < DateTime.MaxValue.Date)
            {
                var until = dt.Date.AddDays(1);
                query = query.Where(r => r.RequestedDeliveryDate.HasValue && r.RequestedDeliveryDate.Value < until);
            }
            else
                query = query.Where(r => r.RequestedDeliveryDate.HasValue);
        }

        // Limit initial display and search results; searches run in SQL so an
        // older job remains discoverable by number, customer or title.
        var requests = await query
            .OrderByDescending(r => r.RequestDate).ThenByDescending(r => r.Id)
            .Take(requestId.HasValue ? 1 : 150).ToListAsync(cancellationToken);
        if (requests.Count == 0)
            return Array.Empty<JobRow>();

        var requestIds = requests.Select(r => r.Id).ToArray();
        var referenced = await db.QuotationLines.AsNoTracking()
            .Where(l => l.SourceRequestId.HasValue &&
                        requestIds.Contains(l.SourceRequestId.Value))
            .Select(l => new { l.QuotationId, l.SourceRequestId })
            .ToListAsync(cancellationToken);
        var linkedQuotationIds = referenced.Select(l => l.QuotationId).Distinct().ToArray();

        var quotations = await db.Quotations.AsNoTracking()
            .Where(q => requestIds.Contains(q.SalesRequestId) ||
                        linkedQuotationIds.Contains(q.Id))
            .ToListAsync(cancellationToken);
        var quotationIds = quotations.Select(q => q.Id).ToArray();

        // Include every source job for a quote when determining whether its
        // production operations can be attributed to a single job.
        var quoteLines = await db.QuotationLines.AsNoTracking()
            .Where(l => quotationIds.Contains(l.QuotationId))
            .Select(l => new { l.Id, l.QuotationId, l.SourceRequestId, l.ItemId })
            .ToListAsync(cancellationToken);
        var sourcesPerQuote = quotations.ToDictionary(
            q => q.Id,
            q => quoteLines
                .Where(l => l.QuotationId == q.Id && l.SourceRequestId.HasValue)
                .Select(l => l.SourceRequestId!.Value)
                .Append(q.SalesRequestId).Distinct().Count());

        var salesOrders = await db.SalesOrders.AsNoTracking()
            .Where(o => quotationIds.Contains(o.QuotationId))
            .ToListAsync(cancellationToken);
        var salesOrderIds = salesOrders.Select(x => x.Id).ToArray();
        var salesOrderLines = await db.SalesOrderLines.AsNoTracking()
            .Where(l => salesOrderIds.Contains(l.SalesOrderId))
            .ToListAsync(cancellationToken);
        var productionOrders = await db.ProductionOrders.AsNoTracking()
            .Where(p => salesOrderIds.Contains(p.SalesOrderId))
            .ToListAsync(cancellationToken);
        var productionOrderIds = productionOrders.Select(p => p.Id).ToArray();

        var operations = await db.ProductionOperations.AsNoTracking()
            .Include(o => o.WorkCenter)
            .Where(o => productionOrderIds.Contains(o.ProductionOrderId))
            .OrderBy(o => o.Sequence).ThenBy(o => o.Id)
            .ToListAsync(cancellationToken);
        var operationIds = operations.Select(o => o.Id).ToArray();
        var schedules = await db.ProductionSchedules.AsNoTracking()
            .Include(s => s.Machine)
            .Where(s => operationIds.Contains(s.ProductionOperationId))
            .ToListAsync(cancellationToken);

        var operationsByOrder = operations.ToLookup(o => o.ProductionOrderId);
        var schedulesByOperation = schedules.ToLookup(s => s.ProductionOperationId);
        var rows = new List<JobRow>(requests.Count);

        foreach (var request in requests)
        {
            var quote = quotations
                .Where(q => q.SalesRequestId == request.Id ||
                            referenced.Any(l => l.QuotationId == q.Id &&
                                                l.SourceRequestId == request.Id))
                .OrderByDescending(q => q.Id)
                .FirstOrDefault();
            var salesOrder = salesOrders.Where(x => x.QuotationId == quote?.Id)
                .OrderByDescending(x => x.Id).FirstOrDefault();
            var productionOrder = productionOrders
                .Where(x => x.SalesOrderId == salesOrder?.Id)
                .OrderBy(x => x.Status == ProductionOrderStatus.Cancelled)
                .ThenByDescending(x => x.CreatedDate)
                .FirstOrDefault();

            var recorded = productionOrder is null
                ? new List<ProductionOperation>()
                : operationsByOrder[productionOrder.Id]
                    .OrderBy(x => x.Sequence).ThenBy(x => x.Id).ToList();

            // An old quotation with several lines lacking source IDs is
            // ambiguous as well; don't assign its operation stages to a job.
            var unlinkedMultiLineQuote = quote is not null &&
                quoteLines.Count(l => l.QuotationId == quote.Id) > 1 &&
                quoteLines.Any(l => l.QuotationId == quote.Id &&
                                    !l.SourceRequestId.HasValue);
            var shared = productionOrder is not null && quote is not null &&
                (sourcesPerQuote.GetValueOrDefault(quote.Id) > 1 ||
                 unlinkedMultiLineQuote);

            // Separately provide per-item quantity progress, but only when
            // every sales line traces back through a quotation line and its
            // ItemId occurs once within this sales order. The legacy production
            // posting service reconciles ItemId, not source job, so duplicates
            // cannot be safely attributed to either job.
            decimal? orderedQuantity = null;
            decimal? producedQuantity = null;
            int? quantityProgress = null;
            if (quote is not null && salesOrder is not null)
            {
                var originatingQuoteLines = quoteLines
                    .Where(l => l.QuotationId == quote.Id &&
                                l.SourceRequestId == request.Id)
                    .Select(l => l.Id).ToHashSet();

                var linesOnQuote = quoteLines.Where(l => l.QuotationId == quote.Id).ToList();
                if (originatingQuoteLines.Count == 0 &&
                    quote.SalesRequestId == request.Id &&
                    linesOnQuote.Count == 1 &&
                    !linesOnQuote[0].SourceRequestId.HasValue)
                    originatingQuoteLines.Add(linesOnQuote[0].Id);

                var linesOnOrder = salesOrderLines
                    .Where(l => l.SalesOrderId == salesOrder.Id).ToList();
                var matching = linesOnOrder.Where(l =>
                    l.QuotationLineId.HasValue &&
                    originatingQuoteLines.Contains(l.QuotationLineId.Value)).ToList();

                if (originatingQuoteLines.Count > 0 &&
                    matching.Count == originatingQuoteLines.Count &&
                    matching.All(l => l.Quantity > 0 &&
                        linesOnOrder.Count(other => other.ItemId == l.ItemId) == 1))
                {
                    orderedQuantity = matching.Sum(l => l.Quantity);
                    producedQuantity = matching.Sum(l => Math.Max(0m, l.ProducedQuantity));
                    quantityProgress = (int)decimal.Round(Math.Min(
                        100m, producedQuantity.Value * 100m / orderedQuantity.Value), 0);
                }
            }

            IReadOnlyList<ProductionJobRouting.SuggestedStage> proposed;
            var invalidSpec = false;
            try
            {
                proposed = ProductionJobRouting.FromJob(
                    request.JobType, request.JobSpecificationJson);
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or
                                       NotSupportedException)
            {
                proposed = Array.Empty<ProductionJobRouting.SuggestedStage>();
                invalidSpec = true;
            }

            var hasVerifiedRoute = recorded.Count > 0 && !shared;
            List<ProcessStage> stages;
            int? jobProgress;

            if (hasVerifiedRoute)
            {
                // Manager-edited production steps override sales suggestions
                // only when there is exactly one originating request.
                stages = recorded.Select(op =>
                {
                    var schedule = schedulesByOperation[op.Id]
                        .Where(x => x.Status != ScheduleStatus.Cancelled)
                        .OrderByDescending(x => x.PlannedStart).FirstOrDefault();
                    return new ProcessStage(
                        op.Sequence,
                        op.Name,
                        FromStatus(op.Status),
                        schedule?.Machine?.Name ?? op.WorkCenter?.Name,
                        op.IsOutsourced ? op.OutsourcedPlannedStart : schedule?.PlannedStart,
                        op.IsOutsourced ? op.OutsourcedPlannedEnd : schedule?.PlannedEnd,
                        op.Name.StartsWith("REVIEW |", StringComparison.OrdinalIgnoreCase));
                }).ToList();
                jobProgress = CalculateProgress(recorded);
            }
            else
            {
                stages = proposed.Select((stage, index) =>
                    new ProcessStage(index + 1, stage.Name,
                        shared ? StageState.Untracked : StageState.NotScheduled,
                        null, null, null,
                        stage.Name.StartsWith("REVIEW |", StringComparison.OrdinalIgnoreCase)))
                    .ToList();
                // 0% means the required stages are known but no job-specific
                // operation completion has been recorded yet.
                jobProgress = shared ? null : 0;
            }

            int? sharedProgress = shared && recorded.Count > 0
                ? CalculateProgress(recorded) : null;

            rows.Add(new JobRow
            {
                RequestId = request.Id,
                RequestNumber = request.RequestNumber,
                Title = ExtractTitle(request.JobSpecificationJson, request.RequestNumber),
                Customer = request.Customer?.Name ?? "",
                JobType = request.JobType,
                RequestStatus = request.Status,
                RequestDate = request.RequestDate,
                RequestedDeliveryDate = request.RequestedDeliveryDate,
                RequestNotes = request.Notes,
                RequestItems = string.Join(" · ", request.Lines.OrderBy(l => l.Id).Select(l =>
                    $"{(string.IsNullOrWhiteSpace(l.Item?.Name) ? l.ItemId.ToString() : l.Item.Name)}" +
                    $" ({l.Item?.Code ?? ""}): {l.Quantity:N0}" +
                    $" {l.Unit?.Symbol ?? ""}" +
                    (string.IsNullOrWhiteSpace(l.Notes) ? "" : $" — {l.Notes}"))),
                Quantity = request.Lines.FirstOrDefault()?.Quantity,
                QuotationId = quote?.Id,
                QuotationNumber = quote?.QuotationNumber,
                SalesOrderId = salesOrder?.Id,
                SalesOrderNumber = salesOrder?.OrderNumber,
                ProductionOrderId = productionOrder?.Id,
                ProductionOrderNumber = productionOrder?.OrderNumber,
                ProductionStatus = productionOrder?.Status,
                PlannedStart = productionOrder?.PlannedStartDate,
                PlannedEnd = productionOrder?.PlannedEndDate,
                ActualStart = productionOrder?.ActualStartDate,
                ActualEnd = productionOrder?.ActualEndDate,
                ProductionNotes = productionOrder?.Notes ?? "",
                SpecificationValues = ExtractSpecificationValues(request.JobSpecificationJson),
                Stages = stages,
                SharedProductionRoute = shared,
                InvalidSpecifications = invalidSpec,
                UsingRecordedOperations = hasVerifiedRoute,
                JobProgressPercent = jobProgress,
                SharedOrderProgressPercent = sharedProgress,
                OrderedQuantity = orderedQuantity,
                ProducedQuantity = producedQuantity,
                QuantityProgressPercent = quantityProgress
            });
        }

        return rows;
    }

    private static StageState FromStatus(ProductionOperationStatus status) =>
        status switch
        {
            ProductionOperationStatus.Ready => StageState.Ready,
            ProductionOperationStatus.Running => StageState.Running,
            ProductionOperationStatus.Completed => StageState.Completed,
            ProductionOperationStatus.Cancelled => StageState.Cancelled,
            _ => StageState.Pending
        };

    private static int CalculateProgress(IReadOnlyCollection<ProductionOperation> operations)
    {
        var active = operations.Count(x => x.Status != ProductionOperationStatus.Cancelled);
        if (active == 0)
            return 0;
        var finished = operations.Count(x => x.Status == ProductionOperationStatus.Completed);
        return (int)decimal.Round(finished * 100m / active, 0);
    }

    private static IReadOnlyDictionary<string, JsonElement> ExtractSpecificationValues(string? json)
    {
        var values = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(json))
            return values;

        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return values;

            foreach (var property in document.RootElement.EnumerateObject())
                values[property.Name] = property.Value.Clone();
        }
        catch (JsonException)
        {
            // The existing InvalidSpecifications marker already flags jobs whose
            // specification JSON cannot be interpreted for routing.
        }

        return values;
    }

    private static string ExtractTitle(string? json, string fallback)
    {
        if (string.IsNullOrWhiteSpace(json))
            return fallback;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("JobTitle", out var title) &&
                title.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(title.GetString()))
                return title.GetString()!.Trim();
        }
        catch (JsonException) { }
        return fallback;
    }
}
