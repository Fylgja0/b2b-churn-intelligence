namespace ChurnIntelligence.ModelGovernance;

internal sealed class ModelGovernanceCliException(string message) : Exception(message);

internal sealed record CliOptions(
    string Command,
    string Version,
    bool Confirm,
    bool ShowHelp);

internal static class CliArguments
{
    public const string PromoteCommand = "promote";

    public static CliOptions Parse(string[] args)
    {
        if (args.Length == 0)
        {
            throw new ModelGovernanceCliException(
                "Missing command. Expected 'promote --version <VERSION> --confirm'. Use --help for usage.");
        }

        if (args.Any(a => a is "-h" or "--help"))
        {
            return new CliOptions(string.Empty, string.Empty, Confirm: false, ShowHelp: true);
        }

        var command = args[0];
        if (!string.Equals(command, PromoteCommand, StringComparison.Ordinal))
        {
            throw new ModelGovernanceCliException(
                $"Unsupported command '{command}'. Only '{PromoteCommand}' is supported. Use --help for usage.");
        }

        string? version = null;
        var confirm = false;

        for (var i = 1; i < args.Length; i++)
        {
            var arg = args[i];
            switch (arg)
            {
                case "--version":
                    version = ReadNextValue(args, ref i, "--version");
                    break;

                case "--confirm":
                    confirm = true;
                    break;

                default:
                    throw new ModelGovernanceCliException(
                        $"Unknown or unsupported argument '{arg}'. Use --help to view supported options.");
            }
        }

        if (string.IsNullOrWhiteSpace(version))
        {
            throw new ModelGovernanceCliException(
                "Missing required argument: --version <VERSION>.");
        }

        return new CliOptions(
            Command: PromoteCommand,
            Version: version.Trim(),
            Confirm: confirm,
            ShowHelp: false);
    }

    private static string ReadNextValue(string[] args, ref int index, string optionName)
    {
        if (index + 1 >= args.Length || args[index + 1].StartsWith("--", StringComparison.Ordinal))
        {
            throw new ModelGovernanceCliException($"Option '{optionName}' requires a value.");
        }

        index++;
        return args[index];
    }

    public static string GetUsage() =>
        """
        ChurnIntelligence Model Governance Tool (Operational CLI)

        Usage:
          dotnet run --project backend/tools/ChurnIntelligence.ModelGovernance -- promote --version <VERSION> --confirm

        Commands:
          promote                    Atomically promote a validated model version to active in the global catalog.

        Options:
          --version <VERSION>        Required. Exact unique model version identifier to promote.
          --confirm                  Required to execute the promotion and modify database state.
          -h, --help                 Show this help message.

        Configuration:
          Provide ConnectionStrings:DefaultConnection via User Secrets or the
          ConnectionStrings__DefaultConnection environment variable.
        """;
}
