using HamiChap_MES_ERP.Data;
using HamiChap_MES_ERP.Models.Production;
using Microsoft.EntityFrameworkCore;

namespace HamiChap_MES_ERP.Services;

/// <summary>
/// Propagates a running operation's delay through order precedence and shared-machine
/// reservations. Only PLANNED machine bookings and not-yet-started external stages may move.
/// Caller must hold a serializable database transaction and save the tracked entities.
/// </summary>
public static class ProductionOperationOverrunScheduler
{
    private sealed class Slot
    {
        public required ProductionOperation Operation { get; init; }
        public ProductionSchedule? Booking { get; init; }
        public int? MachineId => Booking?.MachineId;
        public required DateTime OriginalStart { get; init; }
        public required int ProductiveMinutes { get; init; }
        public DateTime Start { get; set; }
        public DateTime End { get; set; }
        public bool Movable =>
            (Operation.Status is ProductionOperationStatus.Pending or ProductionOperationStatus.Ready) &&
            (Booking is null || Booking.Status == ScheduleStatus.Planned);
    }

    private sealed class ScheduleConflictException(string message) : InvalidOperationException(message);

    public static async Task ExtendAsync(
        ApplicationDbContext db, ProductionOperation operation, ProductionSchedule runningBooking,
        DateTime requestedEnd, string? reason = null, string? sender = null)
    {
        if (operation.Status != ProductionOperationStatus.Running ||
            runningBooking.Status != ScheduleStatus.Running ||
            runningBooking.ProductionOperationId != operation.Id)
            throw new InvalidOperationException("Only a matching running machine operation can be extended.");

        var oldEnd = runningBooking.PlannedEnd;
        if (requestedEnd <= oldEnd) return;
        var moved = await AdjustAsync(db, operation, runningBooking, null, requestedEnd, CancellationToken.None);
        await NotifyManagersAsync(db, operation, runningBooking, oldEnd, runningBooking.PlannedEnd, moved,
            reason, sender, blocked: false, CancellationToken.None);
    }

    internal static async Task RescheduleOverdueAsync(ApplicationDbContext db, ProductionOperation operation,
        ProductionSchedule? booking, DateTime now, CancellationToken cancellationToken,
        bool finishing = false, string? reason = null, string? sender = null)
    {
        var oldEnd = booking?.PlannedEnd ?? operation.OutsourcedPlannedEnd;
        if (oldEnd is null || oldEnd > now ||
            operation.Status is ProductionOperationStatus.Completed or ProductionOperationStatus.Cancelled ||
            operation.ProductionOrder.Status is ProductionOrderStatus.Completed or ProductionOrderStatus.Cancelled)
            return;

        var order = operation.ProductionOrder;
        try
        {
            if (booking?.Status == ScheduleStatus.Released)
                throw new ScheduleConflictException("The released booking needs a manager to review it.");

            // Keep the remaining time reserved for an operation in progress. A missed
            // operation that has not started still needs its full scheduled duration.
            DateTime? newStart = booking?.Status == ScheduleStatus.Planned &&
                operation.Status is ProductionOperationStatus.Pending or ProductionOperationStatus.Ready ? now : null;
            var forecast = finishing ? now :
                ProductionPlanningTime.CalculateEndDateTime(now, 15, order.AvoidOvertime, order.AvoidNightShift);
            var moved = await AdjustAsync(db, operation, booking, newStart, forecast, cancellationToken);
            await NotifyManagersAsync(db, operation, booking, oldEnd.Value,
                (booking?.PlannedEnd ?? operation.OutsourcedPlannedEnd)!.Value, moved,
                reason, sender, blocked: false, cancellationToken);
        }
        catch (ScheduleConflictException)
        {
            await NotifyManagersAsync(db, operation, booking, oldEnd.Value, oldEnd.Value, 0,
                reason, sender, blocked: true, cancellationToken);
        }
    }

