using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace ChurnIntelligence.Infrastructure.Persistence;

internal static class PersistenceHelpers
{
    public static bool IsPostgresConstraintViolation(
        DbUpdateException exception,
        string sqlState,
        params string[] constraintNames)
        => IsPostgresConstraintViolation(exception, [sqlState], constraintNames);

    public static bool IsPostgresConstraintViolation(
        DbUpdateException exception,
        IReadOnlyCollection<string> sqlStates,
        params string[] constraintNames)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is PostgresException pgException)
            {
                var matchesSqlState = sqlStates.Any(sqlState =>
                    string.Equals(pgException.SqlState, sqlState, StringComparison.Ordinal));

                if (!matchesSqlState)
                {
                    return false;
                }

                return constraintNames.Any(name =>
                    string.Equals(pgException.ConstraintName, name, StringComparison.OrdinalIgnoreCase));
            }
        }

        return false;
    }

    public static bool TryNormalizeJson(string? rawJson, out string? normalizedJson)
    {
        if (string.IsNullOrWhiteSpace(rawJson))
        {
            normalizedJson = null;
            return true;
        }

        var trimmed = rawJson.Trim();
        try
        {
            using var doc = JsonDocument.Parse(trimmed);
            normalizedJson = trimmed;
            return true;
        }
        catch (JsonException)
        {
            normalizedJson = null;
            return false;
        }
    }
}
