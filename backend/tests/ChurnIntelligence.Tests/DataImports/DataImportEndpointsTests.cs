using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using ChurnIntelligence.Api.Controllers;
using ChurnIntelligence.Api.Tenancy;
using ChurnIntelligence.Application.Abstractions.DataImports;
using ChurnIntelligence.Application.Abstractions.Tenancy;
using ChurnIntelligence.Domain.Tenancy;
using ChurnIntelligence.Infrastructure.DataImports;
using ChurnIntelligence.Infrastructure.Persistence;
using ChurnIntelligence.Infrastructure.Tenancy;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace ChurnIntelligence.Tests.DataImports;

public sealed class DataImportEndpointsTests
{
    private const string ValidPlansCsv =
        "plan_id,plan_name\n" +
        "PLN_STARTER,Starter\n" +
        "PLN_PRO,Pro\n";

    private const string ValidAccountsCsv =
        "account_id,created_at,region,segment,acquisition_channel\n" +
        "A1,2024-01-10,EMEA,SMB,organic\n" +
        "A2,2024-02-15,,Mid-Market,paid_search\n";

    private const string ValidSubscriptionsCsv =
        "subscription_id,account_id,plan_id,started_at,ended_at,status,seats,mrr\n" +
        "S1,A1,PLN_STARTER,2024-01-15,,active,5,49.00\n" +
        "S2,A2,PLN_PRO,2024-02-20,2024-06-20,cancelled,12,199.50\n";