    private static async Task<int> AdjustAsync(ApplicationDbContext db, ProductionOperation operation,
        ProductionSchedule? booking, DateTime? newStart, DateTime newEnd, CancellationToken cancellationToken)
    {
        var schedules = await db.ProductionSchedules
            .Include(x => x.ProductionOperation).ThenInclude(x => x.ProductionOrder)
            .Where(x => x.Status != ScheduleStatus.Cancelled &&
                x.ProductionOperation.Status != ProductionOperationStatus.Cancelled &&
                x.ProductionOperation.ProductionOrder.Status != ProductionOrderStatus.Cancelled)
            .ToListAsync(cancellationToken);

        // Outsourced steps have no machine booking but still block subsequent steps.
        var outsourced = await db.ProductionOperations
            .Include(x => x.ProductionOrder)
            .Where(x => x.IsOutsourced &&
                        x.OutsourcedPlannedStart.HasValue &&
                        x.OutsourcedPlannedEnd.HasValue &&
                        x.Status != ProductionOperationStatus.Cancelled &&
                        x.ProductionOrder.Status != ProductionOrderStatus.Cancelled).ToListAsync(cancellationToken);

        var slots = new List<Slot>();
        foreach (var schedule in schedules)
        {
            var associated = schedule.ProductionOperation;
            var scheduledOrder = associated.ProductionOrder;
            var minutes = (int)Math.Round(ProductionPlanningTime.ProductiveSegments(
                    schedule.PlannedStart, schedule.PlannedEnd,
                    scheduledOrder.AvoidOvertime, scheduledOrder.AvoidNightShift)
                .Sum(x => (x.End - x.Start).TotalMinutes), MidpointRounding.AwayFromZero);
            slots.Add(new Slot
            {
                Operation = associated, Booking = schedule,
                OriginalStart = schedule.PlannedStart,
                Start = schedule.PlannedStart, End = schedule.PlannedEnd,
                ProductiveMinutes = Math.Max(1, minutes)
            });
        }
        foreach (var outsourcedStep in outsourced)
        {
            var start = outsourcedStep.OutsourcedPlannedStart!.Value;
            var end = outsourcedStep.OutsourcedPlannedEnd!.Value;
            slots.Add(new Slot
            {
                Operation = outsourcedStep,
                OriginalStart = start, Start = start, End = end,
                ProductiveMinutes = ProductionPlanningTime.OperationMinutes(outsourcedStep.PlannedHours)
            });
        }

        var anchor = slots.SingleOrDefault(x => booking is not null
            ? x.Booking?.Id == booking.Id
            : x.Booking is null && x.Operation.Id == operation.Id);
        if (anchor == null)
            throw new InvalidOperationException("The overdue operation's calendar slot was not found.");

        // Freeze the existing machine order; rescheduling can delay future bookings,
        // but cannot put a later booking ahead of an earlier one.
        var machinePrevious = new Dictionary<Slot, Slot>();
        foreach (var machineGroup in slots.Where(x => x.MachineId.HasValue)
                     .GroupBy(x => x.MachineId!.Value))
        {
            Slot? previous = null;
            foreach (var slot in machineGroup.OrderBy(x => x.OriginalStart)
                         .ThenBy(x => x.Booking!.Id))
            {
                if (previous != null) machinePrevious[slot] = previous;
                previous = slot;
            }
        }

        var orderPrevious = new Dictionary<Slot, Slot>();
        foreach (var orderGroup in slots.GroupBy(x => x.Operation.ProductionOrderId))
        {
            Slot? previous = null;
            foreach (var slot in orderGroup.OrderBy(x => x.Operation.Sequence)
                         .ThenBy(x => x.Operation.Id))
            {
                if (previous != null) orderPrevious[slot] = previous;
                previous = slot;
            }
        }

        if (newStart.HasValue)
        {
            var order = operation.ProductionOrder;
            var earliest = newStart.Value;
            if (machinePrevious.TryGetValue(anchor, out var previousMachine) && previousMachine.End > earliest)
                earliest = previousMachine.End;
            if (orderPrevious.TryGetValue(anchor, out var previousOperation) && previousOperation.End > earliest)
                earliest = previousOperation.End;
            anchor.Start = ProductionPlanningTime.NextAllowedProductionMinute(earliest, order.AvoidOvertime, order.AvoidNightShift);
            anchor.End = ProductionPlanningTime.CalculateEndDateTime(
                anchor.Start, anchor.ProductiveMinutes, order.AvoidOvertime, order.AvoidNightShift);
        }
        else
        {
            anchor.End = newEnd;
        }

        // Relax both constraints until stable. Each move is forward-only. This
        // propagates delays across machines and into downstream stages of other orders.
        var affected = new HashSet<Slot> { anchor };
        var orderedSlots = slots.OrderBy(x => x.OriginalStart).ThenBy(x => x.Operation.Id).ToArray();
        var stabilized = false;
        var maxPasses = Math.Max(8, slots.Count * 2 + 2);
        for (var pass = 0; pass < maxPasses; pass++)
        {
            var changed = false;
            foreach (var slot in orderedSlots)
            {
                if (ReferenceEquals(slot, anchor)) continue;

                var machinePredecessor = machinePrevious.GetValueOrDefault(slot);
                var orderPredecessor = orderPrevious.GetValueOrDefault(slot);
                if ((machinePredecessor is null || !affected.Contains(machinePredecessor)) &&
                    (orderPredecessor is null || !affected.Contains(orderPredecessor))) continue;

                var earliest = slot.OriginalStart;
                if (machinePredecessor is not null && machinePredecessor.End > earliest)
                    earliest = machinePredecessor.End;
                if (orderPredecessor is not null && orderPredecessor.End > earliest)
                    earliest = orderPredecessor.End;

                if (earliest <= slot.Start) continue;
                if (!slot.Movable)
                    throw new ScheduleConflictException(
                        "A delay conflicts with released, running, or completed work. Review the machine schedule.");

                var plannedOrder = slot.Operation.ProductionOrder;
                var start = ProductionPlanningTime.NextAllowedProductionMinute(
                    earliest, plannedOrder.AvoidOvertime, plannedOrder.AvoidNightShift);
                var end = ProductionPlanningTime.CalculateEndDateTime(
                    start, slot.ProductiveMinutes,
                    plannedOrder.AvoidOvertime, plannedOrder.AvoidNightShift);
                if (start <= slot.Start) continue;
                slot.Start = start;
                slot.End = end;
                affected.Add(slot);
                changed = true;
            }
            if (!changed)
            {
                stabilized = true;
                break;
            }
        }
        if (!stabilized)
            throw new ScheduleConflictException("Schedule dependencies could not be resolved.");

        // A pre-existing conflict on unrelated work should not prevent this adjustment.
        var byMachine = slots.Where(x => x.MachineId.HasValue).ToLookup(x => x.MachineId!.Value);
        foreach (var slot in affected)
        {
            if (slot.MachineId is int machineId && byMachine[machineId].Any(other =>
                    !ReferenceEquals(other, slot) && other.Start < slot.End && slot.Start < other.End))
                throw new ScheduleConflictException("The delay would overlap another machine booking.");
            if (!ReferenceEquals(slot, anchor)) continue;
            if ((orderPrevious.TryGetValue(anchor, out var previous) && affected.Contains(previous)) ||
                (machinePrevious.TryGetValue(anchor, out previous) && affected.Contains(previous)))
                throw new ScheduleConflictException("Schedule dependencies form a cycle.");
        }

        foreach (var slot in affected)
        {
            if (slot.Booking != null)
            {
                slot.Booking.PlannedStart = slot.Start;
                slot.Booking.PlannedEnd = slot.End;
            }
            else
            {
                slot.Operation.OutsourcedPlannedStart = slot.Start;
                slot.Operation.OutsourcedPlannedEnd = slot.End;
            }
        }
        return affected.Count - 1;
    }

