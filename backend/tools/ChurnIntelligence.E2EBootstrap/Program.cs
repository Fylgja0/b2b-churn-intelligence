using System.Net;
using ChurnIntelligence.Application.Abstractions.ModelVersions;
using ChurnIntelligence.Application.Abstractions.Tenancy;
using ChurnIntelligence.Domain.Entities;
using ChurnIntelligence.Domain.Modeling;
using ChurnIntelligence.Infrastructure.HistoricalImport;
using ChurnIntelligence.Infrastructure.ModelVersions;
using ChurnIntelligence.Infrastructure.Persistence;
using ChurnIntelligence.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace ChurnIntelligence.E2EBootstrap;

internal sealed class E2EBootstrapEntryPoint
{
    internal const string AllowBootstrapEnvVar = "CHURN_E2E_BOOTSTRAP_ALLOWED";
    internal const string AllowedHost = "postgres";
    internal const int AllowedPort = 5432;
    private const string DefaultMetadataPath = "/app/ml/artifacts/e2e/model_metadata.json";
    private const string DefaultArtifactPath = "/app/ml/artifacts/e2e/target_churn_365d_balanced_gb_region_excluded_sigmoid.joblib";

    public static async Task<int> Main()
    {
        return await ExecuteBootstrapPrechecksAsync(
            Environment.GetEnvironmentVariable(AllowBootstrapEnvVar),
            Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection"),
            Environment.GetEnvironmentVariable("E2E_MODEL_METADATA_PATH"),
            Environment.GetEnvironmentVariable("E2E_MODEL_ARTIFACT_PATH"),
            Console.Out,
            Console.Error);
    }

    internal static async Task<int> ExecuteBootstrapPrechecksAsync(
        string? allowedFlag,
        string? connectionString,
        string? metadataPathEnv,
        string? artifactPathEnv,
        TextWriter stdout,
        TextWriter stderr,
        Func<string, string, string, Task<int>>? runDbBootstrapAsync = null)
    {
        if (!IsBootstrapAllowed(allowedFlag))
        {
            await stderr.WriteLineAsync(
                $"Bootstrap aborted: '{AllowBootstrapEnvVar}=true' is required so this tool only runs in isolated E2E environments.");
            return 1;
        }

        if (!TryValidateE2EConnectionString(connectionString, out var failureReason))
        {
            await stderr.WriteLineAsync($"Bootstrap aborted: {failureReason}");
            return 1;
        }

        var metadataPath = string.IsNullOrWhiteSpace(metadataPathEnv)
            ? DefaultMetadataPath
            : metadataPathEnv;

        var artifactPath = string.IsNullOrWhiteSpace(artifactPathEnv)
            ? DefaultArtifactPath
            : artifactPathEnv;

        if (!File.Exists(metadataPath))
        {
            await stderr.WriteLineAsync($"Bootstrap aborted: model metadata file not found at '{metadataPath}'.");
            return 1;
        }

        if (!File.Exists(artifactPath))
        {
            await stderr.WriteLineAsync(
                $"Bootstrap aborted: model artifact file not found at '{artifactPath}'. Run scripts/prepare-e2e-model.sh first.");
            return 1;
        }

        if (runDbBootstrapAsync is not null)
        {
            return await runDbBootstrapAsync(connectionString!, metadataPath, artifactPath);
        }

        return await RunDatabaseBootstrapAsync(connectionString!, metadataPath, artifactPath, stdout, stderr);
    }

    internal static bool IsBootstrapAllowed(string? allowedFlag) =>
        string.Equals(allowedFlag?.Trim(), "true", StringComparison.OrdinalIgnoreCase);

