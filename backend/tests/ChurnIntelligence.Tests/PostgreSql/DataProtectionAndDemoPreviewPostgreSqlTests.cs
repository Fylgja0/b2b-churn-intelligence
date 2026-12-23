using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using ChurnIntelligence.Api.Controllers;
using ChurnIntelligence.Application.Abstractions.Tenancy;
using ChurnIntelligence.Infrastructure.Identity;
using ChurnIntelligence.Infrastructure.Interventions;
using ChurnIntelligence.Infrastructure.Persistence;
using ChurnIntelligence.Infrastructure.PredictionRuns;
using ChurnIntelligence.Infrastructure.Tenancy;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ChurnIntelligence.Tests.PostgreSql;

[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "PostgreSQL")]
public sealed class DataProtectionAndDemoPreviewPostgreSqlTests(PostgreSqlContainerFixture fixture) : IAsyncLifetime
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
    public async Task PasswordResetToken_ShouldSurviveServiceProviderRestart_ViaPostgreSqlDataProtectionKeys()
    {
        string resetToken;
        Guid userId;

        // Instance 1: creates user and generates password reset token (persisting key ring in PostgreSQL)
        await using (var sp1 = BuildIdentityServiceProvider(_testDb.ConnectionString))
        {
            using var scope1 = sp1.CreateScope();
            var userManager1 = scope1.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
            var db1 = scope1.ServiceProvider.GetRequiredService<AppDbContext>();

            var user = new AppUser
            {
                Id = Guid.CreateVersion7(),
                UserName = "restart-test@acme.io",
                Email = "restart-test@acme.io"
            };
            userId = user.Id;

            var createResult = await userManager1.CreateAsync(user, "InitialStrongPass123!");
            Assert.True(createResult.Succeeded);

            resetToken = await userManager1.GeneratePasswordResetTokenAsync(user);
            Assert.False(string.IsNullOrWhiteSpace(resetToken));

            var persistedKeyCount = await db1.DataProtectionKeys.CountAsync();
            Assert.True(persistedKeyCount >= 1);
        }

        // Instance 2: brand new DI container (simulating container restart) verifies and consumes the token
        await using (var sp2 = BuildIdentityServiceProvider(_testDb.ConnectionString))
        {
            using var scope2 = sp2.CreateScope();
            var userManager2 = scope2.ServiceProvider.GetRequiredService<UserManager<AppUser>>();

            var user = await userManager2.FindByIdAsync(userId.ToString());
            Assert.NotNull(user);

            var resetResult = await userManager2.ResetPasswordAsync(user!, resetToken, "RestartedStrongPass999!");
            Assert.True(resetResult.Succeeded);

            // Second use fails (single-use due to SecurityStamp rotation)
            var reuseResult = await userManager2.ResetPasswordAsync(user!, resetToken, "AnotherStrongPass888!");
            Assert.False(reuseResult.Succeeded);
        }
    }

    [Fact]
    public async Task DataProtectionKeys_ProtectedWithCertificate_ShouldEncryptXmlAtRest_AndSupportRotation()
    {
        using var cert1 = CreateSelfSignedCert("CN=ChurnDP-Cert1");
        using var cert2 = CreateSelfSignedCert("CN=ChurnDP-Cert2");

        string resetToken;
        Guid userId;

        // Instance 1: encrypts key ring at rest with cert1
        await using (var sp1 = BuildIdentityServiceProvider(_testDb.ConnectionString, primaryCert: cert1))
        {
            using var scope1 = sp1.CreateScope();
            var userManager1 = scope1.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
            var db1 = scope1.ServiceProvider.GetRequiredService<AppDbContext>();

            var user = new AppUser
            {
                Id = Guid.CreateVersion7(),
                UserName = "cert-enc-test@acme.io",
                Email = "cert-enc-test@acme.io"
            };
            userId = user.Id;

            var createResult = await userManager1.CreateAsync(user, "InitialStrongPass123!");
            Assert.True(createResult.Succeeded);

            resetToken = await userManager1.GeneratePasswordResetTokenAsync(user);
            var storedXml = (await db1.DataProtectionKeys.AsNoTracking().ToListAsync())
                .Select(k => k.Xml ?? string.Empty)
                .ToList();

            Assert.NotEmpty(storedXml);
            Assert.All(storedXml, xml =>
            {
                Assert.Contains("encryptedSecret", xml, StringComparison.Ordinal);
                Assert.DoesNotContain("<masterKey", xml, StringComparison.Ordinal);
            });
        }

        // Instance 2: rotated to primary cert2 while retaining cert1 for decryption
        await using (var sp2 = BuildIdentityServiceProvider(_testDb.ConnectionString, primaryCert: cert2, previousCert: cert1))
        {
            using var scope2 = sp2.CreateScope();
            var userManager2 = scope2.ServiceProvider.GetRequiredService<UserManager<AppUser>>();

            var user = await userManager2.FindByIdAsync(userId.ToString());
            Assert.NotNull(user);

            var resetResult = await userManager2.ResetPasswordAsync(user!, resetToken, "RotatedCertPass999!");
            Assert.True(resetResult.Succeeded);
        }
    }

    [Fact]
    public async Task ProductionApi_ShouldStartAndServeHealthConfigAndLogin_WhenOnlyFirstSixMigrationsAreApplied()
    {
        // Roll back to migration #6 (before AddDataProtectionKeys) to simulate existing Production DB
        await using (var db = _testDb.CreateDbContext())
        {
            var migrator = db.Database.GetService<IMigrator>();
            await migrator.MigrateAsync("20261213001047_AddHistoricalDemoRunType");
        }

        var signingKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Production");
            builder.UseSetting("ConnectionStrings:DefaultConnection", _testDb.ConnectionString);
            builder.UseSetting("Jwt:Issuer", "https://prod.churn-intelligence.test");
            builder.UseSetting("Jwt:Audience", "churn-intelligence-api");
            builder.UseSetting("Jwt:SigningKey", signingKey);
            builder.UseSetting("Jwt:AccessTokenMinutes", "15");
            builder.UseSetting("AuthSecurity:AllowPublicRegistration", "false");
            builder.UseSetting("AuthSecurity:EnableRateLimiting", "false");
            builder.UseSetting("Email:Enabled", "false");
        });

        using var client = factory.CreateClient();

        var liveRes = await client.GetAsync("/health/live");
        Assert.Equal(HttpStatusCode.OK, liveRes.StatusCode);

        var configRes = await client.GetAsync("/api/auth/config");
        Assert.Equal(HttpStatusCode.OK, configRes.StatusCode);
        var config = await configRes.Content.ReadFromJsonAsync<AuthConfigResponse>();
        Assert.NotNull(config);
        Assert.False(config!.PublicRegistrationEnabled);
        Assert.False(config.PasswordResetEnabled);

        // Login attempt does not touch data_protection_keys and returns normal 401
        var loginRes = await client.PostAsJsonAsync(
            "/api/auth/login",
            new LoginRequest("nonexistent@acme.io", "SomePassword123!"));
        Assert.Equal(HttpStatusCode.Unauthorized, loginRes.StatusCode);
    }

    [Fact]
    public async Task DemoInterventionPreview_PostgreSql_ShouldEnforceTenantIsolationAndZeroWrites()
    {
        Guid tenantA;
        Guid tenantB;
        Guid demoRunId;

        await using (var db = _testDb.CreateDbContext())
        {
            var userA = await PostgreSqlSeedHelper.CreateUserAsync(db, "pg-demo-a@acme.io");
            var userB = await PostgreSqlSeedHelper.CreateUserAsync(db, "pg-demo-b@acme.io");
            tenantA = (await PostgreSqlSeedHelper.ProvisionTenantAsync(db, userA.Id, "PG Demo A", "pg-demo-a")).TenantId;
            tenantB = (await PostgreSqlSeedHelper.ProvisionTenantAsync(db, userB.Id, "PG Demo B", "pg-demo-b")).TenantId;
        }

        var tenantCtxA = new TenantContext();
        tenantCtxA.SetTenant(tenantA, ChurnIntelligence.Domain.Tenancy.TenantRoles.Owner);

        await using (var dbA = _testDb.CreateDbContext(tenantCtxA))
        {
            var demoModel = await PostgreSqlSeedHelper.CreateModelVersionAsync(
                dbA,
                "1.0.0-prototype",
                validationStatus: HistoricalCohortService.PrototypeHistoricalDemoCandidateStatus,
                isActive: false);

            var run = new ChurnIntelligence.Domain.Entities.PredictionRun
            {
                Id = Guid.CreateVersion7(),
                TenantId = tenantA,
                ModelVersionId = demoModel.Id,
                RunType = PredictionRunExecutionService.HistoricalDemoRunType,
                Status = "completed",
                TotalScored = 10,
                RunConfig = "{}",
                CreatedAt = DateTimeOffset.UtcNow,
                CompletedAt = DateTimeOffset.UtcNow
            };
            demoRunId = run.Id;
            dbA.PredictionRuns.Add(run);
            await dbA.SaveChangesAsync();

            for (var i = 1; i <= 10; i++)
            {
                var acc = await PostgreSqlSeedHelper.CreateAccountAsync(dbA, tenantA, $"PG-ACC-{i:00}");
                var sub = await PostgreSqlSeedHelper.CreateSubscriptionAsync(dbA, tenantA, acc.Id, $"PG-SUB-{i:00}");
                await PostgreSqlSeedHelper.CreateChurnPredictionAsync(
                    dbA,
                    tenantA,
                    run.Id,
                    sub.Id,
                    probability: Math.Round(0.95m - (i * 0.05m), 6),
                    rankPosition: i);
            }

            var previewServiceA = new DemoInterventionPreviewService(dbA, tenantCtxA);

            var previewResult = await previewServiceA.PreviewTopKAsync(demoRunId, 20);
            Assert.True(previewResult.Succeeded);
            Assert.Equal(2, previewResult.Response!.SelectedCount);
            Assert.Equal(0, await dbA.InterventionRecommendations.CountAsync());
            Assert.Equal(0, await dbA.InterventionEvents.CountAsync());
        }

        var tenantCtxB = new TenantContext();
        tenantCtxB.SetTenant(tenantB, ChurnIntelligence.Domain.Tenancy.TenantRoles.Owner);

        await using (var dbB = _testDb.CreateDbContext(tenantCtxB))
        {
            var previewServiceB = new DemoInterventionPreviewService(dbB, tenantCtxB);

            var crossTenantResult = await previewServiceB.PreviewTopKAsync(demoRunId, 10);
            Assert.False(crossTenantResult.Succeeded);
            Assert.Equal(
                ChurnIntelligence.Application.Abstractions.Interventions.DemoRecommendationPreviewFailureReason.PredictionRunNotFound,
                crossTenantResult.FailureReason);
        }
    }

    private static X509Certificate2 CreateSelfSignedCert(string subjectName)
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest(subjectName, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var created = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(1));
        var pfxBytes = created.Export(X509ContentType.Pfx, "test-pfx-pass");
        return X509CertificateLoader.LoadPkcs12(pfxBytes, "test-pfx-pass", X509KeyStorageFlags.EphemeralKeySet);
    }

    private static ServiceProvider BuildIdentityServiceProvider(
        string connectionString,
        X509Certificate2? primaryCert = null,
        X509Certificate2? previousCert = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddScoped<TenantContext>();
        services.AddScoped<ITenantContext>(sp => sp.GetRequiredService<TenantContext>());
        services.AddDbContext<AppDbContext>(options =>
            options.UseNpgsql(connectionString).UseSnakeCaseNamingConvention());

        var dp = services.AddDataProtection()
            .SetApplicationName("ChurnIntelligence")
            .PersistKeysToDbContext<AppDbContext>();

        if (primaryCert is not null)
        {
            dp.ProtectKeysWithCertificate(primaryCert);
        }

        if (previousCert is not null)
        {
            dp.UnprotectKeysWithAnyCertificate(previousCert);
        }

        services.AddIdentityCore<AppUser>(options =>
            {
                options.Password.RequiredLength = 12;
                options.Password.RequireDigit = false;
                options.Password.RequireLowercase = false;
                options.Password.RequireUppercase = false;
                options.Password.RequireNonAlphanumeric = false;
            })
            .AddRoles<IdentityRole<Guid>>()
            .AddEntityFrameworkStores<AppDbContext>()
            .AddDefaultTokenProviders();

        return services.BuildServiceProvider();
    }
}
