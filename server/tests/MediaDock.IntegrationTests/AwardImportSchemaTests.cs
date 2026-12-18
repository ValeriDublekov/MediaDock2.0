using System.Security.Cryptography;
using System.Text.Json;
using MediaDock.Application.AwardImports;
using MediaDock.Infrastructure.Persistence;
using MediaDock.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.VisualBasic.FileIO;
using Npgsql;

namespace MediaDock.IntegrationTests;

[Trait("Category", "Persistence")]
public sealed class AwardImportSchemaTests
{
    private const string PreviousMigration = "20261214121754_AddUserIgnoredEpgTitles";
    private const string AwardMigration = "20261217145530_AddAwardImportArchive";
    private const string LatestMigration = "20261217155134_EnforceAwardArchiveIntegrity";

    [FrozenAwardManifestFact]
    public async Task FrozenManifestSurvivesTransferFieldForField()
    {
        var path = Environment.GetEnvironmentVariable("MEDIADOCK_FROZEN_AWARD_MANIFEST")!;
        await using var manifest = File.OpenRead(path);
        Assert.Equal("D0E14420F64737CFED574B7705BB4EF53A019ED66FC7041E677BC5032669B46D",
            Convert.ToHexString(await SHA256.HashDataAsync(manifest)));
        manifest.Position = 0;
        var rows = await LoadRowsAsync(manifest);
        var parityDir = Environment.GetEnvironmentVariable("MEDIADOCK_FROZEN_AWARD_PARITY_DIR");
        Dictionary<string, List<JsonElement>>? parity = null;
        if (parityDir != null)
        {
            await using var input = File.OpenRead(Path.Combine(parityDir, "award-parity-input.jsonl"));
            parity = await LoadRowsAsync(input);
        }

        string[] tables = ["oscar_movies", "oscar_nominations", "golden_globe_awards", "golden_globe_titles",
            "golden_globe_nominations", "award_category_aliases", "recommendation_award_weights", "general_recommendation_settings"];
        Assert.Equal(tables.Length, rows.Count);
        await using var database = await SharedPostgreSql.CreateDatabaseAsync("award_frozen_transfer", empty: true);
        var options = new DbContextOptionsBuilder<MediaDockDbContext>().UseNpgsql(database.GetConnectionString()).Options;
        await using var context = new MediaDockDbContext(options);
        var migrator = context.GetService<IMigrator>();
        await migrator.MigrateAsync(PreviousMigration);
        await using var connection = new NpgsqlConnection(database.GetConnectionString());
        await connection.OpenAsync();
        if (parity == null)
        {
            var imdbIds = rows["oscar_movies"].Concat(rows["golden_globe_titles"])
                .Select(item => item.GetProperty("imdb_id").GetString()).OfType<string>().Distinct(StringComparer.Ordinal);
            context.ImdbTitles.AddRange(imdbIds.Select(id => new ImdbTitle { ImdbId = id, UpdatedAt = DateTimeOffset.UtcNow }));
        }
        else
        {
            await InsertRowsAsync(connection, "imdb_titles", parity["imdb_titles"]);
            context.Users.Add(new User { Id = parity["owner"].Single().GetProperty("id").GetInt64(),
                NormalizedEmail = "fixture@example.invalid", GivenName = "Award", FamilyName = "Parity",
                Status = "active", Role = "user", CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow });
        }
        await context.SaveChangesAsync();
        if (parity != null)
            foreach (var table in new[] { "personal_ratings", "user_ignored_movies", "favorite_movies" })
                if (parity.TryGetValue(table, out var entries))
                    await InsertRowsAsync(connection, table, entries);
        await context.Database.ExecuteSqlRawAsync("""
            DELETE FROM award_category_aliases;
            DELETE FROM recommendation_award_weights;
            DELETE FROM general_recommendation_settings;
            """);
        foreach (var table in tables)
            await InsertRowsAsync(connection, table, rows[table]);

        string? baselineQuery = null;
        List<string[]>? expectedEvents = null;
        if (parityDir != null)
        {
            var baselineScript = await File.ReadAllTextAsync(Path.Combine(parityDir, "award-baseline.sql"));
            baselineQuery = baselineScript[baselineScript.IndexOf("COPY (", StringComparison.Ordinal)..
                baselineScript.IndexOf(";", baselineScript.IndexOf("COPY (", StringComparison.Ordinal), StringComparison.Ordinal)];
            using var expected = File.OpenText(Path.Combine(parityDir, "award-events.csv"));
            expectedEvents = ReadCsv(expected);
            using var legacyEvents = await connection.BeginTextExportAsync(baselineQuery);
            AssertEventsEqual(expectedEvents, ReadCsv(legacyEvents));
        }

        await connection.CloseAsync();
        await using var backup = await database.CloneAsync();
        await migrator.MigrateAsync(LatestMigration);
        await connection.OpenAsync();
        Assert.Equal(2552, await AwardLegacyTransfer.PopulateEmptyArchiveAsync(options,
            new("test", "SHA-256 verified frozen manifest"), DateTimeOffset.UtcNow));
        await AssertLegacyRowsEqualAsync(connection, tables, rows);
        Assert.Equal(1196, await context.AwardNominations.CountAsync(item => item.OscarNominationId != null));
        Assert.Equal(1356, await context.AwardNominations.CountAsync(item => item.GoldenGlobeNominationId != null));
        Assert.Equal(2552, await context.AwardNominationWorks.CountAsync());
        Assert.Equal(34, await context.AwardCategoryParticipation.CountAsync());
        Assert.Equal(17, await context.AwardCategoryParticipation.CountAsync(item => item.Enabled));
        Assert.Equal(39, await context.AwardCategoryAliasRevisions.CountAsync());
        if (baselineQuery != null && expectedEvents != null)
        {
            var archiveQuery = UseAwardRegistry(baselineQuery);
            var keyIndex = Array.IndexOf(expectedEvents[0], "category_key");
            var modeIndex = Array.IndexOf(expectedEvents[0], "policy");
            var expectedArchiveEvents = expectedEvents.Select(row => row.ToArray()).ToList();
            foreach (var row in expectedArchiveEvents.Skip(1))
                if (row[keyIndex] is "WRITING (Adapted Screenplay)" or "WRITING (Original Screenplay)" && row[modeIndex] == "missing")
                    row[modeIndex] = "default";
            using var archiveEvents = await connection.BeginTextExportAsync(archiveQuery);
            AssertEventsEqual(expectedArchiveEvents, ReadCsv(archiveEvents));
        }

        if (Environment.GetEnvironmentVariable("MEDIADOCK_GLOBE_2026_CAPTURE") is { Length: > 0 } capturePath)
        {
            await VerifyGlobePilotAsync(options, capturePath);
            await AssertLegacyRowsEqualAsync(connection, tables, rows);
        }

        await using var restored = await backup.CloneAsync();
        await using var restoredConnection = new NpgsqlConnection(restored.GetConnectionString());
        await restoredConnection.OpenAsync();
        await using var verifyVersion = new NpgsqlCommand("SELECT max(\"MigrationId\") FROM \"__EFMigrationsHistory\"", restoredConnection);
        Assert.Equal(PreviousMigration, await verifyVersion.ExecuteScalarAsync());
        await AssertLegacyRowsEqualAsync(restoredConnection, tables, rows);
        if (baselineQuery != null && expectedEvents != null)
        {
            using var restoredEvents = await restoredConnection.BeginTextExportAsync(baselineQuery);
            AssertEventsEqual(expectedEvents, ReadCsv(restoredEvents));
        }
    }

