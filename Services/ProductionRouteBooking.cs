using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using HamiChap_MES_ERP.Data;
using HamiChap_MES_ERP.Models.Production;
using HamiChap_MES_ERP.Models.Sales;
using HamiChap_MES_ERP.Models.Sales.Enums;
using Microsoft.EntityFrameworkCore;

namespace HamiChap_MES_ERP.Services;

// Both calendar entry points run inside the caller's serializable transaction.
public static class ProductionRouteBooking
{
    public static DateTime? DeliveryDeadline(ProductionOrder order)
    {
        // A date-only promise allows work through the end of that day.
        var dates = new List<DateTime>();
        if (order.SalesOrder?.DeliveryDate is DateTime delivery) dates.Add(delivery);
        var quote = order.SalesOrder?.Quotation;
        if (quote?.SalesRequest?.RequestedDeliveryDate is DateTime requested) dates.Add(requested);
        if (quote != null)
            dates.AddRange(quote.Lines.Where(x => x.SourceRequest?.RequestedDeliveryDate != null)
                .Select(x => x.SourceRequest!.RequestedDeliveryDate!.Value));
        if (dates.Count == 0) return null;
        return dates.Select(x => x.TimeOfDay == TimeSpan.Zero ? x.Date.AddDays(1) : x).Min();
    }

    public static bool IsQueueStatus(ProductionOrder order) =>
        order.Status is ProductionOrderStatus.Planned or ProductionOrderStatus.MaterialChecking or
            ProductionOrderStatus.WaitingForMaterial or ProductionOrderStatus.ReadyToStart
        && order.ActualStartDate == null && order.SalesOrder?.Status != SalesOrderStatus.Cancelled;

    public static string OperationSequenceSignature(int totalMinutes, IEnumerable<ProductionOperation> steps)
    {
        var canonical = totalMinutes.ToString(CultureInfo.InvariantCulture) + "\n" +
            String.Join("\n", steps.OrderBy(x => x.Sequence).ThenBy(x => x.Id).Select(x =>
                String.Join("|", x.Id.ToString(CultureInfo.InvariantCulture),
                    x.Sequence.ToString(CultureInfo.InvariantCulture),
                    Convert.ToBase64String(Encoding.UTF8.GetBytes(x.Name.Trim())),
                    x.WorkCenterId?.ToString(CultureInfo.InvariantCulture) ?? "",
                    x.PlannedHours.ToString("G29", CultureInfo.InvariantCulture),
                    x.IsOutsourced ? "External" : "Internal")));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }

    public static void InvalidateSequenceConfirmation(ProductionOrder order)
    {
        order.OperationsSequenceConfirmedAt = null;
        order.OperationsSequenceConfirmedBy = null;
        order.OperationsSequenceSignature = null;
    }


    public static async Task<int> EnsureMachineWorkCenterAsync(ApplicationDbContext db, Machine machine)
    {
        var code = "MC-" + machine.Code;
        var center = await db.ProductionWorkCenters.FirstOrDefaultAsync(x => x.Code == code);
        if (center != null) return center.Id;
        center = new ProductionWorkCenter { Code = code, Name = machine.Name, IsActive = true };
        db.ProductionWorkCenters.Add(center);
        await db.SaveChangesAsync();
        return center.Id;
    }

    public static void Confirm(ProductionOrder order, IEnumerable<ProductionOperation> steps, string approver)
    {
        order.OperationsSequenceSignature = OperationSequenceSignature(order.EstimatedDurationMinutes, steps);
        order.OperationsSequenceConfirmedAt = DateTime.UtcNow;
        order.OperationsSequenceConfirmedBy = approver;
    }

    public static async Task<List<ProductionOperation>> ImportAsync(ApplicationDbContext db, ProductionOrder order,
        IReadOnlyList<ProductionJobRouting.SuggestedStage> route, IReadOnlyList<Machine> machines)
    {
        var minutes = ProductionJobRouting.Allocate(order.EstimatedDurationMinutes, route);
        var steps = new List<ProductionOperation>();
        for (var i = 0; i < route.Count; i++)
        {
            var stage = route[i];
            var machine = stage.MachineCodes.Length == 1 ? machines.FirstOrDefault(x =>
                x.IsActive && x.Code.Equals(stage.MachineCodes[0], StringComparison.OrdinalIgnoreCase)) : null;
            steps.Add(new ProductionOperation
            {
                ProductionOrderId = order.Id,
                Sequence = i + 1,
                Name = stage.Name,
                // Match SQL decimal(18,2) so the confirmed signature survives a reload.
                PlannedHours = Math.Round(minutes[i] / 60m, 2),
                WorkCenterId = machine == null ? null : await EnsureMachineWorkCenterAsync(db, machine),
                Status = ProductionOperationStatus.Pending
            });
        }
        db.ProductionOperations.AddRange(steps);
        order.OperationsRouteInitialized = true;
        InvalidateSequenceConfirmation(order);
        return steps;
    }

    public enum Result { Unchanged, Booked, ReviewRoute, NoSlot }

    public static async Task<Result> BookPaperAsync(ApplicationDbContext db, ProductionOrder order,
        List<ProductionOperation> steps, string userId, DateTime now)
    {
        var quote = order.SalesOrder?.Quotation;
        var route = ProductionJobRouting.PaperRoute(quote?.SalesRequest);
        if (route.Count == 0) return Result.Unchanged;

        // A quotation with several jobs cannot use the header request as the route for all lines.
        if (JobReferences.ForQuotation(quote).Count != 1 || !IsQueueStatus(order) ||
            steps.Any(s => s.Status is not (ProductionOperationStatus.Pending or ProductionOperationStatus.Ready)) ||
            (steps.Count == 0 && order.OperationsRouteInitialized))
            return Result.ReviewRoute;

        var machines = await db.Machines.Where(m => m.IsActive).ToListAsync();
        if (steps.Count == 0)
        {
            steps = await ImportAsync(db, order, route, machines);
            await db.SaveChangesAsync(); // Get operation IDs before creating bookings and the sequence signature.
        }
        if (!steps.Any(s => PaperPrinting.FixedMinutes(s.Name) > 0) ||
            steps.Where((s, i) => s.Sequence != i + 1).Any() ||
            steps.Any(s => string.IsNullOrWhiteSpace(s.Name) || s.PlannedHours <= 0 ||
                (!s.IsOutsourced && !machines.Any(m => ProductionAutomaticScheduler.IsCompatible(s, m)))))
            return Result.ReviewRoute;

        var end = order.PlannedEndDate!.Value;
        var occupied = await db.ProductionSchedules.AsNoTracking()
            .Where(x => x.Status != ScheduleStatus.Cancelled && x.PlannedStart < end &&
                (x.PlannedEnd > order.PlannedStartDate || x.Status == ScheduleStatus.Running))
            .Select(x => new ProductionAutomaticScheduler.BusyInterval(x.MachineId, x.PlannedStart,
                x.Status == ScheduleStatus.Running && x.PlannedEnd <= now ? end : x.PlannedEnd))
            .ToListAsync();

        if (steps.Sum(s => ProductionPlanningTime.OperationMinutes(s.PlannedHours)) > order.EstimatedDurationMinutes ||
            !ProductionAutomaticScheduler.TryBuild(order, steps, machines, occupied,
                ProductionAutomaticScheduler.IsCompatible, out var plan, out _, now, DeliveryDeadline(order)))
            return Result.NoSlot;

        ProductionAutomaticScheduler.ApplyPlacements(db, steps, plan);
        Confirm(order, steps, userId);
        return Result.Booked;
    }
}