    private static WebApplicationFactory<Program> CreateFactory(string databaseName)
    {
        var signingKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

        return new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting(
                "ConnectionStrings:DefaultConnection",
                "Host=localhost;Database=test;Username=test;Password=test");
            builder.UseSetting("Jwt:Issuer", "https://auth.churn-intelligence.test");
            builder.UseSetting("Jwt:Audience", "churn-intelligence-api");
            builder.UseSetting("Jwt:SigningKey", signingKey);
            builder.UseSetting("Jwt:AccessTokenMinutes", "15");

            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IDbContextOptionsConfiguration<AppDbContext>>();
                services.RemoveAll<DbContextOptions<AppDbContext>>();

                services.AddDbContext<AppDbContext>(options =>
                    options.UseInMemoryDatabase(databaseName));
            });
        });
    }

    private static async Task<AuthResponse> RegisterAsync(HttpClient client, string email)
    {
        var res = await client.PostAsJsonAsync(
            "/api/auth/register",
            new RegisterRequest(email, "correct horse battery staple"));
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return (await res.Content.ReadFromJsonAsync<AuthResponse>())!;
    }

    private static async Task<CreateTenantResponse> CreateTenantAsync(
        HttpClient client,
        string token,
        string name,
        string slug)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/tenants")
        {
            Content = JsonContent.Create(new CreateTenantRequest(name, slug))
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var res = await client.SendAsync(req);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return (await res.Content.ReadFromJsonAsync<CreateTenantResponse>())!;
    }

    private static async Task AddMemberAsync(
        HttpClient client,
        string ownerToken,
        Guid tenantId,
        string email,
        string role)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/tenancy/members")
        {
            Content = JsonContent.Create(new AddTenantMemberRequest(email, role))
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ownerToken);
        req.Headers.Add(TenantResolutionMiddleware.TenantHeaderName, tenantId.ToString());

        var res = await client.SendAsync(req);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
    }

    private static HttpRequestMessage CreateMultipartRequest(
        string uri,
        string? token,
        Guid? tenantId,
        string? plansCsv = ValidPlansCsv,
        string? accountsCsv = ValidAccountsCsv,
        string? subscriptionsCsv = ValidSubscriptionsCsv,
        string plansFileName = "plans.csv",
        string accountsFileName = "accounts.csv",
        string subscriptionsFileName = "subscriptions.csv")
    {
        var form = new MultipartFormDataContent();

        if (plansCsv is not null)
        {
            form.Add(new ByteArrayContent(Encoding.UTF8.GetBytes(plansCsv)), "plansFile", plansFileName);
        }

        if (accountsCsv is not null)
        {
            form.Add(new ByteArrayContent(Encoding.UTF8.GetBytes(accountsCsv)), "accountsFile", accountsFileName);
        }

        if (subscriptionsCsv is not null)
        {
            form.Add(
                new ByteArrayContent(Encoding.UTF8.GetBytes(subscriptionsCsv)),
                "subscriptionsFile",
                subscriptionsFileName);
        }

        var req = new HttpRequestMessage(HttpMethod.Post, uri)
        {
            Content = form
        };

        if (!string.IsNullOrWhiteSpace(token))
        {
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        if (tenantId.HasValue)
        {
            req.Headers.Add(TenantResolutionMiddleware.TenantHeaderName, tenantId.Value.ToString());
        }

        return req;
    }

    [Theory]
    [InlineData("/api/data-imports/preview")]
    [InlineData("/api/data-imports/apply")]
    public async Task Endpoints_ShouldReturn401_WhenUnauthenticated(string uri)
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        using var req = CreateMultipartRequest(uri, token: null, tenantId: Guid.CreateVersion7());
        var res = await client.SendAsync(req);

        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    [Theory]
    [InlineData("/api/data-imports/preview")]
    [InlineData("/api/data-imports/apply")]
    public async Task Endpoints_ShouldReturn400_WhenTenantHeaderIsMissing(string uri)
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        var owner = await RegisterAsync(client, "owner@acme.io");

        using var req = CreateMultipartRequest(uri, owner.AccessToken, tenantId: null);
        var res = await client.SendAsync(req);

        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Theory]
    [InlineData("/api/data-imports/preview")]
    [InlineData("/api/data-imports/apply")]
    public async Task Endpoints_ShouldReturn404_WhenTenantIsInaccessible(string uri)
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        var owner = await RegisterAsync(client, "owner@acme.io");
        var outsider = await RegisterAsync(client, "outsider@other.io");
        var tenant = await CreateTenantAsync(client, owner.AccessToken, "Acme", "acme");

        using var req = CreateMultipartRequest(uri, outsider.AccessToken, tenant.TenantId);
        var res = await client.SendAsync(req);

        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
    }

    [Theory]
    [InlineData("/api/data-imports/preview")]
    [InlineData("/api/data-imports/apply")]
    public async Task Endpoints_ShouldForbidViewerRole_AndAllowOwnerAdminAnalyst(string uri)
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        var owner = await RegisterAsync(client, "owner@acme.io");
        var admin = await RegisterAsync(client, "admin@acme.io");
        var analyst = await RegisterAsync(client, "analyst@acme.io");
        var viewer = await RegisterAsync(client, "viewer@acme.io");

        var tenant = await CreateTenantAsync(client, owner.AccessToken, "Acme", "acme");
        await AddMemberAsync(client, owner.AccessToken, tenant.TenantId, "admin@acme.io", TenantRoles.Admin);
        await AddMemberAsync(client, owner.AccessToken, tenant.TenantId, "analyst@acme.io", TenantRoles.Analyst);
        await AddMemberAsync(client, owner.AccessToken, tenant.TenantId, "viewer@acme.io", TenantRoles.Viewer);

        using var viewerReq = CreateMultipartRequest(uri, viewer.AccessToken, tenant.TenantId);
        var viewerRes = await client.SendAsync(viewerReq);
        Assert.Equal(HttpStatusCode.Forbidden, viewerRes.StatusCode);

        foreach (var token in new[] { owner.AccessToken, admin.AccessToken, analyst.AccessToken })
        {
            using var req = CreateMultipartRequest(uri, token, tenant.TenantId);
            var res = await client.SendAsync(req);
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        }
    }

    [Fact]
    public async Task Preview_ShouldValidateAndReportWithoutWritingToDatabase()
    {
        var dbName = Guid.NewGuid().ToString();
        using var factory = CreateFactory(dbName);
        using var client = factory.CreateClient();

        var owner = await RegisterAsync(client, "owner@acme.io");
        var tenant = await CreateTenantAsync(client, owner.AccessToken, "Acme", "acme");

        var accountsWithSkipped =
            "account_id,created_at,region,segment,acquisition_channel\n" +
            "A1,2024-01-10,EMEA,SMB,organic\n" +
            "A_SKIP,,EMEA,SMB,organic\n";

        var subsWithSkipped =
            "subscription_id,account_id,plan_id,started_at,ended_at,status,seats,mrr\n" +
            "S1,A1,PLN_STARTER,2024-01-15,,active,5,49.00\n" +
            "S_SKIP,A_SKIP,PLN_STARTER,2024-01-15,,active,5,49.00\n" +
            "S_NO_START,A1,PLN_PRO,,,active,2,99.00\n";

        using var req = CreateMultipartRequest(
            "/api/data-imports/preview",
            owner.AccessToken,
            tenant.TenantId,
            ValidPlansCsv,
            accountsWithSkipped,
            subsWithSkipped);

        var res = await client.SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);

        var report = await res.Content.ReadFromJsonAsync<TenantDataImportReport>();
        Assert.NotNull(report);
        Assert.Equal(tenant.TenantId, report.TenantId);
        Assert.False(report.Applied);
        Assert.Equal(2, report.TotalPlanRows);
        Assert.Equal(2, report.TotalAccountRows);
        Assert.Equal(1, report.ImportableAccounts);
        Assert.Equal(0, report.ExistingAccounts);
        Assert.Equal(1, report.AccountsToCreate);
        Assert.Equal(0, report.AccountsCreated);
        Assert.Equal(3, report.TotalSubscriptionRows);
        Assert.Equal(1, report.ImportableSubscriptions);
        Assert.Equal(0, report.ExistingSubscriptions);
        Assert.Equal(1, report.SubscriptionsToCreate);
        Assert.Equal(0, report.SubscriptionsCreated);
        Assert.Equal(3, report.SkippedRecords.Count);
        Assert.Contains(report.SkippedRecords, s => s.EntityType == "Account" && s.ExternalId == "A_SKIP");
        Assert.Contains(report.SkippedRecords, s => s.EntityType == "Subscription" && s.ExternalId == "S_SKIP");
        Assert.Contains(report.SkippedRecords, s => s.EntityType == "Subscription" && s.ExternalId == "S_NO_START");

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(0, await db.Accounts.IgnoreQueryFilters().CountAsync());
        Assert.Equal(0, await db.Subscriptions.IgnoreQueryFilters().CountAsync());
    }

    [Fact]
    public async Task Apply_ShouldCreateRecords_BeIdempotent_AndPreserveExistingAttributes()
    {
        var dbName = Guid.NewGuid().ToString();
        using var factory = CreateFactory(dbName);
        using var client = factory.CreateClient();

        var owner = await RegisterAsync(client, "owner@acme.io");
        var tenant = await CreateTenantAsync(client, owner.AccessToken, "Acme", "acme");

        // 1. Apply initial import
        using (var applyReq = CreateMultipartRequest("/api/data-imports/apply", owner.AccessToken, tenant.TenantId))
        {
            var applyRes = await client.SendAsync(applyReq);
            Assert.Equal(HttpStatusCode.OK, applyRes.StatusCode);

            var report = await applyRes.Content.ReadFromJsonAsync<TenantDataImportReport>();
            Assert.NotNull(report);
            Assert.True(report.Applied);
            Assert.Equal(tenant.TenantId, report.TenantId);
            Assert.Equal(2, report.AccountsCreated);
            Assert.Equal(2, report.SubscriptionsCreated);
            Assert.Equal(0, report.ExistingAccounts);
            Assert.Equal(0, report.ExistingSubscriptions);
        }

        // 2. Repeated apply with modified attributes for existing IDs must NOT overwrite existing records
        var modifiedAccounts =
            "account_id,created_at,region,segment,acquisition_channel\n" +
            "A1,2024-01-10,APAC,Enterprise,outbound\n" +
            "A2,2024-02-15,NA,Enterprise,referral\n";

        var modifiedSubscriptions =
            "subscription_id,account_id,plan_id,started_at,ended_at,status,seats,mrr\n" +
            "S1,A1,PLN_PRO,2024-01-15,,paused,99,999.00\n" +
            "S2,A2,PLN_STARTER,2024-02-20,2024-06-20,active,1,10.00\n";

        using (var repeatReq = CreateMultipartRequest(
                   "/api/data-imports/apply",
                   owner.AccessToken,
                   tenant.TenantId,
                   ValidPlansCsv,
                   modifiedAccounts,
                   modifiedSubscriptions))
        {
            var repeatRes = await client.SendAsync(repeatReq);
            Assert.Equal(HttpStatusCode.OK, repeatRes.StatusCode);

            var report = await repeatRes.Content.ReadFromJsonAsync<TenantDataImportReport>();
            Assert.NotNull(report);
            Assert.True(report.Applied);
            Assert.Equal(2, report.ExistingAccounts);
            Assert.Equal(0, report.AccountsToCreate);
            Assert.Equal(0, report.AccountsCreated);
            Assert.Equal(2, report.ExistingSubscriptions);
            Assert.Equal(0, report.SubscriptionsToCreate);
            Assert.Equal(0, report.SubscriptionsCreated);
        }

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var accounts = await db.Accounts.IgnoreQueryFilters()
            .Where(a => a.TenantId == tenant.TenantId)
            .OrderBy(a => a.ExternalAccountId)
            .ToListAsync();
        Assert.Equal(2, accounts.Count);
        Assert.Equal("EMEA", accounts[0].Region);
        Assert.Equal("SMB", accounts[0].Segment);

        var sub1 = await db.Subscriptions.IgnoreQueryFilters()
            .SingleAsync(s => s.TenantId == tenant.TenantId && s.ExternalSubscriptionId == "S1");
        Assert.Equal("Starter", sub1.PlanName);
        Assert.Equal("active", sub1.Status);
        Assert.Equal(49.00m, sub1.MrrAmount);
        Assert.Equal(5, sub1.Seats);
    }

    [Fact]
    public async Task Apply_ShouldIsolateTenants_AndRejectSubscriptionLinkedToDifferentAccount()
    {
        var dbName = Guid.NewGuid().ToString();
        using var factory = CreateFactory(dbName);
        using var client = factory.CreateClient();

        var ownerA = await RegisterAsync(client, "owner-a@acme.io");
        var ownerB = await RegisterAsync(client, "owner-b@beta.io");
        var tenantA = await CreateTenantAsync(client, ownerA.AccessToken, "Tenant A", "tenant-a");
        var tenantB = await CreateTenantAsync(client, ownerB.AccessToken, "Tenant B", "tenant-b");

        // Apply to Tenant A
        using (var reqA = CreateMultipartRequest("/api/data-imports/apply", ownerA.AccessToken, tenantA.TenantId))
        {
            var resA = await client.SendAsync(reqA);
            Assert.Equal(HttpStatusCode.OK, resA.StatusCode);
        }

        // Apply same external IDs to Tenant B -> should create new records in Tenant B
        using (var reqB = CreateMultipartRequest("/api/data-imports/apply", ownerB.AccessToken, tenantB.TenantId))
        {
            var resB = await client.SendAsync(reqB);
            Assert.Equal(HttpStatusCode.OK, resB.StatusCode);
            var reportB = await resB.Content.ReadFromJsonAsync<TenantDataImportReport>();
            Assert.NotNull(reportB);
            Assert.Equal(tenantB.TenantId, reportB.TenantId);
            Assert.Equal(2, reportB.AccountsCreated);
            Assert.Equal(2, reportB.SubscriptionsCreated);
        }

        // In Tenant A, try to link existing S1 to A2 instead of A1 -> rejected with 400
        var mismatchedSubs =
            "subscription_id,account_id,plan_id,started_at,ended_at,status,seats,mrr\n" +
            "S1,A2,PLN_STARTER,2024-01-15,,active,5,49.00\n";

        using var mismatchReq = CreateMultipartRequest(
            "/api/data-imports/preview",
            ownerA.AccessToken,
            tenantA.TenantId,
            ValidPlansCsv,
            ValidAccountsCsv,
            mismatchedSubs);

        var mismatchRes = await client.SendAsync(mismatchReq);
        Assert.Equal(HttpStatusCode.BadRequest, mismatchRes.StatusCode);
        var problem = await mismatchRes.Content.ReadFromJsonAsync<ProblemDetails>();
        Assert.NotNull(problem);
        Assert.Contains("different account", problem.Detail, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task UploadValidation_ShouldRejectMissingEmptyNonCsvAndInvalidCsvInputs()
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        var owner = await RegisterAsync(client, "owner@acme.io");
        var tenant = await CreateTenantAsync(client, owner.AccessToken, "Acme", "acme");

        // Missing file
        using (var req = CreateMultipartRequest(
                   "/api/data-imports/preview",
                   owner.AccessToken,
                   tenant.TenantId,
                   plansCsv: null))
        {
            var res = await client.SendAsync(req);
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        }

        // Empty file
        using (var req = CreateMultipartRequest(
                   "/api/data-imports/preview",
                   owner.AccessToken,
                   tenant.TenantId,
                   accountsCsv: string.Empty))
        {
            var res = await client.SendAsync(req);
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        }

        // Non-CSV extension
        using (var req = CreateMultipartRequest(
                   "/api/data-imports/preview",
                   owner.AccessToken,
                   tenant.TenantId,
                   plansFileName: "plans.txt"))
        {
            var res = await client.SendAsync(req);
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        }

        // Invalid headers
        using (var req = CreateMultipartRequest(
                   "/api/data-imports/preview",
                   owner.AccessToken,
                   tenant.TenantId,
                   plansCsv: "id,name\n1,Starter\n"))
        {
            var res = await client.SendAsync(req);
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        }

        // Malformed CSV (unterminated quote) & wrong field count
        using (var req = CreateMultipartRequest(
                   "/api/data-imports/preview",
                   owner.AccessToken,
                   tenant.TenantId,
                   accountsCsv: "account_id,created_at,region,segment,acquisition_channel\nA1,2024-01-01,EMEA\n"))
        {
            var res = await client.SendAsync(req);
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        }

        // Duplicate source IDs
        using (var req = CreateMultipartRequest(
                   "/api/data-imports/preview",
                   owner.AccessToken,
                   tenant.TenantId,
                   accountsCsv:
                   "account_id,created_at,region,segment,acquisition_channel\n" +
                   "A1,2024-01-10,EMEA,SMB,organic\n" +
                   "A1,2024-01-11,EMEA,SMB,organic\n"))
        {
            var res = await client.SendAsync(req);
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        }

        // Unknown account reference
        using (var req = CreateMultipartRequest(
                   "/api/data-imports/preview",
                   owner.AccessToken,
                   tenant.TenantId,
                   subscriptionsCsv:
                   "subscription_id,account_id,plan_id,started_at,ended_at,status,seats,mrr\n" +
                   "S1,A_UNKNOWN,PLN_STARTER,2024-01-15,,active,5,49.00\n"))
        {
            var res = await client.SendAsync(req);
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        }

        // Unknown plan reference
        using (var req = CreateMultipartRequest(
                   "/api/data-imports/preview",
                   owner.AccessToken,
                   tenant.TenantId,
                   subscriptionsCsv:
                   "subscription_id,account_id,plan_id,started_at,ended_at,status,seats,mrr\n" +
                   "S1,A1,PLN_UNKNOWN,2024-01-15,,active,5,49.00\n"))
        {
            var res = await client.SendAsync(req);
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        }

        // Invalid status, MRR, seats, and dates
        var invalidSubPayloads = new[]
        {
            "S1,A1,PLN_STARTER,2024-01-15,,unknown_status,5,49.00\n",
            "S1,A1,PLN_STARTER,2024-01-15,,active,5,-1.00\n",
            "S1,A1,PLN_STARTER,2024-01-15,,active,5,49.999\n",
            "S1,A1,PLN_STARTER,2024-01-15,,active,0,49.00\n",
            "S1,A1,PLN_STARTER,2024/01/15,,active,5,49.00\n",
            "S1,A1,PLN_STARTER,2024-05-01,2024-04-01,active,5,49.00\n"
        };

        foreach (var row in invalidSubPayloads)
        {
            using var req = CreateMultipartRequest(
                "/api/data-imports/preview",
                owner.AccessToken,
                tenant.TenantId,
                subscriptionsCsv:
                "subscription_id,account_id,plan_id,started_at,ended_at,status,seats,mrr\n" + row);
            var res = await client.SendAsync(req);
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        }
    }

    [Fact]
    public async Task UploadLimits_ShouldRejectOversizedMultipartPayload_AndExcessiveRowCount()
    {
        using var factory = CreateFactory(Guid.NewGuid().ToString());
        using var client = factory.CreateClient();

        var owner = await RegisterAsync(client, "owner@acme.io");
        var tenant = await CreateTenantAsync(client, owner.AccessToken, "Acme", "acme");

        // 1. Exceed 10 MiB multipart limit
        var oversizedCsv = "plan_id,plan_name\nP1," + new string('x', (int)DataImportsController.MaxMultipartRequestBytes + 1024) + "\n";
        using (var req = CreateMultipartRequest(
                   "/api/data-imports/preview",
                   owner.AccessToken,
                   tenant.TenantId,
                   plansCsv: oversizedCsv))
        {
            var res = await client.SendAsync(req);
            Assert.True(
                res.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.RequestEntityTooLarge,
                $"Expected 400 or 413, got {res.StatusCode}");
        }

        // 2. Exceed MaxRowsPerFile (50,000 rows)
        var sb = new StringBuilder("plan_id,plan_name\n");
        for (var i = 1; i <= TenantDataImportService.MaxRowsPerFile + 1; i++)
        {
            sb.Append($"P{i},Plan {i}\n");
        }

        using (var req = CreateMultipartRequest(
                   "/api/data-imports/preview",
                   owner.AccessToken,
                   tenant.TenantId,
                   plansCsv: sb.ToString()))
        {
            var res = await client.SendAsync(req);
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
            var problem = await res.Content.ReadFromJsonAsync<ProblemDetails>();
            Assert.NotNull(problem);
            Assert.Contains("maximum allowed", problem.Detail, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task TenantDataImportService_ShouldRejectMissingOrEmptyTenantContext()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        var emptyContext = new TenantContext();
        await using var db = new AppDbContext(options, emptyContext);
        var service = new TenantDataImportService(db, emptyContext, TimeProvider.System);

        using var plans = new MemoryStream(Encoding.UTF8.GetBytes(ValidPlansCsv));
        using var accounts = new MemoryStream(Encoding.UTF8.GetBytes(ValidAccountsCsv));
        using var subscriptions = new MemoryStream(Encoding.UTF8.GetBytes(ValidSubscriptionsCsv));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ExecuteAsync(new TenantDataImportRequest(plans, accounts, subscriptions, Apply: false)));
    }
}
