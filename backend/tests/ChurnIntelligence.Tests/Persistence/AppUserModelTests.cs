using ChurnIntelligence.Application.Abstractions.Tenancy;
using ChurnIntelligence.Infrastructure.Identity;
using ChurnIntelligence.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ChurnIntelligence.Tests.Persistence;

public sealed class AppUserModelTests
{
    [Fact]
    public void AppUser_NormalizedEmailIndex_ShouldBeUniqueAndFiltered()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql("Host=localhost;Database=test;Username=test;Password=test")
            .UseSnakeCaseNamingConvention()
            .Options;

        using var context = new AppDbContext(options, new NullTenantContext());

        var entityType = context.Model.FindEntityType(typeof(AppUser));
        Assert.NotNull(entityType);

        var normalizedEmailProperty = entityType.FindProperty(nameof(AppUser.NormalizedEmail));
        Assert.NotNull(normalizedEmailProperty);

        var index = entityType.GetIndexes()
            .SingleOrDefault(i => i.Properties.Contains(normalizedEmailProperty));

        Assert.NotNull(index);
        Assert.True(index.IsUnique);
        Assert.Equal("normalized_email IS NOT NULL", index.GetFilter());
        Assert.Equal("ix_asp_net_users_normalized_email", index.GetDatabaseName());
    }

    private sealed class NullTenantContext : ITenantContext
    {
        public Guid? TenantId => null;
        public string? Role => null;
    }
}
