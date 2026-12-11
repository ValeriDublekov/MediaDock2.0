using MediaDock.Api.BackgroundJobs;
using MediaDock.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace MediaDock.IntegrationTests;

[Trait("Category", "Persistence")]
public sealed class EpgJobQueueTests
{
    [Theory]
    [InlineData("2026-03-29", 6, 0, "2026-03-29T03:00:00Z")]
    [InlineData("2026-10-25", 6, 0, "2026-10-25T04:00:00Z")]
    [InlineData("2026-03-29", 3, 30, "2026-03-29T01:00:00Z")]
    [InlineData("2026-10-25", 3, 30, "2026-10-25T01:30:00Z")]
    public void DailySlotHandlesSofiaClockChanges(string date, int hour, int minute, string expected)
    {
        Assert.Equal(DateTimeOffset.Parse(expected), EpgJobQueue.GetDailySlot(DateOnly.Parse(date), new TimeOnly(hour, minute)));
    }

    [Fact]
    public async Task InitialAndDailyReservationsSurviveRestartsAndWaitForManualJob()
    {
        await using var postgres = PostgreSqlTestContainerBuilder.Create("mediadock_epg_queue").Build();
        await postgres.StartAsync();
        var options = new DbContextOptionsBuilder<MediaDockDbContext>().UseNpgsql(postgres.GetConnectionString()).Options;
        await using (var setup = new MediaDockDbContext(options)) { await setup.Database.MigrateAsync(); }
        var before = new DateTimeOffset(2026, 12, 11, 3, 0, 0, TimeSpan.Zero);
        var due = before.AddHours(1);

        async Task<long?> Enqueue(DateTimeOffset now, bool manual)
        {
            await using var context = new MediaDockDbContext(options);
            return (await new EpgJobQueue(context).EnqueueAsync(now, new TimeOnly(6, 0), manual, CancellationToken.None))?.Id;
        }

        var initial = await Enqueue(before, false);
        Assert.NotNull(initial);
        Assert.Equal(initial, await Enqueue(before, false));
        async Task Finish(long id)
        {
            await using var context = new MediaDockDbContext(options);
            var job = await context.BackgroundJobs.SingleAsync(item => item.Id == id);
            job.Status = "failed";
            job.StartedAt = before;
            job.FinishedAt = before;
            await context.SaveChangesAsync();
        }

        await Finish(initial!.Value);
        Assert.Null(await Enqueue(before, false));
        var manual = await Enqueue(before, true);
        Assert.Equal(manual, await Enqueue(due, false));
        await Finish(manual!.Value);
        var daily = await Task.WhenAll(Enqueue(due, false), Enqueue(due, true));
        Assert.NotNull(daily[0]);
        Assert.Equal(daily[0], daily[1]);
        await Finish(daily[0]!.Value);
        Assert.Null(await Enqueue(due, false));
        await using var verify = new MediaDockDbContext(options);
        Assert.Equal(3, await verify.BackgroundJobs.CountAsync(job => job.JobType == "epg_refresh"));
        Assert.Equal(2, await verify.BackgroundJobs.CountAsync(job => job.JobType == "epg_refresh" && job.Trigger == "schedule"));
    }
}