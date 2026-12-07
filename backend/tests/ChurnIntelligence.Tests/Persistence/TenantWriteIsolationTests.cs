using ChurnIntelligence.Application.Abstractions.Tenancy;
using ChurnIntelligence.Domain.Entities;
using ChurnIntelligence.Domain.Tenancy;
using ChurnIntelligence.Infrastructure.Persistence;
using ChurnIntelligence.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ChurnIntelligence.Tests.Persistence;

public sealed class TenantWriteIsolationTests
{
    private static DbContextOptions<AppDbContext> CreateOptions() =>
        new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

    private static async Task<(Guid TenantA, Guid TenantB, Guid OwnerId)> SeedTwoTenantsAsync(
        DbContextOptions<AppDbContext> options)
    {
        var ownerId = Guid.CreateVersion7();
        await using var db = new AppDbContext(options, new TenantContext());
        var provisioning = new TenantProvisioningService(db, TimeProvider.System);

        var a = await provisioning.CreateTenantAsync(new(ownerId, "Tenant A", "tenant-a"));
        var b = await provisioning.CreateTenantAsync(new(ownerId, "Tenant B", "tenant-b"));

        return (a.Tenant!.TenantId, b.Tenant!.TenantId, ownerId);
    }

    private static Account CreateAccount(Guid tenantId, string externalId = "ACC-1") => new()
    {
        Id = Guid.CreateVersion7(),
        TenantId = tenantId,
        ExternalAccountId = externalId,
        Segment = "SMB",
        AcquisitionChannel = "organic",
        AccountCreatedDate = new DateOnly(2024, 1, 1),
        CreatedAt = DateTimeOffset.UtcNow,
        UpdatedAt = DateTimeOffset.UtcNow
    };

    [Fact]
    public async Task Insert_ShouldFail_WhenTenantContextIsUnset_ForAsyncAndSync()
    {
        var options = CreateOptions();
        var (tenantA, _, _) = await SeedTwoTenantsAsync(options);

        await using var db = new AppDbContext(options, new TenantContext());
        db.Accounts.Add(CreateAccount(tenantA));

        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        Assert.Throws<InvalidOperationException>(() => db.SaveChanges());
    }

    [Fact]
    public async Task Insert_ShouldSucceed_WithMatchingTenant_AndFail_WithDifferentTenant()
    {
        var options = CreateOptions();
        var (tenantA, tenantB, _) = await SeedTwoTenantsAsync(options);

        var ctx = new TenantContext();
        ctx.SetTenant(tenantA, TenantRoles.Owner);

        await using (var db = new AppDbContext(options, ctx))
        {
            db.Accounts.Add(CreateAccount(tenantA, "A-1"));
            await db.SaveChangesAsync();
            Assert.Single(await db.Accounts.ToListAsync());
        }

        await using (var dbWrong = new AppDbContext(options, ctx))
        {
            dbWrong.Accounts.Add(CreateAccount(tenantB, "B-1"));
            await Assert.ThrowsAsync<InvalidOperationException>(() => dbWrong.SaveChangesAsync());
        }
    }

    [Fact]
    public async Task Update_ShouldSucceed_ForOwnTenant_AndFail_ForOtherTenantOrTenantIdMutation()
    {
        var options = CreateOptions();
        var (tenantA, tenantB, _) = await SeedTwoTenantsAsync(options);

        var ctxA = new TenantContext();
        ctxA.SetTenant(tenantA, TenantRoles.Owner);
        var accountA = CreateAccount(tenantA, "A-1");

        await using (var dbA = new AppDbContext(options, ctxA))
        {
            dbA.Accounts.Add(accountA);
            await dbA.SaveChangesAsync();

            accountA.Segment = "Mid-Market";
            await dbA.SaveChangesAsync();
        }

        // Attempt to mutate TenantId on own entity must fail.
        await using (var dbMutate = new AppDbContext(options, ctxA))
        {
            var loaded = await dbMutate.Accounts.SingleAsync(a => a.Id == accountA.Id);
            loaded.TenantId = tenantB;
            await Assert.ThrowsAsync<InvalidOperationException>(() => dbMutate.SaveChangesAsync());
        }

        // Attempt by Tenant B to update Tenant A's entity loaded via IgnoreQueryFilters must fail.
        var ctxB = new TenantContext();
        ctxB.SetTenant(tenantB, TenantRoles.Owner);
        await using (var dbB = new AppDbContext(options, ctxB))
        {
            var foreign = await dbB.Accounts.IgnoreQueryFilters().SingleAsync(a => a.Id == accountA.Id);
            foreign.Segment = "Hijacked";
            await Assert.ThrowsAsync<InvalidOperationException>(() => dbB.SaveChangesAsync());
        }
    }

