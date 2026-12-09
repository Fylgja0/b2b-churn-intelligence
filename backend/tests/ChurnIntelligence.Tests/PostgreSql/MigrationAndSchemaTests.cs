using Microsoft.EntityFrameworkCore;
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
            "tenants",
            "tenant_members",
            "accounts",
            "subscriptions",
            "model_versions",
            "prediction_runs",
            "churn_predictions",
            "prediction_outcomes",
            "intervention_recommendations",
            "intervention_events"
        ];

        Assert.Equal(
            expectedTables.OrderBy(t => t, StringComparer.Ordinal),
            tableNames.OrderBy(t => t, StringComparer.Ordinal));
    }
}