    private static async Task VerifyGlobePilotAsync(DbContextOptions<MediaDockDbContext> options, string path)
    {
        var bytes = await File.ReadAllBytesAsync(path);
        Assert.Equal("AF47AF6463B28CDDC000DCC7203FBA3C746948E72709CF67EA7C60765F07B5C4", Convert.ToHexString(SHA256.HashData(bytes)));
        var input = AwardImportCaptureReader.ReadImdb(bytes);
        await using var db = new MediaDockDbContext(options);
        var mappings = await (from alias in db.AwardCategoryAliasRevisions
            join category in db.AwardCategories on alias.CategoryId equals category.Id
            where alias.Source == "golden_globes" && alias.Adapter == "legacy"
            select new { alias.RawName, category.StableKey }).Distinct().ToDictionaryAsync(row => row.RawName, row => row.StableKey);
        mappings["Podcast of the Year"] = "podcast_of_the_year";
        mappings["Cecil B. DeMille Award"] = "cecil_b_demille_award";
        mappings["Carol Burnett Award"] = "carol_burnett_award";
        var selected = input.Categories.ToDictionary(section => section.RawLabel, section => mappings[section.RawLabel]);
        var request = new AwardReviewRequest(System.Text.Encoding.UTF8.GetString(bytes), selected,
            EditionEvidence: "Frozen Golden Globes 2026/1: exact category, title ID and outcome", LegacyMatches: new());
        async Task<AwardReview> Run(string? approval = null)
        {
            await using var context = new MediaDockDbContext(options);
            return await new AwardImportReview(context).RunAsync(request, "disposable-pilot", approval, default);
        }
        var initial = await Run();
        Assert.Null(initial.Approval);
        Assert.Equal(62, initial.Legacy.Length);
        foreach (var owner in initial.Legacy)
        {
            var section = input.Categories.Single(item => selected[item.RawLabel] == owner.Category);
            Assert.NotNull(owner.ImdbId);
            var match = section.Nominations.Index().Single(item => item.Item.Work?.ImdbTitleId == owner.ImdbId);
            Assert.Equal(owner.Winner, match.Item.Outcome == AwardOutcome.Won);
            request.LegacyMatches!.Add($"{section.RawLabel}:{match.Index}", owner.Id);
        }
        request = request with { ConfirmIdentities = true };
        var preview = await Run();
        Assert.True(preview.Approval != null, string.Join("; ", preview.Issues.Concat(preview.Sections.SelectMany(section => section.Conflicts)).Take(3)));
        Assert.Equal((110, 62, 0), (preview.Added, preview.Updated, preview.DatabaseOnly));
        Assert.Empty(await db.AwardCaptures.ToListAsync());
        await Run(preview.Approval);
        var replay = await Run();
        Assert.NotNull(replay.Approval);
        Assert.Equal((0, 0, 172), (replay.Added, replay.Updated, replay.Unchanged));
        await Run(replay.Approval);
        Assert.Single(await db.AwardCaptures.ToListAsync());
        Assert.Equal(30, await db.AwardSectionObservations.CountAsync());
        Assert.Equal(172, await db.AwardCardObservations.Where(card => card.NominationId != null).Select(card => card.NominationId).Distinct().CountAsync());
        Assert.Equal(2662, await db.AwardNominations.CountAsync());
        Assert.Equal(63, await db.AwardNominationWorks.CountAsync(work => work.GoldenGlobeTitleId != null &&
            db.AwardNominations.Any(fact => fact.Id == work.NominationId && fact.Outcome != null)));
        Assert.Equal(45, await db.AwardNominationWorks.CountAsync(work => work.GoldenGlobeTitleId == null && work.OscarMovieId == null));
        Assert.Equal(17, await db.AwardCategoryParticipation.CountAsync(row => row.Enabled));
    }