    [Fact]
    public async Task Delete_ShouldFail_WhenDeletingForeignEntityLoadedViaIgnoreQueryFilters()
    {
        var options = CreateOptions();
        var (tenantA, tenantB, _) = await SeedTwoTenantsAsync(options);

        var ctxA = new TenantContext();
        ctxA.SetTenant(tenantA, TenantRoles.Owner);
        var accountA = CreateAccount(tenantA, "A-1");

        await using (var dbA = new AppDbContext(options, ctxA))
        {
            dbA.Accounts.Add(accountA);
            await dbA.SaveChangesAsync();
        }

        var ctxB = new TenantContext();
        ctxB.SetTenant(tenantB, TenantRoles.Owner);
        await using var dbB = new AppDbContext(options, ctxB);
        var foreign = await dbB.Accounts.IgnoreQueryFilters().SingleAsync(a => a.Id == accountA.Id);
        dbB.Accounts.Remove(foreign);

        await Assert.ThrowsAsync<InvalidOperationException>(() => dbB.SaveChangesAsync());
    }

    [Fact]
    public async Task TenantMember_ShouldEnforceTenantWriteIsolation()
    {
        var options = CreateOptions();
        var (tenantA, tenantB, _) = await SeedTwoTenantsAsync(options);
        var otherUserId = Guid.CreateVersion7();

        // Unset context cannot insert TenantMember directly.
        await using (var unsetDb = new AppDbContext(options, new TenantContext()))
        {
            unsetDb.TenantMembers.Add(new TenantMember
            {
                TenantId = tenantA,
                UserId = otherUserId,
                Role = TenantRoles.Analyst,
                Status = "active",
                JoinedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            });
            await Assert.ThrowsAsync<InvalidOperationException>(() => unsetDb.SaveChangesAsync());
        }

        // Tenant B cannot insert/update TenantMember for Tenant A.
        var ctxB = new TenantContext();
        ctxB.SetTenant(tenantB, TenantRoles.Owner);
        await using (var dbB = new AppDbContext(options, ctxB))
        {
            dbB.TenantMembers.Add(new TenantMember
            {
                TenantId = tenantA,
                UserId = otherUserId,
                Role = TenantRoles.Analyst,
                Status = "active",
                JoinedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            });
            await Assert.ThrowsAsync<InvalidOperationException>(() => dbB.SaveChangesAsync());
        }
    }

    [Fact]
    public async Task TenantRoot_ShouldRejectDirectInsertAndDelete()
    {
        var options = CreateOptions();
        var (tenantA, _, _) = await SeedTwoTenantsAsync(options);

        var ctxA = new TenantContext();
        ctxA.SetTenant(tenantA, TenantRoles.Owner);

        // Direct Tenant insert outside provisioning scope must fail.
        await using (var dbInsert = new AppDbContext(options, ctxA))
        {
            dbInsert.Tenants.Add(new Tenant
            {
                Id = Guid.CreateVersion7(),
                Name = "Bypass",
                Slug = "bypass",
                Status = "active",
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            });
            await Assert.ThrowsAsync<InvalidOperationException>(() => dbInsert.SaveChangesAsync());
        }

        // Tenant delete must fail even with active TenantContext.
        await using (var dbDelete = new AppDbContext(options, ctxA))
        {
            var tenant = await dbDelete.Tenants.SingleAsync(t => t.Id == tenantA);
            dbDelete.Tenants.Remove(tenant);
            await Assert.ThrowsAsync<InvalidOperationException>(() => dbDelete.SaveChangesAsync());
        }
    }

