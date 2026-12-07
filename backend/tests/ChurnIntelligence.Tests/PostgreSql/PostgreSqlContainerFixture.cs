using Testcontainers.PostgreSql;
using Xunit;

namespace ChurnIntelligence.Tests.PostgreSql;

public sealed class PostgreSqlContainerFixture : IAsyncLifetime
{
    private PostgreSqlContainer? _container;

    public string ConnectionString => _container?.GetConnectionString()
        ?? throw new InvalidOperationException("PostgreSQL test container has not been initialized.");

    public async Task InitializeAsync()
    {
        try
        {
            _container = new PostgreSqlBuilder("postgres:19-alpine")
                .WithDatabase("postgres_admin")
                .WithUsername("postgres_test")
                .WithPassword("postgres_test_pwd")
                .Build();

            await _container.StartAsync();
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                "Failed to start PostgreSQL 19 Testcontainers instance. Ensure Docker is running and accessible, and that the 'postgres:19-alpine' image can be pulled.",
                ex);
        }
    }

    public async Task DisposeAsync()
    {
        if (_container is not null)
        {
            await _container.DisposeAsync();
        }
    }
}

[CollectionDefinition(Name)]
public sealed class PostgreSqlCollection : ICollectionFixture<PostgreSqlContainerFixture>
{
    public const string Name = "PostgreSqlIntegration";
}
