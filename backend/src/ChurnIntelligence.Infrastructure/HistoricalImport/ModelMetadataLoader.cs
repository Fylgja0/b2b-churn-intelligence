using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using ChurnIntelligence.Application.Abstractions.HistoricalImport;
using ChurnIntelligence.Domain.Modeling;

namespace ChurnIntelligence.Infrastructure.HistoricalImport;

public sealed record LoadedModelMetadata(
    string Version,
    string ModelName,
    string ConfigurationKey,
    string TargetName,
    string CalibrationMethod,
    string Scenario,
    DateOnly ObservationDate,
    DateOnly DatasetCutoffDate,
    string ValidationStatus,
    string ArtifactLocation,
    string ArtifactSha256,
    string FeatureSchemaJson,
    string ModelParametersJson);

public static class ModelMetadataLoader
{
    private static readonly (string Name, string Type)[] ExpectedFeatures =
    [
        ("segment", "categorical"),
        ("acquisition_channel", "categorical"),
        ("account_age_days_at_t0", "numeric"),
        ("subscription_tenure_days_at_t0", "numeric"),
        ("subscription_start_month", "numeric"),
        ("plan_name", "categorical")
    ];

    public static async Task<LoadedModelMetadata> LoadAsync(
        string metadataPath,
        string? artifactPathOverride = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(metadataPath) || !File.Exists(metadataPath))
        {
            throw new HistoricalImportValidationException($"Model metadata file not found: '{metadataPath}'.");
        }

        JsonDocument doc;
        try
        {
            await using var stream = new FileStream(metadataPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        }
        catch (JsonException ex)
        {
            throw new HistoricalImportValidationException($"Invalid JSON in model metadata: {ex.Message}");
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new HistoricalImportValidationException("Model metadata root must be a JSON object.");
            }

            var version = GetRequiredString(root, "model_version");
            var modelName = GetRequiredString(root, "model_name");
            var configurationKey = GetRequiredString(root, "configuration_key");
            var targetName = GetRequiredString(root, "target");
            if (!TargetHorizonResolver.IsSupported(targetName))
            {
                throw new HistoricalImportValidationException(
                    $"Model metadata property 'target' has unsupported value '{targetName}'. Supported targets: {string.Join(", ", TargetHorizonResolver.SupportedTargets)}.");
            }
            var calibrationMethod = GetRequiredString(root, "calibration_method");
            var scenario = GetRequiredString(root, "scenario");
            var validationStatus = GetRequiredString(root, "validation_status");
            var artifactRelativePath = GetRequiredString(root, "artifact_relative_path").Replace('\\', '/');

            var observationDate = GetRequiredDate(root, "observation_date");
            var datasetCutoffDate = GetRequiredDate(root, "dataset_cutoff_date");
            if (datasetCutoffDate < observationDate)
            {
                throw new HistoricalImportValidationException(
                    $"dataset_cutoff_date ({datasetCutoffDate:yyyy-MM-dd}) cannot precede observation_date ({observationDate:yyyy-MM-dd}).");
            }

            ValidateFeatures(root);

            if (!root.TryGetProperty("model_parameters", out var modelParamsElement) ||
                modelParamsElement.ValueKind != JsonValueKind.Object)
            {
                throw new HistoricalImportValidationException(
                    "Model metadata must include a JSON object for 'model_parameters'.");
            }

            var resolvedArtifactFile = ResolveArtifactFilePath(metadataPath, artifactRelativePath, artifactPathOverride);
            if (!File.Exists(resolvedArtifactFile))
            {
                throw new HistoricalImportValidationException(
                    $"Model artifact file not found: '{Path.GetFileName(resolvedArtifactFile)}'.");
            }

            var fileInfo = new FileInfo(resolvedArtifactFile);
            if (fileInfo.Length == 0)
            {
                throw new HistoricalImportValidationException("Model artifact file is empty.");
            }

            // If an override path is provided, ensure filename matches expected artifact filename if metadata specifies one
            if (!string.IsNullOrWhiteSpace(artifactPathOverride))
            {
                var expectedFileName = Path.GetFileName(artifactRelativePath);
                var overrideFileName = Path.GetFileName(resolvedArtifactFile);
                if (!string.Equals(expectedFileName, overrideFileName, StringComparison.Ordinal))
                {
                    throw new HistoricalImportValidationException(
                        $"Artifact override filename '{overrideFileName}' does not match metadata artifact '{expectedFileName}'.");
                }
            }

            string sha256Hex;
            await using (var artifactStream = new FileStream(resolvedArtifactFile, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var hashBytes = await SHA256.HashDataAsync(artifactStream, cancellationToken);
                sha256Hex = Convert.ToHexStringLower(hashBytes);
            }

            var featureSchemaJson = JsonSerializer.Serialize(new
            {
                selected_features = ExpectedFeatures.Select(f => f.Name).ToArray(),
                categorical_features = ExpectedFeatures.Where(f => f.Type == "categorical").Select(f => f.Name).ToArray(),
                numeric_features = ExpectedFeatures.Where(f => f.Type == "numeric").Select(f => f.Name).ToArray(),
                feature_types = ExpectedFeatures.ToDictionary(f => f.Name, f => f.Type)
            });

            var modelParametersJson = modelParamsElement.GetRawText();

            return new LoadedModelMetadata(
                version,
                modelName,
                configurationKey,
                targetName,
                calibrationMethod,
                scenario,
                observationDate,
                datasetCutoffDate,
                validationStatus,
                artifactRelativePath,
                sha256Hex,
                featureSchemaJson,
                modelParametersJson);
        }
    }

