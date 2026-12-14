using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using MediaDock.Api.BackgroundJobs;
using MediaDock.Api.Common;
using MediaDock.Api.Epg;
using MediaDock.Infrastructure.Epg;
using MediaDock.Infrastructure.Persistence.Entities;
using MediaDock.Application.Epg;

namespace MediaDock.IntegrationTests;

[Trait("Category", "Api")]
public sealed class EpgApiTests
{
    [Fact]
    public async Task StatusDistinguishesSuccessfulAndPartiallyAppliedImports()
    {
        await using var host = await CatalogApiTestHost.CreateAsync("mediadock_epg_status");
        var first = new DateTimeOffset(2026, 12, 11, 0, 0, 0, TimeSpan.Zero);
        var second = first.AddDays(1);
        host.Db.BackgroundJobs.AddRange(
            new BackgroundJob { JobType = "epg_refresh", Trigger = "manual", Status = "succeeded", EnqueuedAt = first, StartedAt = first, FinishedAt = first },
            new BackgroundJob { JobType = "epg_refresh", Trigger = "manual", Status = "partial", EnqueuedAt = second, StartedAt = second, FinishedAt = second });
        await host.Db.SaveChangesAsync();

        var status = await host.Client.GetFromJsonAsync<EpgStatusResponse>("/api/epg/status");
        Assert.True(status!.HasData);
        Assert.Equal("partial", status.LastAttemptStatus);
        Assert.Equal(second, status.LastAppliedAt);
        Assert.Equal(first, status.LastSuccessfulAt);
    }

