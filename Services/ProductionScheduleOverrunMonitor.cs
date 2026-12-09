using HamiChap_MES_ERP.Data;
using HamiChap_MES_ERP.Models.Production;
using Microsoft.EntityFrameworkCore;

namespace HamiChap_MES_ERP.Services;

public sealed class ProductionScheduleOverrunMonitor(
    IDbContextFactory<ApplicationDbContext> factory,
    ILogger<ProductionScheduleOverrunMonitor> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        do
        {
            try
            {
                await ReconcileAsync(DateTime.Now, stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Could not check for overdue production operations");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    internal async Task ReconcileAsync(DateTime now, CancellationToken cancellationToken)
    {
        await using var scan = await factory.CreateDbContextAsync(cancellationToken);
        var machineSlots = await OpenBookings(scan)
            .Where(x => x.PlannedEnd <= now)
            .Select(x => new { x.ProductionOperationId, BookingId = (long?)x.Id, x.PlannedStart })
            .ToListAsync(cancellationToken);
        var externalSlots = await OpenExternalOperations(scan)
            .Where(x => x.OutsourcedPlannedEnd <= now)
            .Select(x => new { ProductionOperationId = x.Id, BookingId = (long?)null, PlannedStart = x.OutsourcedPlannedStart!.Value })
            .ToListAsync(cancellationToken);

        // Earlier reservations may push later ones past the current time. Recheck
        // each candidate inside its write transaction before doing any work.
        foreach (var slot in machineSlots.Concat(externalSlots).OrderBy(x => x.PlannedStart).ThenBy(x => x.ProductionOperationId))
        {
            try
            {
                await using var db = await factory.CreateDbContextAsync(cancellationToken);
                await using var transaction = await db.Database.BeginTransactionAsync(
                    System.Data.IsolationLevel.Serializable, cancellationToken);
                if (slot.BookingId.HasValue)
                {
                    var booking = await OpenBookings(db).Include(x => x.ProductionOperation).ThenInclude(x => x.ProductionOrder)
                        .SingleOrDefaultAsync(x => x.Id == slot.BookingId.Value && x.PlannedEnd <= now, cancellationToken);
                    if (booking is null) continue;
                    await ProductionOperationOverrunScheduler.RescheduleOverdueAsync(
                        db, booking.ProductionOperation, booking, now, cancellationToken);
                }
                else
                {
                    var operation = await OpenExternalOperations(db).Include(x => x.ProductionOrder)
                        .SingleOrDefaultAsync(x => x.Id == slot.ProductionOperationId && x.OutsourcedPlannedEnd <= now, cancellationToken);
                    if (operation is null) continue;
                    await ProductionOperationOverrunScheduler.RescheduleOverdueAsync(db, operation, null, now, cancellationToken);
                }

                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Could not update overdue production operation {OperationId}", slot.ProductionOperationId);
            }
        }
    }

    private static IQueryable<ProductionSchedule> OpenBookings(ApplicationDbContext db) =>
        db.ProductionSchedules.Where(x =>
            (x.Status == ScheduleStatus.Running ||
             (x.ProductionOperation.ProductionOrder.OperationsSequenceConfirmedAt != null &&
              (x.Status == ScheduleStatus.Planned || x.Status == ScheduleStatus.Released))) &&
            x.ProductionOperation.Status != ProductionOperationStatus.Completed &&
            x.ProductionOperation.Status != ProductionOperationStatus.Cancelled &&
            x.ProductionOperation.ProductionOrder.Status != ProductionOrderStatus.Completed &&
            x.ProductionOperation.ProductionOrder.Status != ProductionOrderStatus.Cancelled);

    private static IQueryable<ProductionOperation> OpenExternalOperations(ApplicationDbContext db) =>
        db.ProductionOperations.Where(x => x.IsOutsourced && x.OutsourcedPlannedStart.HasValue &&
            x.ProductionOrder.OperationsSequenceConfirmedAt != null &&
            x.Status != ProductionOperationStatus.Completed && x.Status != ProductionOperationStatus.Cancelled &&
            x.ProductionOrder.Status != ProductionOrderStatus.Completed && x.ProductionOrder.Status != ProductionOrderStatus.Cancelled);
}
