using System.Data.Common;
using System.Text;
using ChurnIntelligence.Application.Abstractions.DataImports;
using ChurnIntelligence.Domain.Tenancy;
using ChurnIntelligence.Infrastructure.DataImports;
using ChurnIntelligence.Infrastructure.Persistence;
using ChurnIntelligence.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;

namespace ChurnIntelligence.Tests.PostgreSql;

[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "PostgreSQL")]
public sealed class TenantDataImportPostgreSqlTests(PostgreSqlContainerFixture fixture) : IAsyncLifetime
{
    private const string PlansCsv =
        "plan_id,plan_name\n" +
        "PLN_STARTER,Starter\n" +
        "PLN_PRO,Pro\n";

    private const string AccountsCsv =
        "account_id,created_at,region,segment,acquisition_channel\n" +
        "A1,2024-01-10,EMEA,SMB,organic\n" +
        "A2,2024-02-15,NA,Mid-Market,paid_search\n";

    private const string SubscriptionsCsv =
        "subscription_id,account_id,plan_id,started_at,ended_at,status,seats,mrr\n" +
        "S1,A1,PLN_STARTER,2024-01-15,,active,5,49.00\n" +
        "S2,A2,PLN_PRO,2024-02-20,2024-06-20,cancelled,12,199.50\n";

    private PostgreSqlTestDatabase _testDb = null!;

    public async Task InitializeAsync()
    {
        _testDb = await PostgreSqlTestDatabase.CreateAsync(fixture);
    }

    public async Task DisposeAsync()
    {
        await _testDb.DisposeAsync();
    }

    private static TenantContext CreateContext(Guid tenantId, string role = TenantRoles.Owner)
    {
        var ctx = new TenantContext();
        ctx.SetTenant(tenantId, role);
        return ctx;
    }

    private static TenantDataImportRequest CreateRequest(
        string plansCsv = PlansCsv,
        string accountsCsv = AccountsCsv,
        string subscriptionsCsv = SubscriptionsCsv,
        bool apply = false) =>
        new(
            new MemoryStream(Encoding.UTF8.GetBytes(plansCsv)),
            new MemoryStream(Encoding.UTF8.GetBytes(accountsCsv)),
            new MemoryStream(Encoding.UTF8.GetBytes(subscriptionsCsv)),
            apply);

    private AppDbContext CreateDbContextWithInterceptor(TenantContext ctx, IInterceptor interceptor)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(
                _testDb.ConnectionString,
                npgsqlOptions => npgsqlOptions
                    .MigrationsAssembly(typeof(AppDbContext).Assembly.FullName)
                    .MigrationsHistoryTable("ef_migrations_history"))
            .UseSnakeCaseNamingConvention()
            .AddInterceptors(interceptor)
            .Options;

