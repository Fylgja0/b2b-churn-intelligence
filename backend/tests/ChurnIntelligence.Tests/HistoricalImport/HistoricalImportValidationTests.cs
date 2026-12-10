using System.Security.Cryptography;
using System.Text.Json.Nodes;
using ChurnIntelligence.Application.Abstractions.HistoricalImport;
using ChurnIntelligence.HistoricalImport;
using ChurnIntelligence.Infrastructure.HistoricalImport;
using Xunit;

namespace ChurnIntelligence.Tests.HistoricalImport;

public sealed class HistoricalImportValidationTests
{
    private static string RepoRoot => CliArguments.FindRepositoryRoot(AppContext.BaseDirectory);

    [Fact]
    public void Rfc4180CsvReader_ShouldHandleBomQuotedFieldsEscapedQuotesAndEmptyValues()
    {
        var csv = "\uFEFFcol_a,col_b,col_c\r\n" +
                  "\"hello, world\",\"say \"\"hi\"\"\",\r\n" +
                  "plain,value,42.5\n";

        var table = Rfc4180CsvReader.Parse(csv, "sample.csv");

        Assert.Equal(["col_a", "col_b", "col_c"], table.Headers);
        Assert.Equal(2, table.Rows.Count);
        Assert.Equal("hello, world", table.Rows[0]["col_a"]);
        Assert.Equal("say \"hi\"", table.Rows[0]["col_b"]);
        Assert.Equal(string.Empty, table.Rows[0]["col_c"]);
        Assert.Equal("42.5", table.Rows[1]["col_c"]);
    }

    [Fact]
    public async Task HistoricalSourceLoader_ShouldLoadRepositoryDataset_With1999AccountsAnd1999Subscriptions_SkippingA000030AndS000030()
    {
        var sourceDir = Path.Combine(RepoRoot, CliArguments.DefaultRelativeSourceDir);
        var loaded = await HistoricalSourceLoader.LoadAsync(sourceDir);

        Assert.Equal(4, loaded.TotalPlanRows);
        Assert.Equal(2000, loaded.TotalAccountRows);
        Assert.Equal(1999, loaded.Accounts.Count);
        Assert.Equal(2000, loaded.TotalSubscriptionRows);
        Assert.Equal(1999, loaded.Subscriptions.Count);

        Assert.Equal(2, loaded.SkippedRecords.Count);
        Assert.Contains(loaded.SkippedRecords, s => s.EntityType == "Account" && s.ExternalId == "A000030");
        Assert.Contains(loaded.SkippedRecords, s => s.EntityType == "Subscription" && s.ExternalId == "S000030");

        Assert.DoesNotContain(loaded.Accounts, a => a.ExternalAccountId == "A000030");
        Assert.DoesNotContain(loaded.Subscriptions, s => s.ExternalSubscriptionId == "S000030");
    }

