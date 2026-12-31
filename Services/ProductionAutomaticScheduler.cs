using HamiChap_MES_ERP.Data;
using HamiChap_MES_ERP.Models.Production;

namespace HamiChap_MES_ERP.Services;

/// <summary>
/// Deterministic, sequential, earliest-feasible schedule of one production order.
/// Caller holds a serializable DB transaction and persists all results atomically.
/// Production time skips disallowed shifts and lunch; a busy machine is never
/// assigned a second operation during any intersecting interval.
/// </summary>
public static class ProductionAutomaticScheduler
{
    public sealed record Placement(long OperationId, int? MachineId, DateTime Start, DateTime End);
    public sealed record BusyInterval(int MachineId, DateTime Start, DateTime End);

    public static bool IsCompatible(ProductionOperation operation, Machine machine)
    {
        if (operation.IsOutsourced || !machine.IsActive) return false;
        if (operation.WorkCenter?.Code is string code && code.StartsWith("MC-", StringComparison.OrdinalIgnoreCase))
            return string.Equals(code[3..], machine.Code, StringComparison.OrdinalIgnoreCase);
        return ProductionJobRouting.Candidates(operation.Name).Contains(machine.Code, StringComparer.OrdinalIgnoreCase);
    }

    public static bool TryBuild(
        ProductionOrder order,
        IReadOnlyList<ProductionOperation> steps,
        IReadOnlyList<Machine> machines,
        IReadOnlyCollection<BusyInterval> existing,
        Func<ProductionOperation, Machine, bool> isCandidate,
        out List<Placement> plan,
        out string error,
        DateTime? earliestStart = null,
        DateTime? searchEnd = null)
    {
        plan = new List<Placement>();
        error = "";
        if (order.PlannedStartDate is not DateTime approvedStart ||
            order.PlannedEndDate is not DateTime approvedEnd || approvedEnd <= approvedStart)
        {
            error = "Set a valid CEO production window before scheduling.";
            return false;
        }

        var windowStart = earliestStart is DateTime startLimit && startLimit > approvedStart ? startLimit : approvedStart;
        var windowEnd = searchEnd is DateTime endLimit && endLimit < approvedEnd ? endLimit : approvedEnd;
        if (windowEnd <= windowStart)
        {
            error = "No production time remains within the CEO window and delivery deadline.";
            return false;
        }
        if (steps.Count == 0) { error = "This order has no operations."; return false; }

        var placements = new List<Placement>(steps.Count);
        var occupied = existing.ToList();
        var cursor = windowStart;
        foreach (var step in steps.OrderBy(x => x.Sequence))
        {
            if (step.PlannedHours <= 0 || ProductionPlanningTime.OperationMinutes(step.PlannedHours) <= PaperPrinting.FixedMinutes(step.Name))
            {
                error = "Estimated duration is missing for " + step.Name;
                return false;
            }
            if (step.IsOutsourced)
            {
                // External operations retain their sequence and lead time but never occupy a machine.
                var start = ProductionPlanningTime.NextAllowedProductionMinute(
                    cursor, order.AvoidOvertime, order.AvoidNightShift);
                var end = ProductionPlanningTime.CalculateEndDateTime(start,
                    ProductionPlanningTime.OperationMinutes(step.PlannedHours),
                    order.AvoidOvertime, order.AvoidNightShift);
                if (end > windowEnd)
                {
                    error = "Outsourced operation '" + step.Name + "' exceeds the scheduling search interval.";
                    return false;
                }
                placements.Add(new Placement(step.Id, null, start, end));
                cursor = end;
                continue;
            }

            var candidates = machines.Where(m => m.IsActive && isCandidate(step, m)).ToList();
            if (candidates.Count == 0)
            {
                error = "Choose a compatible machine for " + step.Name;
                return false;
            }

            Placement? earliest = null;
            foreach (var machine in candidates)
            {
                var candidateCursor = cursor;
                // The cursor strictly advances to the end of a conflicting booking.
                // A guard protects against corrupt/invalid calendar data.
                for (var guard = 0; guard < 10000 && candidateCursor < windowEnd; guard++)
                {
                    var start = ProductionPlanningTime.NextAllowedProductionMinute(
                        candidateCursor, order.AvoidOvertime, order.AvoidNightShift);
                    if (start >= windowEnd) break;
                    var end = ProductionPlanningTime.CalculateEndDateTime(start,
                        ProductionPlanningTime.OperationMinutes(step.PlannedHours),
                        order.AvoidOvertime, order.AvoidNightShift);
                    if (end > windowEnd) break;

                    var conflict = occupied.Where(x => x.MachineId == machine.Id &&
                        x.Start < end && start < x.End).OrderBy(x => x.End).FirstOrDefault();
                    if (conflict == null)
                    {
                        var proposal = new Placement(step.Id, machine.Id, start, end);
                        if (earliest == null || proposal.End < earliest.End ||
                            (proposal.End == earliest.End && proposal.MachineId < earliest.MachineId))
                            earliest = proposal;
                        break;
                    }
                    candidateCursor = conflict.End > candidateCursor
                        ? conflict.End : candidateCursor.AddMinutes(1);
                }
            }

            if (earliest == null)
            {
                error = "The operation '" + step.Name +
                    "' cannot be completed within the scheduling search interval without double-booking a machine.";
                return false;
            }
            placements.Add(earliest);
            occupied.Add(new BusyInterval(earliest.MachineId!.Value, earliest.Start, earliest.End));
            cursor = earliest.End;
        }
        plan = placements;
        return true;
    }

    public static void ApplyPlacements(ApplicationDbContext db, IReadOnlyList<ProductionOperation> steps,
        IReadOnlyList<Placement> plan)
    {
        foreach (var placement in plan)
        {
            var step = steps.First(x => x.Id == placement.OperationId);
            if (step.IsOutsourced)
            {
                step.OutsourcedPlannedStart = placement.Start;
                step.OutsourcedPlannedEnd = placement.End;
                continue;
            }

            step.OutsourcedPlannedStart = null;
            step.OutsourcedPlannedEnd = null;
            // Preserve any explicit work center. Writing an automatic pick here would
            // permanently restrict later replans to the first machine chosen.
            db.ProductionSchedules.Add(new ProductionSchedule
            {
                ProductionOperationId = step.Id, MachineId = placement.MachineId!.Value,
                PlannedStart = placement.Start, PlannedEnd = placement.End,
                Status = ScheduleStatus.Planned
            });
        }
    }
}