    private static void ValidateFeatures(JsonElement root)
    {
        ValidateOrderedFeatureArray(
            root,
            "selected_features",
            ExpectedFeatures.Select(f => f.Name).ToArray());

        ValidateOrderedFeatureArray(
            root,
            "categorical_features",
            ExpectedFeatures.Where(f => f.Type == "categorical").Select(f => f.Name).ToArray());

        ValidateOrderedFeatureArray(
            root,
            "numeric_features",
            ExpectedFeatures.Where(f => f.Type == "numeric").Select(f => f.Name).ToArray());

        if (!root.TryGetProperty("feature_types", out var featureTypesElement) ||
            featureTypesElement.ValueKind != JsonValueKind.Object)
        {
            throw new HistoricalImportValidationException(
                "Model metadata must include a JSON object for 'feature_types'.");
        }

        var featureTypeProps = featureTypesElement.EnumerateObject().ToList();
        if (featureTypeProps.Count != ExpectedFeatures.Length)
        {
            throw new HistoricalImportValidationException(
                $"Model metadata 'feature_types' must contain exactly {ExpectedFeatures.Length} properties, found {featureTypeProps.Count}.");
        }

        foreach (var (name, expectedType) in ExpectedFeatures)
        {
            if (!featureTypesElement.TryGetProperty(name, out var typeEl) ||
                typeEl.ValueKind != JsonValueKind.String ||
                !string.Equals(typeEl.GetString()?.Trim(), expectedType, StringComparison.Ordinal))
            {
                throw new HistoricalImportValidationException(
                    $"Model metadata 'feature_types.{name}' must be '{expectedType}'.");
            }
        }
    }

    private static void ValidateOrderedFeatureArray(
        JsonElement root,
        string propertyName,
        IReadOnlyList<string> expectedNames)
    {
        if (!root.TryGetProperty(propertyName, out var arrayElement) ||
            arrayElement.ValueKind != JsonValueKind.Array)
        {
            throw new HistoricalImportValidationException(
                $"Model metadata must include an array for '{propertyName}'.");
        }

        var actualNames = arrayElement.EnumerateArray()
            .Select(e => e.ValueKind == JsonValueKind.String ? e.GetString()?.Trim() ?? string.Empty : string.Empty)
            .ToList();

        if (actualNames.Count != expectedNames.Count)
        {
            throw new HistoricalImportValidationException(
                $"Model metadata '{propertyName}' count is {actualNames.Count}, expected {expectedNames.Count}.");
        }

        for (var i = 0; i < expectedNames.Count; i++)
        {
            if (!string.Equals(actualNames[i], expectedNames[i], StringComparison.Ordinal))
            {
                throw new HistoricalImportValidationException(
                    $"Model metadata '{propertyName}[{i}]' is '{actualNames[i]}', expected '{expectedNames[i]}'.");
            }
        }
    }

    private static string ResolveArtifactFilePath(
        string metadataPath,
        string artifactRelativePath,
        string? artifactPathOverride)
    {
        if (!string.IsNullOrWhiteSpace(artifactPathOverride))
        {
            return Path.GetFullPath(artifactPathOverride);
        }

        if (Path.IsPathRooted(artifactRelativePath))
        {
            throw new HistoricalImportValidationException(
                "Model metadata 'artifact_relative_path' must be a relative path.");
        }

        var currentDir = new DirectoryInfo(Path.GetDirectoryName(Path.GetFullPath(metadataPath))!);
        while (currentDir is not null)
        {
            var candidate = Path.Combine(currentDir.FullName, artifactRelativePath);
            if (File.Exists(candidate))
            {
                return candidate;
            }

            currentDir = currentDir.Parent;
        }

        return Path.GetFullPath(artifactRelativePath);
    }

    private static string GetRequiredString(JsonElement root, string propertyName)
    {
        if (!root.TryGetProperty(propertyName, out var el) || el.ValueKind != JsonValueKind.String)
        {
            throw new HistoricalImportValidationException(
                $"Model metadata is missing required string property '{propertyName}'.");
        }

        var value = el.GetString()?.Trim();
        if (string.IsNullOrEmpty(value))
        {
            throw new HistoricalImportValidationException(
                $"Model metadata property '{propertyName}' cannot be empty.");
        }

        return value;
    }

    private static DateOnly GetRequiredDate(JsonElement root, string propertyName)
    {
        var raw = GetRequiredString(root, propertyName);
        if (!DateOnly.TryParseExact(raw, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ||
            date == DateOnly.MinValue)
        {
            throw new HistoricalImportValidationException(
                $"Model metadata property '{propertyName}' has invalid date '{raw}'. Expected yyyy-MM-dd.");
        }

        return date;
    }
}