    [Fact]
    public async Task ProvisioningScope_ShouldRejectInvalidCombinations()
    {
        var options = CreateOptions();
        var tenantId = Guid.CreateVersion7();

        // Missing owner role or extra entity inside provisioning scope must fail.
        await using var db = new AppDbContext(options, new TenantContext());
        using var _ = db.BeginProvisioningScope();

        db.Tenants.Add(new Tenant
        {
            Id = tenantId,
            Name = "Invalid",
            Slug = "invalid",
            Status = "active",
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        });
        db.TenantMembers.Add(new TenantMember
        {
            TenantId = tenantId,
            UserId = Guid.CreateVersion7(),
            Role = TenantRoles.Viewer,
            Status = "active",
            JoinedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        });

        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task InterventionEvent_ShouldAllowTenantScopedInsert_AndRejectUpdateOrDelete()
    {
        var options = CreateOptions();
        var (tenantA, _, _) = await SeedTwoTenantsAsync(options);

        var ctxA = new TenantContext();
        ctxA.SetTenant(tenantA, TenantRoles.Owner);

        var ev = new InterventionEvent
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantA,
            SubscriptionId = Guid.CreateVersion7(),
            EventType = "created",
            OccurredAt = DateTimeOffset.UtcNow,
            CreatedAt = DateTimeOffset.UtcNow
        };

        await using (var dbInsert = new AppDbContext(options, ctxA))
        {
            dbInsert.InterventionEvents.Add(ev);
            await dbInsert.SaveChangesAsync();
        }

        await using (var dbUpdate = new AppDbContext(options, ctxA))
        {
            var loaded = await dbUpdate.InterventionEvents.SingleAsync(e => e.Id == ev.Id);
            loaded.Notes = "Tampered";
            await Assert.ThrowsAsync<InvalidOperationException>(() => dbUpdate.SaveChangesAsync());
        }

        await using (var dbDelete = new AppDbContext(options, ctxA))
        {
            var loaded = await dbDelete.InterventionEvents.SingleAsync(e => e.Id == ev.Id);
            dbDelete.InterventionEvents.Remove(loaded);
            await Assert.ThrowsAsync<InvalidOperationException>(() => dbDelete.SaveChangesAsync());
        }
    }

    [Fact]
    public async Task Provisioning_ShouldFail_WhenTenantContextIsActive_AndPersistNothing()
    {
        var options = CreateOptions();
        var (tenantA, _, _) = await SeedTwoTenantsAsync(options);

        var ctxA = new TenantContext();
        ctxA.SetTenant(tenantA, TenantRoles.Owner);

        await using var db = new AppDbContext(options, ctxA);
        var provisioning = new TenantProvisioningService(db, TimeProvider.System);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            provisioning.CreateTenantAsync(new(Guid.CreateVersion7(), "Should Fail", "should-fail")));