    internal static bool TryValidateE2EConnectionString(string? connectionString, out string failureReason)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            failureReason = "ConnectionStrings__DefaultConnection is missing or empty.";
            return false;
        }

        NpgsqlConnectionStringBuilder builder;
        try
        {
            builder = new NpgsqlConnectionStringBuilder(connectionString);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException)
        {
            failureReason = "ConnectionStrings__DefaultConnection is malformed.";
            return false;
        }

        var rawHost = builder.Host?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(rawHost))
        {
            failureReason = "Database host must not be empty.";
            return false;
        }

        if (rawHost.Contains(',', StringComparison.Ordinal))
        {
            failureReason = "Multiple-host connection strings are not permitted for E2E bootstrap.";
            return false;
        }

        if (IPAddress.TryParse(rawHost, out _))
        {
            failureReason = "IP-address database hosts are not permitted for E2E bootstrap.";
            return false;
        }

        if (!string.Equals(rawHost, AllowedHost, StringComparison.OrdinalIgnoreCase))
        {
            failureReason = $"Database host '{rawHost}' is not permitted; only exact host '{AllowedHost}' is allowed.";
            return false;
        }

        if (builder.Port != AllowedPort)
        {
            failureReason = $"Database port {builder.Port} is not permitted; port {AllowedPort} is required.";
            return false;
        }

        failureReason = string.Empty;
        return true;
    }

    private static async Task<int> RunDatabaseBootstrapAsync(
        string connectionString,
        string metadataPath,
        string artifactPath,
        TextWriter stdout,
        TextWriter stderr)
    {
        var modelMetadata = await ModelMetadataLoader.LoadAsync(metadataPath, artifactPath);

        var services = new ServiceCollection();
        services.AddSingleton(TimeProvider.System);
        services.AddScoped<TenantContext>();
        services.AddScoped<ITenantContext>(sp => sp.GetRequiredService<TenantContext>());
        services.AddScoped<ITenantContextSetter>(sp => sp.GetRequiredService<TenantContext>());
        services.AddScoped<IModelVersionPromotionService, ModelVersionPromotionService>();
        services.AddDbContext<AppDbContext>(dbOptions =>
            dbOptions
                .UseNpgsql(
                    connectionString,
                    npgsql => npgsql
                        .MigrationsAssembly(typeof(AppDbContext).Assembly.FullName)
                        .MigrationsHistoryTable("ef_migrations_history"))
                .UseSnakeCaseNamingConvention());

        await using var serviceProvider = services.BuildServiceProvider();
        using var scope = serviceProvider.CreateScope();

        var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var timeProvider = scope.ServiceProvider.GetRequiredService<TimeProvider>();
        var promotionService = scope.ServiceProvider.GetRequiredService<IModelVersionPromotionService>();

        await stdout.WriteLineAsync("Applying EF Core migrations to E2E PostgreSQL database...");
        await dbContext.Database.MigrateAsync();

        // Register the prototype artifact as 'validated' strictly inside the isolated E2E DB
        // so the historical simulation + recommendation + outcome workflow can be exercised end-to-end.
        // This does NOT imply production validation of the prototype model.
        var existingModel = await dbContext.ModelVersions
            .SingleOrDefaultAsync(m => m.Version == modelMetadata.Version);

        if (existingModel is null)
        {
            dbContext.ModelVersions.Add(new ModelVersion
            {
                Id = Guid.CreateVersion7(),
                Version = modelMetadata.Version,
                ModelName = modelMetadata.ModelName,
                ConfigurationKey = modelMetadata.ConfigurationKey,
                TargetName = modelMetadata.TargetName,
                CalibrationMethod = modelMetadata.CalibrationMethod,
                Scenario = modelMetadata.Scenario,
                ArtifactLocation = modelMetadata.ArtifactLocation,
                ArtifactSha256 = modelMetadata.ArtifactSha256,
                ObservationDate = modelMetadata.ObservationDate,
                DatasetCutoffDate = modelMetadata.DatasetCutoffDate,
                ValidationStatus = ModelValidationStatuses.Validated,
                IsActive = false,
                FeatureSchema = modelMetadata.FeatureSchemaJson,
                ModelParameters = modelMetadata.ModelParametersJson,
                CreatedAt = timeProvider.GetUtcNow()
            });

            await dbContext.SaveChangesAsync();
            await stdout.WriteLineAsync(
                $"Registered E2E ModelVersion '{modelMetadata.Version}' (SHA-256: {modelMetadata.ArtifactSha256}).");
        }
        else
        {
            if (!string.Equals(existingModel.ArtifactSha256, modelMetadata.ArtifactSha256, StringComparison.OrdinalIgnoreCase))
            {
                await stderr.WriteLineAsync(
                    $"Bootstrap aborted: existing ModelVersion '{existingModel.Version}' SHA-256 mismatch.");
                return 1;
            }

            if (!string.Equals(existingModel.ValidationStatus, ModelValidationStatuses.Validated, StringComparison.Ordinal))
            {
                existingModel.ValidationStatus = ModelValidationStatuses.Validated;
                await dbContext.SaveChangesAsync();
            }
        }

        var promotionResult = await promotionService.PromoteByVersionAsync(modelMetadata.Version);
        if (promotionResult.Status is not (ModelVersionPromotionStatus.Promoted or ModelVersionPromotionStatus.AlreadyActive))
        {
            await stderr.WriteLineAsync(
                $"Bootstrap failed during model promotion ({promotionResult.Status}): {promotionResult.Message}");
            return 1;
        }

        await stdout.WriteLineAsync(
            $"E2E bootstrap completed. Active ModelVersion: '{modelMetadata.Version}' ({promotionResult.Status}).");
        return 0;
    }
}
