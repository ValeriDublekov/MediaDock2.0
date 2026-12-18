using MediaDock.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Testcontainers.PostgreSql;

namespace MediaDock.IntegrationTests;

internal sealed class SharedPostgreSql : IAsyncDisposable
{
    private const string TemplateName = "mediadock_template";
    private static readonly Lazy<Task<SharedPostgreSql>> Instance = new(() => CreateAsync());
    private readonly PostgreSqlContainer _container;
    private readonly string _adminConnectionString;

    private SharedPostgreSql(PostgreSqlContainer container)
    {
        _container = container;
        _adminConnectionString = new NpgsqlConnectionStringBuilder(container.GetConnectionString())
        {
            Database = "postgres",
            Pooling = false
        }.ConnectionString;
    }

    internal static Task<SharedPostgreSql> GetSharedAsync() => Instance.Value;

    internal static async Task<TestDatabase> CreateDatabaseAsync(string name, bool empty = false, Func<string, Task>? afterCreate = null)
    {
        var server = await GetSharedAsync();
        var prefix = new string(name.Where(character => char.IsAsciiLetterOrDigit(character) || character == '_').Take(28).ToArray());
        var databaseName = $"{prefix}_{Guid.NewGuid():N}";
        var quotedName = new NpgsqlCommandBuilder().QuoteIdentifier(databaseName);
        try
        {
            await server.ExecuteAsync($"CREATE DATABASE {quotedName} TEMPLATE {(empty ? "template0" : TemplateName)}");
            var connectionString = new NpgsqlConnectionStringBuilder(server._adminConnectionString)
            {
                Database = databaseName
            }.ConnectionString;
            if (afterCreate is not null)
            {
                await afterCreate(connectionString);
            }
            return new TestDatabase(server, databaseName, connectionString);
        }
        catch
        {
            await server.DropDatabaseAsync(databaseName);
            throw;
        }
    }

    internal static async Task<SharedPostgreSql> CreateAsync(Func<string, Task>? beforeMigration = null)
    {
        var container = PostgreSqlTestContainerBuilder.Create("postgres").Build();
        try
        {
            await container.StartAsync();
            var server = new SharedPostgreSql(container);
            await server.ExecuteAsync($"CREATE DATABASE {TemplateName} TEMPLATE template0");
            var connectionString = new NpgsqlConnectionStringBuilder(server._adminConnectionString)
            {
                Database = TemplateName
            }.ConnectionString;
            if (beforeMigration is not null)
            {
                await beforeMigration(connectionString);
            }
            var options = new DbContextOptionsBuilder<MediaDockDbContext>().UseNpgsql(connectionString).Options;
            await using (var db = new MediaDockDbContext(options))
            {
                await db.Database.MigrateAsync();
            }
            return server;
        }
        catch
        {
            await container.DisposeAsync();
            throw;
        }
    }

    private async Task ExecuteAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(_adminConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private Task DropDatabaseAsync(string databaseName) =>
        ExecuteAsync($"DROP DATABASE IF EXISTS {new NpgsqlCommandBuilder().QuoteIdentifier(databaseName)} WITH (FORCE)");

    internal static void DisposeShared()
    {
        if (Instance.IsValueCreated)
        {
            SharedPostgreSql server;
            try
            {
                server = Instance.Value.GetAwaiter().GetResult();
            }
            catch
            {
                return;
            }
            server.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    public ValueTask DisposeAsync() => _container.DisposeAsync();

    internal sealed class TestDatabase(SharedPostgreSql server, string databaseName, string connectionString) : IAsyncDisposable
    {
        internal string GetConnectionString() => connectionString;

        internal async Task<TestDatabase> CloneAsync()
        {
            var cloneName = $"award_clone_{Guid.NewGuid():N}";
            var identifiers = new NpgsqlCommandBuilder();
            await server.ExecuteAsync($"CREATE DATABASE {identifiers.QuoteIdentifier(cloneName)} TEMPLATE {identifiers.QuoteIdentifier(databaseName)}");
            var cloneConnectionString = new NpgsqlConnectionStringBuilder(connectionString) { Database = cloneName }.ConnectionString;
            return new TestDatabase(server, cloneName, cloneConnectionString);
        }

        public async ValueTask DisposeAsync() => await server.DropDatabaseAsync(databaseName);
    }
}