    [Fact]
    public async Task HistoricalSourceLoader_ShouldRejectUnknownAccountOrPlanReference()
    {
        var tempDir = CreateTempDirectory();
        try
        {
            await WriteValidBaseCsvsAsync(tempDir);

            // Unknown account reference
            await File.WriteAllTextAsync(
                Path.Combine(tempDir, "subscriptions.csv"),
                "subscription_id,account_id,plan_id,started_at,ended_at,status,seats,mrr\n" +
                "S1,A_UNKNOWN,PLN_STARTER,2024-02-01,,active,5,49.0\n");

            var ex1 = await Assert.ThrowsAsync<HistoricalImportValidationException>(() =>
                HistoricalSourceLoader.LoadAsync(tempDir));
            Assert.Contains("unknown account_id", ex1.Message, StringComparison.OrdinalIgnoreCase);

            // Unknown plan reference
            await File.WriteAllTextAsync(
                Path.Combine(tempDir, "subscriptions.csv"),
                "subscription_id,account_id,plan_id,started_at,ended_at,status,seats,mrr\n" +
                "S1,A1,PLN_UNKNOWN,2024-02-01,,active,5,49.0\n");

            var ex2 = await Assert.ThrowsAsync<HistoricalImportValidationException>(() =>
                HistoricalSourceLoader.LoadAsync(tempDir));
            Assert.Contains("unknown plan_id", ex2.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task HistoricalSourceLoader_ShouldRejectDuplicateExternalIds()
    {
        var tempDir = CreateTempDirectory();
        try
        {
            await WriteValidBaseCsvsAsync(tempDir);

            await File.WriteAllTextAsync(
                Path.Combine(tempDir, "accounts.csv"),
                "account_id,created_at,region,segment,acquisition_channel\n" +
                "A1,2024-01-01,EMEA,SMB,organic\n" +
                "A1,2024-01-02,EMEA,SMB,organic\n");

            var exAccount = await Assert.ThrowsAsync<HistoricalImportValidationException>(() =>
                HistoricalSourceLoader.LoadAsync(tempDir));
            Assert.Contains("duplicate account_id", exAccount.Message, StringComparison.OrdinalIgnoreCase);

            await WriteValidBaseCsvsAsync(tempDir);
            await File.WriteAllTextAsync(
                Path.Combine(tempDir, "subscriptions.csv"),
                "subscription_id,account_id,plan_id,started_at,ended_at,status,seats,mrr\n" +
                "S1,A1,PLN_STARTER,2024-02-01,,active,5,49.0\n" +
                "S1,A1,PLN_STARTER,2024-02-02,,active,5,49.0\n");

            var exSub = await Assert.ThrowsAsync<HistoricalImportValidationException>(() =>
                HistoricalSourceLoader.LoadAsync(tempDir));
            Assert.Contains("duplicate subscription_id", exSub.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task HistoricalSourceLoader_ShouldSkipEmptyRequiredDates_AndRejectNonEmptyInvalidDates()
    {
        var tempDir = CreateTempDirectory();
        try
        {
            await WriteValidBaseCsvsAsync(tempDir);

            // Empty required dates -> skipped
            await File.WriteAllTextAsync(
                Path.Combine(tempDir, "accounts.csv"),
                "account_id,created_at,region,segment,acquisition_channel\n" +
                "A1,2024-01-01,EMEA,SMB,organic\n" +
                "A2,,EMEA,SMB,organic\n");
            await File.WriteAllTextAsync(
                Path.Combine(tempDir, "subscriptions.csv"),
                "subscription_id,account_id,plan_id,started_at,ended_at,status,seats,mrr\n" +
                "S1,A1,PLN_STARTER,2024-02-01,,active,5,49.0\n" +
                "S2,A2,PLN_STARTER,,,active,5,49.0\n");

            var loaded = await HistoricalSourceLoader.LoadAsync(tempDir);
            Assert.Single(loaded.Accounts);
            Assert.Single(loaded.Subscriptions);
            Assert.Equal(2, loaded.SkippedRecords.Count);

            // Non-empty invalid account created_at -> error
            await File.WriteAllTextAsync(
                Path.Combine(tempDir, "accounts.csv"),
                "account_id,created_at,region,segment,acquisition_channel\n" +
                "A1,not-a-date,EMEA,SMB,organic\n");
            await Assert.ThrowsAsync<HistoricalImportValidationException>(() =>
                HistoricalSourceLoader.LoadAsync(tempDir));

            // Non-empty invalid subscription started_at -> error
            await WriteValidBaseCsvsAsync(tempDir);
            await File.WriteAllTextAsync(
                Path.Combine(tempDir, "subscriptions.csv"),
                "subscription_id,account_id,plan_id,started_at,ended_at,status,seats,mrr\n" +
                "S1,A1,PLN_STARTER,2024/02/01,,active,5,49.0\n");
            await Assert.ThrowsAsync<HistoricalImportValidationException>(() =>
                HistoricalSourceLoader.LoadAsync(tempDir));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task ModelMetadataLoader_ShouldRejectFeatureOrderMismatch_AndMissingOrMismatchedArtifact()
    {
        var tempDir = CreateTempDirectory();
        try
        {
            var artifactFile = Path.Combine(tempDir, "target_churn_365d_balanced_gb_region_excluded_sigmoid.joblib");
            var payload = "dummy-model-artifact-bytes"u8.ToArray();
            await File.WriteAllBytesAsync(artifactFile, payload);
            var expectedSha = Convert.ToHexStringLower(SHA256.HashData(payload));

            var realMetadataPath = Path.Combine(RepoRoot, CliArguments.DefaultRelativeMetadataPath);
            var validMetadataJson = await File.ReadAllTextAsync(realMetadataPath);
            var metadataFile = Path.Combine(tempDir, "model_metadata.json");
            await File.WriteAllTextAsync(metadataFile, validMetadataJson);

            // Valid with override
            var loaded = await ModelMetadataLoader.LoadAsync(metadataFile, artifactFile);
            Assert.Equal("1.0.0-prototype", loaded.Version);
            Assert.Equal(expectedSha, loaded.ArtifactSha256);

            // Missing artifact -> error
            await Assert.ThrowsAsync<HistoricalImportValidationException>(() =>
                ModelMetadataLoader.LoadAsync(metadataFile, Path.Combine(tempDir, "missing.joblib")));

            // Mismatched artifact filename -> error
            var wrongArtifact = Path.Combine(tempDir, "different_model.joblib");
            await File.WriteAllBytesAsync(wrongArtifact, payload);
            await Assert.ThrowsAsync<HistoricalImportValidationException>(() =>
                ModelMetadataLoader.LoadAsync(metadataFile, wrongArtifact));

            // Wrong feature order -> error
            var wrongOrderJson = validMetadataJson.Replace(
                "\"segment\",\n    \"acquisition_channel\"",
                "\"acquisition_channel\",\n    \"segment\"");
            var badMetadataFile = Path.Combine(tempDir, "bad_metadata.json");
            await File.WriteAllTextAsync(badMetadataFile, wrongOrderJson);
            await Assert.ThrowsAsync<HistoricalImportValidationException>(() =>
                ModelMetadataLoader.LoadAsync(badMetadataFile, artifactFile));

            // categorical_features wrong order -> error
            var wrongCatOrderJson = validMetadataJson.Replace(
                "\"categorical_features\": [\n    \"segment\",\n    \"acquisition_channel\",\n    \"plan_name\"\n  ]",
                "\"categorical_features\": [\n    \"plan_name\",\n    \"acquisition_channel\",\n    \"segment\"\n  ]");
            await File.WriteAllTextAsync(badMetadataFile, wrongCatOrderJson);
            await Assert.ThrowsAsync<HistoricalImportValidationException>(() =>
                ModelMetadataLoader.LoadAsync(badMetadataFile, artifactFile));

            // categorical_features missing -> error
            var missingCatJson = validMetadataJson.Replace("\"categorical_features\":", "\"categorical_features_removed\":");
            await File.WriteAllTextAsync(badMetadataFile, missingCatJson);
            await Assert.ThrowsAsync<HistoricalImportValidationException>(() =>
                ModelMetadataLoader.LoadAsync(badMetadataFile, artifactFile));

            // numeric_features missing -> error
            var missingNumJson = validMetadataJson.Replace("\"numeric_features\":", "\"numeric_features_removed\":");
            await File.WriteAllTextAsync(badMetadataFile, missingNumJson);
            await Assert.ThrowsAsync<HistoricalImportValidationException>(() =>
                ModelMetadataLoader.LoadAsync(badMetadataFile, artifactFile));

            // numeric_features unexpected element -> error (mutate only numeric_features via JsonNode)
            var unexpectedNumNode = JsonNode.Parse(validMetadataJson)!.AsObject();
            unexpectedNumNode["numeric_features"]!.AsArray().Add("extra_numeric_feature");
            await File.WriteAllTextAsync(badMetadataFile, unexpectedNumNode.ToJsonString());
            var unexpectedNumEx = await Assert.ThrowsAsync<HistoricalImportValidationException>(() =>
                ModelMetadataLoader.LoadAsync(badMetadataFile, artifactFile));
            Assert.Contains("numeric_features", unexpectedNumEx.Message, StringComparison.Ordinal);

            // feature_types extra property -> error
            var extraFeatureTypeJson = validMetadataJson.Replace(
                "\"plan_name\": \"categorical\"",
                "\"plan_name\": \"categorical\",\n    \"region\": \"categorical\"");
            await File.WriteAllTextAsync(badMetadataFile, extraFeatureTypeJson);
            await Assert.ThrowsAsync<HistoricalImportValidationException>(() =>
                ModelMetadataLoader.LoadAsync(badMetadataFile, artifactFile));

            // Unsupported target -> error
            var unsupportedTargetNode = JsonNode.Parse(validMetadataJson)!.AsObject();
            unsupportedTargetNode["target"] = "target_churn_730d";
            await File.WriteAllTextAsync(badMetadataFile, unsupportedTargetNode.ToJsonString());
            var unsupportedTargetEx = await Assert.ThrowsAsync<HistoricalImportValidationException>(() =>
                ModelMetadataLoader.LoadAsync(badMetadataFile, artifactFile));
            Assert.Contains("unsupported value 'target_churn_730d'", unsupportedTargetEx.Message, StringComparison.OrdinalIgnoreCase);

            // Supported alternative target (90d / 180d) -> succeeds
            foreach (var supportedTarget in new[] { "target_churn_90d", "target_churn_180d" })
            {
                var supportedTargetNode = JsonNode.Parse(validMetadataJson)!.AsObject();
                supportedTargetNode["target"] = supportedTarget;
                await File.WriteAllTextAsync(badMetadataFile, supportedTargetNode.ToJsonString());
                var loadedAlt = await ModelMetadataLoader.LoadAsync(badMetadataFile, artifactFile);
                Assert.Equal(supportedTarget, loadedAlt.TargetName);
            }

            // Real repository metadata file loads cleanly (with override if artifact not present locally)
            var defaultArtifact = Path.Combine(
                RepoRoot,
                "ml/artifacts/models/final/target_churn_365d_balanced_gb_region_excluded_sigmoid.joblib");
            var realLoaded = await ModelMetadataLoader.LoadAsync(
                realMetadataPath,
                File.Exists(defaultArtifact) ? null : artifactFile);
            Assert.Equal("1.0.0-prototype", realLoaded.Version);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void CliArguments_ShouldDefaultToDryRun_AndRejectUnknownOrMissingTenantId()
    {
        var tenantId = Guid.CreateVersion7();
        var dryRun = CliArguments.Parse(["--tenant-id", tenantId.ToString()], RepoRoot);
        Assert.Equal(tenantId, dryRun.TenantId);
        Assert.False(dryRun.Apply);

        var apply = CliArguments.Parse(["--tenant-id", tenantId.ToString(), "--apply"], RepoRoot);
        Assert.True(apply.Apply);

        Assert.Throws<HistoricalImportValidationException>(() => CliArguments.Parse([], RepoRoot));
        Assert.Throws<HistoricalImportValidationException>(() =>
            CliArguments.Parse(["--tenant-id", tenantId.ToString(), "--connection-string", "Host=x"], RepoRoot));
    }

    [Fact]
    public async Task HistoricalSourceLoader_ShouldValidateMrrPrecisionAndBounds()
    {
        var tempDir = CreateTempDirectory();
        try
        {
            await WriteValidBaseCsvsAsync(tempDir);

            // 199.99 -> accepted
            await File.WriteAllTextAsync(
                Path.Combine(tempDir, "subscriptions.csv"),
                "subscription_id,account_id,plan_id,started_at,ended_at,status,seats,mrr\n" +
                "S1,A1,PLN_STARTER,2024-02-01,,active,5,199.99\n");
            var valid = await HistoricalSourceLoader.LoadAsync(tempDir);
            Assert.Single(valid.Subscriptions);
            Assert.Equal(199.99m, valid.Subscriptions[0].MrrAmount);

            // 199.999 (> 2 decimal places) -> rejected
            await File.WriteAllTextAsync(
                Path.Combine(tempDir, "subscriptions.csv"),
                "subscription_id,account_id,plan_id,started_at,ended_at,status,seats,mrr\n" +
                "S1,A1,PLN_STARTER,2024-02-01,,active,5,199.999\n");
            await Assert.ThrowsAsync<HistoricalImportValidationException>(() =>
                HistoricalSourceLoader.LoadAsync(tempDir));

            // -1.00 (negative) -> rejected
            await File.WriteAllTextAsync(
                Path.Combine(tempDir, "subscriptions.csv"),
                "subscription_id,account_id,plan_id,started_at,ended_at,status,seats,mrr\n" +
                "S1,A1,PLN_STARTER,2024-02-01,,active,5,-1.00\n");
            await Assert.ThrowsAsync<HistoricalImportValidationException>(() =>
                HistoricalSourceLoader.LoadAsync(tempDir));

            // 10000000000.00 (exceeds numeric(12,2) max 9,999,999,999.99) -> rejected
            await File.WriteAllTextAsync(
                Path.Combine(tempDir, "subscriptions.csv"),
                "subscription_id,account_id,plan_id,started_at,ended_at,status,seats,mrr\n" +
                "S1,A1,PLN_STARTER,2024-02-01,,active,5,10000000000.00\n");
            await Assert.ThrowsAsync<HistoricalImportValidationException>(() =>
                HistoricalSourceLoader.LoadAsync(tempDir));

            // "1,2" (comma separator / thousands separator) -> rejected
            await File.WriteAllTextAsync(
                Path.Combine(tempDir, "subscriptions.csv"),
                "subscription_id,account_id,plan_id,started_at,ended_at,status,seats,mrr\n" +
                "S1,A1,PLN_STARTER,2024-02-01,,active,5,\"1,2\"\n");
            await Assert.ThrowsAsync<HistoricalImportValidationException>(() =>
                HistoricalSourceLoader.LoadAsync(tempDir));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), $"churn-import-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static async Task WriteValidBaseCsvsAsync(string dir)
    {
        await File.WriteAllTextAsync(
            Path.Combine(dir, "plans.csv"),
            "plan_id,plan_name,monthly_price,included_seats\nPLN_STARTER,Starter,49.0,5\n");
        await File.WriteAllTextAsync(
            Path.Combine(dir, "accounts.csv"),
            "account_id,created_at,region,segment,acquisition_channel\nA1,2024-01-01,EMEA,SMB,organic\n");
        await File.WriteAllTextAsync(
            Path.Combine(dir, "subscriptions.csv"),
            "subscription_id,account_id,plan_id,started_at,ended_at,status,seats,mrr\nS1,A1,PLN_STARTER,2024-02-01,,active,5,49.0\n");
    }
}