    private static async Task NotifyManagersAsync(ApplicationDbContext db, ProductionOperation operation,
        ProductionSchedule? booking, DateTime oldEnd, DateTime newEnd, int moved,
        string? reason, string? sender, bool blocked, CancellationToken cancellationToken)
    {
        var source = booking is null ? $"external:{operation.Id}" : $"booking:{booking.Id}";
        var key = $"{EmployeeInboxEvents.ProductionDelay}:{source}:{(blocked ? "blocked" : "moved")}";
        var managers = await EmployeeInboxEvents.ProductionManagerRecipientsAsync(db);
        if (managers.Count == 0) return;
        var notified = await db.EmployeeInboxItems.Where(x => x.EventKey == key)
            .Select(x => x.RecipientUserId).ToListAsync(cancellationToken);
        var orderNumber = operation.ProductionOrder.OrderNumber;
        var details = $"{orderNumber} · #{operation.Sequence} {operation.Name}";
        var body = blocked
            ? $"{details} missed its scheduled finish at {oldEnd:yyyy-MM-dd HH:mm}. Existing work prevents automatic rescheduling. Review the machine calendar."
            : $"{details}: finish moved from {oldEnd:yyyy-MM-dd HH:mm} to {newEnd:yyyy-MM-dd HH:mm}. {moved} following operations moved. Review the approved windows.";
        var bodyFa = blocked
            ? $"{details} در زمان برنامه‌ریزی‌شده {oldEnd:yyyy-MM-dd HH:mm} تکمیل نشد. برنامه فعلی مانع جابه‌جایی خودکار است. تقویم دستگاه‌ها را بررسی کنید."
            : $"{details}: زمان پایان از {oldEnd:yyyy-MM-dd HH:mm} به {newEnd:yyyy-MM-dd HH:mm} منتقل شد. {moved} عملیات بعدی جابه‌جا شد. بازه‌های تأییدشده را بررسی کنید.";
        if (!string.IsNullOrWhiteSpace(reason))
        {
            body += $" Reason: {reason}";
            bodyFa += $" دلیل: {reason}";
        }
        EmployeeInboxEvents.Add(db, managers.Except(notified), EmployeeInboxEvents.ProductionDelay, operation.Id,
            $"Production delay: {orderNumber}", body, $"تأخیر تولید: {orderNumber}", bodyFa, sender, key);
    }
}
