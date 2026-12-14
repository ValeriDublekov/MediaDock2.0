using System.IO.Compression;
using System.Text;
using System.Text.Json;
using MediaDock.Application.Epg;
using MediaDock.Infrastructure.Epg;
using MediaDock.Infrastructure.Persistence;
using MediaDock.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace MediaDock.IntegrationTests;

[Trait("Category", "Persistence")]
public sealed class EpgImportTests
{
    [Fact]
    public async Task RefreshUsesActiveDatabaseChannelsAndAssociatesAppliedDataWithJob()
    {
        await using var postgres = PostgreSqlTestContainerBuilder.Create("mediadock_epg_refresh").Build();
        await postgres.StartAsync();
        var options = new DbContextOptionsBuilder<MediaDockDbContext>().UseNpgsql(postgres.GetConnectionString()).Options;
        await using var db = new MediaDockDbContext(options);
        await db.Database.MigrateAsync();
        var inactive = await db.EpgChannels.SingleAsync(channel => channel.ExternalChannelId == "nova.bg");
        inactive.IsActive = false;
        var now = new DateTimeOffset(2026, 12, 11, 0, 0, 0, TimeSpan.Zero);
        var job = new BackgroundJob { JobType = "epg_refresh", Trigger = "schedule", Status = "queued", EnqueuedAt = now };
        db.BackgroundJobs.Add(job);
        await db.SaveChangesAsync();
        var source = new FixtureSource();
        var service = new EpgRefreshService(db, source, new EpgFixtureImporter(db));

        await service.RefreshAsync(job.Id, now);

        Assert.Contains("btv.bg", source.RequestedChannels!);
        Assert.DoesNotContain("nova.bg", source.RequestedChannels!);
        Assert.Equal(job.Id, (await db.EpgAirings.SingleAsync()).LastImportJobId);
        Assert.Equal(job.Id, (await db.EpgChannelDayCoverage.SingleAsync()).LatestAttemptJobId);
    }

    [Fact]
    public async Task RefreshRejectsChannelChangesDuringDownloadWithoutWritingAirings()
    {
        await using var postgres = PostgreSqlTestContainerBuilder.Create("mediadock_epg_channel_race").Build();
        await postgres.StartAsync();
        var options = new DbContextOptionsBuilder<MediaDockDbContext>().UseNpgsql(postgres.GetConnectionString()).Options;
        await using var db = new MediaDockDbContext(options);
        await db.Database.MigrateAsync();
        var now = new DateTimeOffset(2026, 12, 11, 0, 0, 0, TimeSpan.Zero);
        var job = new BackgroundJob { JobType = "epg_refresh", Trigger = "manual", Status = "queued", EnqueuedAt = now };
        db.BackgroundJobs.Add(job);
        await db.SaveChangesAsync();
        var source = new FixtureSource(async () =>
        {
            (await db.EpgChannels.SingleAsync(channel => channel.ExternalChannelId == "nova.bg")).IsActive = false;
            await db.SaveChangesAsync();
        });
        await Assert.ThrowsAsync<InvalidDataException>(() => new EpgRefreshService(db, source, new EpgFixtureImporter(db)).RefreshAsync(job.Id, now));
        Assert.Empty(await db.EpgAirings.ToArrayAsync());
    }

    [Fact]
    public async Task RefreshDoesNotRewriteAiringThatStartsDuringDownload()
    {
        await using var postgres = PostgreSqlTestContainerBuilder.Create("mediadock_epg_started_during_download").Build();
        await postgres.StartAsync();
        var options = new DbContextOptionsBuilder<MediaDockDbContext>().UseNpgsql(postgres.GetConnectionString()).Options;
        await using var db = new MediaDockDbContext(options);
        await db.Database.MigrateAsync();
        var before = new DateTimeOffset(2026, 12, 12, 7, 59, 0, TimeSpan.Zero);
        var importer = new EpgFixtureImporter(db);
        await using (var input = Compress("<tv><programme channel='btv.bg' start='20261212100000 +0200'><title>Old</title></programme></tv>"))
            await importer.ImportAsync(input, before);
        var job = new BackgroundJob { JobType = "epg_refresh", Trigger = "manual", Status = "queued", EnqueuedAt = before };
        db.BackgroundJobs.Add(job);
        await db.SaveChangesAsync();
        var clock = new MutableClock { Now = before };
        await new EpgRefreshService(db, new FixtureSource(), importer, clock).RefreshAsync(job.Id, before,
            beforeApply: _ => { clock.Now = before.AddMinutes(2); return Task.CompletedTask; });
        Assert.Equal("Old", (await db.EpgAirings.SingleAsync()).OriginalTitle);
    }

