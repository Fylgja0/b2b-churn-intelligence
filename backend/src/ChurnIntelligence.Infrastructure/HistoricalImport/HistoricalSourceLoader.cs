using System.Globalization;
using ChurnIntelligence.Application.Abstractions.HistoricalImport;
using ChurnIntelligence.Domain.Subscriptions;

namespace ChurnIntelligence.Infrastructure.HistoricalImport;

public sealed record ParsedAccountRow(
    string ExternalAccountId,
    string Segment,
    string AcquisitionChannel,
    string? Region,
    DateOnly AccountCreatedDate);

public sealed record ParsedSubscriptionRow(
    string ExternalSubscriptionId,
    string ExternalAccountId,
    string PlanName,
    string Status,
    decimal MrrAmount,
    int? Seats,
    DateOnly SubscriptionStartDate,
    DateOnly? SubscriptionEndDate);

public sealed record LoadedHistoricalSources(
    int TotalPlanRows,
    int TotalAccountRows,
    int TotalSubscriptionRows,
    IReadOnlyList<ParsedAccountRow> Accounts,
    IReadOnlyList<ParsedSubscriptionRow> Subscriptions,
    IReadOnlyList<SkippedRecordInfo> SkippedRecords);

public static class HistoricalSourceLoader
{
    private const decimal MaxMrrAmount = 9_999_999_999.99m;

    private static readonly string[] RequiredPlanHeaders = ["plan_id", "plan_name"];
    private static readonly string[] RequiredAccountHeaders = ["account_id", "created_at", "region", "segment", "acquisition_channel"];
    private static readonly string[] RequiredSubscriptionHeaders = ["subscription_id", "account_id", "plan_id", "started_at", "ended_at", "status", "seats", "mrr"];

