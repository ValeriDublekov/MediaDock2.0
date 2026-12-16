using Npgsql;

namespace MediaDock.IntegrationTests;

[Trait("Category", "Infrastructure")]
public sealed class SharedPostgreSqlTests
{
    [Fact]
    public async Task ConcurrentInitializationCreatesOneServer()
    {
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var requests = Enumerable.Range(0, 8).Select(_ => Task.Run(async () =>
        {
            await start.Task;
            return SharedPostgreSql.GetSharedAsync();
        })).ToArray();
        start.SetResult();
        var initializations = await Task.WhenAll(requests);
        Assert.All(initializations, initialization => Assert.Same(initializations[0], initialization));
        var servers = await Task.WhenAll(initializations);
        Assert.All(servers, server => Assert.Same(servers[0], server));
    }

    [Fact]
    public async Task ConcurrentClonesAreIsolatedAndRemovedEvenWithOpenConnections()
    {
        var databases = await Task.WhenAll(Enumerable.Range(0, 8)
            .Select(index => SharedPostgreSql.CreateDatabaseAsync($"isolation_{index}")));
        var names = databases.Select(database => new NpgsqlConnectionStringBuilder(database.GetConnectionString()).Database!).ToArray();
        var connections = databases.Select(database => new NpgsqlConnection(database.GetConnectionString())).ToArray();
        try
        {
            Assert.Equal(names.Length, names.Distinct().Count());
            Assert.All(databases, database => Assert.Equal(
                new NpgsqlConnectionStringBuilder(databases[0].GetConnectionString()).Port,
                new NpgsqlConnectionStringBuilder(database.GetConnectionString()).Port));
            await Task.WhenAll(connections.Select(async connection =>
            {
                await connection.OpenAsync();
                await using var command = new NpgsqlCommand("CREATE TABLE isolation_marker (value text); INSERT INTO isolation_marker VALUES (current_database()); SELECT value FROM isolation_marker", connection);
                Assert.Equal(connection.Database, await command.ExecuteScalarAsync());
            }));
        }
        finally
        {
            await Task.WhenAll(databases.Select(database => database.DisposeAsync().AsTask()));
            await Task.WhenAll(connections.Select(connection => connection.DisposeAsync().AsTask()));
        }

        await using var admin = AdminConnection(databases[0].GetConnectionString());
        await admin.OpenAsync();
        await using var check = new NpgsqlCommand("SELECT count(*) FROM pg_database WHERE datname = ANY(@names)", admin);
        check.Parameters.AddWithValue("names", names);
        Assert.Equal(0L, await check.ExecuteScalarAsync());
        await using var sessions = new NpgsqlCommand("SELECT count(*) FROM pg_stat_activity WHERE datname = ANY(@names)", admin);
        sessions.Parameters.AddWithValue("names", names);
        Assert.Equal(0L, await sessions.ExecuteScalarAsync());
    }

    [Fact]
    public async Task EmptyDatabaseHasNoMigratedTables()
    {
        await using var database = await SharedPostgreSql.CreateDatabaseAsync("empty", empty: true);
        await using var connection = new NpgsqlConnection(database.GetConnectionString());
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT count(*) FROM information_schema.tables WHERE table_schema = 'public'", connection);
        Assert.Equal(0L, await command.ExecuteScalarAsync());
    }

    [Fact]
    public async Task FailedDatabaseSetupRemovesDatabase()
    {
        string? connectionString = null;
        await Assert.ThrowsAsync<InvalidOperationException>(() => SharedPostgreSql.CreateDatabaseAsync("failed_setup", afterCreate: value =>
        {
            connectionString = value;
            throw new InvalidOperationException("setup failed");
        }));
        Assert.NotNull(connectionString);
        var name = new NpgsqlConnectionStringBuilder(connectionString).Database!;
        await using var admin = AdminConnection(connectionString);
        await admin.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT count(*) FROM pg_database WHERE datname = @name", admin);
        command.Parameters.AddWithValue("name", name);
        Assert.Equal(0L, await command.ExecuteScalarAsync());
    }

    [Fact]
    public async Task FailedTemplateInitializationStopsContainer()
    {
        string? connectionString = null;
        await Assert.ThrowsAsync<InvalidOperationException>(() => SharedPostgreSql.CreateAsync(value =>
        {
            connectionString = value;
            throw new InvalidOperationException("migration setup failed");
        }));
        Assert.NotNull(connectionString);
        await using var connection = new NpgsqlConnection(connectionString);
        await Assert.ThrowsAsync<NpgsqlException>(() => connection.OpenAsync());
    }

    [Fact]
    public async Task FailedApiHostSetupRemovesDatabase()
    {
        await using var monitor = await SharedPostgreSql.CreateDatabaseAsync("monitor");
        await Assert.ThrowsAsync<InvalidOperationException>(() => CatalogApiTestHost.CreateAsync(
            "failed_host_setup", configureServices: _ => throw new InvalidOperationException("host setup failed")));
        await using var admin = AdminConnection(monitor.GetConnectionString());
        await admin.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT count(*) FROM pg_database WHERE datname LIKE 'failed_host_setup_%'", admin);
        Assert.Equal(0L, await command.ExecuteScalarAsync());
    }

    private static NpgsqlConnection AdminConnection(string connectionString) =>
        new(new NpgsqlConnectionStringBuilder(connectionString) { Database = "postgres" }.ConnectionString);
}