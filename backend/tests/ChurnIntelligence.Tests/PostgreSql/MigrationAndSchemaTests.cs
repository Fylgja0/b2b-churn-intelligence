using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Npgsql;
using Xunit;

namespace ChurnIntelligence.Tests.PostgreSql;

[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "PostgreSQL")]
public sealed class MigrationAndSchemaTests(PostgreSqlContainerFixture fixture) : IAsyncLifetime
{
    private PostgreSqlTestDatabase _testDb = null!;

    public async Task InitializeAsync()
    {
        _testDb = await PostgreSqlTestDatabase.CreateAsync(fixture);
    }

    public async Task DisposeAsync()
    {
        await _testDb.DisposeAsync();
    }

    [Fact]
    public async Task Migrations_ShouldCreateSnakeCaseHistoryAndAllApplicationTables()
    {
        await using var db = _testDb.CreateDbContext();
        var appliedMigrations = (await db.Database.GetAppliedMigrationsAsync()).ToList();

        Assert.Contains("20261207170902_InitialSchema", appliedMigrations);
        Assert.Contains("20261207180645_EnforceUniqueNormalizedEmail", appliedMigrations);
        Assert.Contains("20261209162641_AddInterventionEventStatusChangedType", appliedMigrations);
        Assert.Contains("20261209165201_AddInterventionRecommendationConcurrencyVersion", appliedMigrations);
        Assert.Contains("20261210224234_EnforceSingleActiveModelVersion", appliedMigrations);
        Assert.Contains(appliedMigrations, m => m.EndsWith("_AddDataProtectionKeys", StringComparison.Ordinal));

        await using var connection = new NpgsqlConnection(_testDb.ConnectionString);
        await connection.OpenAsync();

        var tableNames = new HashSet<string>(StringComparer.Ordinal);
        await using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = """
                SELECT table_name
                FROM information_schema.tables
                WHERE table_schema = 'public'
                  AND table_type = 'BASE TABLE';
                """;
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                tableNames.Add(reader.GetString(0));
            }
        }

        string[] expectedTables =
        [
            "ef_migrations_history",
            "asp_net_users",
            "asp_net_roles",
            "asp_net_user_roles",
            "asp_net_user_claims",
            "asp_net_user_logins",
            "asp_net_user_tokens",
            "asp_net_role_claims",
            "data_protection_keys",
            "tenants",
            "tenant_members",
            "accounts",
            "subscriptions",
            "model_versions",
            "prediction_runs",
            "churn_predictions",
            "prediction_outcomes",
            "intervention_recommendations",
            "intervention_events",
            "user_sessions",
            "user_session_refresh_tokens"
        ];

        Assert.Equal(
            expectedTables.OrderBy(t => t, StringComparer.Ordinal),
            tableNames.OrderBy(t => t, StringComparer.Ordinal));
    }

    [Fact]
    public async Task EnforceSingleActiveModelVersionMigration_ShouldFailClearly_WhenMultipleActiveModelsExist()
    {
        await using var db = _testDb.CreateDbContext();
        var migrator = db.Database.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>();

        // Roll back to the previous migration so the non-unique index is restored
        await migrator.MigrateAsync("20261209165201_AddInterventionRecommendationConcurrencyVersion");

        // Seed two active models under the old schema
        await PostgreSqlSeedHelper.CreateModelVersionAsync(db, "1.0.0-dup-a");
        await PostgreSqlSeedHelper.CreateModelVersionAsync(db, "1.0.1-dup-b");

        var ex = await Assert.ThrowsAsync<PostgresException>(
            () => migrator.MigrateAsync("20261210224234_EnforceSingleActiveModelVersion"));

        Assert.Contains("Manual reconciliation is required", ex.MessageText, StringComparison.Ordinal);
        Assert.Contains("found 2 active rows", ex.MessageText, StringComparison.Ordinal);

        var appliedAfterRollback = (await db.Database.GetAppliedMigrationsAsync()).ToList();
        Assert.DoesNotContain("20261210224234_EnforceSingleActiveModelVersion", appliedAfterRollback);
        Assert.Contains("20261209165201_AddInterventionRecommendationConcurrencyVersion", appliedAfterRollback);

        await using var connection = new NpgsqlConnection(_testDb.ConnectionString);
        await connection.OpenAsync();
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT indexname
            FROM pg_indexes
            WHERE schemaname = 'public'
              AND tablename = 'model_versions';
            """;
        var indexes = new HashSet<string>(StringComparer.Ordinal);
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            indexes.Add(reader.GetString(0));
        }

        Assert.Contains("ix_model_versions_active", indexes);
        Assert.DoesNotContain("uq_model_versions_single_active", indexes);
    }
}
