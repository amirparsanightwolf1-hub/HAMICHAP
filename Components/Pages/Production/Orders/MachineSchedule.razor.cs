using HamiChap_MES_ERP.Data;
using HamiChap_MES_ERP.Models.Production;
using HamiChap_MES_ERP.Models.Sales.Enums;
using HamiChap_MES_ERP.Services;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace HamiChap_MES_ERP.Components.Pages.Production.Orders;

public partial class MachineSchedule
{
    private sealed record ScheduleAction(string Tone, string Label);

    private static readonly (string Tone, string English, string Persian)[] ActionLegend =
    [
        ("attention", "Needs attention", "نیازمند رسیدگی"),
        ("planning", "Needs planning", "نیازمند برنامه‌ریزی"),
        ("waiting", "Waiting or paused", "در انتظار یا متوقف"),
        ("scheduled", "Scheduled or ready", "زمان‌بندی‌شده یا آماده"),
        ("active", "In progress or follow-up", "در حال اجرا یا پیگیری"),
        ("complete", "Completed", "تکمیل‌شده"),
        ("closed", "Cancelled", "لغوشده")
    ];

    private readonly Dictionary<long, ScheduleAction> operationActions = new();
    private readonly Dictionary<long, ScheduleAction> jobActions = new();

    private ScheduleAction Action(string tone, string english, string persian) => new(tone, T(english, persian));

    private async Task<(HashSet<long> Paused, HashSet<long> WaitingForIssue)> LoadActionInputsAsync(
        ApplicationDbContext db, CancellationToken cancellationToken)
    {
        try
        {
            var paused = await db.ProductionOperations.AsNoTracking()
                .Where(step => step.Status == ProductionOperationStatus.Running && !step.IsOutsourced &&
                    db.ProductionOperationEvents.Where(entry => entry.ProductionOperationId == step.Id &&
                            (entry.EventType == "Started" || entry.EventType == "Resumed" ||
                             entry.EventType == "Paused" || entry.EventType == "Finished"))
                        .OrderByDescending(entry => entry.OccurredAtUtc).ThenByDescending(entry => entry.Id)
                        .Select(entry => entry.EventType).FirstOrDefault() == "Paused")
                .Select(step => step.Id).ToListAsync(cancellationToken);
            var waitingForIssue = await db.ProductionMaterialRequests.AsNoTracking()
                .Where(request => request.ProductionOperationId.HasValue && request.Status == "Requested")
                .Select(request => request.ProductionOperationId!.Value).Distinct().ToListAsync(cancellationToken);
            return (paused.ToHashSet(), waitingForIssue.ToHashSet());
        }
        catch (SqlException exception) when (exception.Number == 208)
        {
            // Older databases may not have the operator execution tables yet.
            return ([], []);
        }
    }

    private void UpdateActions(HashSet<long> paused, HashSet<long> waitingForIssue, DateTime now)
    {
        operationActions.Clear();
        jobActions.Clear();
        var stepsByOrder = operations.ToLookup(step => step.ProductionOrderId);
        var ordersById = orders.ToDictionary(order => order.Id);
        var bookingsByOperation = schedules.GroupBy(booking => booking.ProductionOperationId)
            .ToDictionary(group => group.Key, group => group.MaxBy(booking => booking.Id)!);
        var bookingsByMachine = schedules.ToLookup(booking => booking.MachineId);
        var openBookings = schedules.Where(booking => booking.Status != ScheduleStatus.Completed &&
            booking.ProductionOperation.Status is not (ProductionOperationStatus.Completed or ProductionOperationStatus.Cancelled) &&
            ordersById.TryGetValue(booking.ProductionOperation.ProductionOrderId, out var order) &&
            order.Status != ProductionOrderStatus.Completed && order.SalesOrder?.Status != SalesOrderStatus.Cancelled);
        var conflicts = new HashSet<long>();
        foreach (var group in openBookings.GroupBy(booking => booking.MachineId))
            AddConflictingOperations(group, conflicts);
        foreach (var group in openBookings.GroupBy(booking => booking.ProductionOperation.ProductionOrderId))
            AddConflictingOperations(group, conflicts);

        foreach (var order in orders)
        {
            var steps = stepsByOrder[order.Id].ToList();
            var firstIncomplete = steps.FirstOrDefault(step => step.Status != ProductionOperationStatus.Completed)?.Sequence;
            foreach (var step in steps)
            {
                var booking = bookingsByOperation.GetValueOrDefault(step.Id);
                operationActions[step.Id] = DescribeOperation(order, step, booking,
                    booking is null ? [] : bookingsByMachine[booking.MachineId],
                    firstIncomplete >= step.Sequence, conflicts.Contains(step.Id), paused.Contains(step.Id),
                    waitingForIssue.Contains(step.Id), now);
            }

            jobActions[order.Id] = DescribeJob(order, steps);
        }
    }

    private static void AddConflictingOperations(IEnumerable<ProductionSchedule> bookings, HashSet<long> conflicts)
    {
        var active = new List<ProductionSchedule>();
        foreach (var booking in bookings.OrderBy(booking => booking.PlannedStart))
        {
            active.RemoveAll(other => other.PlannedEnd <= booking.PlannedStart);
            foreach (var other in active)
            {
                if (other.ProductionOperationId == booking.ProductionOperationId) continue;
                conflicts.Add(other.ProductionOperationId);
                conflicts.Add(booking.ProductionOperationId);
            }
            active.Add(booking);
        }
    }