    private sealed class MutableClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; }
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class FixtureSource(Func<Task>? duringDownload = null) : IEpgSource
    {
        public IReadOnlySet<string>? RequestedChannels { get; private set; }

        public async Task<EpgDownloadResult> DownloadAsync(IReadOnlySet<string> activeChannelIds, CancellationToken cancellationToken = default)
        {
            RequestedChannels = activeChannelIds;
            if (duringDownload is not null) await duringDownload();
            await using var input = Compress("<tv><programme channel='btv.bg' start='20261212100000 +0200' stop='20261212110000 +0200'><title>Film</title></programme></tv>");
            return new EpgDownloadResult(await new XmltvSnapshotParser().ParseAsync(input, activeChannelIds, cancellationToken), 200, 1, "fixture");
        }
    }

    [Fact]
    public async Task FixtureReimportKeepsIdentityAndRejectsInvalidInputAtomically()
    {
        await using var postgres = PostgreSqlTestContainerBuilder.Create("mediadock_epg_import").Build();
        await postgres.StartAsync();
        var options = new DbContextOptionsBuilder<MediaDockDbContext>().UseNpgsql(postgres.GetConnectionString()).Options;
        await using var db = new MediaDockDbContext(options);
        await db.Database.MigrateAsync();
        var inactive = await db.EpgChannels.SingleAsync(channel => channel.ExternalChannelId == "nova.bg");
        inactive.IsActive = false;
        await db.SaveChangesAsync();
        const string xml = """
            <tv>
              <programme channel="btv.bg" start="20261212090000 +0200" stop="20261212100000 +0200"><title>Film</title><desc>Story</desc></programme>
              <programme channel="btv.bg" start="20261212100000 +0200"><title>Film</title><desc>Story</desc></programme>
              <programme channel="btv.bg" start="20261212110000 +0200"><title>Series - сезон 1 епизод 2</title><desc>Episode</desc></programme>
              <programme channel="nova.bg" start="20261212120000 +0200"><title>Inactive</title></programme>
            </tv>
            """;
        var now = new DateTimeOffset(2026, 12, 11, 0, 0, 0, TimeSpan.Zero);
        var importer = new EpgFixtureImporter(db);
        await using (var input = Compress(xml))
        {
            await importer.ImportAsync(input, now);
        }

        var firstAirings = await db.EpgAirings.AsNoTracking().OrderBy(item => item.StartsAt).ToArrayAsync();
        var firstTitles = await db.EpgTitles.AsNoTracking().OrderBy(item => item.Id).ToArrayAsync();
        Assert.Equal(3, firstAirings.Length);
        Assert.Equal(2, firstTitles.Length);
        Assert.Equal(firstAirings[0].TitleId, firstAirings[1].TitleId);
        Assert.NotNull(firstAirings[2].EpisodeId);

        var job = new BackgroundJob { JobType = "epg_refresh", Trigger = "manual", Status = "queued", EnqueuedAt = now };
        db.BackgroundJobs.Add(job);
        await db.SaveChangesAsync();
        await using (var input = Compress(xml))
        {
            var snapshot = await new XmltvSnapshotParser().ParseAsync(input, new HashSet<string> { "btv.bg" });
            await importer.ImportAsync(snapshot, now, job.Id);
        }

        Assert.Equal(firstAirings.Select(item => item.Id), await db.EpgAirings.OrderBy(item => item.StartsAt).Select(item => item.Id).ToArrayAsync());
        Assert.Equal(firstTitles.Select(item => item.Id), await db.EpgTitles.OrderBy(item => item.Id).Select(item => item.Id).ToArrayAsync());
        Assert.Single(await db.EpgEpisodes.ToListAsync());
        Assert.All(await db.EpgAirings.ToListAsync(), airing => Assert.Equal(job.Id, airing.LastImportJobId));
        Assert.All(await db.EpgChannelDayCoverage.ToListAsync(), day => Assert.Equal(job.Id, day.LatestAttemptJobId));
        var summary = await db.BackgroundJobEvents.SingleAsync(item => item.JobId == job.Id && item.EventCode == "epg_import_summary");
        using var diagnostic = JsonDocument.Parse(summary.DataJson!);
        var reasons = diagnostic.RootElement.GetProperty("channels").GetProperty("btv.bg").GetProperty("classifications").EnumerateArray().ToArray();
        var filmReason = Assert.Single(reasons, item => item.GetProperty("reason").GetString() == "no_series_marker");
        var seriesReason = Assert.Single(reasons, item => item.GetProperty("reason").GetString() == "episode_marker");
        Assert.Equal(firstAirings[0].TitleId, filmReason.GetProperty("titleId").GetInt64());
        Assert.Equal(2, filmReason.GetProperty("slotCount").GetInt32());
        Assert.Equal(firstAirings[2].TitleId, seriesReason.GetProperty("titleId").GetInt64());
        Assert.Equal(1, seriesReason.GetProperty("slotCount").GetInt32());
        await Assert.ThrowsAsync<InvalidDataException>(() => importer.ImportAsync(new MemoryStream([1, 2, 3]), now));
        Assert.Equal(3, await db.EpgAirings.CountAsync());
    }

    [Fact]
    public async Task DifferentDescriptionsOnSameChannelShareSeriesIdentityAcrossImports()
    {
        await using var postgres = PostgreSqlTestContainerBuilder.Create("mediadock_epg_description_series").Build();
        await postgres.StartAsync();
        var options = new DbContextOptionsBuilder<MediaDockDbContext>().UseNpgsql(postgres.GetConnectionString()).Options;
        await using var db = new MediaDockDbContext(options);
        await db.Database.MigrateAsync();
        var importer = new EpgFixtureImporter(db);
        var now = new DateTimeOffset(2026, 12, 11, 0, 0, 0, TimeSpan.Zero);
        const string first = "<tv><programme channel='btv.bg' start='20261212100000 +0200'><title>Investigation</title><desc>First</desc></programme></tv>";
        const string second = "<tv><programme channel='btv.bg' start='20261212110000 +0200'><title>Investigation</title><desc>Second</desc></programme></tv>";
        const string third = "<tv><programme channel='btv.bg' start='20261212120000 +0200'><title>Investigation</title><desc>Third</desc></programme></tv>";

        await using (var input = Compress(first)) { await importer.ImportAsync(input, now); }
        var originalId = (await db.EpgTitles.SingleAsync()).Id;
        var job = new BackgroundJob { JobType = "epg_refresh", Trigger = "manual", Status = "queued", EnqueuedAt = now };
        db.BackgroundJobs.Add(job);
        await db.SaveChangesAsync();
        await using (var input = Compress(second))
        {
            var snapshot = await new XmltvSnapshotParser().ParseAsync(input, new HashSet<string> { "btv.bg" });
            await importer.ImportAsync(snapshot, now, job.Id);
        }
        await using (var input = Compress(third)) { await importer.ImportAsync(input, now); }
        await using (var input = Compress(third)) { await importer.ImportAsync(input, now); }

        db.ChangeTracker.Clear();
        var title = await db.EpgTitles.SingleAsync();
        Assert.Equal(originalId, title.Id);
        Assert.Equal("series", title.AutomaticType);
        var airings = await db.EpgAirings.OrderBy(item => item.StartsAt).ToArrayAsync();
        Assert.Equal(3, airings.Length);
        Assert.All(airings, airing => Assert.Equal(title.Id, airing.TitleId));
        Assert.Equal(new[] { "First", "Second", "Third" }, airings.Select(item => item.Description));
        var summary = await db.BackgroundJobEvents.SingleAsync(item => item.JobId == job.Id && item.EventCode == "epg_import_summary");
        using var diagnostic = JsonDocument.Parse(summary.DataJson!);
        Assert.Equal(0, diagnostic.RootElement.GetProperty("identityConflicts").GetInt32());
        var reason = Assert.Single(diagnostic.RootElement.GetProperty("channels").GetProperty("btv.bg").GetProperty("classifications").EnumerateArray());
        Assert.Equal("multiple_descriptions", reason.GetProperty("reason").GetString());
        Assert.Equal(title.Id, reason.GetProperty("titleId").GetInt64());
    }

    [Fact]
    public async Task SeriesInferenceUsesNormalizedDescriptionsOnlyWithinTheSameChannel()
    {
        await using var postgres = PostgreSqlTestContainerBuilder.Create("mediadock_epg_local_descriptions").Build();
        await postgres.StartAsync();
        var options = new DbContextOptionsBuilder<MediaDockDbContext>().UseNpgsql(postgres.GetConnectionString()).Options;
        await using var db = new MediaDockDbContext(options);
        await db.Database.MigrateAsync();
        const string xml = """
            <tv>
              <programme channel="btv.bg" start="20261212100000 +0200"><title>Film</title><desc>Same story</desc></programme>
              <programme channel="btv.bg" start="20261212110000 +0200"><title>Film</title><desc> SAME   STORY </desc></programme>
              <programme channel="nova.bg" start="20261212120000 +0200"><title>Film</title><desc>Other story</desc></programme>
            </tv>
            """;
        await using (var input = Compress(xml)) { await new EpgFixtureImporter(db).ImportAsync(input, new DateTimeOffset(2026, 12, 11, 0, 0, 0, TimeSpan.Zero)); }
        var titles = await db.EpgTitles.OrderBy(item => item.Id).ToArrayAsync();
        Assert.Equal(2, titles.Length);
        Assert.All(titles, title => Assert.Equal("movie", title.AutomaticType));
        var airings = await db.EpgAirings.OrderBy(item => item.StartsAt).ToArrayAsync();
        Assert.Equal(airings[0].TitleId, airings[1].TitleId);
        Assert.NotEqual(airings[0].TitleId, airings[2].TitleId);
    }

    [Fact]
    public async Task DifferentDescriptionsInOneSnapshotShareOneSeries()
    {
        await using var postgres = PostgreSqlTestContainerBuilder.Create("mediadock_epg_batch_series").Build();
        await postgres.StartAsync();
        var options = new DbContextOptionsBuilder<MediaDockDbContext>().UseNpgsql(postgres.GetConnectionString()).Options;
        await using var db = new MediaDockDbContext(options);
        await db.Database.MigrateAsync();
        const string xml = """
            <tv>
              <programme channel="btv.bg" start="20261212100000 +0200"><title>Investigation</title><desc>First</desc></programme>
              <programme channel="btv.bg" start="20261212110000 +0200"><title>Investigation</title><desc>Second</desc></programme>
              <programme channel="btv.bg" start="20261212120000 +0200"><title>Investigation</title></programme>
            </tv>
            """;
        await using (var input = Compress(xml)) { await new EpgFixtureImporter(db).ImportAsync(input, new DateTimeOffset(2026, 12, 11, 0, 0, 0, TimeSpan.Zero)); }
        db.ChangeTracker.Clear();
        var title = await db.EpgTitles.SingleAsync();
        Assert.Equal("series", title.AutomaticType);
        var airings = await db.EpgAirings.ToArrayAsync();
        Assert.Equal(3, airings.Length);
        Assert.All(airings, airing => Assert.Equal(title.Id, airing.TitleId));
    }

    [Fact]
    public async Task ReclassifyConsolidatesExistingTitlesAndPreservesRelatedData()
    {
        await using var postgres = PostgreSqlTestContainerBuilder.Create("mediadock_epg_existing_series").Build();
        await postgres.StartAsync();
        var options = new DbContextOptionsBuilder<MediaDockDbContext>().UseNpgsql(postgres.GetConnectionString()).Options;
        await using var db = new MediaDockDbContext(options);
        await db.Database.MigrateAsync();
        var now = new DateTimeOffset(2026, 12, 11, 0, 0, 0, TimeSpan.Zero);
        var channelId = await db.EpgChannels.Where(item => item.ExternalChannelId == "btv.bg").Select(item => item.Id).SingleAsync();
        var first = new EpgTitle { Title = "Investigation", NormalizedName = "investigation", Description = "First" };
        var second = new EpgTitle { Title = "Investigation", NormalizedName = "investigation", Description = "Second", ManualType = "show" };
        var user = new User { NormalizedEmail = "epg-series@example.com", GivenName = "Test", FamilyName = "User", Status = "active", Role = "user", CreatedAt = now, UpdatedAt = now };
        db.EpgTitles.AddRange(first, second);
        db.Users.Add(user);
        await db.SaveChangesAsync();
        var firstEpisode = new EpgEpisode { TitleId = first.Id, SeasonNumber = 1, EpisodeNumber = 1, Description = "Episode" };
        var secondEpisode = new EpgEpisode { TitleId = second.Id, SeasonNumber = 1, EpisodeNumber = 1, Description = "Episode" };
        var nextEpisode = new EpgEpisode { TitleId = second.Id, SeasonNumber = 1, EpisodeNumber = 2, Description = "Next episode" };
        db.EpgEpisodes.AddRange(firstEpisode, secondEpisode, nextEpisode);
        await db.SaveChangesAsync();
        db.EpgTitleObservations.AddRange(
            new EpgTitleObservation { ChannelId = channelId, NormalizedName = first.NormalizedName, TitleId = first.Id },
            new EpgTitleObservation { ChannelId = channelId, NormalizedName = second.NormalizedName, TitleId = second.Id },
            new EpgTitleObservation { ChannelId = channelId, NormalizedName = "alternate name", TitleId = second.Id });
        db.EpgTitleKeys.Add(new EpgTitleKey { Kind = "description", Value = "legacy-key", TitleId = second.Id });
        db.EpgAirings.AddRange(
            new EpgAiring { ChannelId = channelId, TitleId = first.Id, EpisodeId = firstEpisode.Id, StartsAt = now.AddDays(-2), OriginalTitle = "Investigation", Description = "First" },
            new EpgAiring { ChannelId = channelId, TitleId = second.Id, EpisodeId = secondEpisode.Id, StartsAt = now.AddDays(-1), OriginalTitle = "Investigation", Description = "Second" },
            new EpgAiring { ChannelId = channelId, TitleId = second.Id, EpisodeId = nextEpisode.Id, StartsAt = now.AddDays(1), OriginalTitle = "Investigation", Description = "Second" });
        db.UserIgnoredEpgTitles.Add(new UserIgnoredEpgTitle { UserId = user.Id, TitleId = second.Id, CreatedAt = now });
        db.UserIgnoredEpgTitles.Add(new UserIgnoredEpgTitle { UserId = user.Id, TitleId = first.Id, CreatedAt = now.AddDays(1) });
        await db.SaveChangesAsync();

        var importer = new EpgFixtureImporter(db);
        Assert.Equal(1, await importer.ReclassifyExistingTitlesAsync());
        Assert.Equal(0, await importer.ReclassifyExistingTitlesAsync());
        db.ChangeTracker.Clear();
        var title = await db.EpgTitles.SingleAsync();
        Assert.Equal(first.Id, title.Id);
        Assert.Equal("series", title.AutomaticType);
        Assert.Equal("show", title.ManualType);
        var episodes = await db.EpgEpisodes.OrderBy(item => item.EpisodeNumber).ToArrayAsync();
        Assert.Equal(2, episodes.Length);
        Assert.Equal(firstEpisode.Id, episodes[0].Id);
        Assert.Equal("Next episode", episodes[1].Description);
        var airings = await db.EpgAirings.OrderBy(item => item.StartsAt).ToArrayAsync();
        Assert.All(airings, airing => Assert.Equal(title.Id, airing.TitleId));
        Assert.Equal(episodes[0].Id, airings[0].EpisodeId);
        Assert.Equal(episodes[0].Id, airings[1].EpisodeId);
        Assert.Equal(episodes[1].Id, airings[2].EpisodeId);
        Assert.Equal(title.Id, (await db.UserIgnoredEpgTitles.SingleAsync()).TitleId);
        Assert.Equal(now, (await db.UserIgnoredEpgTitles.SingleAsync()).CreatedAt);
        Assert.Equal(title.Id, (await db.EpgTitleKeys.SingleAsync(item => item.Value == "legacy-key")).TitleId);
        Assert.Equal(title.Id, (await db.EpgTitleObservations.SingleAsync(item => item.NormalizedName == "alternate name")).TitleId);
    }

    [Fact]
    public async Task ReclassifyDoesNotMergeConflictingManualTypesOrOtherChannels()
    {
        await using var postgres = PostgreSqlTestContainerBuilder.Create("mediadock_epg_series_conflicts").Build();
        await postgres.StartAsync();
        var options = new DbContextOptionsBuilder<MediaDockDbContext>().UseNpgsql(postgres.GetConnectionString()).Options;
        await using var db = new MediaDockDbContext(options);
        await db.Database.MigrateAsync();
        var channelId = await db.EpgChannels.Where(item => item.ExternalChannelId == "btv.bg").Select(item => item.Id).SingleAsync();
        var otherChannelId = await db.EpgChannels.Where(item => item.ExternalChannelId == "nova.bg").Select(item => item.Id).SingleAsync();
        var now = new DateTimeOffset(2026, 12, 11, 0, 0, 0, TimeSpan.Zero);
        var titles = new[]
        {
            new EpgTitle { Title = "Conflict", NormalizedName = "conflict", ManualType = "movie" },
            new EpgTitle { Title = "Conflict", NormalizedName = "conflict", ManualType = "show" },
            new EpgTitle { Title = "Shared", NormalizedName = "shared" },
            new EpgTitle { Title = "Shared", NormalizedName = "shared" },
            new EpgTitle { Title = "Manual film", NormalizedName = "manual film", ManualType = "movie" },
            new EpgTitle { Title = "Manual film", NormalizedName = "manual film" },
            new EpgTitle { Title = "Episode conflict", NormalizedName = "episode conflict" },
            new EpgTitle { Title = "Episode conflict", NormalizedName = "episode conflict" }
        };
        db.EpgTitles.AddRange(titles);
        await db.SaveChangesAsync();
        for (var index = 0; index < titles.Length; index++)
        {
            var title = titles[index];
            db.EpgTitleObservations.Add(new EpgTitleObservation { ChannelId = channelId, NormalizedName = title.NormalizedName, TitleId = title.Id });
            db.EpgAirings.Add(new EpgAiring { ChannelId = channelId, TitleId = title.Id, StartsAt = now.AddHours(index), OriginalTitle = title.Title, Description = index % 2 == 0 ? "First" : "Second" });
        }
        db.EpgTitleObservations.Add(new EpgTitleObservation { ChannelId = otherChannelId, NormalizedName = titles[2].NormalizedName, TitleId = titles[2].Id });
        db.EpgEpisodes.AddRange(
            new EpgEpisode { TitleId = titles[6].Id, SeasonNumber = 1, EpisodeNumber = 1, Description = "First episode" },
            new EpgEpisode { TitleId = titles[7].Id, SeasonNumber = 1, EpisodeNumber = 1, Description = "Different episode" });
        await db.SaveChangesAsync();

        Assert.Equal(0, await new EpgFixtureImporter(db).ReclassifyExistingTitlesAsync());
        db.ChangeTracker.Clear();
        Assert.Equal(8, await db.EpgTitles.CountAsync());
        Assert.Equal(8, await db.EpgAirings.Select(item => item.TitleId).Distinct().CountAsync());
    }

    [Fact]
    public async Task RepeatSuffixDoesNotCreateAnotherTitleIdentity()
    {
        await using var postgres = PostgreSqlTestContainerBuilder.Create("mediadock_epg_repeat_suffix").Build();
        await postgres.StartAsync();
        var options = new DbContextOptionsBuilder<MediaDockDbContext>().UseNpgsql(postgres.GetConnectionString()).Options;
        await using var db = new MediaDockDbContext(options);
        await db.Database.MigrateAsync();
        var now = new DateTimeOffset(2026, 12, 11, 0, 0, 0, TimeSpan.Zero);
        const string xml = """
            <tv>
              <programme channel="btv.bg" start="20261212100000 +0200"><title>## Извор на надежда – комедия, романтика</title></programme>
              <programme channel="btv.bg" start="20261212110000 +0200"><title>## Извор на надежда – комедия, романтика /п/</title></programme>
            </tv>
            """;

        await using (var input = Compress(xml))
        {
            await new EpgFixtureImporter(db).ImportAsync(input, now);
        }

        var airings = await db.EpgAirings.AsNoTracking().OrderBy(item => item.StartsAt).ToArrayAsync();
        var title = await db.EpgTitles.AsNoTracking().SingleAsync();
        Assert.Equal(2, airings.Length);
        Assert.All(airings, airing => Assert.Equal(title.Id, airing.TitleId));
        Assert.Equal("## Извор на надежда – комедия, романтика", title.Title);
        Assert.Equal(EpgTitleParser.Normalize(title.Title), title.NormalizedName);
    }

        [Fact]
        public async Task ReplacesOnlyProvenFutureIntervalsAndRetainsCoverageOnPartialInput()
        {
                await using var postgres = PostgreSqlTestContainerBuilder.Create("mediadock_epg_coverage").Build();
                await postgres.StartAsync();
                var options = new DbContextOptionsBuilder<MediaDockDbContext>().UseNpgsql(postgres.GetConnectionString()).Options;
                await using var db = new MediaDockDbContext(options);
                await db.Database.MigrateAsync();
                var importer = new EpgFixtureImporter(db);
                var now = new DateTimeOffset(2026, 12, 11, 0, 0, 0, TimeSpan.Zero);
                const string initial = """
                        <tv>
                            <programme channel="btv.bg" start="20261212100000 +0200" stop="20261212120000 +0200"><title>Old</title></programme>
                            <programme channel="nova.bg" start="20261212100000 +0200" stop="20261212120000 +0200"><title>Retained</title></programme>
                        </tv>
                        """;
                const string replacement = """
                        <tv>
                            <programme channel="btv.bg" start="20261212093000 +0200" stop="20261212110000 +0200"><title>New one</title></programme>
                            <programme channel="btv.bg" start="20261212110000 +0200" stop="20261212123000 +0200"><title>New two</title></programme>
                        </tv>
                        """;
                var firstJob = new BackgroundJob { JobType = "epg_refresh", Trigger = "manual", Status = "succeeded", EnqueuedAt = now, StartedAt = now, FinishedAt = now };
                var secondJob = new BackgroundJob { JobType = "epg_refresh", Trigger = "manual", Status = "queued", EnqueuedAt = now };
                db.BackgroundJobs.AddRange(firstJob, secondJob);
                await db.SaveChangesAsync();
                var channels = new HashSet<string> { "btv.bg", "nova.bg" };
                await using (var input = Compress(initial))
                    await importer.ImportAsync(await new XmltvSnapshotParser().ParseAsync(input, channels), now, firstJob.Id);
                await using (var input = Compress(replacement))
                    await importer.ImportAsync(await new XmltvSnapshotParser().ParseAsync(input, channels), now, secondJob.Id);

                Assert.Equal("replaced", (await db.EpgAirings.SingleAsync(item => item.OriginalTitle == "Old")).Status);
                Assert.Equal("active", (await db.EpgAirings.SingleAsync(item => item.OriginalTitle == "Retained")).Status);
                var novaId = await db.EpgChannels.Where(item => item.ExternalChannelId == "nova.bg").Select(item => item.Id).SingleAsync();
                var novaCoverage = await db.EpgChannelDayCoverage.SingleAsync(item => item.ChannelId == novaId);
                Assert.Equal(1, novaCoverage.AvailableSlotCount);
                Assert.Equal(0, novaCoverage.LatestAttemptSlotCount);
                Assert.NotEqual("[]", novaCoverage.AvailableIntervals);
                Assert.Equal("[]", novaCoverage.LatestAttemptIntervals);
                var events = await db.BackgroundJobEvents.Where(item => item.EventCode == "epg_import_summary").ToArrayAsync();
                using var first = JsonDocument.Parse(events.Single(item => item.JobId == firstJob.Id).DataJson!);
                using var second = JsonDocument.Parse(events.Single(item => item.JobId == secondJob.Id).DataJson!);
                var firstNova = first.RootElement.GetProperty("channels").GetProperty("nova.bg").GetProperty("coverage")[0];
                var secondNova = second.RootElement.GetProperty("channels").GetProperty("nova.bg").GetProperty("coverage")[0];
                Assert.Equal("2026-12-12", firstNova.GetProperty("date").GetString());
                Assert.Equal(1, firstNova.GetProperty("attempt").GetProperty("SlotCount").GetInt32());
                Assert.Single(firstNova.GetProperty("attempt").GetProperty("Intervals").EnumerateArray());
                Assert.Equal(JsonValueKind.Null, secondNova.GetProperty("attempt").ValueKind);
                Assert.Equal(1, secondNova.GetProperty("available").GetProperty("SlotCount").GetInt32());
        }

        [Fact]
        public async Task PromotesTemporaryIdentityAndConsolidatesDifferentDescriptions()
        {
            await using var postgres = PostgreSqlTestContainerBuilder.Create("mediadock_epg_identity").Build();
            await postgres.StartAsync();
            var options = new DbContextOptionsBuilder<MediaDockDbContext>().UseNpgsql(postgres.GetConnectionString()).Options;
            await using var db = new MediaDockDbContext(options);
            await db.Database.MigrateAsync();
            var importer = new EpgFixtureImporter(db);
            var now = new DateTimeOffset(2026, 12, 11, 0, 0, 0, TimeSpan.Zero);
            const string temporary = "<tv><programme channel='btv.bg' start='20261212100000 +0200'><title>Same</title></programme></tv>";
            const string confirmed = "<tv><programme channel='btv.bg' start='20261212110000 +0200'><title>Same</title><desc>First</desc></programme></tv>";
                const string conflict = """
                <tv>
                  <programme channel="btv.bg" start="20261212120000 +0200"><title>Same</title><desc>Second</desc></programme>
                </tv>
                """;
            await using (var input = Compress(temporary)) { await importer.ImportAsync(input, now); }
            var originalId = (await db.EpgAirings.SingleAsync()).TitleId;
            await using (var input = Compress(confirmed)) { await importer.ImportAsync(input, now); }
            Assert.All(await db.EpgAirings.ToListAsync(), airing => Assert.Equal(originalId, airing.TitleId));
            await using (var input = Compress(conflict)) { await importer.ImportAsync(input, now); }
            var airings = await db.EpgAirings.OrderBy(item => item.StartsAt).ToArrayAsync();
            Assert.All(airings, airing => Assert.Equal(originalId, airing.TitleId));
            Assert.Equal("series", (await db.EpgTitles.SingleAsync()).AutomaticType);
        }

        [Fact]
        public async Task UnknownRejectedDatePreventsProvenReplacement()
        {
            await using var postgres = PostgreSqlTestContainerBuilder.Create("mediadock_epg_rejected").Build();
            await postgres.StartAsync();
            var options = new DbContextOptionsBuilder<MediaDockDbContext>().UseNpgsql(postgres.GetConnectionString()).Options;
            await using var db = new MediaDockDbContext(options);
            await db.Database.MigrateAsync();
            var importer = new EpgFixtureImporter(db);
            var now = new DateTimeOffset(2026, 12, 11, 0, 0, 0, TimeSpan.Zero);
            const string initial = "<tv><programme channel='btv.bg' start='20261212100000 +0200' stop='20261212120000 +0200'><title>Old</title></programme></tv>";
            const string partial = """
                <tv>
                  <programme channel="btv.bg" start="20261212090000 +0200" stop="20261212130000 +0200"><title>New</title></programme>
                  <programme channel="btv.bg" start="invalid"><title>Rejected</title></programme>
                </tv>
                """;
            await using (var input = Compress(initial)) { await importer.ImportAsync(input, now); }
            await using (var input = Compress(partial)) { await importer.ImportAsync(input, now); }
            Assert.Equal("unconfirmed", (await db.EpgAirings.SingleAsync(item => item.OriginalTitle == "Old")).Status);
        }

        [Fact]
        public async Task CleanupUsesCalendarMonthAndPreservesTitleIdentities()
        {
            await using var postgres = PostgreSqlTestContainerBuilder.Create("mediadock_epg_retention").Build();
            await postgres.StartAsync();
            var options = new DbContextOptionsBuilder<MediaDockDbContext>().UseNpgsql(postgres.GetConnectionString()).Options;
            await using var db = new MediaDockDbContext(options);
            await db.Database.MigrateAsync();
            var importer = new EpgFixtureImporter(db);
            const string xml = """
                <tv>
                  <programme channel="btv.bg" start="20270227233000 +0200" stop="20270228003000 +0200"><title>Old</title></programme>
                  <programme channel="btv.bg" start="20270228003000 +0200" stop="20270228010000 +0200"><title>Retained</title></programme>
                </tv>
                """;
            await using (var input = Compress(xml))
            {
                await importer.ImportAsync(input, new DateTimeOffset(2027, 2, 26, 0, 0, 0, TimeSpan.Zero));
            }

            var maintenance = new EpgMaintenanceService(db, importer);
            var cleanupTime = new DateTimeOffset(2027, 3, 31, 12, 0, 0, TimeSpan.Zero);
            await maintenance.CleanupIfDueAsync(cleanupTime);
            await maintenance.CleanupIfDueAsync(cleanupTime.AddHours(1));
            db.ChangeTracker.Clear();
            Assert.Equal(cleanupTime, (await db.BackgroundSchedulerStates.SingleAsync(item => item.ScheduleName == "epg_retention_harrygg")).LastEvaluatedSlotUtc);
            Assert.Equal("Retained", (await db.EpgAirings.SingleAsync()).OriginalTitle);
            Assert.Equal(2, await db.EpgTitles.CountAsync());
            Assert.All(await db.EpgChannelDayCoverage.ToArrayAsync(), day => Assert.True(day.Date >= new DateOnly(2027, 2, 28)));
            var retainedDay = await db.EpgChannelDayCoverage.SingleAsync();
            var interval = Assert.Single(JsonSerializer.Deserialize<EpgCoverageInterval[]>(retainedDay.AvailableIntervals)!);
            Assert.Equal(new DateTimeOffset(2027, 2, 27, 22, 30, 0, TimeSpan.Zero), interval.StartsAt);
        }

        [Fact]
        public async Task ManualShowClassificationSurvivesNumberedEpisodesAndChangingDescriptions()
        {
            await using var postgres = PostgreSqlTestContainerBuilder.Create("mediadock_epg_manual").Build();
            await postgres.StartAsync();
            var options = new DbContextOptionsBuilder<MediaDockDbContext>().UseNpgsql(postgres.GetConnectionString()).Options;
            await using var db = new MediaDockDbContext(options);
            await db.Database.MigrateAsync();
            var importer = new EpgFixtureImporter(db);
            var now = new DateTimeOffset(2026, 12, 11, 0, 0, 0, TimeSpan.Zero);
            const string first = "<tv><programme channel='btv.bg' start='20261212100000 +0200'><title>Programme</title><desc>First</desc></programme></tv>";
            const string later = """
                <tv>
                  <programme channel="btv.bg" start="20261212110000 +0200"><title>Programme</title><desc>Changed</desc></programme>
                  <programme channel="btv.bg" start="20261212120000 +0200"><title>Programme - сезон 1 епизод 2</title><desc>Episode</desc></programme>
                </tv>
                """;
            await using (var input = Compress(first)) { await importer.ImportAsync(input, now); }
            var title = await db.EpgTitles.SingleAsync();
            var channelId = await db.EpgChannels.Where(channel => channel.ExternalChannelId == "btv.bg").Select(channel => channel.Id).SingleAsync();
            Assert.False(await importer.ClassifyAsync(title.Id, channelId, "show"));
            await using (var input = Compress(later)) { await importer.ImportAsync(input, now); }
            Assert.Equal("show", title.ManualType);
            Assert.Equal("series", title.AutomaticType);
            Assert.All(await db.EpgAirings.ToArrayAsync(), airing => Assert.Equal(title.Id, airing.TitleId));
            Assert.Single(await db.EpgEpisodes.ToArrayAsync());
            const string unmarked = "<tv><programme channel='btv.bg' start='20261212130000 +0200'><title>Programme</title><desc>Another</desc></programme></tv>";
            await using (var input = Compress(unmarked)) { await importer.ImportAsync(input, now); }
            Assert.All(await db.EpgAirings.ToArrayAsync(), airing => Assert.Equal(title.Id, airing.TitleId));
            Assert.False(await importer.ClassifyAsync(title.Id, channelId, null));
            Assert.Null(title.ManualType);
            Assert.Contains(await db.EpgTitleKeys.ToArrayAsync(), key => key.Kind == "series" && !key.ManualOnly);
        }

        [Fact]
        public async Task SummaryGroupsRepeatsAndKeepsUnconfirmedOnlyRows()
        {
            await using var postgres = PostgreSqlTestContainerBuilder.Create("mediadock_epg_summary").Build();
            await postgres.StartAsync();
            var options = new DbContextOptionsBuilder<MediaDockDbContext>().UseNpgsql(postgres.GetConnectionString()).Options;
            await using var db = new MediaDockDbContext(options);
            await db.Database.MigrateAsync();
            var importer = new EpgFixtureImporter(db);
            const string xml = """
                <tv>
                  <programme channel="btv.bg" start="20261212000000 +0200"><title>Film</title><desc>Story</desc></programme>
                  <programme channel="btv.bg" start="20261212010000 +0200"><title>Film</title><desc>Story</desc></programme>
                  <programme channel="btv.bg" start="20261212020000 +0200"><title>Film</title><desc>Story</desc></programme>
                  <programme channel="btv.bg" start="20261212030000 +0200"><title>Film</title><desc>Story</desc></programme>
                  <programme channel="btv.bg" start="20261212230000 +0200"><title>Film</title><desc>Story</desc></programme>
                  <programme channel="btv.bg" start="20261212120000 +0200"><title>Uncertain</title></programme>
                  <programme channel="btv.bg" start="20261213000000 +0200"><title>Outside</title></programme>
                </tv>
                """;
            await using (var input = Compress(xml)) { await importer.ImportAsync(input, new DateTimeOffset(2026, 12, 11, 0, 0, 0, TimeSpan.Zero)); }
            (await db.EpgAirings.SingleAsync(item => item.OriginalTitle == "Uncertain")).Status = "unconfirmed";
            await db.SaveChangesAsync();
            var rows = await new EpgSummaryReader(db).ReadAsync(new DateOnly(2026, 12, 12), new DateOnly(2026, 12, 12));
            Assert.Equal(2, rows.Count);
            Assert.Equal(5, rows.Single(item => item.Title == "Film").AiringCount);
            var uncertain = rows.Single(item => item.Title == "Uncertain");
            Assert.Equal(0, uncertain.AiringCount);
            Assert.True(uncertain.HasUnconfirmed);
            var film = rows.Single(item => item.Title == "Film");
            var details = await new EpgSummaryReader(db).ReadAiringsAsync(film.TitleId, film.ChannelId,
                new DateOnly(2026, 12, 12), new DateOnly(2026, 12, 12));
            Assert.Equal(5, details.Count);
            Assert.Equal(new DateTimeOffset(2026, 12, 11, 22, 0, 0, TimeSpan.Zero), details[0].StartsAt);
            Assert.Equal(new DateTimeOffset(2026, 12, 12, 21, 0, 0, TimeSpan.Zero), details[^1].StartsAt);
        }

        [Fact]
        public async Task DatabaseFailureRollsBackEarlierWrites()
        {
            await using var postgres = PostgreSqlTestContainerBuilder.Create("mediadock_epg_rollback").Build();
            await postgres.StartAsync();
            var options = new DbContextOptionsBuilder<MediaDockDbContext>().UseNpgsql(postgres.GetConnectionString()).Options;
            await using var db = new MediaDockDbContext(options);
            await db.Database.MigrateAsync();
            var importer = new EpgFixtureImporter(db);
            var xml = $"<tv><programme channel='btv.bg' start='20261212100000 +0200'><title>Valid</title></programme><programme channel='btv.bg' start='20261212110000 +0200'><title>{new string('X', 1001)}</title></programme></tv>";
            await using (var input = Compress(xml))
            {
                await Assert.ThrowsAsync<DbUpdateException>(() => importer.ImportAsync(input, new DateTimeOffset(2026, 12, 11, 0, 0, 0, TimeSpan.Zero)));
            }

            db.ChangeTracker.Clear();
            Assert.Empty(await db.EpgTitles.ToArrayAsync());
            Assert.Empty(await db.EpgAirings.ToArrayAsync());
            Assert.Empty(await db.EpgTitleKeys.ToArrayAsync());
        }

        [Fact]
        public async Task ConflictingManualClassificationDoesNotClaimLocalKey()
        {
            await using var postgres = PostgreSqlTestContainerBuilder.Create("mediadock_epg_manual_conflict").Build();
            await postgres.StartAsync();
            var options = new DbContextOptionsBuilder<MediaDockDbContext>().UseNpgsql(postgres.GetConnectionString()).Options;
            await using var db = new MediaDockDbContext(options);
            await db.Database.MigrateAsync();
            var importer = new EpgFixtureImporter(db);
                        const string xml = "<tv><programme channel='btv.bg' start='20261212100000 +0200'><title>Same</title><desc>First</desc></programme></tv>";
            await using (var input = Compress(xml)) { await importer.ImportAsync(input, new DateTimeOffset(2026, 12, 11, 0, 0, 0, TimeSpan.Zero)); }
            var title = await db.EpgTitles.OrderBy(item => item.Id).FirstAsync();
            var channelId = await db.EpgChannels.Where(channel => channel.ExternalChannelId == "btv.bg").Select(channel => channel.Id).SingleAsync();
                        var other = new EpgTitle { Title = title.Title, NormalizedName = title.NormalizedName };
                        db.EpgTitles.Add(other);
                        await db.SaveChangesAsync();
                        db.EpgTitleObservations.Add(new EpgTitleObservation { ChannelId = channelId, NormalizedName = other.NormalizedName, TitleId = other.Id });
                        await db.SaveChangesAsync();
            Assert.True(await importer.ClassifyAsync(title.Id, channelId, "show"));
            Assert.Equal("show", title.ManualType);
            Assert.DoesNotContain(await db.EpgTitleKeys.ToArrayAsync(), key => key.Kind == "series");
        }

        [Fact]
        public async Task BatchOrderDoesNotPromoteAmbiguousIdentityOrRewriteStartedAiring()
        {
                await using var postgres = PostgreSqlTestContainerBuilder.Create("mediadock_epg_batch_order").Build();
                await postgres.StartAsync();
                var options = new DbContextOptionsBuilder<MediaDockDbContext>().UseNpgsql(postgres.GetConnectionString()).Options;
                await using var db = new MediaDockDbContext(options);
                await db.Database.MigrateAsync();
                var importer = new EpgFixtureImporter(db);
                var now = new DateTimeOffset(2026, 12, 12, 9, 0, 0, TimeSpan.Zero);
                const string initial = """
                        <tv>
                            <programme channel="btv.bg" start="20261212100000 +0200"><title>Same</title></programme>
                            <programme channel="nova.bg" start="20261212100000 +0200"><title>Same</title></programme>
                        </tv>
                        """;
                const string batch = """
                        <tv>
                            <programme channel="btv.bg" start="20261212130000 +0200"><title>Same</title><desc>Second</desc></programme>
                            <programme channel="btv.bg" start="20261212120000 +0200"><title>Same</title><desc>First</desc></programme>
                            <programme channel="btv.bg" start="20261212100000 +0200"><title>Changed</title></programme>
                            <programme channel="nova.bg" start="20261212120000 +0200"><title>Same</title><desc>First</desc></programme>
                            <programme channel="nova.bg" start="20261212130000 +0200"><title>Same</title><desc>Second</desc></programme>
                        </tv>
                        """;
                await using (var input = Compress(initial)) { await importer.ImportAsync(input, now); }
                var original = await db.EpgAirings.OrderBy(item => item.ChannelId).ToArrayAsync();
                var job = new BackgroundJob { JobType = "epg_refresh", Trigger = "manual", Status = "queued", EnqueuedAt = now };
                db.BackgroundJobs.Add(job);
                await db.SaveChangesAsync();
                await using (var input = Compress(batch))
                {
                    var snapshot = await new XmltvSnapshotParser().ParseAsync(input, new HashSet<string> { "btv.bg", "nova.bg" });
                    await importer.ImportAsync(snapshot, now, job.Id);
                }
                var airings = await db.EpgAirings.ToArrayAsync();
                Assert.Equal("Same", airings.Single(item => item.Id == original[0].Id).OriginalTitle);
                Assert.Equal(original[0].TitleId, airings.Single(item => item.Id == original[0].Id).TitleId);
                Assert.Equal(original[1].TitleId, airings.Single(item => item.Id == original[1].Id).TitleId);
                var firstIds = airings.Where(item => item.Description == "First").Select(item => item.TitleId).Distinct().ToArray();
                var secondIds = airings.Where(item => item.Description == "Second").Select(item => item.TitleId).Distinct().ToArray();
                Assert.Single(firstIds);
                Assert.Single(secondIds);
                Assert.NotEqual(firstIds[0], secondIds[0]);
                Assert.DoesNotContain(firstIds[0], original.Select(item => item.TitleId));
                Assert.DoesNotContain(secondIds[0], original.Select(item => item.TitleId));
                var importEvent = await db.BackgroundJobEvents.SingleAsync(item => item.JobId == job.Id && item.EventCode == "epg_import_summary");
                using var diagnostic = JsonDocument.Parse(importEvent.DataJson!);
                Assert.Equal(2, diagnostic.RootElement.GetProperty("identityConflicts").GetInt32());
        }

        private static MemoryStream Compress(string xml)
    {
        var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionMode.Compress, leaveOpen: true))
        {
            gzip.Write(Encoding.UTF8.GetBytes(xml));
        }

        output.Position = 0;
        return output;
    }
}