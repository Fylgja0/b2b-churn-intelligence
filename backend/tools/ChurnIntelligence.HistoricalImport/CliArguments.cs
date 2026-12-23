using ChurnIntelligence.Application.Abstractions.HistoricalImport;

namespace ChurnIntelligence.HistoricalImport;

internal sealed record CliOptions(
    Guid TenantId,
    string SourceDirectory,
    string ModelMetadataPath,
    string? ArtifactPathOverride,
    bool Apply,
    bool ModelOnly,
    bool ShowHelp);

internal static class CliArguments
{
    public const string DefaultRelativeSourceDir = "ml/data/processed/tables";
    public const string DefaultRelativeMetadataPath = "ml/reports/modeling/final_model/model_metadata.json";

    public static CliOptions Parse(string[] args, string? baseSearchDirectory = null)
    {
        Guid? tenantId = null;
        string? sourceDir = null;
        string? modelMetadata = null;
        string? artifactPath = null;
        var apply = false;
        var modelOnly = false;

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            switch (arg)
            {
                case "--help":
                case "-h":
                    return new CliOptions(Guid.Empty, string.Empty, string.Empty, null, false, false, ShowHelp: true);

                case "--apply":
                    apply = true;
                    break;

                case "--model-only":
                    modelOnly = true;
                    break;

                case "--tenant-id":
                    var rawTenantId = ReadNextValue(args, ref i, "--tenant-id");
                    if (!Guid.TryParse(rawTenantId, out var parsedTenantId) || parsedTenantId == Guid.Empty)
                    {
                        throw new HistoricalImportValidationException(
                            $"Invalid --tenant-id value '{rawTenantId}'. Expected a non-empty GUID.");
                    }

                    tenantId = parsedTenantId;
                    break;

                case "--source-dir":
                    sourceDir = ReadNextValue(args, ref i, "--source-dir");
                    break;

                case "--model-metadata":
                    modelMetadata = ReadNextValue(args, ref i, "--model-metadata");
                    break;

                case "--artifact-path":
                    artifactPath = ReadNextValue(args, ref i, "--artifact-path");
                    break;

                default:
                    throw new HistoricalImportValidationException(
                        $"Unknown or unsupported argument '{arg}'. Use --help to view supported options.");
            }
        }

        if (modelOnly)
        {
            if (tenantId is not null)
            {
                throw new HistoricalImportValidationException(
                    "Option '--model-only' cannot be combined with '--tenant-id'.");
            }

            if (!string.IsNullOrWhiteSpace(sourceDir))
            {
                throw new HistoricalImportValidationException(
                    "Option '--model-only' cannot be combined with '--source-dir'.");
            }
        }
        else if (tenantId is null)
        {
            throw new HistoricalImportValidationException("Missing required argument: --tenant-id <GUID>.");
        }

        var repoRoot = FindRepositoryRoot(baseSearchDirectory ?? Directory.GetCurrentDirectory());

        var resolvedSourceDir = modelOnly
            ? string.Empty
            : string.IsNullOrWhiteSpace(sourceDir)
                ? Path.Combine(repoRoot, DefaultRelativeSourceDir)
                : Path.GetFullPath(sourceDir);

        var resolvedMetadataPath = string.IsNullOrWhiteSpace(modelMetadata)
            ? Path.Combine(repoRoot, DefaultRelativeMetadataPath)
            : Path.GetFullPath(modelMetadata);

        var resolvedArtifactOverride = string.IsNullOrWhiteSpace(artifactPath)
            ? null
            : Path.GetFullPath(artifactPath);

        return new CliOptions(
            tenantId ?? Guid.Empty,
            resolvedSourceDir,
            resolvedMetadataPath,
            resolvedArtifactOverride,
            apply,
            modelOnly,
            ShowHelp: false);
    }

    private static string ReadNextValue(string[] args, ref int index, string optionName)
    {
        if (index + 1 >= args.Length || args[index + 1].StartsWith("--", StringComparison.Ordinal))
        {
            throw new HistoricalImportValidationException($"Option '{optionName}' requires a value.");
        }

        index++;
        return args[index];
    }

    internal static string FindRepositoryRoot(string startDirectory)
    {
        var current = new DirectoryInfo(Path.GetFullPath(startDirectory));
        while (current is not null)
        {
            if (Directory.Exists(Path.Combine(current.FullName, "ml")) &&
                Directory.Exists(Path.Combine(current.FullName, "backend")))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        return Path.GetFullPath(startDirectory);
    }

    public static string GetUsage() =>
        """
        ChurnIntelligence Historical Data Import Tool (Maintenance CLI)

        Usage:
          dotnet run --project backend/tools/ChurnIntelligence.HistoricalImport -- --tenant-id <GUID> [options]
          dotnet run --project backend/tools/ChurnIntelligence.HistoricalImport -- --model-only [options]

        Options:
          --tenant-id <GUID>         Required unless --model-only is set. Target active tenant GUID.
          --model-only               Optional. Register only the inactive prototype model version (no tenant, no CSV import).
          --source-dir <PATH>        Optional. Directory containing accounts.csv, subscriptions.csv, plans.csv.
                                     Default: ml/data/processed/tables
          --model-metadata <PATH>    Optional. Path to model_metadata.json.
                                     Default: ml/reports/modeling/final_model/model_metadata.json
          --artifact-path <PATH>     Optional. Override path for the model .joblib artifact file.
          --apply                    Optional. Persist changes to the database. Without --apply, runs in dry-run mode.
          -h, --help                 Show this help message.

        Configuration:
          Provide ConnectionStrings:DefaultConnection via User Secrets or the
          ConnectionStrings__DefaultConnection environment variable.
        """;
}