        Assert.Equal(2, await db.Tenants.IgnoreQueryFilters().CountAsync());
        Assert.Equal(2, await db.TenantMembers.IgnoreQueryFilters().CountAsync());
    }

    [Fact]
    public async Task TenantMember_ShouldAllowOwnUpdateAndDelete_AndRejectForeignOrUnsetContext()
    {
        var options = CreateOptions();
        var (tenantA, tenantB, _) = await SeedTwoTenantsAsync(options);
        var memberUserId = Guid.CreateVersion7();

        var ctxA = new TenantContext();
        ctxA.SetTenant(tenantA, TenantRoles.Owner);

        // Insert a member in Tenant A
        await using (var db = new AppDbContext(options, ctxA))
        {
            db.TenantMembers.Add(new TenantMember
            {
                TenantId = tenantA,
                UserId = memberUserId,
                Role = TenantRoles.Viewer,
                Status = "active",
                JoinedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            });
            await db.SaveChangesAsync();
        }

        // Foreign tenant (Tenant B) cannot update or delete Tenant A's member loaded via IgnoreQueryFilters
        var ctxB = new TenantContext();
        ctxB.SetTenant(tenantB, TenantRoles.Owner);
        await using (var dbBUpdate = new AppDbContext(options, ctxB))
        {
            var foreignMember = await dbBUpdate.TenantMembers
                .IgnoreQueryFilters()
                .SingleAsync(m => m.TenantId == tenantA && m.UserId == memberUserId);
            foreignMember.Role = TenantRoles.Admin;
            await Assert.ThrowsAsync<InvalidOperationException>(() => dbBUpdate.SaveChangesAsync());
        }

        await using (var dbBDelete = new AppDbContext(options, ctxB))
        {
            var foreignMember = await dbBDelete.TenantMembers
                .IgnoreQueryFilters()
                .SingleAsync(m => m.TenantId == tenantA && m.UserId == memberUserId);
            dbBDelete.TenantMembers.Remove(foreignMember);
            await Assert.ThrowsAsync<InvalidOperationException>(() => dbBDelete.SaveChangesAsync());
        }

        // Unset TenantContext cannot update or delete Tenant A's member
        await using (var dbUnsetUpdate = new AppDbContext(options, new TenantContext()))
        {
            var member = await dbUnsetUpdate.TenantMembers
                .IgnoreQueryFilters()
                .SingleAsync(m => m.TenantId == tenantA && m.UserId == memberUserId);
            member.Status = "disabled";
            await Assert.ThrowsAsync<InvalidOperationException>(() => dbUnsetUpdate.SaveChangesAsync());
        }

        await using (var dbUnsetDelete = new AppDbContext(options, new TenantContext()))
        {
            var member = await dbUnsetDelete.TenantMembers
                .IgnoreQueryFilters()
                .SingleAsync(m => m.TenantId == tenantA && m.UserId == memberUserId);
            dbUnsetDelete.TenantMembers.Remove(member);
            await Assert.ThrowsAsync<InvalidOperationException>(() => dbUnsetDelete.SaveChangesAsync());
        }

        // Active Tenant A can update its own member
        await using (var dbAUpdate = new AppDbContext(options, ctxA))
        {
            var ownMember = await dbAUpdate.TenantMembers
                .SingleAsync(m => m.TenantId == tenantA && m.UserId == memberUserId);
            ownMember.Role = TenantRoles.Analyst;
            await dbAUpdate.SaveChangesAsync();
        }

        // Active Tenant A can delete its own member
        await using (var dbADelete = new AppDbContext(options, ctxA))
        {
            var ownMember = await dbADelete.TenantMembers
                .SingleAsync(m => m.TenantId == tenantA && m.UserId == memberUserId);
            dbADelete.TenantMembers.Remove(ownMember);
            await dbADelete.SaveChangesAsync();
            Assert.Single(await dbADelete.TenantMembers.ToListAsync());
        }
    }

    [Fact]
    public async Task TenantRoot_ShouldAllowOwnUpdate_AndRejectForeignUpdate()
    {
        var options = CreateOptions();
        var (tenantA, tenantB, _) = await SeedTwoTenantsAsync(options);

        var ctxA = new TenantContext();
        ctxA.SetTenant(tenantA, TenantRoles.Owner);

        await using (var dbA = new AppDbContext(options, ctxA))
        {
            var ownTenant = await dbA.Tenants.SingleAsync(t => t.Id == tenantA);
            ownTenant.Name = "Tenant A Updated";
            await dbA.SaveChangesAsync();
        }

        await using (var dbForeign = new AppDbContext(options, ctxA))
        {
            var foreignTenant = await dbForeign.Tenants
                .IgnoreQueryFilters()
                .SingleAsync(t => t.Id == tenantB);
            foreignTenant.Name = "Hijacked";
            await Assert.ThrowsAsync<InvalidOperationException>(() => dbForeign.SaveChangesAsync());
        }
    }

    [Fact]
    public async Task ProvisioningScope_ShouldAllowOnlyOneSaveChanges_AndAllowNewScopeAfterDispose()
    {
        var options = CreateOptions();
        var ownerId = Guid.CreateVersion7();

        await using var db = new AppDbContext(options, new TenantContext());

        using (db.BeginProvisioningScope())
        {
            var tenant1Id = Guid.CreateVersion7();
            db.Tenants.Add(new Tenant
            {
                Id = tenant1Id,
                Name = "First",
                Slug = "first",
                Status = "active",
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            });
            db.TenantMembers.Add(new TenantMember
            {
                TenantId = tenant1Id,
                UserId = ownerId,
                Role = TenantRoles.Owner,
                Status = "active",
                JoinedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            });

            await db.SaveChangesAsync();

            // Second SaveChanges within the same scope must fail even with valid Tenant + owner TenantMember.
            var tenant2Id = Guid.CreateVersion7();
            db.Tenants.Add(new Tenant
            {
                Id = tenant2Id,
                Name = "Second",
                Slug = "second",
                Status = "active",
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            });
            db.TenantMembers.Add(new TenantMember
            {
                TenantId = tenant2Id,
                UserId = ownerId,
                Role = TenantRoles.Owner,
                Status = "active",
                JoinedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            });

            await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        }

        // Clear tracked failed entries before starting a new scope.
        db.ChangeTracker.Clear();

        // After Dispose, a new provisioning scope must succeed.
        using (db.BeginProvisioningScope())
        {
            var tenant3Id = Guid.CreateVersion7();
            db.Tenants.Add(new Tenant
            {
                Id = tenant3Id,
                Name = "Third",
                Slug = "third",
                Status = "active",
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            });
            db.TenantMembers.Add(new TenantMember
            {
                TenantId = tenant3Id,
                UserId = ownerId,
                Role = TenantRoles.Owner,
                Status = "active",
                JoinedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            });

            await db.SaveChangesAsync();
        }

        Assert.Equal(2, await db.Tenants.IgnoreQueryFilters().CountAsync());
    }

    [Fact]
    public async Task ProvisioningScope_ShouldBeConsumed_EvenByEmptySaveChanges()
    {
        var options = CreateOptions();
        var ownerId = Guid.CreateVersion7();

        await using var db = new AppDbContext(options, new TenantContext());

        using (db.BeginProvisioningScope())
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());

            var tenantId = Guid.CreateVersion7();
            db.Tenants.Add(new Tenant
            {
                Id = tenantId,
                Name = "After Empty",
                Slug = "after-empty",
                Status = "active",
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            });
            db.TenantMembers.Add(new TenantMember
            {
                TenantId = tenantId,
                UserId = ownerId,
                Role = TenantRoles.Owner,
                Status = "active",
                JoinedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            });

            await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        }

        Assert.Empty(await db.Tenants.IgnoreQueryFilters().ToListAsync());
    }

    [Fact]
    public void ProvisioningScope_SyncSaveChanges_ShouldAllowOnlyOneAttempt_AndConsumeOnFailure()
    {
        var options = CreateOptions();
        var ownerId = Guid.CreateVersion7();

        using var db = new AppDbContext(options, new TenantContext());

        // 1) Failed first sync SaveChanges must consume the scope so a second valid sync SaveChanges fails.
        using (db.BeginProvisioningScope())
        {
            var invalidTenantId = Guid.CreateVersion7();
            db.Tenants.Add(new Tenant
            {
                Id = invalidTenantId,
                Name = "Invalid Role",
                Slug = "invalid-role",
                Status = "active",
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            });
            db.TenantMembers.Add(new TenantMember
            {
                TenantId = invalidTenantId,
                UserId = ownerId,
                Role = TenantRoles.Viewer,
                Status = "active",
                JoinedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            });

            Assert.Throws<InvalidOperationException>(() => db.SaveChanges());

            db.ChangeTracker.Clear();

            var validTenantId = Guid.CreateVersion7();
            db.Tenants.Add(new Tenant
            {
                Id = validTenantId,
                Name = "Valid After Failure",
                Slug = "valid-after-failure",
                Status = "active",
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            });
            db.TenantMembers.Add(new TenantMember
            {
                TenantId = validTenantId,
                UserId = ownerId,
                Role = TenantRoles.Owner,
                Status = "active",
                JoinedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            });

            Assert.Throws<InvalidOperationException>(() => db.SaveChanges());
        }

        db.ChangeTracker.Clear();

        // 2) After Dispose, a fresh scope with sync SaveChanges succeeds once and rejects a second sync SaveChanges.
        using (db.BeginProvisioningScope())
        {
            var tenant1Id = Guid.CreateVersion7();
            db.Tenants.Add(new Tenant
            {
                Id = tenant1Id,
                Name = "Sync First",
                Slug = "sync-first",
                Status = "active",
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            });
            db.TenantMembers.Add(new TenantMember
            {
                TenantId = tenant1Id,
                UserId = ownerId,
                Role = TenantRoles.Owner,
                Status = "active",
                JoinedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            });

            db.SaveChanges();

            var tenant2Id = Guid.CreateVersion7();
            db.Tenants.Add(new Tenant
            {
                Id = tenant2Id,
                Name = "Sync Second",
                Slug = "sync-second",
                Status = "active",
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            });
            db.TenantMembers.Add(new TenantMember
            {
                TenantId = tenant2Id,
                UserId = ownerId,
                Role = TenantRoles.Owner,
                Status = "active",
                JoinedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            });

            Assert.Throws<InvalidOperationException>(() => db.SaveChanges());
        }

        Assert.Single(db.Tenants.IgnoreQueryFilters().ToList());
    }
}