    private ScheduleAction DescribeOperation(ProductionOrder order, ProductionOperation step, ProductionSchedule? booking,
        IEnumerable<ProductionSchedule> machineBookings, bool previousCompleted, bool conflict, bool paused,
        bool waitingForIssue, DateTime now)
    {
        if (step.Status == ProductionOperationStatus.Completed || booking?.Status == ScheduleStatus.Completed)
            return new("complete", L["Completed"]);
        if (step.Status == ProductionOperationStatus.Cancelled || order.SalesOrder?.Status == SalesOrderStatus.Cancelled)
            return new("closed", L["Cancelled"]);
        if (order.Status == ProductionOrderStatus.Completed)
            return new("complete", L["Completed"]);
        if (conflict)
            return Action("attention", "Resolve booking overlap", "رفع تداخل زمان‌بندی");

        var start = step.IsOutsourced ? step.OutsourcedPlannedStart : booking?.PlannedStart;
        var end = step.IsOutsourced ? step.OutsourcedPlannedEnd : booking?.PlannedEnd;
        if (step.Status == ProductionOperationStatus.Running || booking?.Status == ScheduleStatus.Running)
        {
            if (end <= now)
                return paused ? Action("attention", "Resume overdue operation", "ادامه عملیات عقب‌افتاده")
                    : Action("attention", "Review delay", "بررسی تأخیر");
            return paused ? new("waiting", L["OperatorResume"]) : new("active", L["OperatorInProgress"]);
        }
        if (!start.HasValue || !end.HasValue)
            return Action("planning", "Schedule operation", "زمان‌بندی عملیات");
        if (end <= start)
            return Action("attention", "Review booking times", "بررسی زمان رزرو");
        if (end <= now)
        {
            if (step.IsOutsourced && previousCompleted && order.OperationsSequenceConfirmedAt.HasValue)
                return Action("attention", "Confirm overdue receipt", "تأیید دریافت برون‌سپاری عقب‌افتاده");
            return Action("attention", "Review overdue booking", "بررسی زمان‌بندی عقب‌افتاده");
        }
        if (!order.OperationsSequenceConfirmedAt.HasValue)
            return Action("planning", "Review and schedule", "بررسی و زمان‌بندی");
        if (!previousCompleted)
            return Action("waiting", "Wait for previous operation", "انتظار برای عملیات قبلی");
        if (step.IsOutsourced)
            return now >= start ? Action("active", "Confirm external receipt", "تأیید دریافت برون‌سپاری")
                : Action("scheduled", "External work scheduled", "برون‌سپاری زمان‌بندی‌شده");
        if (waitingForIssue)
            return Action("waiting", "Await material issue", "در انتظار تحویل مواد از انبار");
        if (booking is not { Status: ScheduleStatus.Planned })
            return Action("attention", "Review booking status", "بررسی وضعیت رزرو");

        if (order.PlannedStartDate is not DateTime approvedStart || order.PlannedEndDate is not DateTime approvedEnd)
            return Action("planning", "Approve production window", "تأیید بازه تولید");
        if (!ProductionPlanningTime.IsWithinStartWindow(now, approvedStart, approvedEnd, start.Value, end.Value) ||
            ProductionPlanningTime.NextAllowedProductionMinute(now, order.AvoidOvertime, order.AvoidNightShift) > now)
            return new("scheduled", L["Scheduled"]);
        if (machineBookings.Any(other => other.Id != booking.Id &&
            (other.Status == ScheduleStatus.Running ||
             (now < start && other.PlannedStart < start && other.PlannedEnd > now))))
            return Action("waiting", "Wait for machine", "انتظار برای دستگاه");
        return new("scheduled", L["OperatorStart"]);
    }

    private ScheduleAction DescribeJob(ProductionOrder order, IReadOnlyList<ProductionOperation> steps)
    {
        if (order.Status == ProductionOrderStatus.Completed) return new("complete", L["Completed"]);
        if (order.SalesOrder?.Status == SalesOrderStatus.Cancelled) return new("closed", L["Cancelled"]);
        if (order.Status == ProductionOrderStatus.QualityControl)
            return Action("active", "Review quality control", "بررسی کنترل کیفیت");

        var next = steps.Select(step => operationActions[step.Id])
            .Where(action => action.Tone is not ("complete" or "closed")).ToList();
        var urgent = next.FirstOrDefault(action => action.Tone == "attention");
        if (urgent is not null) return urgent;
        var running = steps.FirstOrDefault(step => step.Status == ProductionOperationStatus.Running);
        if (running is not null) return operationActions[running.Id];
        if (order.Status == ProductionOrderStatus.WaitingForMaterial) return new("waiting", L["WaitingForMaterial"]);
        if (order.Status == ProductionOrderStatus.MaterialChecking)
            return Action("waiting", "Check materials", "بررسی مواد");
        if (next.Count == 0 && steps.Any(step => operationActions[step.Id].Tone == "complete"))
            return Action("active", "Review job completion", "بررسی تکمیل سفارش");
        if (!order.PlannedStartDate.HasValue || !order.PlannedEndDate.HasValue)
            return Action("planning", "Approve production window", "تأیید بازه تولید");
        if (next.Count == 0) return Action("planning", "Add operations", "افزودن عملیات");
        if (!IsSequenceConfirmed(order, steps)) return Action("planning", "Review and schedule", "بررسی و زمان‌بندی");

        return next[0];
    }

    private ScheduleAction JobAction(ProductionOrder order) =>
        jobActions[order.Id];

    private ScheduleAction OperationAction(ProductionOperation step) =>
        operationActions.TryGetValue(step.Id, out var action) ? action : new("closed", L["Cancelled"]);
}
