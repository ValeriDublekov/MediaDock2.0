using MediaDock.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace MediaDock.Infrastructure.Epg;

public sealed class EpgMaintenanceService(MediaDockDbContext db, EpgFixtureImporter importer)
{
    private const string ScheduleName = "epg_retention_harrygg";
    private static readonly TimeZoneInfo Sofia = TimeZoneInfo.FindSystemTimeZoneById("Europe/Sofia");

    public async Task CleanupIfDueAsync(DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, Sofia).DateTime);
        var previous = await db.BackgroundSchedulerStates.AsNoTracking().Where(item => item.ScheduleName == ScheduleName)
            .Select(item => (DateTimeOffset?)item.LastEvaluatedSlotUtc).SingleOrDefaultAsync(cancellationToken);
        if (previous.HasValue && DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(previous.Value, Sofia).DateTime) >= today) return;

        await importer.CleanupAsync(now, cancellationToken);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO background_scheduler_state (schedule_name, last_evaluated_slot_utc) VALUES ({ScheduleName}, {now}) ON CONFLICT (schedule_name) DO UPDATE SET last_evaluated_slot_utc = EXCLUDED.last_evaluated_slot_utc;",
            cancellationToken);
    }
}