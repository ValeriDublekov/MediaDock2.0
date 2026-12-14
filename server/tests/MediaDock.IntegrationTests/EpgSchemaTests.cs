using MediaDock.Infrastructure.Persistence;
using MediaDock.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace MediaDock.IntegrationTests;

[Trait("Category", "Persistence")]
public sealed class EpgSchemaTests
{
    [Fact]
    public async Task IgnoreMigrationPreservesPersonalChoicesOnRollback()
    {
        await using var postgres = PostgreSqlTestContainerBuilder.Create("mediadock_epg_ignore_schema").Build();
        await postgres.StartAsync();
        var options = new DbContextOptionsBuilder<MediaDockDbContext>().UseNpgsql(postgres.GetConnectionString()).Options;
        await using var db = new MediaDockDbContext(options);
        await db.Database.MigrateAsync();
        var now = DateTimeOffset.UtcNow;
        var user = new User { NormalizedEmail = "epg-schema@example.com", GivenName = "Test", FamilyName = "User", Status = "active", Role = "user", CreatedAt = now, UpdatedAt = now };
        var title = new EpgTitle { Title = "Film", NormalizedName = "film" };
        db.Users.Add(user);
        db.EpgTitles.Add(title);
        await db.SaveChangesAsync();
        db.UserIgnoredEpgTitles.Add(new UserIgnoredEpgTitle { UserId = user.Id, TitleId = title.Id, CreatedAt = now });
        await db.SaveChangesAsync();
        var previousMigration = db.Database.GetMigrations().TakeWhile(name => !name.EndsWith("_AddUserIgnoredEpgTitles")).Last();
        var exception = await Assert.ThrowsAnyAsync<Exception>(() => db.GetService<IMigrator>().MigrateAsync(previousMigration));
        Assert.Contains("Cannot remove EPG ignores", exception.Message);
        Assert.Equal(1, await db.UserIgnoredEpgTitles.CountAsync());
    }

    [Fact]
    public async Task MigrationRejectsConcurrentActiveRefreshAndPreservesJobHistoryOnRollback()
    {
        await using var postgres = PostgreSqlTestContainerBuilder.Create("mediadock_epg_job_schema").Build();
        await postgres.StartAsync();
        var options = new DbContextOptionsBuilder<MediaDockDbContext>().UseNpgsql(postgres.GetConnectionString()).Options;
        await using var db = new MediaDockDbContext(options);
        await db.Database.MigrateAsync();
        var now = DateTimeOffset.UtcNow;
        db.BackgroundJobs.Add(new BackgroundJob { JobType = "epg_refresh", Trigger = "manual", Status = "queued", EnqueuedAt = now });
        await db.SaveChangesAsync();
        db.BackgroundJobs.Add(new BackgroundJob { JobType = "epg_refresh", Trigger = "schedule", Status = "queued", EnqueuedAt = now });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());

        await using var rollbackContext = new MediaDockDbContext(options);
        var previousMigration = rollbackContext.Database.GetMigrations().TakeWhile(name => !name.EndsWith("_AddEpgRefreshJob")).Last();
        var exception = await Assert.ThrowsAnyAsync<Exception>(() => rollbackContext.GetService<IMigrator>().MigrateAsync(previousMigration));
        Assert.Contains("Cannot remove EPG refresh job schema", exception.Message);
        Assert.Equal(1, await rollbackContext.BackgroundJobs.CountAsync(job => job.JobType == "epg_refresh"));
    }

    [Fact]
    public async Task MigrationSeedsChannelsIdempotentlyAndEnforcesEpisodeOwnership()
    {
        await using var postgres = PostgreSqlTestContainerBuilder.Create("mediadock_epg_schema").Build();
        await postgres.StartAsync();
        var options = new DbContextOptionsBuilder<MediaDockDbContext>().UseNpgsql(postgres.GetConnectionString()).Options;
        await using var db = new MediaDockDbContext(options);
        await db.Database.MigrateAsync();
        await db.Database.MigrateAsync();

        var channels = await db.EpgChannels.AsNoTracking().OrderBy(channel => channel.SortOrder).ToListAsync();
        Assert.Equal(12, channels.Count);
        Assert.Equal("btv.bg", channels[0].ExternalChannelId);
        Assert.Equal("history.viasat.bg", channels[^1].ExternalChannelId);
        Assert.All(channels, channel => Assert.True(channel.IsActive));

        var addedChannel = new EpgChannel { Name = "Additional", ExternalChannelId = "additional.test", SortOrder = 13 };
        var firstTitle = new EpgTitle { Title = "First", NormalizedName = "first" };
        var otherTitle = new EpgTitle { Title = "Other", NormalizedName = "other" };
        db.EpgChannels.Add(addedChannel);
        db.EpgTitles.AddRange(firstTitle, otherTitle);
        await db.SaveChangesAsync();
        Assert.True(addedChannel.Id > 12);

        var episode = new EpgEpisode { TitleId = firstTitle.Id, SeasonNumber = 1, EpisodeNumber = 1 };
        db.EpgEpisodes.Add(episode);
        await db.SaveChangesAsync();
        db.EpgAirings.Add(new EpgAiring
        {
            ChannelId = addedChannel.Id,
            TitleId = otherTitle.Id,
            EpisodeId = episode.Id,
            StartsAt = new DateTimeOffset(2026, 12, 12, 10, 0, 0, TimeSpan.Zero),
            OriginalTitle = "Other"
        });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());

        await using var rollbackContext = new MediaDockDbContext(options);
        var previousMigration = rollbackContext.Database.GetMigrations().TakeWhile(name => !name.EndsWith("_AddEpgSchema")).Last();
        var migrator = rollbackContext.GetService<IMigrator>();
        var exception = await Assert.ThrowsAnyAsync<Exception>(() => migrator.MigrateAsync(previousMigration));
        Assert.Contains("Cannot remove EPG schema", exception.Message);
        Assert.Equal(2, await rollbackContext.EpgTitles.CountAsync());
    }
}