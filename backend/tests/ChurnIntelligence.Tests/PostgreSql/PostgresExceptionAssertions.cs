using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit;

namespace ChurnIntelligence.Tests.PostgreSql;

internal static class PostgresExceptionAssertions
{
    public static async Task<PostgresException> AssertConstraintViolationAsync(
        Func<Task> action,
        string expectedSqlState,
        string expectedConstraintName)
    {
        var dbEx = await Assert.ThrowsAsync<DbUpdateException>(action);

        PostgresException? pgEx = null;
        for (Exception? current = dbEx; current is not null; current = current.InnerException)
        {
            if (current is PostgresException found)
            {
                pgEx = found;
                break;
            }
        }

        Assert.NotNull(pgEx);
        Assert.Equal(expectedSqlState, pgEx.SqlState);
        Assert.Equal(expectedConstraintName, pgEx.ConstraintName);

        return pgEx;
    }
}
