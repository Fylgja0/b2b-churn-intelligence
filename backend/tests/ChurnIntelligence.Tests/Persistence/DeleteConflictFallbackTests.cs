using ChurnIntelligence.Application.Abstractions.Accounts;
using ChurnIntelligence.Application.Abstractions.Subscriptions;
using ChurnIntelligence.Domain.Entities;
using ChurnIntelligence.Domain.Subscriptions;
using ChurnIntelligence.Domain.Tenancy;
using ChurnIntelligence.Infrastructure.Accounts;
using ChurnIntelligence.Infrastructure.Persistence;
using ChurnIntelligence.Infrastructure.Subscriptions;
using ChurnIntelligence.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;
using Xunit;

namespace ChurnIntelligence.Tests.Persistence;

public sealed class DeleteConflictFallbackTests
{
    private static TenantContext CreateTenantContext(Guid tenantId)
    {
        var ctx = new TenantContext();
        ctx.SetTenant(tenantId, TenantRoles.Owner);
        return ctx;
    }

    private static DbContextOptions<AppDbContext> CreateOptions(
        string databaseName,
        IInterceptor? interceptor = null)
    {
        var builder = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(databaseName);

        if (interceptor is not null)
        {
            builder.AddInterceptors(interceptor);
        }

        return builder.Options;
    }

    [Theory]
    [InlineData(PostgresErrorCodes.ForeignKeyViolation)]
    [InlineData(PostgresErrorCodes.RestrictViolation)]
    public async Task AccountService_DeleteAsync_FallbackShouldReturnConflict_For23503And23001(string sqlState)
    {
        var dbName = Guid.NewGuid().ToString();
        var tenantId = Guid.CreateVersion7();
        var ctx = CreateTenantContext(tenantId);

        Guid accountId;
        await using (var seedDb = new AppDbContext(CreateOptions(dbName), ctx))
        {
            var account = new Account
            {
                Id = Guid.CreateVersion7(),
                TenantId = tenantId,
                ExternalAccountId = "ACC-1",
                Segment = "SMB",
                AcquisitionChannel = "organic",
                AccountCreatedDate = new DateOnly(2024, 1, 1),
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            };
            accountId = account.Id;
            seedDb.Accounts.Add(account);
            await seedDb.SaveChangesAsync();
        }

        // No Subscription exists in DB, so pre-check passes and SaveChanges interceptor triggers fallback catch.
        var interceptor = new ThrowOnDeleteInterceptor<Account>(sqlState, "fk_subscriptions_account");
        await using var db = new AppDbContext(CreateOptions(dbName, interceptor), ctx);
        var service = new AccountService(db, ctx, TimeProvider.System);

        var status = await service.DeleteAsync(accountId);

        Assert.Equal(AccountDeleteStatus.ConflictHasSubscriptions, status);
    }

    [Theory]
    [InlineData(PostgresErrorCodes.UniqueViolation, "fk_subscriptions_account")]
    [InlineData(PostgresErrorCodes.RestrictViolation, "fk_unrelated_constraint")]
    public async Task AccountService_DeleteAsync_FallbackShouldRethrow_ForWrongSqlStateOrConstraint(
        string sqlState,
        string constraintName)
    {
        var dbName = Guid.NewGuid().ToString();
        var tenantId = Guid.CreateVersion7();
        var ctx = CreateTenantContext(tenantId);

        Guid accountId;
        await using (var seedDb = new AppDbContext(CreateOptions(dbName), ctx))
        {
            var account = new Account
            {
                Id = Guid.CreateVersion7(),
                TenantId = tenantId,
                ExternalAccountId = "ACC-1",
                Segment = "SMB",
                AcquisitionChannel = "organic",
                AccountCreatedDate = new DateOnly(2024, 1, 1),
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            };
            accountId = account.Id;
            seedDb.Accounts.Add(account);
            await seedDb.SaveChangesAsync();
        }

        var interceptor = new ThrowOnDeleteInterceptor<Account>(sqlState, constraintName);
        await using var db = new AppDbContext(CreateOptions(dbName, interceptor), ctx);
        var service = new AccountService(db, ctx, TimeProvider.System);

        await Assert.ThrowsAsync<DbUpdateException>(() => service.DeleteAsync(accountId));
    }