    private static async Task AssertLegacyRowsEqualAsync(NpgsqlConnection connection, string[] tables,
        Dictionary<string, List<JsonElement>> rows)
    {
        foreach (var table in tables)
        {
            await using var command = new NpgsqlCommand($"""
                WITH expected AS (SELECT value AS item FROM jsonb_array_elements(@payload)),
                     actual AS (SELECT to_jsonb(row) AS item FROM public.{table} AS row)
                SELECT NOT EXISTS (SELECT item FROM expected EXCEPT ALL SELECT item FROM actual)
                   AND NOT EXISTS (SELECT item FROM actual EXCEPT ALL SELECT item FROM expected)
                """, connection);
            command.Parameters.AddWithValue("payload", NpgsqlTypes.NpgsqlDbType.Jsonb, JsonSerializer.Serialize(rows[table]));
            Assert.True((bool)(await command.ExecuteScalarAsync())!, $"Frozen table differs: {table}");
        }
    }

    private static async Task<Dictionary<string, List<JsonElement>>> LoadRowsAsync(Stream input)
    {
        using var reader = new StreamReader(input);
        var rows = new Dictionary<string, List<JsonElement>>(StringComparer.Ordinal);
        while (await reader.ReadLineAsync() is { } line)
        {
            using var document = JsonDocument.Parse(line);
            var kind = document.RootElement.GetProperty("kind").GetString()!;
            if (!rows.TryGetValue(kind, out var items))
                rows.Add(kind, items = []);
            items.Add(document.RootElement.GetProperty("item").Clone());
        }
        return rows;
    }

