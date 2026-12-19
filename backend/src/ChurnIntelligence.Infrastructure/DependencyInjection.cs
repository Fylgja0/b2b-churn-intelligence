using ChurnIntelligence.Application.Abstractions.Accounts;
using ChurnIntelligence.Application.Abstractions.Authentication;
using ChurnIntelligence.Application.Abstractions.ChurnPredictions;
using ChurnIntelligence.Application.Abstractions.Dashboard;
using ChurnIntelligence.Application.Abstractions.DataImports;
using ChurnIntelligence.Application.Abstractions.Interventions;
using ChurnIntelligence.Application.Abstractions.MlInference;
using ChurnIntelligence.Application.Abstractions.ModelVersions;
using ChurnIntelligence.Application.Abstractions.PredictionOutcomes;
using ChurnIntelligence.Application.Abstractions.PredictionRuns;
using ChurnIntelligence.Application.Abstractions.Subscriptions;
using ChurnIntelligence.Application.Abstractions.Tenancy;
using ChurnIntelligence.Infrastructure.Accounts;
using ChurnIntelligence.Infrastructure.Authentication;
using ChurnIntelligence.Infrastructure.ChurnPredictions;
using ChurnIntelligence.Infrastructure.Dashboard;
using ChurnIntelligence.Infrastructure.DataImports;
using ChurnIntelligence.Infrastructure.Health;
using ChurnIntelligence.Infrastructure.Identity;
using ChurnIntelligence.Infrastructure.Interventions;
using ChurnIntelligence.Infrastructure.MlInference;
using ChurnIntelligence.Infrastructure.ModelVersions;
using ChurnIntelligence.Infrastructure.Persistence;
using ChurnIntelligence.Infrastructure.PredictionOutcomes;
using ChurnIntelligence.Infrastructure.PredictionRuns;
using ChurnIntelligence.Infrastructure.Subscriptions;
using ChurnIntelligence.Infrastructure.Tenancy;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace ChurnIntelligence.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("DefaultConnection");

        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                "Connection string 'ConnectionStrings:DefaultConnection' was not found or is empty.");
        }

        services.TryAddSingleton(TimeProvider.System);
        services.AddHttpContextAccessor();

        services.AddOptions<JwtOptions>()
            .Bind(configuration.GetSection(JwtOptions.SectionName))
            .ValidateOnStart();

        services.AddOptions<AuthSecurityOptions>()
            .Bind(configuration.GetSection(AuthSecurityOptions.SectionName));

        services.AddSingleton<IValidateOptions<JwtOptions>, JwtOptionsValidator>();
        services.AddSingleton<IConfigureOptions<JwtBearerOptions>, ConfigureJwtBearerOptions>();
        services.AddScoped<IJwtTokenService, JwtTokenService>();

        services.AddScoped<TenantContext>();
        services.AddScoped<ITenantContext>(sp => sp.GetRequiredService<TenantContext>());
        services.AddScoped<ITenantContextSetter>(sp => sp.GetRequiredService<TenantContext>());
        services.AddScoped<ITenantProvisioningService, TenantProvisioningService>();
        services.AddScoped<ITenantMemberService, TenantMemberService>();
        services.AddScoped<IAccountService, AccountService>();
        services.AddScoped<ISubscriptionService, SubscriptionService>();
        services.AddScoped<ITenantDataImportService, TenantDataImportService>();
        services.AddScoped<IDashboardService, DashboardService>();
        services.AddScoped<IModelVersionService, ModelVersionService>();
        services.AddScoped<IModelVersionPromotionService, ModelVersionPromotionService>();
        services.AddScoped<IPredictionRunService, PredictionRunService>();
        services.AddScoped<IPredictionRunExecutionService, PredictionRunExecutionService>();
        services.AddScoped<IHistoricalCohortService, HistoricalCohortService>();
        services.AddScoped<IChurnPredictionService, ChurnPredictionService>();
        services.AddScoped<IPredictionOutcomeService, PredictionOutcomeService>();
        services.AddScoped<IInterventionRecommendationService, InterventionRecommendationService>();
        services.AddScoped<IInterventionDecisionService, InterventionDecisionService>();
        services.AddScoped<IInterventionEventService, InterventionEventService>();

        services.AddOptions<PredictionRunOptions>()
            .Bind(configuration.GetSection(PredictionRunOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<PredictionRunOptions>, PredictionRunOptionsValidator>();

        services.AddOptions<MlInferenceOptions>()
            .Bind(configuration.GetSection(MlInferenceOptions.SectionName));
        services.AddSingleton<IValidateOptions<MlInferenceOptions>, MlInferenceOptionsValidator>();

        services.AddHttpClient<IChurnInferenceClient, ChurnInferenceHttpClient>((sp, client) =>
        {
            var options = sp.GetRequiredService<IOptions<MlInferenceOptions>>().Value;
            client.BaseAddress = new Uri(options.BaseAddress, UriKind.Absolute);
            client.Timeout = TimeSpan.FromSeconds(options.TimeoutSeconds);
        });

        services.AddHttpClient(MlInferenceReadinessHealthCheck.HttpClientName, client =>
        {
            client.Timeout = MlInferenceReadinessHealthCheck.CheckTimeout;
        });

        services.AddHealthChecks()
            .AddCheck<PostgreSqlReadinessHealthCheck>(
                "postgresql",
                failureStatus: Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Unhealthy,
                tags: ["ready"])
            .AddCheck<MlInferenceReadinessHealthCheck>(
                "ml_inference",
                failureStatus: Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Unhealthy,
                tags: ["ready"]);

        services.AddDbContext<AppDbContext>(options =>
            options
                .UseNpgsql(
                    connectionString,
                    npgsqlOptions => npgsqlOptions
                        .MigrationsAssembly(typeof(AppDbContext).Assembly.FullName)
                        .MigrationsHistoryTable("ef_migrations_history"))
                .UseSnakeCaseNamingConvention());

        services
            .AddIdentityCore<AppUser>(options =>
            {
                options.User.RequireUniqueEmail = true;

                options.Lockout.AllowedForNewUsers = true;
                options.Lockout.MaxFailedAccessAttempts = 5;
                options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);

                options.Password.RequiredLength = 12;
                options.Password.RequireDigit = false;
                options.Password.RequireLowercase = false;
                options.Password.RequireUppercase = false;
                options.Password.RequireNonAlphanumeric = false;
            })
            .AddRoles<IdentityRole<Guid>>()
            .AddEntityFrameworkStores<AppDbContext>()
            .AddSignInManager<SignInManager<AppUser>>()
            .AddDefaultTokenProviders();

        return services;
    }
}
