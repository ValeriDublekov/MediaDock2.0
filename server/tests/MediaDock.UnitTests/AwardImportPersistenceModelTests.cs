using MediaDock.Infrastructure.Persistence;
using MediaDock.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace MediaDock.UnitTests;

public sealed class AwardImportPersistenceModelTests
{
    [Fact]
    public void CategoryBindingsAreUniqueSourceScopedAndRestrictive()
    {
        var options = new DbContextOptionsBuilder<MediaDockDbContext>()
            .UseNpgsql("Host=localhost;Database=unused;Username=unused;Password=unused").Options;
        using var context = new MediaDockDbContext(options);
        var category = context.Model.FindEntityType(typeof(AwardCategoryDefinition))!;
        var participation = context.Model.FindEntityType(typeof(AwardCategoryParticipation))!;
        var binding = context.Model.FindEntityType(typeof(AwardCategoryWeightBinding))!;

        Assert.Contains(category.GetIndexes(), index => index.IsUnique
            && index.Properties.Select(property => property.Name).SequenceEqual(["Source", "StableKey"]));
        Assert.Equal(["CategoryId"], participation.FindPrimaryKey()!.Properties.Select(property => property.Name));
        Assert.Contains(binding.GetIndexes(), index => index.IsUnique
            && index.Properties.Select(property => property.Name).SequenceEqual(["WeightId"]));
        Assert.Equal(2, binding.GetForeignKeys().Count());
        Assert.All(binding.GetForeignKeys(), key =>
        {
            Assert.Equal(DeleteBehavior.Restrict, key.DeleteBehavior);
            Assert.Equal("Source", key.Properties[1].Name);
        });
        Assert.Contains("stable_key <> 'award_other'", context.Database.GenerateCreateScript());
        var aliases = context.Model.FindEntityType(typeof(AwardCategoryAliasRevisionEntity))!;
        var aliasForeignKey = Assert.Single(aliases.GetForeignKeys());
        Assert.Equal(["CategoryId", "Source"], aliasForeignKey.Properties.Select(property => property.Name));
        Assert.Equal(DeleteBehavior.Restrict, aliasForeignKey.DeleteBehavior);
    }

    [Fact]
    public void LegacyOwnersAndEditionsRemainSourceScopedAndDistinct()
    {
        var options = new DbContextOptionsBuilder<MediaDockDbContext>()
            .UseNpgsql("Host=localhost;Database=unused;Username=unused;Password=unused").Options;
        using var context = new MediaDockDbContext(options);
        var edition = context.Model.FindEntityType(typeof(AwardEditionEntity))!;
        var nomination = context.Model.FindEntityType(typeof(AwardNominationEntity))!;

        Assert.True(edition.FindProperty("CeremonyYear")!.IsNullable);
        Assert.Contains(edition.GetIndexes(), index => index.IsUnique
            && index.Properties.Select(property => property.Name).SequenceEqual(["Source", "EventId", "EditionId"]));
        Assert.Contains(nomination.GetIndexes(), index => index.IsUnique
            && index.Properties.Select(property => property.Name).SequenceEqual(["Source", "ExternalId"]));
        Assert.All(nomination.GetForeignKeys(), key => Assert.Equal(DeleteBehavior.Restrict, key.DeleteBehavior));
        Assert.Equal(4, nomination.GetForeignKeys().Count());
        var script = context.Database.GenerateCreateScript();
        Assert.Contains("ck_award_nominations_owner", script);
        Assert.Contains("golden_globe_nomination_id IS NOT NULL", script);
        Assert.Contains("outcome IS NULL", script);
    }

    [Fact]
    public void ObservationsKeepUnresolvedCardsAndCaptureEvidence()
    {
        var options = new DbContextOptionsBuilder<MediaDockDbContext>()
            .UseNpgsql("Host=localhost;Database=unused;Username=unused;Password=unused").Options;
        using var context = new MediaDockDbContext(options);
        var card = context.Model.FindEntityType(typeof(AwardCardObservationEntity))!;
        var capture = context.Model.FindEntityType(typeof(AwardCaptureEntity))!;
        Assert.True(card.FindProperty("NominationId")!.IsNullable);
        Assert.Contains(capture.GetIndexes(), index => index.IsUnique
            && index.Properties.Select(property => property.Name).SequenceEqual(["EditionId", "InputSha256"]));
        Assert.All(card.GetForeignKeys(), key => Assert.Equal(DeleteBehavior.Restrict, key.DeleteBehavior));
        Assert.All(card.GetForeignKeys(), key => Assert.Equal(["EditionId", "Source"], key.Properties.Skip(1).Select(property => property.Name)));
        var script = context.Database.GenerateCreateScript();
        Assert.Contains("'navigation_only', 'rendered_empty', 'partial', 'complete'", script);
        Assert.Contains("identity_namespace IS NOT NULL AND identity_key IS NOT NULL", script);
    }

    [Fact]
    public void WorksCreditsAndLegacyAliasesRetainSeparateIdentities()
    {
        var options = new DbContextOptionsBuilder<MediaDockDbContext>()
            .UseNpgsql("Host=localhost;Database=unused;Username=unused;Password=unused").Options;
        using var context = new MediaDockDbContext(options);
        var work = context.Model.FindEntityType(typeof(AwardNominationWorkEntity))!;
        var alias = context.Model.FindEntityType(typeof(AwardNominationAliasEntity))!;
        Assert.True(work.FindProperty("OscarMovieId")!.IsNullable);
        Assert.True(work.FindProperty("GoldenGlobeTitleId")!.IsNullable);
        Assert.Contains(alias.GetIndexes(), index => index.IsUnique
            && index.Properties.Select(property => property.Name).SequenceEqual(["Source", "Namespace", "Key"]));
        Assert.Equal(DeleteBehavior.Restrict, Assert.Single(alias.GetForeignKeys()).DeleteBehavior);
        var script = context.Database.GenerateCreateScript();
        Assert.Contains("ck_award_works_source", script);
        Assert.Contains("ux_award_credits_nomination_ordinal", script);
    }

    [Fact]
    public void DowngradeRefusesToDiscardAnyAwardImportData()
    {
        var options = new DbContextOptionsBuilder<MediaDockDbContext>()
            .UseNpgsql("Host=localhost;Database=unused;Username=unused;Password=unused").Options;
        using var context = new MediaDockDbContext(options);
        var script = context.GetService<IMigrator>().GenerateScript("20261217145530_AddAwardImportArchive", "20261214121754_AddUserIgnoredEpgTitles");
        Assert.Contains("Cannot remove award import data", script);
        Assert.Contains("EXISTS (SELECT 1 FROM award_nomination_revisions)", script);
        Assert.True(script.IndexOf("Cannot remove award import data", StringComparison.Ordinal)
            < script.IndexOf("DROP TABLE award_card_observations", StringComparison.Ordinal));
    }

    [Fact]
    public void CeremonyYearDowngradeDoesNotInventMissingYears()
    {
        var options = new DbContextOptionsBuilder<MediaDockDbContext>()
            .UseNpgsql("Host=localhost;Database=unused;Username=unused;Password=unused").Options;
        using var context = new MediaDockDbContext(options);
        var script = context.GetService<IMigrator>().GenerateScript("20261217152248_AllowUnknownAwardCeremonyYear", "20261217145530_AddAwardImportArchive");
        Assert.Contains("Cannot require ceremony year while award editions have unknown years", script);
        Assert.DoesNotContain("SET ceremony_year = 0", script);
    }
}