    private static async Task InsertRowsAsync(NpgsqlConnection connection, string table, List<JsonElement> rows)
    {
        await using var command = new NpgsqlCommand($"""
            INSERT INTO public.{table} SELECT * FROM jsonb_populate_recordset(NULL::public.{table}, @payload)
            """, connection);
        command.Parameters.AddWithValue("payload", NpgsqlTypes.NpgsqlDbType.Jsonb, JsonSerializer.Serialize(rows));
        Assert.Equal(rows.Count, await command.ExecuteNonQueryAsync());
    }

    private static List<string[]> ReadCsv(TextReader reader)
    {
        using var parser = new TextFieldParser(reader) { TrimWhiteSpace = false, HasFieldsEnclosedInQuotes = true };
        parser.SetDelimiters(",");
        var rows = new List<string[]>();
        while (!parser.EndOfData)
            rows.Add(parser.ReadFields()!);
        return rows;
    }

    private static void AssertEventsEqual(List<string[]> expected, List<string[]> actual)
    {
        Assert.Equal(expected.Count, actual.Count);
        for (var index = 0; index < expected.Count; index++)
            Assert.True(expected[index].SequenceEqual(actual[index]), $"Frozen event comparison differs at CSV record {index + 1}.");
    }

    private static string UseAwardRegistry(string baseline)
    {
        static string ReplaceRequired(string sql, string oldValue, string newValue)
        {
            Assert.Contains(oldValue, sql, StringComparison.Ordinal);
            return sql.Replace(oldValue, newValue, StringComparison.Ordinal);
        }

        baseline = ReplaceRequired(baseline, "nom.canonical_category AS category_key,", "category.stable_key AS category_key,");
        baseline = ReplaceRequired(baseline, "nom.ceremony AS edition", "edition.ceremony_number AS edition");
        baseline = ReplaceRequired(baseline, "movie.id=nom.oscar_movie_id", """
            movie.id=nom.oscar_movie_id
            JOIN public.award_nominations anchor ON anchor.oscar_nomination_id=nom.id
            JOIN public.award_editions edition ON edition.id=anchor.edition_id
            JOIN public.award_categories category ON category.id=anchor.category_id
            JOIN public.award_category_participation participation ON participation.category_id=category.id AND participation.enabled
            """);
        baseline = ReplaceRequired(baseline, "award.category_key,title.year,nom.winner,", "category.stable_key,edition.ceremony_year,nom.winner,");
        baseline = ReplaceRequired(baseline, "JOIN public.golden_globe_awards award ON award.id=nom.award_id", """
            JOIN public.award_nominations anchor ON anchor.golden_globe_nomination_id=nom.id
            JOIN public.award_editions edition ON edition.id=anchor.edition_id
            JOIN public.award_categories category ON category.id=anchor.category_id
            JOIN public.award_category_participation participation ON participation.category_id=category.id AND participation.enabled
            """);
        return ReplaceRequired(baseline, "LEFT JOIN public.recommendation_award_weights weights USING(award_source,category_key)", """
            LEFT JOIN (
                SELECT category.source AS award_source, category.stable_key AS category_key,
                       weight.win_points, weight.nomination_points, weight.is_override
                FROM public.award_category_weight_bindings binding
                JOIN public.award_categories category ON category.id=binding.category_id
                JOIN public.recommendation_award_weights weight ON weight.id=binding.weight_id
            ) weights USING(award_source,category_key)
            """);
    }