    [Theory]
    [InlineData(PostgresErrorCodes.ForeignKeyViolation, "fk_churn_predictions_subscription")]
    [InlineData(PostgresErrorCodes.RestrictViolation, "fk_churn_predictions_subscription")]
    [InlineData(PostgresErrorCodes.ForeignKeyViolation, "fk_intervention_events_subscription")]
    [InlineData(PostgresErrorCodes.RestrictViolation, "fk_intervention_events_subscription")]
    public async Task SubscriptionService_DeleteAsync_FallbackShouldReturnConflict_For23503And23001(
        string sqlState,
        string constraintName)
    {
        var dbName = Guid.NewGuid().ToString();
        var tenantId = Guid.CreateVersion7();
        var ctx = CreateTenantContext(tenantId);

        Guid subscriptionId;
        await using (var seedDb = new AppDbContext(CreateOptions(dbName), ctx))
        {
            var subscription = new Subscription
            {
                Id = Guid.CreateVersion7(),
                TenantId = tenantId,
                AccountId = Guid.CreateVersion7(),
                ExternalSubscriptionId = "SUB-1",
                PlanName = "Growth",
                Status = SubscriptionStatuses.Active,
                MrrAmount = 100m,
                Seats = 5,
                SubscriptionStartDate = new DateOnly(2024, 1, 1),
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            };
            subscriptionId = subscription.Id;
            seedDb.Subscriptions.Add(subscription);
            await seedDb.SaveChangesAsync();
        }

        // No ChurnPrediction or InterventionEvent exists in DB, so pre-checks pass and SaveChanges triggers fallback.
        var interceptor = new ThrowOnDeleteInterceptor<Subscription>(sqlState, constraintName);
        await using var db = new AppDbContext(CreateOptions(dbName, interceptor), ctx);
        var service = new SubscriptionService(db, ctx, TimeProvider.System);

        var status = await service.DeleteAsync(subscriptionId);

        Assert.Equal(SubscriptionDeleteStatus.ConflictInUse, status);
    }

    [Theory]
    [InlineData(PostgresErrorCodes.UniqueViolation, "fk_churn_predictions_subscription")]
    [InlineData(PostgresErrorCodes.RestrictViolation, "fk_unrelated_constraint")]
    public async Task SubscriptionService_DeleteAsync_FallbackShouldRethrow_ForWrongSqlStateOrConstraint(
        string sqlState,
        string constraintName)
    {
        var dbName = Guid.NewGuid().ToString();
        var tenantId = Guid.CreateVersion7();
        var ctx = CreateTenantContext(tenantId);

        Guid subscriptionId;
        await using (var seedDb = new AppDbContext(CreateOptions(dbName), ctx))
        {
            var subscription = new Subscription
            {
                Id = Guid.CreateVersion7(),
                TenantId = tenantId,
                AccountId = Guid.CreateVersion7(),
                ExternalSubscriptionId = "SUB-1",
                PlanName = "Growth",
                Status = SubscriptionStatuses.Active,
                MrrAmount = 100m,
                Seats = 5,
                SubscriptionStartDate = new DateOnly(2024, 1, 1),
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            };
            subscriptionId = subscription.Id;
            seedDb.Subscriptions.Add(subscription);
            await seedDb.SaveChangesAsync();
        }

        var interceptor = new ThrowOnDeleteInterceptor<Subscription>(sqlState, constraintName);
        await using var db = new AppDbContext(CreateOptions(dbName, interceptor), ctx);
        var service = new SubscriptionService(db, ctx, TimeProvider.System);

        await Assert.ThrowsAsync<DbUpdateException>(() => service.DeleteAsync(subscriptionId));
    }

    private sealed class ThrowOnDeleteInterceptor<TEntity>(
        string sqlState,
        string constraintName) : SaveChangesInterceptor where TEntity : class
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (eventData.Context is not null &&
                eventData.Context.ChangeTracker.Entries<TEntity>().Any(e => e.State == EntityState.Deleted))
            {
                var pgException = new PostgresException(
                    messageText: "Simulated delete constraint violation",
                    severity: "ERROR",
                    invariantSeverity: "ERROR",
                    sqlState: sqlState,
                    constraintName: constraintName);

                throw new DbUpdateException("Simulated SaveChanges failure.", pgException);
            }

            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }
}
