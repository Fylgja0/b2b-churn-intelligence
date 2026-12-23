using System.Text.Json;
using ChurnIntelligence.Application.Abstractions.HistoricalImport;
using ChurnIntelligence.HistoricalImport;
using ChurnIntelligence.Infrastructure.HistoricalImport;
using ChurnIntelligence.Infrastructure.Persistence;
using ChurnIntelligence.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ChurnIntelligence.Tests.HistoricalImport;

public sealed class HistoricalImportModelOnlyTests
{
    [Fact]
    public void CliArguments_Parse_ShouldAcceptModelOnlyAlone()
    {
        var options = CliArguments.Parse(["--model-only", "--apply"]);

        Assert.True(options.ModelOnly);
        Assert.True(options.Apply);
        Assert.Equal(Guid.Empty, options.TenantId);
        Assert.Equal(string.Empty, options.SourceDirectory);
        Assert.False(options.ShowHelp);
    }

    [Fact]
    public void CliArguments_Parse_ShouldRejectModelOnlyCombinedWithTenantIdOrSourceDirOrUnknownArg()
    {
        var tenantId = Guid.CreateVersion7().ToString();

        var withTenant = Assert.Throws<HistoricalImportValidationException>(() =>
            CliArguments.Parse(["--model-only", "--tenant-id", tenantId]));
        Assert.Contains("--tenant-id", withTenant.Message, StringComparison.Ordinal);

        var withSourceDir = Assert.Throws<HistoricalImportValidationException>(() =>
            CliArguments.Parse(["--model-only", "--source-dir", "/tmp/data"]));
        Assert.Contains("--source-dir", withSourceDir.Message, StringComparison.Ordinal);

        var withUnknown = Assert.Throws<HistoricalImportValidationException>(() =>
            CliArguments.Parse(["--model-only", "--unsupported-flag"]));
        Assert.Contains("--unsupported-flag", withUnknown.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void CliArguments_Parse_ShouldStillRequireTenantIdInNormalMode()
    {
        var ex = Assert.Throws<HistoricalImportValidationException>(() =>
            CliArguments.Parse(["--apply"]));
        Assert.Contains("--tenant-id", ex.Message, StringComparison.Ordinal);
    }
    [Fact]
    public async Task RegisterModelOnly_DryRun_ThenApply_ThenIdempotentReuse_WithoutCreatingTenantOrCsvRows()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"ci-model-only-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var artifactPath = Path.Combine(tempDir, "prototype.joblib");
            await File.WriteAllBytesAsync(artifactPath, "fake-prototype-model-bytes"u8.ToArray());

            var metadataPath = Path.Combine(tempDir, "model_metadata.json");
            await File.WriteAllTextAsync(metadataPath, BuildMetadataJson("prototype_historical_demo_candidate", artifactPath));

            var dbOptions = new DbContextOptionsBuilder<AppDbContext>()
                .UseInMemoryDatabase($"model-only-{Guid.NewGuid():N}")
                .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning))
                .Options;

            var tenantContext = new TenantContext();
            await using var db = new AppDbContext(dbOptions, tenantContext);
            var service = new HistoricalImportService(db, tenantContext, tenantContext, TimeProvider.System);

            // Dry-run
            var dryRun = await service.RegisterModelOnlyAsync(
                new ModelOnlyImportRequest(metadataPath, artifactPath, Apply: false));
            Assert.False(dryRun.Applied);
            Assert.Equal(ModelVersionImportStatus.WillCreate, dryRun.ModelVersion.Status);
            Assert.Equal(0, await db.ModelVersions.CountAsync());
            Assert.Equal(0, await db.Tenants.IgnoreQueryFilters().CountAsync());

            // Apply
            var applied = await service.RegisterModelOnlyAsync(
                new ModelOnlyImportRequest(metadataPath, artifactPath, Apply: true));
            Assert.True(applied.Applied);
            Assert.Equal(ModelVersionImportStatus.Created, applied.ModelVersion.Status);

