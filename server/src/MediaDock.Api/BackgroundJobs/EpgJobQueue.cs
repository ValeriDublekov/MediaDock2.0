using MediaDock.Infrastructure.Persistence;
using MediaDock.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using System.Globalization;

namespace MediaDock.Api.BackgroundJobs;

public sealed class EpgJobQueue(MediaDockDbContext db)
{
    private const string DailySchedule = "epg_refresh_harrygg";
    private const string InitialSchedule = "epg_refresh_harrygg_initial";
    private static readonly TimeZoneInfo Sofia = TimeZoneInfo.FindSystemTimeZoneById("Europe/Sofia");

    public static TimeOnly GetDailyTime(IConfiguration configuration)
    {
        var value = configuration["Epg:DailyTime"] ?? "06:00";
        return TimeOnly.TryParseExact(value, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)
            ? time
            : throw new InvalidOperationException("Epg:DailyTime must use HH:mm format.");
    }

    public static DateTimeOffset GetDailySlot(DateOnly date, TimeOnly time)
    {
        var local = date.ToDateTime(time, DateTimeKind.Unspecified);
        while (Sofia.IsInvalidTime(local)) local = local.AddMinutes(1);
        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, Sofia), TimeSpan.Zero);
    }

    public async Task<BackgroundJob?> EnqueueAsync(DateTimeOffset now, TimeOnly dailyTime, bool manual, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO background_scheduler_state (schedule_name, last_evaluated_slot_utc) VALUES ({DailySchedule}, {DateTimeOffset.UnixEpoch}) ON CONFLICT (schedule_name) DO NOTHING;",
            cancellationToken);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE background_scheduler_state SET schedule_name = schedule_name WHERE schedule_name = {DailySchedule};",
            cancellationToken);
        var state = await db.BackgroundSchedulerStates.SingleAsync(item => item.ScheduleName == DailySchedule, cancellationToken);
        var active = await db.BackgroundJobs.AsNoTracking().SingleOrDefaultAsync(job => job.JobType == "epg_refresh" &&
            (job.Status == "queued" || job.Status == "running"), cancellationToken);
        if (active is not null)
        {
            await transaction.CommitAsync(cancellationToken);
            return active;
        }

        var localNow = TimeZoneInfo.ConvertTime(now, Sofia);
        var dueSlot = GetDailySlot(DateOnly.FromDateTime(localNow.DateTime), dailyTime);
        var dailyDue = now >= dueSlot && state.LastEvaluatedSlotUtc < dueSlot;
        var initialAttempted = await db.BackgroundSchedulerStates.AsNoTracking().AnyAsync(item => item.ScheduleName == InitialSchedule, cancellationToken);
        var hasApplied = await db.BackgroundJobs.AsNoTracking().AnyAsync(job => job.JobType == "epg_refresh" &&
            (job.Status == "succeeded" || job.Status == "partial"), cancellationToken);
        var initialDue = !manual && !dailyDue && !initialAttempted && !hasApplied;
        if (!dailyDue && !initialDue && !manual)
        {
            await transaction.CommitAsync(cancellationToken);
            return null;
        }

        var scheduled = dailyDue || initialDue;
        var job = new BackgroundJob
        {
            JobType = "epg_refresh",
            Trigger = scheduled ? "schedule" : "manual",
            Status = "queued",
            EnqueuedAt = now,
            CurrentStage = "queued"
        };
        job.Events.Add(new BackgroundJobEvent
        {
            OccurredAt = now,
            Level = "information",
            EventCode = dailyDue ? "epg_daily_scheduled" : initialDue ? "epg_initial_scheduled" : "job_queued",
            Message = dailyDue ? "Daily EPG refresh queued." : initialDue ? "Initial EPG refresh queued." : "Manual EPG refresh queued."
        });
        db.BackgroundJobs.Add(job);
        if (dailyDue)
        {
            state.LastEvaluatedSlotUtc = dueSlot;
        }
        if (scheduled && !initialAttempted)
        {
            db.BackgroundSchedulerStates.Add(new BackgroundSchedulerState { ScheduleName = InitialSchedule, LastEvaluatedSlotUtc = now });
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return job;
    }
}