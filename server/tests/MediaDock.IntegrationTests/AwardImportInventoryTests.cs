using System.Text.Json;
using Npgsql;

namespace MediaDock.IntegrationTests;

public sealed class AwardImportInventoryTests
{
    [Fact]
    [Trait("Category", "Persistence")]
    public async Task LegacyInventoryReportsCollisionsAndUnlinkedFactsWithoutRewritingThem()
    {
        await using var database = await SharedPostgreSql.CreateDatabaseAsync("award_import_inventory");
        await using var connection = new NpgsqlConnection(database.GetConnectionString());
        await connection.OpenAsync();
        await using (var seed = new NpgsqlCommand("""
            INSERT INTO public.imdb_titles (imdb_id, metadata_status, updated_at)
                VALUES ('tt0000001', 'pending', now()), ('tt0000002', 'pending', now());
            INSERT INTO public.golden_globe_titles
                (id, title, year, nominee_type, imdb_id, is_imdb_id_manual, enrichment_status, enrichment_attempt_count)
                VALUES (90001, 'Sample Film', 2025, 'movie', 'tt0000001', true, 'pending', 0),
                       (90002, 'Sample Film', 2026, 'movie', 'tt0000002', true, 'pending', 0);
            INSERT INTO public.golden_globe_awards (id, name, category_key) VALUES (90001, 'Sample award', 'award_other');
            INSERT INTO public.golden_globe_nominations (id, import_key, winner, award_id, golden_globe_title_id)
                VALUES (90001, 'fixture-a', false, 90001, 90001), (90002, 'fixture-b', true, 90001, 90001);
            INSERT INTO public.oscar_nominations
                (id, import_key, ceremony, class, canonical_category, category, name, nominees, nominee_ids, detail, is_winner, imported_at, updated_at)
                VALUES (90001, 'fixture-unlinked', 98, 'Special', 'award_other', 'Honorary Award', 'Sample Person', '', '', '', true, now(), now());
            """, connection))
        {
            await seed.ExecuteNonQueryAsync();
        }

        await using var transaction = await connection.BeginTransactionAsync();
        await using (var readOnly = new NpgsqlCommand("SET TRANSACTION READ ONLY", connection, transaction))
        {
            await readOnly.ExecuteNonQueryAsync();
        }

        var path = Path.Combine(AppContext.BaseDirectory, "award_import_inventory.sql");
        await using var query = new NpgsqlCommand(await File.ReadAllTextAsync(path), connection, transaction);
        await using var reader = await query.ExecuteReaderAsync();
        var sections = new Dictionary<string, List<JsonElement>>(StringComparer.Ordinal);
        while (await reader.ReadAsync())
        {
            var section = reader.GetString(0);
            if (!sections.TryGetValue(section, out var items))
            {
                sections.Add(section, items = []);
            }
            items.Add(JsonSerializer.Deserialize<JsonElement>(reader.GetString(1)));
        }

        var collision = Assert.Single(sections["golden_globe_collisions"]);
        Assert.Equal(new[] { 90001, 90002 }, collision.GetProperty("nomination_ids").EnumerateArray().Select(id => id.GetInt32()));
        Assert.Equal(new[] { false, true }, collision.GetProperty("outcomes").EnumerateArray().Select(outcome => outcome.GetBoolean()));
        Assert.Equal(2, sections["golden_globe_manual_links"].Count);
        Assert.Single(sections["golden_globe_manual_link_collisions"]);
        Assert.Equal(90002, Assert.Single(sections["unreferenced_source_titles"]).GetProperty("id").GetInt32());
        Assert.Equal(90001, Assert.Single(sections["oscar_unlinked_nominations"]).GetProperty("id").GetInt32());
        Assert.NotEmpty(sections["aliases"]);
        Assert.Single(sections["default_weights"]);
    }
}