    private sealed class FrozenAwardManifestFactAttribute : FactAttribute
    {
        public FrozenAwardManifestFactAttribute()
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("MEDIADOCK_FROZEN_AWARD_MANIFEST")))
                Skip = "The local frozen manifest is not distributed with the repository.";
        }
    }

    [Fact]
    public async Task LegacyTransferPreservesSourceOwnershipAndRejectsRepeat()
    {
        await using var database = await SharedPostgreSql.CreateDatabaseAsync("award_legacy_transfer");
        var options = new DbContextOptionsBuilder<MediaDockDbContext>().UseNpgsql(database.GetConnectionString()).Options;
        await using var context = new MediaDockDbContext(options);
        await context.Database.ExecuteSqlRawAsync("""
            INSERT INTO oscar_nominations
                (id, import_key, ceremony, class, canonical_category, category, name, nominees, nominee_ids, detail, is_winner, imported_at, updated_at)
            VALUES (900001, 'oscar-key', 98, 'Film', 'BEST PICTURE', 'Best Picture', 'Author', '', '', 'Original detail', false, now(), now());
            INSERT INTO golden_globe_awards (id, name, category_key)
            VALUES (900001, 'Best Motion Picture - Non-English Language', 'foreign_film_foreign_language');
            INSERT INTO golden_globe_titles (id, title, year, nominee_type, enrichment_status, imdb_id_version, is_imdb_id_manual, enrichment_attempt_count)
            VALUES (900001, 'Example', 2025, 'movie', 'pending', 0, false, 0);
            INSERT INTO golden_globe_nominations (id, import_key, award_id, golden_globe_title_id, winner)
            VALUES (900001, 'globe-key', 900001, 900001, true);
            """);
        var template = (await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "golden_globes_import.sql")))
            .ReplaceLineEndings("\n");
        const string preflight = "DO $$\nDECLARE";
        Assert.Contains(preflight, template);
        var reviewedSql = template.Replace(preflight, """
            INSERT INTO gg_import_totals VALUES (2025, 1, 1, 1);
            INSERT INTO gg_import_categories VALUES ('Foreign film', 'Best Motion Picture - Non-English Language', 1, 0);
            INSERT INTO gg_import_source_rows VALUES ('Foreign film', 2025, false, 'movie', 'Example', 'tt9000001', repeat('0', 64));

            """ + preflight, StringComparison.Ordinal);
        async Task RunReviewedSqlAsync()
        {
            await using var connection = new NpgsqlConnection(database.GetConnectionString());
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(reviewedSql, connection);
            await command.ExecuteNonQueryAsync();
        }
        var sqlConflict = await Assert.ThrowsAsync<PostgresException>(RunReviewedSqlAsync);
        Assert.Contains("nomination conflict requires review", sqlConflict.MessageText);
        var audit = new MediaDock.Application.AwardImports.AwardAudit("test", "reviewed fixture");
        Assert.Equal(2, await AwardLegacyTransfer.PopulateEmptyArchiveAsync(options, audit, DateTimeOffset.UtcNow));
        var sqlDisabled = await Assert.ThrowsAsync<PostgresException>(RunReviewedSqlAsync);
        Assert.Contains("disabled after the award archive transfer", sqlDisabled.MessageText);
        Assert.Equal(34, await context.AwardCategoryParticipation.CountAsync());
        Assert.Equal(2, await context.AwardNominationRevisions.CountAsync());
        Assert.Null((await context.AwardEditions.SingleAsync(edition => edition.Source == "oscar")).CeremonyYear);
        Assert.Equal(2025, (await context.AwardEditions.SingleAsync(edition => edition.Source == "golden_globes")).CeremonyYear);
        var anchors = await context.AwardNominations.OrderBy(nomination => nomination.Source).ToArrayAsync();
        Assert.Equal(900001L, anchors[0].GoldenGlobeNominationId);
        Assert.Equal(900001L, anchors[1].OscarNominationId);
        Assert.All(anchors, nomination => Assert.Null(nomination.Outcome));
        Assert.Equal(900001L, (await context.AwardNominationWorks.SingleAsync()).GoldenGlobeTitleId);
        Assert.Equal(4, await context.AwardNominationAliases.CountAsync());
        Assert.True((await context.GoldenGlobeNominations.SingleAsync()).Winner);
        Assert.Equal("Original detail", (await context.OscarNominations.SingleAsync()).Detail);
        var importer = new MediaDock.Infrastructure.GoldenGlobes.GoldenGlobeDatasetImporter(context);
        var csv = "nominee_type,year,winner,award,title\nfilm,2025,true,Best Motion Picture - Drama,New nominee\n";
        var exception = await Assert.ThrowsAsync<InvalidDataException>(() => importer.ImportAsync(System.Text.Encoding.UTF8.GetBytes(csv)));
        Assert.Contains("disabled", exception.Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() => AwardLegacyTransfer.PopulateEmptyArchiveAsync(options, audit, DateTimeOffset.UtcNow));
        Assert.Equal(2, await context.AwardNominations.CountAsync());
    }

    [Fact]
    public async Task EmptyArchiveMigrationAndRollbackPreserveLegacyRowsAndWeights()
    {
        await using var database = await SharedPostgreSql.CreateDatabaseAsync("award_schema_roundtrip", empty: true);
        var options = new DbContextOptionsBuilder<MediaDockDbContext>().UseNpgsql(database.GetConnectionString()).Options;
        await using var context = new MediaDockDbContext(options);
        var migrator = context.GetService<IMigrator>();
        await migrator.MigrateAsync(PreviousMigration);
        await context.Database.ExecuteSqlRawAsync("""
            INSERT INTO oscar_nominations
                (id, import_key, ceremony, class, canonical_category, category, name, nominees, nominee_ids, detail, is_winner, imported_at, updated_at)
            VALUES (900001, 'legacy-fixture', 98, 'Writing', 'WRITING (Adapted Screenplay)', 'Original label',
                'Author', 'Author', 'nm1', 'Original detail', false, now(), now());
            UPDATE recommendation_award_weights SET win_points = 7, nomination_points = 2, is_override = true
            WHERE award_source = 'oscar' AND category_key = 'BEST PICTURE';
            """);
        await migrator.MigrateAsync(LatestMigration);
        var nomination = await context.OscarNominations.AsNoTracking().SingleAsync(item => item.Id == 900001);
        var weight = await context.RecommendationAwardWeights.AsNoTracking()
            .SingleAsync(item => item.AwardSource == "oscar" && item.CategoryKey == "BEST PICTURE");
        Assert.Equal("legacy-fixture", nomination.ImportKey);
        Assert.Equal("Original detail", nomination.Detail);
        Assert.Equal(7m, weight.WinPoints);
        Assert.Equal(2m, weight.NominationPoints);
        Assert.True(weight.IsOverride);
        Assert.Empty(await context.AwardCategories.ToListAsync());
        await migrator.MigrateAsync(PreviousMigration);
        Assert.Equal("Original detail", (await context.OscarNominations.AsNoTracking().SingleAsync(item => item.Id == 900001)).Detail);
        Assert.Equal(7m, (await context.RecommendationAwardWeights.AsNoTracking()
            .SingleAsync(item => item.AwardSource == "oscar" && item.CategoryKey == "BEST PICTURE")).WinPoints);
    }

    [Fact]
    public async Task RegistryRejectsCrossSourceLinksDuplicateOwnersAndCompetingOutcomes()
    {
        await using var database = await SharedPostgreSql.CreateDatabaseAsync("award_schema_constraints");
        var options = new DbContextOptionsBuilder<MediaDockDbContext>().UseNpgsql(database.GetConnectionString()).Options;
        await using var context = new MediaDockDbContext(options);
        await context.Database.ExecuteSqlRawAsync("""
            INSERT INTO award_categories (id, source, stable_key) VALUES
                (900001, 'oscar', 'BEST PICTURE'), (900002, 'golden_globes', 'film');
            INSERT INTO award_category_participation (category_id) VALUES (900001), (900002);
            INSERT INTO award_editions (id, source, event_id, edition_id, ceremony_year, ceremony_number) VALUES
                (900001, 'oscar', 'legacy-csv', '98', NULL, 98),
                (900002, 'golden_globes', 'ev-globe', '2026/1', 2026, NULL);
            INSERT INTO oscar_nominations
                (id, import_key, ceremony, class, canonical_category, category, name, nominees, nominee_ids, detail, is_winner, imported_at, updated_at)
                VALUES (900001, 'legacy-fixture', 98, 'Film', 'BEST PICTURE', 'Best Picture', 'Author', '', '', '', true, now(), now());
            INSERT INTO award_nominations (id, source, edition_id, category_id, oscar_nomination_id)
                VALUES (900001, 'oscar', 900001, 900001, 900001);
            """);
        var crossSource = await Assert.ThrowsAsync<PostgresException>(() => context.Database.ExecuteSqlRawAsync("""
            INSERT INTO award_nominations (source, edition_id, category_id, outcome)
                VALUES ('oscar', 900001, 900002, 'pending')
            """));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, crossSource.SqlState);
        var duplicateOwner = await Assert.ThrowsAsync<PostgresException>(() => context.Database.ExecuteSqlRawAsync("""
            INSERT INTO award_nominations (source, edition_id, category_id, oscar_nomination_id)
                VALUES ('oscar', 900001, 900001, 900001)
            """));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, duplicateOwner.SqlState);
        var competingOutcome = await Assert.ThrowsAsync<PostgresException>(() => context.Database.ExecuteSqlRawAsync("""
            UPDATE award_nominations SET outcome = 'won' WHERE id = 900001
            """));
        Assert.Equal(PostgresErrorCodes.CheckViolation, competingOutcome.SqlState);
        var partialIdentity = await Assert.ThrowsAsync<PostgresException>(() => context.Database.ExecuteSqlRawAsync("""
            INSERT INTO award_nominations (source, edition_id, category_id, identity_namespace, outcome)
                VALUES ('oscar', 900001, 900001, 'tuple-v1', 'pending')
            """));
        Assert.Equal(PostgresErrorCodes.CheckViolation, partialIdentity.SqlState);
    }

    [Fact]
    public async Task RollbackRejectsStoredArchiveData()
    {
        await using var database = await SharedPostgreSql.CreateDatabaseAsync("award_schema_rollback", empty: true);
        var options = new DbContextOptionsBuilder<MediaDockDbContext>().UseNpgsql(database.GetConnectionString()).Options;
        await using var context = new MediaDockDbContext(options);
        var migrator = context.GetService<IMigrator>();
        await migrator.MigrateAsync(LatestMigration);
        await context.Database.ExecuteSqlRawAsync("""
            INSERT INTO award_categories (id, source, stable_key) VALUES (900001, 'oscar', 'test_category');
            INSERT INTO award_category_participation (category_id) VALUES (900001);
            """);
        var exception = await Assert.ThrowsAnyAsync<Exception>(() => migrator.MigrateAsync(PreviousMigration));
        Assert.Contains("Cannot remove award import data", exception.Message);
        Assert.Equal(1, await context.AwardCategories.CountAsync());
    }

    [Fact]
    public async Task RequiredParticipationAliasScopesAndReviewedEquivalenceAreEnforced()
    {
        await using var database = await SharedPostgreSql.CreateDatabaseAsync("award_integrity");
        var options = new DbContextOptionsBuilder<MediaDockDbContext>().UseNpgsql(database.GetConnectionString()).Options;
        await using var context = new MediaDockDbContext(options);
        var missingParticipation = await Assert.ThrowsAsync<PostgresException>(() => context.Database.ExecuteSqlRawAsync("""
            INSERT INTO award_categories (source, stable_key) VALUES ('oscar', 'orphan');
            """));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, missingParticipation.SqlState);
        await context.Database.ExecuteSqlRawAsync("""
            INSERT INTO award_categories (id, source, stable_key) VALUES (900001, 'oscar', 'first'), (900002, 'oscar', 'second');
            INSERT INTO award_category_participation (category_id) VALUES (900001), (900002);
            INSERT INTO award_category_alias_revisions
                (category_id, source, adapter, raw_name, verified_id, from_edition, through_edition, decision, recorded_at)
            VALUES (900001, 'oscar', 'imdb', 'Example', 'id-1', 80, 90, 'test', now()),
                   (900002, 'oscar', 'imdb', 'Example', 'id-1', 91, NULL, 'test', now());
            INSERT INTO award_editions (id, source, event_id, edition_id, ceremony_number)
            VALUES (900001, 'oscar', 'legacy-csv', '98', 98), (900002, 'oscar', 'ev-oscar', '2026/1', 98);
            INSERT INTO award_edition_equivalences (source, capture_event_id, capture_edition_id, legacy_edition_id, actor, evidence, recorded_at)
            VALUES ('oscar', 'ev-oscar', 'reviewed-edition', 900001, 'test', 'reviewed equivalent', now());
            """);
        var overlap = await Assert.ThrowsAsync<PostgresException>(() => context.Database.ExecuteSqlRawAsync("""
            INSERT INTO award_category_alias_revisions
                (category_id, source, adapter, raw_name, verified_id, from_edition, through_edition, decision, recorded_at)
            VALUES (900002, 'oscar', 'imdb', 'Different name', 'id-1', 90, 90, 'test', now());
            """));
        Assert.Equal(PostgresErrorCodes.ExclusionViolation, overlap.SqlState);
        var immutable = await Assert.ThrowsAsync<PostgresException>(() => context.Database.ExecuteSqlRawAsync("""
            UPDATE award_edition_equivalences SET evidence = 'rewritten';
            """));
        Assert.Equal(PostgresErrorCodes.CheckViolation, immutable.SqlState);
        var invalidTarget = await Assert.ThrowsAsync<PostgresException>(() => context.Database.ExecuteSqlRawAsync("""
            INSERT INTO award_edition_equivalences (source, capture_event_id, capture_edition_id, legacy_edition_id, actor, evidence, recorded_at)
            VALUES ('oscar', 'ev-oscar', 'other-edition', 900002, 'test', 'not a legacy target', now());
            """));
        Assert.Equal(PostgresErrorCodes.CheckViolation, invalidTarget.SqlState);

        await using var winnerConnection = new NpgsqlConnection(database.GetConnectionString());
        await winnerConnection.OpenAsync();
        await using var insertion = await winnerConnection.BeginTransactionAsync();
        await using var winner = new NpgsqlCommand("""
            INSERT INTO award_category_alias_revisions (category_id, source, adapter, raw_name, decision, recorded_at)
            VALUES (900001, 'oscar', 'imdb', 'Concurrent label', 'first decision', now());
            """, winnerConnection, insertion);
        await winner.ExecuteNonQueryAsync();
        var competitor = context.Database.ExecuteSqlRawAsync("""
            INSERT INTO award_category_alias_revisions (category_id, source, adapter, raw_name, decision, recorded_at)
            VALUES (900002, 'oscar', 'imdb', 'Concurrent label', 'competing decision', now());
            """);
        await insertion.CommitAsync();
        var concurrentConflict = await Assert.ThrowsAsync<PostgresException>(() => competitor);
        Assert.Equal(PostgresErrorCodes.ExclusionViolation, concurrentConflict.SqlState);
    }

    [Fact]
    public async Task UnknownCeremonyYearSurvivesAndBlocksUnsafeDowngrade()
    {
        await using var database = await SharedPostgreSql.CreateDatabaseAsync("award_schema_unknown_year", empty: true);
        var options = new DbContextOptionsBuilder<MediaDockDbContext>().UseNpgsql(database.GetConnectionString()).Options;
        await using var context = new MediaDockDbContext(options);
        var migrator = context.GetService<IMigrator>();
        await migrator.MigrateAsync(LatestMigration);
        await context.Database.ExecuteSqlRawAsync("""
            INSERT INTO award_editions (source, event_id, edition_id, ceremony_year, ceremony_number, film_year)
                VALUES ('oscar', 'ev-oscar', 'legacy-98', NULL, 98, 2025)
            """);
        var exception = await Assert.ThrowsAnyAsync<Exception>(() => migrator.MigrateAsync(AwardMigration));
        Assert.Contains("unknown years", exception.Message);
        Assert.Null((await context.AwardEditions.AsNoTracking().SingleAsync()).CeremonyYear);
    }
}