    [Fact]
    public async Task SummaryUsesSearchRateLimit()
    {
        await using var host = await CatalogApiTestHost.CreateAsync("mediadock_epg_rate_limit", new Dictionary<string, string?>
        {
            ["AbuseControls:RateLimits:Search:PermitLimit"] = "1",
            ["AbuseControls:RateLimits:Search:WindowSeconds"] = "60"
        });
        Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync("/api/epg/summary")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await host.Client.GetAsync("/api/epg/summary")).StatusCode);
    }

    [Fact]
    public async Task CoverageMarksChannelMissingFromLatestAttemptAsPreviousRefresh()
    {
        await using var host = await CatalogApiTestHost.CreateAsync("mediadock_epg_coverage_api");
        var now = DateTimeOffset.UtcNow;
        var channels = new HashSet<string> { "btv.bg", "nova.bg" };
        var importer = new EpgFixtureImporter(host.Db);
        async Task<long> Apply(string xml)
        {
            var job = new BackgroundJob { JobType = "epg_refresh", Trigger = "manual", Status = "queued", EnqueuedAt = now };
            host.Db.BackgroundJobs.Add(job);
            await host.Db.SaveChangesAsync();
            using var buffer = new MemoryStream();
            using (var gzip = new GZipStream(buffer, CompressionMode.Compress, true)) gzip.Write(Encoding.UTF8.GetBytes(xml));
            buffer.Position = 0;
            var snapshot = await new XmltvSnapshotParser().ParseAsync(buffer, channels);
            await importer.ImportAsync(snapshot, now, job.Id);
            job.Status = "succeeded";
            job.StartedAt = now;
            job.FinishedAt = now;
            await host.Db.SaveChangesAsync();
            return job.Id;
        }
        const string btv = "<programme channel='btv.bg' start='20991212100000 +0200' stop='20991212110000 +0200'><title>Film</title></programme>";
        const string nova = "<programme channel='nova.bg' start='20991212100000 +0200' stop='20991212110000 +0200'><title>Film</title></programme>";
        var firstJobId = await Apply($"<tv>{btv}{nova}</tv>");
        await Apply($"<tv>{btv}</tv>");
        var channelsResponse = await host.Client.GetFromJsonAsync<EpgChannelResponse[]>("/api/epg/channels");
        var coverage = await host.Client.GetFromJsonAsync<EpgCoverageResponse[]>("/api/epg/coverage?from=2099-12-12&to=2099-12-12");
        var btvId = channelsResponse!.Single(item => item.Name == "bTV").Id;
        var novaId = channelsResponse.Single(item => item.Name == "Nova TV").Id;
        Assert.False(coverage!.Single(item => item.ChannelId == btvId).FromPreviousRefresh);
        Assert.True(coverage.Single(item => item.ChannelId == novaId).FromPreviousRefresh);
        var events = await host.Client.GetFromJsonAsync<BackgroundJobEventsResponse>($"/api/background-jobs/{firstJobId}/events?afterId=0&pageSize=1");
        var summary = Assert.Single(events!.Items);
        Assert.Equal("epg_import_summary", summary.EventCode);
        var historical = summary.Data!.Value.GetProperty("channels").GetProperty("nova.bg").GetProperty("coverage")[0];
        Assert.Equal(1, historical.GetProperty("attempt").GetProperty("SlotCount").GetInt32());
    }

    [Fact]
    public async Task TitleSummaryGroupsAcrossChannelsBeforePaging()
    {
        await using var host = await CatalogApiTestHost.CreateAsync("mediadock_epg_title_summary");
        var xml = "<tv>" +
            "<programme channel='btv.bg' start='20991212100000 +0200'><title>Film</title><desc>Story</desc></programme>" +
            "<programme channel='nova.bg' start='20991212120000 +0200'><title>Film</title><desc>Story</desc></programme>" +
            "<programme channel='btv.bg' start='20991212110000 +0200'><title>Other</title></programme></tv>";
        using var buffer = new MemoryStream();
        using (var gzip = new GZipStream(buffer, CompressionMode.Compress, true)) gzip.Write(Encoding.UTF8.GetBytes(xml));
        buffer.Position = 0;
        await new EpgFixtureImporter(host.Db).ImportAsync(buffer, DateTimeOffset.UtcNow);
        const string query = "from=2099-12-12&to=2099-12-12&groupByTitle=true";
        var page = await host.Client.GetFromJsonAsync<PageResponse<EpgTitleSummaryRow>>($"/api/epg/summary?{query}&pageSize=1");
        var film = Assert.Single(page!.Items);
        Assert.Equal(2, page.TotalCount);
        Assert.Equal("Film", film.Title);
        Assert.Equal(2, film.AiringCount);
        Assert.Equal(new DateTimeOffset(2099, 12, 12, 8, 0, 0, TimeSpan.Zero), film.NextStartsAt);
        var details = await host.Client.GetFromJsonAsync<EpgAiringDetail[]>($"/api/epg/titles/{film.TitleId}/airings?from=2099-12-12&to=2099-12-12");
        Assert.Equal(2, details!.Select(item => item.ChannelId).Distinct().Count());
        var filtered = await host.Client.GetFromJsonAsync<PageResponse<EpgTitleSummaryRow>>($"/api/epg/summary?{query}&channelId={film.ChannelId}&search=Film");
        Assert.Equal(1, Assert.Single(filtered!.Items).AiringCount);
        var second = await host.Client.GetFromJsonAsync<PageResponse<EpgTitleSummaryRow>>($"/api/epg/summary?{query}&pageSize=1&page=2");
        Assert.Equal("Other", Assert.Single(second!.Items).Title);
        var (ongoing, _) = await new EpgSummaryReader(host.Db).ReadTitlePageAsync(new DateOnly(2099, 12, 12), new DateOnly(2099, 12, 12),
            null, null, null, 1, 10, new DateTimeOffset(2099, 12, 12, 9, 30, 0, TimeSpan.Zero));
        Assert.Equal("Film", ongoing[0].Title);
        Assert.Equal(new DateTimeOffset(2099, 12, 12, 10, 0, 0, TimeSpan.Zero), ongoing[0].NextStartsAt);
        Assert.Equal("Other", ongoing[1].Title);
    }

    [Fact]
    public async Task SummaryGroupsAiringsAndClassificationPersists()
    {
        await using var host = await CatalogApiTestHost.CreateAsync("mediadock_epg_api");
        var empty = await host.Client.GetFromJsonAsync<EpgStatusResponse>("/api/epg/status");
        Assert.False(empty!.HasData);
        var xml = "<tv>" + string.Concat(Enumerable.Range(0, 5).Select(hour =>
            $"<programme channel='btv.bg' start='20261212{hour:00}0000 +0200'><title>Film</title><desc>Story</desc></programme>")) +
            "<programme channel='btv.bg' start='20261212120000 +0200'><title>Uncertain</title></programme></tv>";
        using var buffer = new MemoryStream();
        using (var gzip = new GZipStream(buffer, CompressionMode.Compress, true)) gzip.Write(Encoding.UTF8.GetBytes(xml));
        buffer.Position = 0;
        await new EpgFixtureImporter(host.Db).ImportAsync(buffer, new DateTimeOffset(2026, 12, 11, 0, 0, 0, TimeSpan.Zero));
        (await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.SingleAsync(host.Db.EpgAirings, airing => airing.OriginalTitle == "Uncertain")).Status = "unconfirmed";
        await host.Db.SaveChangesAsync();
        Assert.True((await host.Client.GetFromJsonAsync<EpgStatusResponse>("/api/epg/status"))!.HasData);
        var response = await host.Client.GetFromJsonAsync<PageResponse<EpgSummaryRow>>("/api/epg/summary?from=2026-12-12&to=2026-12-12");
        var row = response!.Items.Single(item => item.Title == "Film");
        Assert.Equal(5, row.AiringCount);
        var uncertain = response.Items.Single(item => item.Title == "Uncertain");
        Assert.Equal(0, uncertain.AiringCount);
        Assert.True(uncertain.HasUnconfirmed);
        var secondPage = await host.Client.GetFromJsonAsync<PageResponse<EpgSummaryRow>>("/api/epg/summary?from=2026-12-12&to=2026-12-12&page=2&pageSize=1");
        Assert.Equal(2, secondPage!.TotalCount);
        Assert.Equal("Uncertain", Assert.Single(secondPage.Items).Title);
        var searched = await host.Client.GetFromJsonAsync<PageResponse<EpgSummaryRow>>("/api/epg/summary?from=2026-12-12&to=2026-12-12&search=fIlM");
        Assert.Equal("Film", Assert.Single(searched!.Items).Title);
        var literalWildcard = await host.Client.GetFromJsonAsync<PageResponse<EpgSummaryRow>>("/api/epg/summary?from=2026-12-12&to=2026-12-12&search=%25");
        Assert.Empty(literalWildcard!.Items);
        var uncertainDetails = await host.Client.GetFromJsonAsync<EpgAiringDetail[]>($"/api/epg/titles/{uncertain.TitleId}/airings?channelId={uncertain.ChannelId}&from=2026-12-12&to=2026-12-12");
        Assert.Equal("unconfirmed", Assert.Single(uncertainDetails!).Status);
        var details = await host.Client.GetFromJsonAsync<EpgAiringDetail[]>($"/api/epg/titles/{row.TitleId}/airings?channelId={row.ChannelId}&from=2026-12-12&to=2026-12-12");
        Assert.Equal(5, details!.Length);
        var coverage = await host.Client.GetFromJsonAsync<EpgCoverageResponse[]>("/api/epg/coverage?from=2026-12-12&to=2026-12-12");
        Assert.Equal(12, coverage!.Length);
        Assert.Equal("partial", Assert.Single(coverage, item => item.ChannelId == row.ChannelId).Status);
        Assert.Equal(11, coverage.Count(item => item.Status == "none"));
        var classification = await host.Client.PatchAsJsonAsync($"/api/epg/titles/{row.TitleId}/classification", new { channelId = row.ChannelId, type = "show" });
        Assert.Equal(HttpStatusCode.OK, classification.StatusCode);
        var shows = await host.Client.GetFromJsonAsync<PageResponse<EpgSummaryRow>>("/api/epg/summary?from=2026-12-12&to=2026-12-12&type=show");
        Assert.Single(shows!.Items);
        Assert.Equal(HttpStatusCode.BadRequest, (await host.Client.GetAsync("/api/epg/summary?from=2026-12-13&to=2026-12-12")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await host.Client.GetAsync("/api/epg/summary?type=invalid")).StatusCode);
    }

    [Fact]
    public async Task ReclassifiesExistingTitlesFromStoredOriginalTitlesAndPreservesManualTypes()
    {
        await using var host = await CatalogApiTestHost.CreateAsync("mediadock_epg_reclassify");
        var channelId = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.SingleAsync(
            host.Db.EpgChannels.Where(channel => channel.ExternalChannelId == "btv.bg").Select(channel => channel.Id));
        var marked = new EpgTitle { Title = "Ловци на трофеи: Реставраторите", NormalizedName = "ловци на трофеи: реставраторите" };
        var manuallyClassified = new EpgTitle
        {
            Title = "Долината на любовта",
            NormalizedName = "долината на любовта",
            ManualType = "show"
        };
        var unmarked = new EpgTitle { Title = "Малкълм", NormalizedName = "малкълм" };
        host.Db.EpgTitles.AddRange(marked, manuallyClassified, unmarked);
        await host.Db.SaveChangesAsync();
        host.Db.EpgAirings.AddRange(
            new EpgAiring
            {
                ChannelId = channelId,
                TitleId = marked.Id,
                StartsAt = new DateTimeOffset(2026, 12, 14, 10, 0, 0, TimeSpan.Zero),
                OriginalTitle = "Ловци на трофеи: Реставраторите , сезон 1 , епизод 1"
            },
            new EpgAiring
            {
                ChannelId = channelId,
                TitleId = manuallyClassified.Id,
                StartsAt = new DateTimeOffset(2026, 12, 14, 11, 0, 0, TimeSpan.Zero),
                OriginalTitle = "## Долината на любовта (премиера) – сериен филм"
            },
            new EpgAiring
            {
                ChannelId = channelId,
                TitleId = unmarked.Id,
                StartsAt = new DateTimeOffset(2026, 12, 14, 12, 0, 0, TimeSpan.Zero),
                OriginalTitle = "Малкълм"
            });
        await host.Db.SaveChangesAsync();

        var response = await host.Client.PostAsync("/api/epg/reclassify-existing-titles", content: null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, (await response.Content.ReadFromJsonAsync<EpgReclassifyTitlesResponse>())!.UpdatedCount);

        host.Db.ChangeTracker.Clear();
        var titles = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.ToDictionaryAsync(
            host.Db.EpgTitles, title => title.Id);
        Assert.Equal("series", titles[marked.Id].AutomaticType);
        Assert.Equal("series", titles[manuallyClassified.Id].AutomaticType);
        Assert.Equal("show", titles[manuallyClassified.Id].ManualType);
        Assert.Equal("movie", titles[unmarked.Id].AutomaticType);

        var repeated = await host.Client.PostAsync("/api/epg/reclassify-existing-titles", content: null);
        Assert.Equal(0, (await repeated.Content.ReadFromJsonAsync<EpgReclassifyTitlesResponse>())!.UpdatedCount);
    }
}