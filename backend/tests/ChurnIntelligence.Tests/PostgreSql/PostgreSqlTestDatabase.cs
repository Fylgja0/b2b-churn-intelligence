using ChurnIntelligence.Application.Abstractions.Tenancy;
using ChurnIntelligence.Infrastructure.Persistence;
using ChurnIntelligence.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace ChurnIntelligence.Tests.PostgreSql;

public sealed class PostgreSqlTestDatabase : IAsyncDisposable
{
    private readonly string _adminConnectionString;

    public string DatabaseName { get; }
    public string ConnectionString { get; }

    private PostgreSqlTestDatabase(
        string adminConnectionString,
        string databaseName,
        string connectionString)
    {
        _adminConnectionString = adminConnectionString;
        DatabaseName = databaseName;
        ConnectionString = connectionString;
    }

    public static async Task<PostgreSqlTestDatabase> CreateAsync(PostgreSqlContainerFixture fixture)
    {
        var databaseName = $"ci_test_{Guid.NewGuid():N}";

        await using (var adminConnection = new NpgsqlConnection(fixture.ConnectionString))
        {
            await adminConnection.OpenAsync();
            await using var createCommand = adminConnection.CreateCommand();
            createCommand.CommandText = $"CREATE DATABASE \"{databaseName}\";";
            await createCommand.ExecuteNonQueryAsync();
        }

        var builder = new NpgsqlConnectionStringBuilder(fixture.ConnectionString)
        {
            Database = databaseName,
            Pooling = false
        };

        var testDb = new PostgreSqlTestDatabase(
            fixture.ConnectionString,
            databaseName,
            builder.ConnectionString);

        try
        {
            await using var dbContext = testDb.CreateDbContext();
            await dbContext.Database.MigrateAsync();
        }
        catch (Exception migrationException)
        {
            try
            {
                await testDb.DropDatabaseInternalAsync();
            }
            catch (Exception cleanupException)
            {
                throw new AggregateException(
                    $"Database migration failed for '{databaseName}', and cleanup of the temporary database also failed.",
                    migrationException,
                    cleanupException);
            }

            throw;
        }

        return testDb;
    }

    public AppDbContext CreateDbContext(ITenantContext? tenantContext = null)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(
                ConnectionString,
                npgsqlOptions => npgsqlOptions
                    .MigrationsAssembly(typeof(AppDbContext).Assembly.FullName)
                    .MigrationsHistoryTable("ef_migrations_history"))
            .UseSnakeCaseNamingConvention()
            .Options;

        return new AppDbContext(options, tenantContext ?? new TenantContext());
    }

    public async ValueTask DisposeAsync()
    {
        await DropDatabaseInternalAsync();
    }

    private async Task DropDatabaseInternalAsync()
    {
        NpgsqlConnection.ClearAllPools();

        await using var adminConnection = new NpgsqlConnection(_adminConnectionString);
        await adminConnection.OpenAsync();

        await using (var terminateCommand = adminConnection.CreateCommand())
        {
            terminateCommand.CommandText = """
                SELECT pg_terminate_backend(pid)
                FROM pg_stat_activity
                WHERE datname = @dbName
                  AND pid <> pg_backend_pid();
                """;
            terminateCommand.Parameters.AddWithValue("dbName", DatabaseName);
            await terminateCommand.ExecuteNonQueryAsync();
        }

        await using var dropCommand = adminConnection.CreateCommand();
        dropCommand.CommandText = $"DROP DATABASE IF EXISTS \"{DatabaseName}\";";
        await dropCommand.ExecuteNonQueryAsync();
    }
}