    public static async Task<LoadedHistoricalSources> LoadAsync(
        string sourceDirectory,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sourceDirectory) || !Directory.Exists(sourceDirectory))
        {
            throw new HistoricalImportValidationException($"Source directory does not exist: '{sourceDirectory}'.");
        }

        var plansTable = await Rfc4180CsvReader.ReadFileAsync(Path.Combine(sourceDirectory, "plans.csv"), cancellationToken);
        var accountsTable = await Rfc4180CsvReader.ReadFileAsync(Path.Combine(sourceDirectory, "accounts.csv"), cancellationToken);
        var subscriptionsTable = await Rfc4180CsvReader.ReadFileAsync(Path.Combine(sourceDirectory, "subscriptions.csv"), cancellationToken);

        return LoadFromTables(plansTable, accountsTable, subscriptionsTable);
    }

    public static async Task<LoadedHistoricalSources> LoadFromStreamsAsync(
        Stream plansStream,
        Stream accountsStream,
        Stream subscriptionsStream,
        int? maxRowsPerFile = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plansStream);
        ArgumentNullException.ThrowIfNull(accountsStream);
        ArgumentNullException.ThrowIfNull(subscriptionsStream);

        var plansTable = await Rfc4180CsvReader.ReadStreamAsync(
            plansStream,
            "plans.csv",
            maxRowsPerFile,
            cancellationToken);
        var accountsTable = await Rfc4180CsvReader.ReadStreamAsync(
            accountsStream,
            "accounts.csv",
            maxRowsPerFile,
            cancellationToken);
        var subscriptionsTable = await Rfc4180CsvReader.ReadStreamAsync(
            subscriptionsStream,
            "subscriptions.csv",
            maxRowsPerFile,
            cancellationToken);

        return LoadFromTables(plansTable, accountsTable, subscriptionsTable);
    }

    private static LoadedHistoricalSources LoadFromTables(
        CsvTable plansTable,
        CsvTable accountsTable,
        CsvTable subscriptionsTable)
    {
        EnsureHeaders(plansTable, "plans.csv", RequiredPlanHeaders);
        EnsureHeaders(accountsTable, "accounts.csv", RequiredAccountHeaders);
        EnsureHeaders(subscriptionsTable, "subscriptions.csv", RequiredSubscriptionHeaders);

        var plans = ParsePlans(plansTable);
        var skipped = new List<SkippedRecordInfo>();
        var (accounts, skippedAccountIds) = ParseAccounts(accountsTable, skipped);
        var validAccountIds = accounts.Select(a => a.ExternalAccountId).ToHashSet(StringComparer.Ordinal);
        var subscriptions = ParseSubscriptions(subscriptionsTable, plans, validAccountIds, skippedAccountIds, skipped);

        return new LoadedHistoricalSources(
            plansTable.Rows.Count,
            accountsTable.Rows.Count,
            subscriptionsTable.Rows.Count,
            accounts,
            subscriptions,
            skipped);
    }

    private static void EnsureHeaders(CsvTable table, string fileName, IReadOnlyList<string> required)
    {
        var headerSet = table.Headers.ToHashSet(StringComparer.Ordinal);
        var missing = required.Where(h => !headerSet.Contains(h)).ToList();
        if (missing.Count > 0)
        {
            throw new HistoricalImportValidationException(
                $"CSV file '{fileName}' is missing required header(s): {string.Join(", ", missing)}.");
        }
    }

    private static Dictionary<string, string> ParsePlans(CsvTable table)
    {
        var plans = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < table.Rows.Count; i++)
        {
            var row = table.Rows[i];
            var rowNum = i + 2;

            var planId = row["plan_id"].Trim();
            var planName = row["plan_name"].Trim();

            if (string.IsNullOrEmpty(planId))
            {
                throw new HistoricalImportValidationException($"plans.csv row {rowNum}: plan_id is required.");
            }

            if (string.IsNullOrEmpty(planName))
            {
                throw new HistoricalImportValidationException($"plans.csv row {rowNum}: plan_name is required.");
            }

            if (!plans.TryAdd(planId, planName))
            {
                throw new HistoricalImportValidationException($"plans.csv row {rowNum}: duplicate plan_id '{planId}'.");
            }
        }

        return plans;
    }

    private static (List<ParsedAccountRow> Accounts, HashSet<string> SkippedAccountIds) ParseAccounts(
        CsvTable table,
        List<SkippedRecordInfo> skipped)
    {
        var accounts = new List<ParsedAccountRow>(table.Rows.Count);
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        var skippedIds = new HashSet<string>(StringComparer.Ordinal);

        for (var i = 0; i < table.Rows.Count; i++)
        {
            var row = table.Rows[i];
            var rowNum = i + 2;

            var accountId = row["account_id"].Trim();
            if (string.IsNullOrEmpty(accountId))
            {
                throw new HistoricalImportValidationException($"accounts.csv row {rowNum}: account_id is required.");
            }

            if (!seenIds.Add(accountId))
            {
                throw new HistoricalImportValidationException(
                    $"accounts.csv row {rowNum}: duplicate account_id '{accountId}'.");
            }

            var segment = row["segment"].Trim();
            if (string.IsNullOrEmpty(segment))
            {
                throw new HistoricalImportValidationException(
                    $"accounts.csv row {rowNum} ({accountId}): segment is required.");
            }

            var channel = row["acquisition_channel"].Trim();
            if (string.IsNullOrEmpty(channel))
            {
                throw new HistoricalImportValidationException(
                    $"accounts.csv row {rowNum} ({accountId}): acquisition_channel is required.");
            }

            var rawCreatedAt = row["created_at"].Trim();
            if (string.IsNullOrEmpty(rawCreatedAt))
            {
                skippedIds.Add(accountId);
                skipped.Add(new SkippedRecordInfo(
                    "Account",
                    accountId,
                    "Missing required created_at date in accounts.csv."));
                continue;
            }

            if (!TryParseIsoDate(rawCreatedAt, out var createdDate))
            {
                throw new HistoricalImportValidationException(
                    $"accounts.csv row {rowNum} ({accountId}): invalid created_at date '{rawCreatedAt}'. Expected yyyy-MM-dd.");
            }

            var rawRegion = row["region"].Trim();
            var region = string.IsNullOrEmpty(rawRegion) ? null : rawRegion;

            accounts.Add(new ParsedAccountRow(
                accountId,
                segment,
                channel,
                region,
                createdDate));
        }

        return (accounts, skippedIds);
    }

    private static List<ParsedSubscriptionRow> ParseSubscriptions(
        CsvTable table,
        Dictionary<string, string> plans,
        HashSet<string> validAccountIds,
        HashSet<string> skippedAccountIds,
        List<SkippedRecordInfo> skipped)
    {
        var subscriptions = new List<ParsedSubscriptionRow>(table.Rows.Count);
        var seenIds = new HashSet<string>(StringComparer.Ordinal);

        for (var i = 0; i < table.Rows.Count; i++)
        {
            var row = table.Rows[i];
            var rowNum = i + 2;

            var subscriptionId = row["subscription_id"].Trim();
            if (string.IsNullOrEmpty(subscriptionId))
            {
                throw new HistoricalImportValidationException(
                    $"subscriptions.csv row {rowNum}: subscription_id is required.");
            }

            if (!seenIds.Add(subscriptionId))
            {
                throw new HistoricalImportValidationException(
                    $"subscriptions.csv row {rowNum}: duplicate subscription_id '{subscriptionId}'.");
            }

            var accountId = row["account_id"].Trim();
            if (string.IsNullOrEmpty(accountId))
            {
                throw new HistoricalImportValidationException(
                    $"subscriptions.csv row {rowNum} ({subscriptionId}): account_id is required.");
            }

            var accountExists = validAccountIds.Contains(accountId) || skippedAccountIds.Contains(accountId);
            if (!accountExists)
            {
                throw new HistoricalImportValidationException(
                    $"subscriptions.csv row {rowNum} ({subscriptionId}): unknown account_id '{accountId}'.");
            }

            var planId = row["plan_id"].Trim();
            if (string.IsNullOrEmpty(planId) || !plans.TryGetValue(planId, out var planName))
            {
                throw new HistoricalImportValidationException(
                    $"subscriptions.csv row {rowNum} ({subscriptionId}): unknown plan_id '{planId}'.");
            }

            var status = row["status"].Trim();
            if (!SubscriptionStatuses.Allowed.Contains(status))
            {
                throw new HistoricalImportValidationException(
                    $"subscriptions.csv row {rowNum} ({subscriptionId}): invalid status '{status}'.");
            }

            var rawMrr = row["mrr"].Trim();
            if (!decimal.TryParse(
                    rawMrr,
                    NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture,
                    out var mrr) ||
                mrr < 0m ||
                mrr > MaxMrrAmount ||
                decimal.Round(mrr, 2, MidpointRounding.AwayFromZero) != mrr)
            {
                throw new HistoricalImportValidationException(
                    $"subscriptions.csv row {rowNum} ({subscriptionId}): invalid mrr '{rawMrr}'. Must be between 0 and {MaxMrrAmount} with at most 2 decimal places.");
            }

            int? seats = null;
            var rawSeats = row["seats"].Trim();
            if (!string.IsNullOrEmpty(rawSeats))
            {
                if (!int.TryParse(rawSeats, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedSeats) ||
                    parsedSeats <= 0)
                {
                    throw new HistoricalImportValidationException(
                        $"subscriptions.csv row {rowNum} ({subscriptionId}): invalid seats '{rawSeats}'. Must be a positive integer.");
                }

                seats = parsedSeats;
            }

            var rawEndedAt = row["ended_at"].Trim();
            DateOnly? endDate = null;
            if (!string.IsNullOrEmpty(rawEndedAt))
            {
                if (!TryParseIsoDate(rawEndedAt, out var parsedEndDate))
                {
                    throw new HistoricalImportValidationException(
                        $"subscriptions.csv row {rowNum} ({subscriptionId}): invalid ended_at date '{rawEndedAt}'. Expected yyyy-MM-dd.");
                }

                endDate = parsedEndDate;
            }

            var rawStartedAt = row["started_at"].Trim();
            var accountWasSkipped = skippedAccountIds.Contains(accountId);

            if (string.IsNullOrEmpty(rawStartedAt))
            {
                var reason = accountWasSkipped
                    ? $"Missing required started_at date and references skipped account '{accountId}'."
                    : "Missing required started_at date in subscriptions.csv.";
                skipped.Add(new SkippedRecordInfo("Subscription", subscriptionId, reason));
                continue;
            }

            if (!TryParseIsoDate(rawStartedAt, out var startDate))
            {
                throw new HistoricalImportValidationException(
                    $"subscriptions.csv row {rowNum} ({subscriptionId}): invalid started_at date '{rawStartedAt}'. Expected yyyy-MM-dd.");
            }

            if (endDate.HasValue && endDate.Value < startDate)
            {
                throw new HistoricalImportValidationException(
                    $"subscriptions.csv row {rowNum} ({subscriptionId}): ended_at ({endDate.Value:yyyy-MM-dd}) cannot precede started_at ({startDate:yyyy-MM-dd}).");
            }

            if (accountWasSkipped)
            {
                skipped.Add(new SkippedRecordInfo(
                    "Subscription",
                    subscriptionId,
                    $"References account '{accountId}' which was skipped due to missing created_at date."));
                continue;
            }

            subscriptions.Add(new ParsedSubscriptionRow(
                subscriptionId,
                accountId,
                planName,
                status,
                mrr,
                seats,
                startDate,
                endDate));
        }

        return subscriptions;
    }

    private static bool TryParseIsoDate(string value, out DateOnly date) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date) &&
        date != DateOnly.MinValue;
}
