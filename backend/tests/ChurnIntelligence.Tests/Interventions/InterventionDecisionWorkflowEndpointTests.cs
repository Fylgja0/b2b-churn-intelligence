using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ChurnIntelligence.Api.Controllers;
using ChurnIntelligence.Api.Tenancy;
using ChurnIntelligence.Application.Abstractions.Common;
using ChurnIntelligence.Application.Abstractions.Interventions;
using ChurnIntelligence.Application.Abstractions.Tenancy;
using ChurnIntelligence.Domain.Entities;
using ChurnIntelligence.Domain.Interventions;
using ChurnIntelligence.Domain.Subscriptions;
using ChurnIntelligence.Domain.Tenancy;
using ChurnIntelligence.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace ChurnIntelligence.Tests.Interventions;

public sealed class InterventionDecisionWorkflowEndpointTests
{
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

    private static HttpRequestMessage CreateTenantRequest(
        HttpMethod method,
        string uri,
        string token,
        Guid tenantId,
        HttpContent? content = null)
    {
        var req = new HttpRequestMessage(method, uri) { Content = content };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        req.Headers.Add(TenantResolutionMiddleware.TenantHeaderName, tenantId.ToString());
        return req;
    }

    private static async Task AddTenantMemberAsync(
        WebApplicationFactory<Program> factory,
        Guid tenantId,
        Guid userId,
        string role,
        string status = "active")
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var setter = scope.ServiceProvider.GetRequiredService<ITenantContextSetter>();
        setter.SetTenant(tenantId, TenantRoles.Owner);

        db.TenantMembers.Add(new TenantMember
        {
            TenantId = tenantId,
            UserId = userId,
            Role = role,
            Status = status,
            JoinedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync();
    }

    private static async Task<Guid> SeedCompletedRunWithPredictionsAsync(
        WebApplicationFactory<Program> factory,
        Guid tenantId,
        int predictionCount = 10,
        string status = "completed")
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var setter = scope.ServiceProvider.GetRequiredService<ITenantContextSetter>();
        setter.SetTenant(tenantId, TenantRoles.Owner);

        var now = DateTimeOffset.UtcNow;
        var mv = new ModelVersion
        {
            Id = Guid.CreateVersion7(),
            Version = $"v-{Guid.NewGuid():N}",
            ModelName = "gradient_boosting",
            ConfigurationKey = "balanced_gb_region_excluded",
            TargetName = "target_churn_365d",
            CalibrationMethod = "sigmoid",
            Scenario = "region_excluded",
            ArtifactLocation = "ml/artifacts/models/final/model.joblib",
            ArtifactSha256 = new string('a', 64),
            ObservationDate = new DateOnly(2024, 12, 31),
            DatasetCutoffDate = new DateOnly(2025, 12, 31),
            ValidationStatus = "validated",
            IsActive = true,
            FeatureSchema = "{}",
            ModelParameters = "{}",
            CreatedAt = now
        };
        db.ModelVersions.Add(mv);

        var account = new Account
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            ExternalAccountId = $"ACC-{Guid.NewGuid():N}"[..16],
            AccountName = "Acme Corp",
            Segment = "enterprise",
            AcquisitionChannel = "referral",
            AccountCreatedDate = new DateOnly(2023, 1, 1),
            CreatedAt = now,
            UpdatedAt = now
        };
        db.Accounts.Add(account);