            var stored = await db.ModelVersions.SingleAsync();
            Assert.Equal("1.0.0-prototype", stored.Version);
            Assert.False(stored.IsActive);
            Assert.Equal("prototype_historical_demo_candidate", stored.ValidationStatus);
            Assert.Equal(0, await db.Tenants.IgnoreQueryFilters().CountAsync());
            Assert.Equal(0, await db.Accounts.IgnoreQueryFilters().CountAsync());
            Assert.Equal(0, await db.Subscriptions.IgnoreQueryFilters().CountAsync());

            // Idempotent re-run
            var secondApply = await service.RegisterModelOnlyAsync(
                new ModelOnlyImportRequest(metadataPath, artifactPath, Apply: true));
            Assert.True(secondApply.Applied);
            Assert.Equal(ModelVersionImportStatus.ReusedExisting, secondApply.ModelVersion.Status);
            Assert.Equal(1, await db.ModelVersions.CountAsync());

            // Checksum conflict fails safely
            await File.WriteAllBytesAsync(artifactPath, "tampered-different-bytes"u8.ToArray());
            await Assert.ThrowsAsync<HistoricalImportValidationException>(() =>
                service.RegisterModelOnlyAsync(new ModelOnlyImportRequest(metadataPath, artifactPath, Apply: true)));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task RegisterModelOnly_ShouldRejectValidatedModelStatus()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"ci-model-only-val-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var artifactPath = Path.Combine(tempDir, "prototype.joblib");
            await File.WriteAllBytesAsync(artifactPath, "fake-bytes"u8.ToArray());

            var metadataPath = Path.Combine(tempDir, "model_metadata.json");
            await File.WriteAllTextAsync(metadataPath, BuildMetadataJson("validated", artifactPath));

            var dbOptions = new DbContextOptionsBuilder<AppDbContext>()
                .UseInMemoryDatabase($"model-only-reject-{Guid.NewGuid():N}")
                .Options;

            var tenantContext = new TenantContext();
            await using var db = new AppDbContext(dbOptions, tenantContext);
            var service = new HistoricalImportService(db, tenantContext, tenantContext, TimeProvider.System);

            await Assert.ThrowsAsync<HistoricalImportValidationException>(() =>
                service.RegisterModelOnlyAsync(new ModelOnlyImportRequest(metadataPath, artifactPath, Apply: true)));

            Assert.Equal(0, await db.ModelVersions.CountAsync());
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    private static string BuildMetadataJson(string validationStatus, string artifactPath)
    {
        var payload = new
        {
            model_version = "1.0.0-prototype",
            model_name = "gradient_boosting",
            configuration_key = "balanced_gb_region_excluded",
            target = "target_churn_365d",
            calibration_method = "sigmoid",
            scenario = "region_excluded",
            artifact_relative_path = "ml/artifacts/models/final/prototype.joblib",
            observation_date = "2024-12-31",
            dataset_cutoff_date = "2025-12-31",
            validation_status = validationStatus,
            selected_features = new[]
            {
                "segment",
                "acquisition_channel",
                "account_age_days_at_t0",
                "subscription_tenure_days_at_t0",
                "subscription_start_month",
                "plan_name"
            },
            categorical_features = new[] { "segment", "acquisition_channel", "plan_name" },
            numeric_features = new[]
            {
                "account_age_days_at_t0",
                "subscription_tenure_days_at_t0",
                "subscription_start_month"
            },
            feature_types = new Dictionary<string, string>
            {
                ["segment"] = "categorical",
                ["acquisition_channel"] = "categorical",
                ["account_age_days_at_t0"] = "numeric",
                ["subscription_tenure_days_at_t0"] = "numeric",
                ["subscription_start_month"] = "numeric",
                ["plan_name"] = "categorical"
            },
            model_parameters = new { n_estimators = 100 }
        };

        return JsonSerializer.Serialize(payload);
    }
}
