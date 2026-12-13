using ChurnIntelligence.Application.Abstractions.Tenancy;
using ChurnIntelligence.Domain.Tenancy;
using ChurnIntelligence.Infrastructure.Identity;
using ChurnIntelligence.Infrastructure.Persistence;
using ChurnIntelligence.Infrastructure.Tenancy;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ChurnIntelligence.Tests.PostgreSql;

[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "PostgreSQL")]
public sealed class TenantMemberPostgreSqlTests(PostgreSqlContainerFixture fixture) : IAsyncLifetime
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

    private static TenantContext CreateContext(Guid tenantId, string role)
    {
        var ctx = new TenantContext();
        ctx.SetTenant(tenantId, role);
        return ctx;
    }

    private static TenantMemberService CreateService(AppDbContext db, TenantContext ctx)
    {
        var userStore = new UserStore<AppUser, IdentityRole<Guid>, AppDbContext, Guid>(db);
        var userManager = new UserManager<AppUser>(
            userStore,
            null!,
            new PasswordHasher<AppUser>(),
            [],
            [],
            new UpperInvariantLookupNormalizer(),
            new IdentityErrorDescriber(),
            null!,
            NullLogger<UserManager<AppUser>>.Instance);

        return new TenantMemberService(db, ctx, userManager, TimeProvider.System);
    }

    [Fact]
    public async Task AddReactivateDuplicateRoleRestrictionsOwnerProtectionAndTenantIsolation_ShouldExecuteOnPostgreSql()
    {
        Guid tenantAId;
        Guid tenantBId;
        Guid ownerAId;
        Guid adminAId;
        Guid memberUserId;
        Guid ownerBId;

        await using (var setupDb = _testDb.CreateDbContext())
        {
            var ownerA = await PostgreSqlSeedHelper.CreateUserAsync(setupDb, "owner-a@acme.io");
            var adminA = await PostgreSqlSeedHelper.CreateUserAsync(setupDb, "admin-a@acme.io");
            var memberUser = await PostgreSqlSeedHelper.CreateUserAsync(setupDb, "Member.User@acme.io");
            var ownerB = await PostgreSqlSeedHelper.CreateUserAsync(setupDb, "owner-b@beta.io");

            var tenantA = await PostgreSqlSeedHelper.ProvisionTenantAsync(setupDb, ownerA.Id, "Tenant A", "tenant-a-tm");
            var tenantB = await PostgreSqlSeedHelper.ProvisionTenantAsync(setupDb, ownerB.Id, "Tenant B", "tenant-b-tm");

            tenantAId = tenantA.TenantId;
            tenantBId = tenantB.TenantId;
            ownerAId = ownerA.Id;
            adminAId = adminA.Id;
            memberUserId = memberUser.Id;
            ownerBId = ownerB.Id;
        }

        // 1. Owner adds existing user by non-normalized email
        await using (var dbOwner = _testDb.CreateDbContext(CreateContext(tenantAId, TenantRoles.Owner)))
        {
            var svcOwner = CreateService(dbOwner, CreateContext(tenantAId, TenantRoles.Owner));

            var addAdmin = await svcOwner.AddByEmailAsync(
                new AddTenantMemberCommand("admin-a@acme.io", TenantRoles.Admin));
            Assert.True(addAdmin.Succeeded);
            Assert.Equal(TenantRoles.Admin, addAdmin.Member!.Role);

            var addMember = await svcOwner.AddByEmailAsync(
                new AddTenantMemberCommand("  member.user@acme.io ", TenantRoles.Analyst));
            Assert.True(addMember.Succeeded);
            Assert.Equal(memberUserId, addMember.Member!.UserId);
            Assert.Equal(TenantMemberStatuses.Active, addMember.Member.Status);

            // 3. Prevent duplicate active membership
            var duplicate = await svcOwner.AddByEmailAsync(
                new AddTenantMemberCommand("member.user@acme.io", TenantRoles.Viewer));
            Assert.False(duplicate.Succeeded);
            Assert.Equal(TenantMemberMutationFailureReason.DuplicateActiveMembership, duplicate.FailureReason);

            // Soft-disable member
            var removed = await svcOwner.RemoveAsync(new RemoveTenantMemberCommand(memberUserId));
            Assert.True(removed.Succeeded);
            Assert.Equal(TenantMemberStatuses.Disabled, removed.Member!.Status);

            // 2. Reactivate disabled membership without creating duplicate rows
            var reactivated = await svcOwner.AddByEmailAsync(
                new AddTenantMemberCommand("member.user@acme.io", TenantRoles.Viewer));
            Assert.True(reactivated.Succeeded);
            Assert.Equal(TenantMemberStatuses.Active, reactivated.Member!.Status);
            Assert.Equal(TenantRoles.Viewer, reactivated.Member.Role);

            var rowCount = await dbOwner.TenantMembers
                .AsNoTracking()
                .CountAsync(m => m.TenantId == tenantAId && m.UserId == memberUserId);
            Assert.Equal(1, rowCount);

            // 5. Prevent removal or demotion of the last active Owner
            var demoteOwner = await svcOwner.UpdateRoleAsync(
                new UpdateTenantMemberRoleCommand(ownerAId, TenantRoles.Admin));
            Assert.False(demoteOwner.Succeeded);
            Assert.Equal(TenantMemberMutationFailureReason.OwnerProtected, demoteOwner.FailureReason);

            var removeOwner = await svcOwner.RemoveAsync(new RemoveTenantMemberCommand(ownerAId));
            Assert.False(removeOwner.Succeeded);
            Assert.Equal(TenantMemberMutationFailureReason.OwnerProtected, removeOwner.FailureReason);

            var assignOwner = await svcOwner.UpdateRoleAsync(
                new UpdateTenantMemberRoleCommand(memberUserId, TenantRoles.Owner));
            Assert.False(assignOwner.Succeeded);
            Assert.Equal(TenantMemberMutationFailureReason.ValidationError, assignOwner.FailureReason);

            // 6. Tenant isolation: Tenant A cannot list, update, or remove Tenant B's member
            var listA = await svcOwner.ListAsync();
            Assert.DoesNotContain(listA, m => m.UserId == ownerBId);

            var crossUpdate = await svcOwner.UpdateRoleAsync(
                new UpdateTenantMemberRoleCommand(ownerBId, TenantRoles.Viewer));
            Assert.False(crossUpdate.Succeeded);
            Assert.Equal(TenantMemberMutationFailureReason.MemberNotFound, crossUpdate.FailureReason);

            var crossRemove = await svcOwner.RemoveAsync(new RemoveTenantMemberCommand(ownerBId));
            Assert.False(crossRemove.Succeeded);
            Assert.Equal(TenantMemberMutationFailureReason.MemberNotFound, crossRemove.FailureReason);
        }

        // 4. Admin role restrictions
        await using (var dbAdmin = _testDb.CreateDbContext(CreateContext(tenantAId, TenantRoles.Admin)))
        {
            var svcAdmin = CreateService(dbAdmin, CreateContext(tenantAId, TenantRoles.Admin));

            var promoteToAdmin = await svcAdmin.UpdateRoleAsync(
                new UpdateTenantMemberRoleCommand(memberUserId, TenantRoles.Admin));
            Assert.False(promoteToAdmin.Succeeded);
            Assert.Equal(TenantMemberMutationFailureReason.ForbiddenRoleOperation, promoteToAdmin.FailureReason);

            var modifyOtherAdmin = await svcAdmin.UpdateRoleAsync(
                new UpdateTenantMemberRoleCommand(adminAId, TenantRoles.Viewer));
            Assert.False(modifyOtherAdmin.Succeeded);
            Assert.Equal(TenantMemberMutationFailureReason.ForbiddenRoleOperation, modifyOtherAdmin.FailureReason);

            var removeOtherAdmin = await svcAdmin.RemoveAsync(new RemoveTenantMemberCommand(adminAId));
            Assert.False(removeOtherAdmin.Succeeded);
            Assert.Equal(TenantMemberMutationFailureReason.ForbiddenRoleOperation, removeOtherAdmin.FailureReason);

            var promoteToAnalyst = await svcAdmin.UpdateRoleAsync(
                new UpdateTenantMemberRoleCommand(memberUserId, TenantRoles.Analyst));
            Assert.True(promoteToAnalyst.Succeeded);
            Assert.Equal(TenantRoles.Analyst, promoteToAnalyst.Member!.Role);
        }
    }

    [Fact]
    public async Task ConcurrentMembershipOperations_ShouldHandleSerializableConflictsCleanly_AndPreserveLastOwner()
    {
        Guid tenantId;
        Guid ownerId;
        Guid userAId;
        Guid userBId;

        await using (var setupDb = _testDb.CreateDbContext())
        {
            var owner = await PostgreSqlSeedHelper.CreateUserAsync(setupDb, "conc-owner@acme.io");
            var userA = await PostgreSqlSeedHelper.CreateUserAsync(setupDb, "conc-a@acme.io");
            var userB = await PostgreSqlSeedHelper.CreateUserAsync(setupDb, "conc-b@acme.io");
            var tenant = await PostgreSqlSeedHelper.ProvisionTenantAsync(setupDb, owner.Id, "Concurrent Tenant", "conc-tenant");

            tenantId = tenant.TenantId;
            ownerId = owner.Id;
            userAId = userA.Id;
            userBId = userB.Id;
        }

        // Concurrent AddByEmailAsync for the same user -> one succeeds, the other gets DuplicateActiveMembership or ConcurrencyConflict
        await using (var db1 = _testDb.CreateDbContext(CreateContext(tenantId, TenantRoles.Owner)))
        await using (var db2 = _testDb.CreateDbContext(CreateContext(tenantId, TenantRoles.Owner)))
        {
            var svc1 = CreateService(db1, CreateContext(tenantId, TenantRoles.Owner));
            var svc2 = CreateService(db2, CreateContext(tenantId, TenantRoles.Owner));

            var results = await Task.WhenAll(
                svc1.AddByEmailAsync(new AddTenantMemberCommand("conc-a@acme.io", TenantRoles.Analyst)),
                svc2.AddByEmailAsync(new AddTenantMemberCommand("conc-a@acme.io", TenantRoles.Viewer)));

            Assert.Equal(1, results.Count(r => r.Succeeded));
            var failed = results.Single(r => !r.Succeeded);
            Assert.True(
                failed.FailureReason is TenantMemberMutationFailureReason.DuplicateActiveMembership
                    or TenantMemberMutationFailureReason.ConcurrencyConflict,
                $"Unexpected failure reason: {failed.FailureReason}");
        }

        // Add userB, then race UpdateRoleAsync and RemoveAsync on userB + concurrent RemoveAsync on last active Owner
        await using (var prepDb = _testDb.CreateDbContext(CreateContext(tenantId, TenantRoles.Owner)))
        {
            var prepSvc = CreateService(prepDb, CreateContext(tenantId, TenantRoles.Owner));
            var addedB = await prepSvc.AddByEmailAsync(new AddTenantMemberCommand("conc-b@acme.io", TenantRoles.Viewer));
            Assert.True(addedB.Succeeded);
        }

        await using (var dbUpdate = _testDb.CreateDbContext(CreateContext(tenantId, TenantRoles.Owner)))
        await using (var dbRemove = _testDb.CreateDbContext(CreateContext(tenantId, TenantRoles.Owner)))
        await using (var dbOwnerGuard = _testDb.CreateDbContext(CreateContext(tenantId, TenantRoles.Owner)))
        {
            var svcUpdate = CreateService(dbUpdate, CreateContext(tenantId, TenantRoles.Owner));
            var svcRemove = CreateService(dbRemove, CreateContext(tenantId, TenantRoles.Owner));
            var svcOwnerGuard = CreateService(dbOwnerGuard, CreateContext(tenantId, TenantRoles.Owner));

            var tUpdate = svcUpdate.UpdateRoleAsync(new UpdateTenantMemberRoleCommand(userBId, TenantRoles.Analyst));
            var tRemove = svcRemove.RemoveAsync(new RemoveTenantMemberCommand(userBId));
            var tOwnerRemove = svcOwnerGuard.RemoveAsync(new RemoveTenantMemberCommand(ownerId));

            var results = await Task.WhenAll(tUpdate, tRemove, tOwnerRemove);

            // Last-active-owner removal must be rejected cleanly
            Assert.False(results[2].Succeeded);
            Assert.Equal(TenantMemberMutationFailureReason.OwnerProtected, results[2].FailureReason);

            // Any failed concurrent mutation on userB must map to ConcurrencyConflict or MemberNotFound (never throw)
            foreach (var r in results.Take(2).Where(x => !x.Succeeded))
            {
                Assert.True(
                    r.FailureReason is TenantMemberMutationFailureReason.ConcurrencyConflict
                        or TenantMemberMutationFailureReason.MemberNotFound,
                    $"Unexpected concurrent failure reason: {r.FailureReason}");
            }
        }

        await using (var verifyDb = _testDb.CreateDbContext(CreateContext(tenantId, TenantRoles.Owner)))
        {
            var activeOwnerCount = await verifyDb.TenantMembers
                .AsNoTracking()
                .CountAsync(m =>
                    m.TenantId == tenantId &&
                    m.Status == TenantMemberStatuses.Active &&
                    m.Role == TenantRoles.Owner);
            Assert.Equal(1, activeOwnerCount);

            var userACount = await verifyDb.TenantMembers
                .AsNoTracking()
                .CountAsync(m => m.TenantId == tenantId && m.UserId == userAId);
            Assert.Equal(1, userACount);
        }
    }
}