        return new AppDbContext(options, ctx);
    }

    [Fact]
    public async Task Preview_Apply_Idempotency_ForeignKeys_AndMultiTenantIsolation_ShouldWorkOnPostgreSql()
    {
        Guid tenantAId;
        Guid tenantBId;
        await using (var setupDb = _testDb.CreateDbContext())
        {
            var userA = await PostgreSqlSeedHelper.CreateUserAsync(setupDb, "owner-a@acme.io");
            var userB = await PostgreSqlSeedHelper.CreateUserAsync(setupDb, "owner-b@beta.io");
            tenantAId = (await PostgreSqlSeedHelper.ProvisionTenantAsync(setupDb, userA.Id, "Tenant A", "tenant-a")).TenantId;
            tenantBId = (await PostgreSqlSeedHelper.ProvisionTenantAsync(setupDb, userB.Id, "Tenant B", "tenant-b")).TenantId;
        }

        // 1. Preview leaves all row counts unchanged
        await using (var db = _testDb.CreateDbContext(CreateContext(tenantAId)))
        {
            var service = new TenantDataImportService(db, CreateContext(tenantAId), TimeProvider.System);
            var preview = await service.ExecuteAsync(CreateRequest(apply: false));

            Assert.False(preview.Applied);
            Assert.Equal(tenantAId, preview.TenantId);
            Assert.Equal(2, preview.AccountsToCreate);
            Assert.Equal(0, preview.AccountsCreated);
            Assert.Equal(2, preview.SubscriptionsToCreate);
            Assert.Equal(0, preview.SubscriptionsCreated);
        }

        await using (var verifyPreviewDb = _testDb.CreateDbContext(CreateContext(tenantAId)))
        {
            Assert.Equal(0, await verifyPreviewDb.Accounts.CountAsync());
            Assert.Equal(0, await verifyPreviewDb.Subscriptions.CountAsync());
        }

        // 2. Apply creates Accounts and Subscriptions atomically with correct FK mapping
        await using (var db = _testDb.CreateDbContext(CreateContext(tenantAId)))
        {
            var service = new TenantDataImportService(db, CreateContext(tenantAId), TimeProvider.System);
            var applied = await service.ExecuteAsync(CreateRequest(apply: true));

            Assert.True(applied.Applied);
            Assert.Equal(2, applied.AccountsCreated);
            Assert.Equal(2, applied.SubscriptionsCreated);
        }

        await using (var verifyApplyDb = _testDb.CreateDbContext(CreateContext(tenantAId)))
        {
            var accounts = await verifyApplyDb.Accounts.OrderBy(a => a.ExternalAccountId).ToListAsync();
            var subscriptions = await verifyApplyDb.Subscriptions.OrderBy(s => s.ExternalSubscriptionId).ToListAsync();

            Assert.Equal(2, accounts.Count);
            Assert.Equal(2, subscriptions.Count);
            Assert.Equal(accounts[0].Id, subscriptions[0].AccountId);
            Assert.Equal(accounts[1].Id, subscriptions[1].AccountId);
            Assert.All(accounts, a => Assert.Equal(tenantAId, a.TenantId));
            Assert.All(subscriptions, s => Assert.Equal(tenantAId, s.TenantId));
        }

        // 3. Repeated apply creates no additional records
        await using (var db = _testDb.CreateDbContext(CreateContext(tenantAId)))
        {
            var service = new TenantDataImportService(db, CreateContext(tenantAId), TimeProvider.System);
            var repeat = await service.ExecuteAsync(CreateRequest(apply: true));

            Assert.True(repeat.Applied);
            Assert.Equal(2, repeat.ExistingAccounts);
            Assert.Equal(0, repeat.AccountsCreated);
            Assert.Equal(2, repeat.ExistingSubscriptions);
            Assert.Equal(0, repeat.SubscriptionsCreated);
        }

        // 4. Same external IDs can exist independently in Tenant B
        await using (var dbB = _testDb.CreateDbContext(CreateContext(tenantBId)))
        {
            var serviceB = new TenantDataImportService(dbB, CreateContext(tenantBId), TimeProvider.System);
            var reportB = await serviceB.ExecuteAsync(CreateRequest(apply: true));

            Assert.True(reportB.Applied);
            Assert.Equal(tenantBId, reportB.TenantId);
            Assert.Equal(2, reportB.AccountsCreated);
            Assert.Equal(2, reportB.SubscriptionsCreated);
        }

        await using (var verifyB = _testDb.CreateDbContext(CreateContext(tenantBId)))
        {
            Assert.Equal(2, await verifyB.Accounts.CountAsync());
            Assert.Equal(2, await verifyB.Subscriptions.CountAsync());
        }
    }

    [Fact]
    public async Task Apply_ShouldRollbackAllWrites_WhenDatabaseFailureOccursAfterAccountInserts()
    {
        Guid tenantId;
        await using (var setupDb = _testDb.CreateDbContext())
        {
            var user = await PostgreSqlSeedHelper.CreateUserAsync(setupDb, "owner-rollback@acme.io");
            tenantId = (await PostgreSqlSeedHelper.ProvisionTenantAsync(setupDb, user.Id, "Rollback Co", "rollback-co")).TenantId;
        }

        var ctx = CreateContext(tenantId);
        var interceptor = new FailOnSubscriptionsInsertInterceptor();

        await using (var db = CreateDbContextWithInterceptor(ctx, interceptor))
        {
            var service = new TenantDataImportService(db, ctx, TimeProvider.System);

            var ex = await Assert.ThrowsAsync<DbUpdateException>(() =>
                service.ExecuteAsync(CreateRequest(apply: true)));
            Assert.IsType<InvalidOperationException>(ex.InnerException);
        }

        Assert.True(interceptor.FailedOnSubscriptionsInsert);

        await using (var verifyDb = _testDb.CreateDbContext(CreateContext(tenantId)))
        {
            Assert.Equal(0, await verifyDb.Accounts.CountAsync());
            Assert.Equal(0, await verifyDb.Subscriptions.CountAsync());
        }
    }

    [Fact]
    public async Task Apply_ShouldThrowConflictAndLeaveNoPartialWrites_OnConcurrentDuplicateInsert()
    {
        Guid tenantId;
        await using (var setupDb = _testDb.CreateDbContext())
        {
            var user = await PostgreSqlSeedHelper.CreateUserAsync(setupDb, "owner-concurrent@acme.io");
            tenantId = (await PostgreSqlSeedHelper.ProvisionTenantAsync(setupDb, user.Id, "Concurrent Co", "concurrent-co")).TenantId;
        }

        var ctx = CreateContext(tenantId);
        var interceptor = new ConcurrentDuplicateInsertInterceptor(_testDb, tenantId);

        await using (var db = CreateDbContextWithInterceptor(ctx, interceptor))
        {
            var service = new TenantDataImportService(db, ctx, TimeProvider.System);

            await Assert.ThrowsAsync<TenantDataImportConflictException>(() =>
                service.ExecuteAsync(CreateRequest(apply: true)));
        }

        // Only the 1 pre-inserted concurrent account should exist; A2 and all subscriptions must be rolled back.
        await using (var verifyDb = _testDb.CreateDbContext(CreateContext(tenantId)))
        {
            var accounts = await verifyDb.Accounts.ToListAsync();
            Assert.Single(accounts);
            Assert.Equal("A1", accounts[0].ExternalAccountId);
            Assert.Equal(0, await verifyDb.Subscriptions.CountAsync());
        }
    }

    private sealed class FailOnSubscriptionsInsertInterceptor : DbCommandInterceptor
    {
        public bool FailedOnSubscriptionsInsert { get; private set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("INSERT INTO subscriptions", StringComparison.OrdinalIgnoreCase))
            {
                FailedOnSubscriptionsInsert = true;
                throw new InvalidOperationException("Simulated database failure on subscriptions insert.");
            }

            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    private sealed class ConcurrentDuplicateInsertInterceptor(
        PostgreSqlTestDatabase testDb,
        Guid tenantId) : SaveChangesInterceptor
    {
        private bool _triggered;

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (!_triggered)
            {
                _triggered = true;
                var ctx = CreateContext(tenantId);
                await using var concurrentDb = testDb.CreateDbContext(ctx);
                concurrentDb.Accounts.Add(new Domain.Entities.Account
                {
                    Id = Guid.CreateVersion7(),
                    TenantId = tenantId,
                    ExternalAccountId = "A1",
                    Segment = "SMB",
                    AcquisitionChannel = "organic",
                    Region = "EMEA",
                    AccountCreatedDate = new DateOnly(2024, 1, 10),
                    CreatedAt = DateTimeOffset.UtcNow,
                    UpdatedAt = DateTimeOffset.UtcNow
                });
                await concurrentDb.SaveChangesAsync(cancellationToken);
            }

            return await base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }
}
