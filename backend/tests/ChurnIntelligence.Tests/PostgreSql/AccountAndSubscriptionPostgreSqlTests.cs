using ChurnIntelligence.Domain.Tenancy;
using ChurnIntelligence.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit;

namespace ChurnIntelligence.Tests.PostgreSql;

[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "PostgreSQL")]
public sealed class AccountAndSubscriptionPostgreSqlTests(PostgreSqlContainerFixture fixture) : IAsyncLifetime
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

    private async Task<(Guid TenantA, Guid TenantB, Guid UserId)> SeedTwoTenantsAsync()
    {
        await using var db = _testDb.CreateDbContext();
        var user = await PostgreSqlSeedHelper.CreateUserAsync(db, "owner@acme.io");
        var tenantA = await PostgreSqlSeedHelper.ProvisionTenantAsync(db, user.Id, "Tenant A", "tenant-a");
        var tenantB = await PostgreSqlSeedHelper.ProvisionTenantAsync(db, user.Id, "Tenant B", "tenant-b");
        return (tenantA.TenantId, tenantB.TenantId, user.Id);
    }

    private static TenantContext CreateContext(Guid tenantId, string role = TenantRoles.Owner)
    {
        var ctx = new TenantContext();
        ctx.SetTenant(tenantId, role);
        return ctx;
    }

    [Fact]
    public async Task Account_UniqueExternalId_ShouldEnforcePerTenant_AndIsolateQueries()
    {
        var (tenantA, tenantB, _) = await SeedTwoTenantsAsync();

        await using (var dbA = _testDb.CreateDbContext(CreateContext(tenantA)))
        {
            await PostgreSqlSeedHelper.CreateAccountAsync(dbA, tenantA, "EXT-001");
        }

        // Duplicate ExternalAccountId in Tenant A must raise 23505 on uq_accounts_tenant_external
        await using (var dbDup = _testDb.CreateDbContext(CreateContext(tenantA)))
        {
            await PostgresExceptionAssertions.AssertConstraintViolationAsync(
                () => PostgreSqlSeedHelper.CreateAccountAsync(dbDup, tenantA, "EXT-001"),
                PostgresErrorCodes.UniqueViolation,
                "uq_accounts_tenant_external");
        }

        // Same ExternalAccountId in Tenant B must succeed
        await using (var dbB = _testDb.CreateDbContext(CreateContext(tenantB)))
        {
            var accountB = await PostgreSqlSeedHelper.CreateAccountAsync(dbB, tenantB, "EXT-001");
            Assert.Equal(tenantB, accountB.TenantId);
        }

        // Global query filter must return only Tenant A's account under Tenant A context
        await using (var dbQueryA = _testDb.CreateDbContext(CreateContext(tenantA)))
        {
            var accounts = await dbQueryA.Accounts.ToListAsync();
            Assert.Single(accounts);
            Assert.Equal(tenantA, accounts[0].TenantId);
        }
    }

    [Fact]
    public async Task Subscription_CompositeForeignKey_ShouldRejectCrossTenantAccount_AndAllowSameTenant()
    {
        var (tenantA, tenantB, _) = await SeedTwoTenantsAsync();

        Guid accountAId;
        await using (var dbA = _testDb.CreateDbContext(CreateContext(tenantA)))
        {
            var accountA = await PostgreSqlSeedHelper.CreateAccountAsync(dbA, tenantA, "ACC-A");
            accountAId = accountA.Id;

            var subA = await PostgreSqlSeedHelper.CreateSubscriptionAsync(dbA, tenantA, accountAId, "SUB-A");
            Assert.Equal(accountAId, subA.AccountId);
        }

        // Tenant B attempting to create a Subscription referencing Tenant A's AccountId must fail with fk_subscriptions_account
        await using var dbB = _testDb.CreateDbContext(CreateContext(tenantB));
        await PostgresExceptionAssertions.AssertConstraintViolationAsync(
            () => PostgreSqlSeedHelper.CreateSubscriptionAsync(dbB, tenantB, accountAId, "SUB-CROSS"),
            PostgresErrorCodes.ForeignKeyViolation,
            "fk_subscriptions_account");
    }

    [Fact]
    public async Task Subscription_UniqueExternalId_ShouldEnforcePerTenant()
    {
        var (tenantA, tenantB, _) = await SeedTwoTenantsAsync();

        Guid accountAId;
        await using (var dbA = _testDb.CreateDbContext(CreateContext(tenantA)))
        {
            var accountA = await PostgreSqlSeedHelper.CreateAccountAsync(dbA, tenantA, "ACC-A");
            accountAId = accountA.Id;
            await PostgreSqlSeedHelper.CreateSubscriptionAsync(dbA, tenantA, accountAId, "SUB-001");
        }

        await using (var dbDup = _testDb.CreateDbContext(CreateContext(tenantA)))
        {
            await PostgresExceptionAssertions.AssertConstraintViolationAsync(
                () => PostgreSqlSeedHelper.CreateSubscriptionAsync(dbDup, tenantA, accountAId, "SUB-001"),
                PostgresErrorCodes.UniqueViolation,
                "uq_subscriptions_tenant_external");
        }

        await using (var dbB = _testDb.CreateDbContext(CreateContext(tenantB)))
        {
            var accountB = await PostgreSqlSeedHelper.CreateAccountAsync(dbB, tenantB, "ACC-B");
            var subB = await PostgreSqlSeedHelper.CreateSubscriptionAsync(dbB, tenantB, accountB.Id, "SUB-001");
            Assert.Equal(tenantB, subB.TenantId);
        }
    }

    [Fact]
    public async Task OnDeleteRestrict_ShouldBlockAccountAndSubscriptionDeletes_WhenReferenced()
    {
        var (tenantA, _, userId) = await SeedTwoTenantsAsync();

        Guid accountId;
        Guid subWithPredictionId;
        Guid subWithEventId;

        await using (var dbSeed = _testDb.CreateDbContext(CreateContext(tenantA)))
        {
            var account = await PostgreSqlSeedHelper.CreateAccountAsync(dbSeed, tenantA, "ACC-DEL");
            accountId = account.Id;

            var sub1 = await PostgreSqlSeedHelper.CreateSubscriptionAsync(dbSeed, tenantA, accountId, "SUB-PRED");
            var sub2 = await PostgreSqlSeedHelper.CreateSubscriptionAsync(dbSeed, tenantA, accountId, "SUB-EVT");
            subWithPredictionId = sub1.Id;
            subWithEventId = sub2.Id;

            var model = await PostgreSqlSeedHelper.CreateModelVersionAsync(dbSeed);
            var run = await PostgreSqlSeedHelper.CreatePredictionRunAsync(dbSeed, tenantA, model.Id, userId);
            await PostgreSqlSeedHelper.CreateChurnPredictionAsync(dbSeed, tenantA, run.Id, subWithPredictionId);
            await PostgreSqlSeedHelper.CreateInterventionEventAsync(dbSeed, tenantA, subWithEventId, userId);
        }

        // 1) Deleting Account with Subscriptions -> 23001 (restrict_violation) fk_subscriptions_account
        await using (var dbAcc = _testDb.CreateDbContext(CreateContext(tenantA)))
        {
            var account = await dbAcc.Accounts.SingleAsync(a => a.Id == accountId);
            dbAcc.Accounts.Remove(account);
            await PostgresExceptionAssertions.AssertConstraintViolationAsync(
                () => dbAcc.SaveChangesAsync(),
                PostgresErrorCodes.RestrictViolation,
                "fk_subscriptions_account");
        }

        // 2) Deleting Subscription referenced by ChurnPrediction -> 23001 (restrict_violation) fk_churn_predictions_subscription
        await using (var dbPred = _testDb.CreateDbContext(CreateContext(tenantA)))
        {
            var sub = await dbPred.Subscriptions.SingleAsync(s => s.Id == subWithPredictionId);
            dbPred.Subscriptions.Remove(sub);
            await PostgresExceptionAssertions.AssertConstraintViolationAsync(
                () => dbPred.SaveChangesAsync(),
                PostgresErrorCodes.RestrictViolation,
                "fk_churn_predictions_subscription");
        }

        // 3) Deleting Subscription referenced by InterventionEvent -> 23001 (restrict_violation) fk_intervention_events_subscription
        await using (var dbEvt = _testDb.CreateDbContext(CreateContext(tenantA)))
        {
            var sub = await dbEvt.Subscriptions.SingleAsync(s => s.Id == subWithEventId);
            dbEvt.Subscriptions.Remove(sub);
            await PostgresExceptionAssertions.AssertConstraintViolationAsync(
                () => dbEvt.SaveChangesAsync(),
                PostgresErrorCodes.RestrictViolation,
                "fk_intervention_events_subscription");
        }
    }

    [Fact]
    public async Task TransactionRollback_ShouldRevertInsertedAccount()
    {
        var (tenantA, _, _) = await SeedTwoTenantsAsync();

        await using (var dbTx = _testDb.CreateDbContext(CreateContext(tenantA)))
        {
            await using var transaction = await dbTx.Database.BeginTransactionAsync();
            await PostgreSqlSeedHelper.CreateAccountAsync(dbTx, tenantA, "ACC-ROLLBACK");
            await transaction.RollbackAsync();
        }

        await using var dbVerify = _testDb.CreateDbContext(CreateContext(tenantA));
        Assert.Empty(await dbVerify.Accounts.ToListAsync());
    }

    [Fact]
    public async Task WriteIsolation_ShouldBlockForeignUpdateAndDelete_OnRealPostgreSql()
    {
        var (tenantA, tenantB, _) = await SeedTwoTenantsAsync();

        Guid accountAId;
        await using (var dbA = _testDb.CreateDbContext(CreateContext(tenantA)))
        {
            var acc = await PostgreSqlSeedHelper.CreateAccountAsync(dbA, tenantA, "ACC-ISO");
            accountAId = acc.Id;
        }

        // Attempt update under Tenant B context
        await using (var dbBUpdate = _testDb.CreateDbContext(CreateContext(tenantB)))
        {
            var foreign = await dbBUpdate.Accounts.IgnoreQueryFilters().SingleAsync(a => a.Id == accountAId);
            foreign.Segment = "Enterprise";
            await Assert.ThrowsAsync<InvalidOperationException>(() => dbBUpdate.SaveChangesAsync());
        }

        // Attempt delete under Tenant B context
        await using (var dbBDelete = _testDb.CreateDbContext(CreateContext(tenantB)))
        {
            var foreign = await dbBDelete.Accounts.IgnoreQueryFilters().SingleAsync(a => a.Id == accountAId);
            dbBDelete.Accounts.Remove(foreign);
            await Assert.ThrowsAsync<InvalidOperationException>(() => dbBDelete.SaveChangesAsync());
        }

        // Verify Tenant A record is untouched
        await using var dbVerify = _testDb.CreateDbContext(CreateContext(tenantA));
        var intact = await dbVerify.Accounts.SingleAsync(a => a.Id == accountAId);
        Assert.Equal("SMB", intact.Segment);
    }
}