        var run = new PredictionRun
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            ModelVersionId = mv.Id,
            RunType = "historical_simulation",
            ObservationDate = new DateOnly(2024, 12, 31),
            Status = status,
            TotalScored = predictionCount,
            StartedAt = now.AddMinutes(-1),
            CompletedAt = status == "completed" ? now : null,
            CreatedAt = now.AddMinutes(-1)
        };
        db.PredictionRuns.Add(run);

        for (var i = 1; i <= predictionCount; i++)
        {
            var sub = new Subscription
            {
                Id = Guid.CreateVersion7(),
                TenantId = tenantId,
                AccountId = account.Id,
                ExternalSubscriptionId = $"SUB-{i}-{Guid.NewGuid():N}"[..20],
                PlanName = "Growth",
                Status = SubscriptionStatuses.Active,
                MrrAmount = 299m,
                SubscriptionStartDate = new DateOnly(2024, 1, 1),
                CreatedAt = now,
                UpdatedAt = now
            };
            db.Subscriptions.Add(sub);

            db.ChurnPredictions.Add(new ChurnPrediction
            {
                Id = Guid.CreateVersion7(),
                TenantId = tenantId,
                PredictionRunId = run.Id,
                SubscriptionId = sub.Id,
                ChurnProbability = Math.Round(1.0m - (i * 0.05m), 6),
                RankPosition = i,
                InputFeatures = """{"segment":"enterprise","acquisition_channel":"referral","account_age_days_at_t0":730,"subscription_tenure_days_at_t0":365,"subscription_start_month":1,"plan_name":"Growth"}""",
                ScoredAt = now,
                CreatedAt = now
            });
        }

        await db.SaveChangesAsync();
        return run.Id;
    }

    [Fact]
    public async Task EndToEndWorkflow_ShouldGenerateIdempotently_Assign_TransitionStatus_AndRecordReadEvents()
    {
        using var factory = CreateFactory($"wf-e2e-{Guid.NewGuid():N}");
        using var client = factory.CreateClient();

        var owner = await RegisterAsync(client, "owner@acme.io");
        var analyst = await RegisterAsync(client, "analyst@acme.io");
        var tenant = await CreateTenantAsync(client, owner.AccessToken, "Acme", "acme");
        await AddTenantMemberAsync(factory, tenant.TenantId, analyst.User.Id, TenantRoles.Analyst);

        var runId = await SeedCompletedRunWithPredictionsAsync(factory, tenant.TenantId, predictionCount: 10);

        // 1) First Generate (20% of 10 = 2) -> 201 Created
        using var gen1Req = CreateTenantRequest(
            HttpMethod.Post,
            $"/api/prediction-runs/{runId}/recommendations/generate",
            owner.AccessToken,
            tenant.TenantId,
            JsonContent.Create(new GenerateRecommendationsRequest(20)));
        var gen1Res = await client.SendAsync(gen1Req);
        Assert.Equal(HttpStatusCode.Created, gen1Res.StatusCode);

        var gen1 = await gen1Res.Content.ReadFromJsonAsync<GenerateTopKRecommendationsResponseDto>();
        Assert.NotNull(gen1);
        Assert.Equal(runId, gen1.PredictionRunId);
        Assert.Equal(20, gen1.CapacityPct);
        Assert.Equal("TOP_K_20_PERCENT", gen1.RuleCode);
        Assert.Equal(10, gen1.TotalScored);
        Assert.Equal(2, gen1.SelectedCount);
        Assert.Equal(2, gen1.CreatedCount);
        Assert.False(gen1.AlreadyGenerated);
        Assert.Equal(0.900000m, gen1.CutoffProbability);

        // 2) Repeat same policy -> 200 OK, AlreadyGenerated = true, CreatedCount = 0
        using var gen2Req = CreateTenantRequest(
            HttpMethod.Post,
            $"/api/prediction-runs/{runId}/recommendations/generate",
            owner.AccessToken,
            tenant.TenantId,
            JsonContent.Create(new GenerateRecommendationsRequest(20)));
        var gen2Res = await client.SendAsync(gen2Req);
        Assert.Equal(HttpStatusCode.OK, gen2Res.StatusCode);

        var gen2 = await gen2Res.Content.ReadFromJsonAsync<GenerateTopKRecommendationsResponseDto>();
        Assert.NotNull(gen2);
        Assert.True(gen2.AlreadyGenerated);
        Assert.Equal(0, gen2.CreatedCount);
        Assert.Equal(2, gen2.SelectedCount);

        // 3) List generated recommendations via existing GET endpoint
        using var listReq = CreateTenantRequest(
            HttpMethod.Get,
            $"/api/prediction-runs/{runId}/recommendations",
            owner.AccessToken,
            tenant.TenantId);
        var listRes = await client.SendAsync(listReq);
        Assert.Equal(HttpStatusCode.OK, listRes.StatusCode);
        var recs = await listRes.Content.ReadFromJsonAsync<PagedResult<InterventionRecommendationDto>>();
        Assert.NotNull(recs);
        Assert.Equal(2, recs.TotalCount);
        var topRec = recs.Items[0];
        Assert.True(InterventionRecommendationTypes.IsValid(topRec.RecommendationType));
        Assert.True(InterventionRecommendationPriorityLevels.IsValid(topRec.PriorityLevel));
        Assert.False(string.IsNullOrWhiteSpace(topRec.MatchedRuleCode));
        Assert.False(string.IsNullOrWhiteSpace(topRec.RecommendationTitle));
        Assert.False(string.IsNullOrWhiteSpace(topRec.RecommendationReason));
        Assert.False(string.IsNullOrWhiteSpace(topRec.SuggestedAction));
        Assert.Equal("TOP_K_20_PERCENT", topRec.RuleCode);
        Assert.Equal(1, topRec.PriorityRank);
        Assert.Equal(20m, topRec.TopKCutoffPct);
        Assert.Equal(InterventionRecommendationStatuses.Pending, topRec.Status);
        Assert.Null(topRec.AssignedToUserId);

        // 4) Assign to analyst
        using var assignReq = CreateTenantRequest(
            HttpMethod.Patch,
            $"/api/prediction-runs/{runId}/recommendations/{topRec.Id}/assignee",
            owner.AccessToken,
            tenant.TenantId,
            JsonContent.Create(new UpdateRecommendationAssigneeRequest(analyst.User.Id)));
        var assignRes = await client.SendAsync(assignReq);
        Assert.Equal(HttpStatusCode.OK, assignRes.StatusCode);
        var assignedDto = await assignRes.Content.ReadFromJsonAsync<InterventionRecommendationDto>();
        Assert.NotNull(assignedDto);
        Assert.Equal(analyst.User.Id, assignedDto.AssignedToUserId);

        // 4b) Re-assigning same user should NOT create duplicate assigned event
        using var reassignSameReq = CreateTenantRequest(
            HttpMethod.Patch,
            $"/api/prediction-runs/{runId}/recommendations/{topRec.Id}/assignee",
            owner.AccessToken,
            tenant.TenantId,
            JsonContent.Create(new UpdateRecommendationAssigneeRequest(analyst.User.Id)));
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(reassignSameReq)).StatusCode);

        // 4c) Unassign (null)
        using var unassignReq = CreateTenantRequest(
            HttpMethod.Patch,
            $"/api/prediction-runs/{runId}/recommendations/{topRec.Id}/assignee",
            owner.AccessToken,
            tenant.TenantId,
            JsonContent.Create(new UpdateRecommendationAssigneeRequest(null)));
        var unassignRes = await client.SendAsync(unassignReq);
        Assert.Equal(HttpStatusCode.OK, unassignRes.StatusCode);
        Assert.Null((await unassignRes.Content.ReadFromJsonAsync<InterventionRecommendationDto>())!.AssignedToUserId);

        // 5) Transition pending -> in_progress
        using var inProgReq = CreateTenantRequest(
            HttpMethod.Patch,
            $"/api/prediction-runs/{runId}/recommendations/{topRec.Id}/status",
            analyst.AccessToken,
            tenant.TenantId,
            JsonContent.Create(new UpdateRecommendationStatusRequest("in_progress", "Review started.")));
        var inProgRes = await client.SendAsync(inProgReq);
        Assert.Equal(HttpStatusCode.OK, inProgRes.StatusCode);
        Assert.Equal(InterventionRecommendationStatuses.InProgress, (await inProgRes.Content.ReadFromJsonAsync<InterventionRecommendationDto>())!.Status);

        // 6) Record user-initiated event (contacted via email)
        using var evReq = CreateTenantRequest(
            HttpMethod.Post,
            $"/api/prediction-runs/{runId}/recommendations/{topRec.Id}/events",
            analyst.AccessToken,
            tenant.TenantId,
            JsonContent.Create(new CreateInterventionEventRequest("contacted", "email", "Discussed renewal timeline.")));
        var evRes = await client.SendAsync(evReq);
        Assert.Equal(HttpStatusCode.Created, evRes.StatusCode);
        var createdEvent = await evRes.Content.ReadFromJsonAsync<InterventionEventDto>();
        Assert.NotNull(createdEvent);
        Assert.Equal(analyst.User.Id, createdEvent.ActorUserId);
        Assert.Equal("contacted", createdEvent.EventType);
        Assert.Equal("email", createdEvent.Channel);
        Assert.Equal("Discussed renewal timeline.", createdEvent.Notes);

        // 7) Transition in_progress -> completed
        using var compReq = CreateTenantRequest(
            HttpMethod.Patch,
            $"/api/prediction-runs/{runId}/recommendations/{topRec.Id}/status",
            analyst.AccessToken,
            tenant.TenantId,
            JsonContent.Create(new UpdateRecommendationStatusRequest("completed", "Retention call completed.")));
        var compRes = await client.SendAsync(compReq);
        Assert.Equal(HttpStatusCode.OK, compRes.StatusCode);
        Assert.Equal(InterventionRecommendationStatuses.Completed, (await compRes.Content.ReadFromJsonAsync<InterventionRecommendationDto>())!.Status);

        // 8) Terminal status rejects assignee change and status transition -> 409 Conflict
        using var terminalAssignReq = CreateTenantRequest(
            HttpMethod.Patch,
            $"/api/prediction-runs/{runId}/recommendations/{topRec.Id}/assignee",
            owner.AccessToken,
            tenant.TenantId,
            JsonContent.Create(new UpdateRecommendationAssigneeRequest(owner.User.Id)));
        Assert.Equal(HttpStatusCode.Conflict, (await client.SendAsync(terminalAssignReq)).StatusCode);

        using var terminalStatusReq = CreateTenantRequest(
            HttpMethod.Patch,
            $"/api/prediction-runs/{runId}/recommendations/{topRec.Id}/status",
            owner.AccessToken,
            tenant.TenantId,
            JsonContent.Create(new UpdateRecommendationStatusRequest("dismissed")));
        Assert.Equal(HttpStatusCode.Conflict, (await client.SendAsync(terminalStatusReq)).StatusCode);

        // 9) Read chronological event history: created -> assigned (analyst) -> assigned (null) -> status_changed -> contacted -> completed (6 events)
        using var eventsReq = CreateTenantRequest(
            HttpMethod.Get,
            $"/api/prediction-runs/{runId}/recommendations/{topRec.Id}/events?page=1&pageSize=20",
            owner.AccessToken,
            tenant.TenantId);
        var eventsRes = await client.SendAsync(eventsReq);
        Assert.Equal(HttpStatusCode.OK, eventsRes.StatusCode);
        var eventsPage = await eventsRes.Content.ReadFromJsonAsync<PagedResult<InterventionEventDto>>();
        Assert.NotNull(eventsPage);
        Assert.Equal(6, eventsPage.TotalCount);
        Assert.Equal(
            ["created", "assigned", "assigned", "status_changed", "contacted", "completed"],
            eventsPage.Items.Select(e => e.EventType).ToArray());
    }

    [Theory]
    [InlineData(TenantRoles.Owner, HttpStatusCode.Created)]
    [InlineData(TenantRoles.Admin, HttpStatusCode.Created)]
    [InlineData(TenantRoles.Analyst, HttpStatusCode.Created)]
    [InlineData(TenantRoles.Viewer, HttpStatusCode.Forbidden)]
    public async Task WriteEndpoints_ShouldEnforceTenantWritePolicy(string role, HttpStatusCode expectedGenerateStatus)
    {
        using var factory = CreateFactory($"wf-auth-{role}-{Guid.NewGuid():N}");
        using var client = factory.CreateClient();

        var owner = await RegisterAsync(client, "owner@acme.io");
        var tenant = await CreateTenantAsync(client, owner.AccessToken, "Acme", "acme");
        var runId = await SeedCompletedRunWithPredictionsAsync(factory, tenant.TenantId, predictionCount: 5);

        AuthResponse caller = owner;
        if (role != TenantRoles.Owner)
        {
            caller = await RegisterAsync(client, $"{role}@acme.io");
            await AddTenantMemberAsync(factory, tenant.TenantId, caller.User.Id, role);
        }

        using var genReq = CreateTenantRequest(
            HttpMethod.Post,
            $"/api/prediction-runs/{runId}/recommendations/generate",
            caller.AccessToken,
            tenant.TenantId,
            JsonContent.Create(new GenerateRecommendationsRequest(10)));
        var genRes = await client.SendAsync(genReq);
        Assert.Equal(expectedGenerateStatus, genRes.StatusCode);

        if (role == TenantRoles.Viewer)
        {
            // Owner generates first so viewer can test write rejection vs read allowed
            using var ownerGen = CreateTenantRequest(
                HttpMethod.Post,
                $"/api/prediction-runs/{runId}/recommendations/generate",
                owner.AccessToken,
                tenant.TenantId,
                JsonContent.Create(new GenerateRecommendationsRequest(10)));
            Assert.Equal(HttpStatusCode.Created, (await client.SendAsync(ownerGen)).StatusCode);

            using var listReq = CreateTenantRequest(
                HttpMethod.Get,
                $"/api/prediction-runs/{runId}/recommendations",
                owner.AccessToken,
                tenant.TenantId);
            var recId = (await (await client.SendAsync(listReq)).Content.ReadFromJsonAsync<PagedResult<InterventionRecommendationDto>>())!.Items[0].Id;

            // Viewer forbidden on PATCH assignee, PATCH status, POST events
            using var vAssign = CreateTenantRequest(
                HttpMethod.Patch,
                $"/api/prediction-runs/{runId}/recommendations/{recId}/assignee",
                caller.AccessToken,
                tenant.TenantId,
                JsonContent.Create(new UpdateRecommendationAssigneeRequest(owner.User.Id)));
            Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(vAssign)).StatusCode);

            using var vStatus = CreateTenantRequest(
                HttpMethod.Patch,
                $"/api/prediction-runs/{runId}/recommendations/{recId}/status",
                caller.AccessToken,
                tenant.TenantId,
                JsonContent.Create(new UpdateRecommendationStatusRequest("in_progress")));
            Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(vStatus)).StatusCode);

            using var vEvent = CreateTenantRequest(
                HttpMethod.Post,
                $"/api/prediction-runs/{runId}/recommendations/{recId}/events",
                caller.AccessToken,
                tenant.TenantId,
                JsonContent.Create(new CreateInterventionEventRequest("contacted", "email")));
            Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(vEvent)).StatusCode);

            // Viewer allowed on GET events (TenantRead)
            using var vReadEvents = CreateTenantRequest(
                HttpMethod.Get,
                $"/api/prediction-runs/{runId}/recommendations/{recId}/events",
                caller.AccessToken,
                tenant.TenantId);
            Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(vReadEvents)).StatusCode);
        }
    }

    [Fact]
    public async Task Endpoints_ShouldValidateInputs_RejectNonCompletedRun_RejectSpoofedActor_AndEnforceTenantIsolation()
    {
        using var factory = CreateFactory($"wf-val-{Guid.NewGuid():N}");
        using var client = factory.CreateClient();

        var ownerA = await RegisterAsync(client, "a@acme.io");
        var ownerB = await RegisterAsync(client, "b@beta.io");
        var tenantA = await CreateTenantAsync(client, ownerA.AccessToken, "Acme", "acme");
        var tenantB = await CreateTenantAsync(client, ownerB.AccessToken, "Beta", "beta");

        var runningRunId = await SeedCompletedRunWithPredictionsAsync(factory, tenantA.TenantId, predictionCount: 5, status: "running");
        var completedRunId = await SeedCompletedRunWithPredictionsAsync(factory, tenantA.TenantId, predictionCount: 5, status: "completed");

        // Invalid capacity -> 400
        using var badCapReq = CreateTenantRequest(
            HttpMethod.Post,
            $"/api/prediction-runs/{completedRunId}/recommendations/generate",
            ownerA.AccessToken,
            tenantA.TenantId,
            JsonContent.Create(new GenerateRecommendationsRequest(12)));
        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(badCapReq)).StatusCode);

        // Non-completed run -> 409
        using var nonCompReq = CreateTenantRequest(
            HttpMethod.Post,
            $"/api/prediction-runs/{runningRunId}/recommendations/generate",
            ownerA.AccessToken,
            tenantA.TenantId,
            JsonContent.Create(new GenerateRecommendationsRequest(10)));
        Assert.Equal(HttpStatusCode.Conflict, (await client.SendAsync(nonCompReq)).StatusCode);

        // Generate with spoofed actorUserId in body -> JWT sub must be used
        var spoofedActor = Guid.CreateVersion7();
        using var spoofGenReq = CreateTenantRequest(
            HttpMethod.Post,
            $"/api/prediction-runs/{completedRunId}/recommendations/generate",
            ownerA.AccessToken,
            tenantA.TenantId,
            new StringContent(
                JsonSerializer.Serialize(new { capacityPct = 10, actorUserId = spoofedActor }),
                Encoding.UTF8,
                "application/json"));
        Assert.Equal(HttpStatusCode.Created, (await client.SendAsync(spoofGenReq)).StatusCode);

        using var listReq = CreateTenantRequest(
            HttpMethod.Get,
            $"/api/prediction-runs/{completedRunId}/recommendations",
            ownerA.AccessToken,
            tenantA.TenantId);
        var recId = (await (await client.SendAsync(listReq)).Content.ReadFromJsonAsync<PagedResult<InterventionRecommendationDto>>())!.Items[0].Id;

        // Cross-tenant assignee (ownerB is not a member of tenantA) -> 400
        using var crossAssigneeReq = CreateTenantRequest(
            HttpMethod.Patch,
            $"/api/prediction-runs/{completedRunId}/recommendations/{recId}/assignee",
            ownerA.AccessToken,
            tenantA.TenantId,
            JsonContent.Create(new UpdateRecommendationAssigneeRequest(ownerB.User.Id)));
        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(crossAssigneeReq)).StatusCode);

        // Invalid status -> 400
        using var badStatusReq = CreateTenantRequest(
            HttpMethod.Patch,
            $"/api/prediction-runs/{completedRunId}/recommendations/{recId}/status",
            ownerA.AccessToken,
            tenantA.TenantId,
            JsonContent.Create(new UpdateRecommendationStatusRequest("unknown_status")));
        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(badStatusReq)).StatusCode);

        // Invalid eventType (spoofing lifecycle event) -> 400
        using var spoofLifecycleEv = CreateTenantRequest(
            HttpMethod.Post,
            $"/api/prediction-runs/{completedRunId}/recommendations/{recId}/events",
            ownerA.AccessToken,
            tenantA.TenantId,
            JsonContent.Create(new CreateInterventionEventRequest("created", "email")));
        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(spoofLifecycleEv)).StatusCode);

        // Invalid channel ("system") -> 400
        using var systemChannelEv = CreateTenantRequest(
            HttpMethod.Post,
            $"/api/prediction-runs/{completedRunId}/recommendations/{recId}/events",
            ownerA.AccessToken,
            tenantA.TenantId,
            JsonContent.Create(new CreateInterventionEventRequest("contacted", "system")));
        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(systemChannelEv)).StatusCode);

        // Verify created event used ownerA.User.Id, NOT spoofedActor
        using var getEventsReq = CreateTenantRequest(
            HttpMethod.Get,
            $"/api/prediction-runs/{completedRunId}/recommendations/{recId}/events",
            ownerA.AccessToken,
            tenantA.TenantId);
        var eventsPage = await (await client.SendAsync(getEventsReq)).Content.ReadFromJsonAsync<PagedResult<InterventionEventDto>>();
        Assert.NotNull(eventsPage);
        Assert.Single(eventsPage.Items);
        Assert.Equal(ownerA.User.Id, eventsPage.Items[0].ActorUserId);
        Assert.NotEqual(spoofedActor, eventsPage.Items[0].ActorUserId);

        // Tenant B cannot read or mutate Tenant A's recommendation/events -> 404
        using var crossReadEvents = CreateTenantRequest(
            HttpMethod.Get,
            $"/api/prediction-runs/{completedRunId}/recommendations/{recId}/events",
            ownerB.AccessToken,
            tenantB.TenantId);
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(crossReadEvents)).StatusCode);

        using var crossStatusReq = CreateTenantRequest(
            HttpMethod.Patch,
            $"/api/prediction-runs/{completedRunId}/recommendations/{recId}/status",
            ownerB.AccessToken,
            tenantB.TenantId,
            JsonContent.Create(new UpdateRecommendationStatusRequest("in_progress")));
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(crossStatusReq)).StatusCode);
    }

    [Fact]
    public async Task UpdateEndpoints_ShouldReturn409Conflict_WhenConcurrencyConflictOccurs()
    {
        var interceptor = new ThrowConcurrencyOnUpdateInterceptor();
        var signingKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var dbName = $"wf-conc-api-{Guid.NewGuid():N}";

        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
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
                    options.UseInMemoryDatabase(dbName).AddInterceptors(interceptor));
            });
        });

        using var client = factory.CreateClient();
        var owner = await RegisterAsync(client, "conc-api@acme.io");
        var tenant = await CreateTenantAsync(client, owner.AccessToken, "Conc API", "conc-api");
        var runId = await SeedCompletedRunWithPredictionsAsync(factory, tenant.TenantId, predictionCount: 5);

        using var genReq = CreateTenantRequest(
            HttpMethod.Post,
            $"/api/prediction-runs/{runId}/recommendations/generate",
            owner.AccessToken,
            tenant.TenantId,
            JsonContent.Create(new GenerateRecommendationsRequest(20)));
        Assert.Equal(HttpStatusCode.Created, (await client.SendAsync(genReq)).StatusCode);

        using var listReq = CreateTenantRequest(
            HttpMethod.Get,
            $"/api/prediction-runs/{runId}/recommendations",
            owner.AccessToken,
            tenant.TenantId);
        var recId = (await (await client.SendAsync(listReq)).Content.ReadFromJsonAsync<PagedResult<InterventionRecommendationDto>>())!.Items[0].Id;

        interceptor.ThrowOnNextSave = true;

        using var statusReq = CreateTenantRequest(
            HttpMethod.Patch,
            $"/api/prediction-runs/{runId}/recommendations/{recId}/status",
            owner.AccessToken,
            tenant.TenantId,
            JsonContent.Create(new UpdateRecommendationStatusRequest("in_progress")));
        var statusRes = await client.SendAsync(statusReq);
        Assert.Equal(HttpStatusCode.Conflict, statusRes.StatusCode);

        interceptor.ThrowOnNextSave = true;

        using var assignReq = CreateTenantRequest(
            HttpMethod.Patch,
            $"/api/prediction-runs/{runId}/recommendations/{recId}/assignee",
            owner.AccessToken,
            tenant.TenantId,
            JsonContent.Create(new UpdateRecommendationAssigneeRequest(owner.User.Id)));
        var assignRes = await client.SendAsync(assignReq);
        Assert.Equal(HttpStatusCode.Conflict, assignRes.StatusCode);

        // Only the original 'created' event should exist
        using var eventsReq = CreateTenantRequest(
            HttpMethod.Get,
            $"/api/prediction-runs/{runId}/recommendations/{recId}/events",
            owner.AccessToken,
            tenant.TenantId);
        var eventsPage = await (await client.SendAsync(eventsReq)).Content.ReadFromJsonAsync<PagedResult<InterventionEventDto>>();
        Assert.NotNull(eventsPage);
        Assert.Single(eventsPage.Items);
        Assert.Equal(InterventionEventTypes.Created, eventsPage.Items[0].EventType);
    }

    private sealed class ThrowConcurrencyOnUpdateInterceptor : Microsoft.EntityFrameworkCore.Diagnostics.SaveChangesInterceptor
    {
        public bool ThrowOnNextSave { get; set; }

        public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int>> SavingChangesAsync(
            Microsoft.EntityFrameworkCore.Diagnostics.DbContextEventData eventData,
            Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (ThrowOnNextSave)
            {
                ThrowOnNextSave = false;
                throw new DbUpdateConcurrencyException("Simulated concurrency conflict.");
            }

            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    [Fact]
    public async Task CreateEvent_ShouldAllowPendingAndInProgress_AndReturn409Conflict_WhenRecommendationIsTerminal()
    {
        using var factory = CreateFactory($"wf-term-ev-{Guid.NewGuid():N}");
        using var client = factory.CreateClient();

        var owner = await RegisterAsync(client, "term-ev@acme.io");
        var tenant = await CreateTenantAsync(client, owner.AccessToken, "Term Ev", "term-ev");
        var runId = await SeedCompletedRunWithPredictionsAsync(factory, tenant.TenantId, predictionCount: 10);

        // Generate 2 recommendations (20% of 10)
        using var genReq = CreateTenantRequest(
            HttpMethod.Post,
            $"/api/prediction-runs/{runId}/recommendations/generate",
            owner.AccessToken,
            tenant.TenantId,
            JsonContent.Create(new GenerateRecommendationsRequest(20)));
        Assert.Equal(HttpStatusCode.Created, (await client.SendAsync(genReq)).StatusCode);

        using var listReq = CreateTenantRequest(
            HttpMethod.Get,
            $"/api/prediction-runs/{runId}/recommendations",
            owner.AccessToken,
            tenant.TenantId);
        var recs = (await (await client.SendAsync(listReq)).Content.ReadFromJsonAsync<PagedResult<InterventionRecommendationDto>>())!.Items;
        var rec1Id = recs[0].Id;
        var rec2Id = recs[1].Id;

        // 1) Pending recommendation allows 'contacted'
        using var pendingContacted = CreateTenantRequest(
            HttpMethod.Post,
            $"/api/prediction-runs/{runId}/recommendations/{rec1Id}/events",
            owner.AccessToken,
            tenant.TenantId,
            JsonContent.Create(new CreateInterventionEventRequest("contacted", "email", "Initial outreach")));
        Assert.Equal(HttpStatusCode.Created, (await client.SendAsync(pendingContacted)).StatusCode);

        // 2) Move rec1 to in_progress -> allows both 'contacted' and 'offer_sent'
        using var toInProg = CreateTenantRequest(
            HttpMethod.Patch,
            $"/api/prediction-runs/{runId}/recommendations/{rec1Id}/status",
            owner.AccessToken,
            tenant.TenantId,
            JsonContent.Create(new UpdateRecommendationStatusRequest("in_progress")));
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(toInProg)).StatusCode);

        using var inProgContacted = CreateTenantRequest(
            HttpMethod.Post,
            $"/api/prediction-runs/{runId}/recommendations/{rec1Id}/events",
            owner.AccessToken,
            tenant.TenantId,
            JsonContent.Create(new CreateInterventionEventRequest("contacted", "call")));
        Assert.Equal(HttpStatusCode.Created, (await client.SendAsync(inProgContacted)).StatusCode);

        using var inProgOffer = CreateTenantRequest(
            HttpMethod.Post,
            $"/api/prediction-runs/{runId}/recommendations/{rec1Id}/events",
            owner.AccessToken,
            tenant.TenantId,
            JsonContent.Create(new CreateInterventionEventRequest("offer_sent", "meeting")));
        Assert.Equal(HttpStatusCode.Created, (await client.SendAsync(inProgOffer)).StatusCode);

        // 3) Move rec1 to completed -> both 'contacted' and 'offer_sent' return 409 Conflict
        using var toCompleted = CreateTenantRequest(
            HttpMethod.Patch,
            $"/api/prediction-runs/{runId}/recommendations/{rec1Id}/status",
            owner.AccessToken,
            tenant.TenantId,
            JsonContent.Create(new UpdateRecommendationStatusRequest("completed")));
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(toCompleted)).StatusCode);

        foreach (var eventType in new[] { "contacted", "offer_sent" })
        {
            using var req = CreateTenantRequest(
                HttpMethod.Post,
                $"/api/prediction-runs/{runId}/recommendations/{rec1Id}/events",
                owner.AccessToken,
                tenant.TenantId,
                JsonContent.Create(new CreateInterventionEventRequest(eventType, "email")));
            Assert.Equal(HttpStatusCode.Conflict, (await client.SendAsync(req)).StatusCode);
        }

        // Verify rec1 has only the 6 valid events (created, contacted, status_changed, contacted, offer_sent, completed)
        using var rec1EventsReq = CreateTenantRequest(
            HttpMethod.Get,
            $"/api/prediction-runs/{runId}/recommendations/{rec1Id}/events",
            owner.AccessToken,
            tenant.TenantId);
        var rec1Events = await (await client.SendAsync(rec1EventsReq)).Content.ReadFromJsonAsync<PagedResult<InterventionEventDto>>();
        Assert.NotNull(rec1Events);
        Assert.Equal(6, rec1Events.TotalCount);

        // 4) Move rec2 (pending) to dismissed -> both 'contacted' and 'offer_sent' return 409 Conflict
        using var toDismissed = CreateTenantRequest(
            HttpMethod.Patch,
            $"/api/prediction-runs/{runId}/recommendations/{rec2Id}/status",
            owner.AccessToken,
            tenant.TenantId,
            JsonContent.Create(new UpdateRecommendationStatusRequest("dismissed")));
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(toDismissed)).StatusCode);

        foreach (var eventType in new[] { "contacted", "offer_sent" })
        {
            using var req = CreateTenantRequest(
                HttpMethod.Post,
                $"/api/prediction-runs/{runId}/recommendations/{rec2Id}/events",
                owner.AccessToken,
                tenant.TenantId,
                JsonContent.Create(new CreateInterventionEventRequest(eventType, "in_app")));
            Assert.Equal(HttpStatusCode.Conflict, (await client.SendAsync(req)).StatusCode);
        }

        // Verify rec2 has only 2 events (created, dismissed)
        using var rec2EventsReq = CreateTenantRequest(
            HttpMethod.Get,
            $"/api/prediction-runs/{runId}/recommendations/{rec2Id}/events",
            owner.AccessToken,
            tenant.TenantId);
        var rec2Events = await (await client.SendAsync(rec2EventsReq)).Content.ReadFromJsonAsync<PagedResult<InterventionEventDto>>();
        Assert.NotNull(rec2Events);
        Assert.Equal(2, rec2Events.TotalCount);
    }
}
