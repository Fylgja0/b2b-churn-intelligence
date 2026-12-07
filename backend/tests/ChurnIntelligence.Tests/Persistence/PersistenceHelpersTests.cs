using ChurnIntelligence.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit;

namespace ChurnIntelligence.Tests.Persistence;

public sealed class PersistenceHelpersTests
{
    private static readonly string[] DeleteSqlStates =
    [
        PostgresErrorCodes.ForeignKeyViolation,
        PostgresErrorCodes.RestrictViolation
    ];

    private static DbUpdateException CreateDbUpdateException(string sqlState, string constraintName)
    {
        var pgException = new PostgresException(
            messageText: "Simulated constraint violation",
            severity: "ERROR",
            invariantSeverity: "ERROR",
            sqlState: sqlState,
            constraintName: constraintName);

        return new DbUpdateException("Update failed.", pgException);
    }

    [Theory]
    [InlineData(PostgresErrorCodes.ForeignKeyViolation)]
    [InlineData(PostgresErrorCodes.RestrictViolation)]
    public void MultiSqlStateOverload_ShouldMatch_23503And23001(string sqlState)
    {
        var ex = CreateDbUpdateException(sqlState, "fk_subscriptions_account");

        var matched = PersistenceHelpers.IsPostgresConstraintViolation(
            ex,
            DeleteSqlStates,
            "fk_subscriptions_account");

        Assert.True(matched);
    }

    [Fact]
    public void MultiSqlStateOverload_ShouldReturnFalse_ForUnsupportedSqlState()
    {
        var ex = CreateDbUpdateException(PostgresErrorCodes.UniqueViolation, "fk_subscriptions_account");

        var matched = PersistenceHelpers.IsPostgresConstraintViolation(
            ex,
            DeleteSqlStates,
            "fk_subscriptions_account");

        Assert.False(matched);
    }

    [Fact]
    public void MultiSqlStateOverload_ShouldReturnFalse_ForWrongConstraintName()
    {
        var ex = CreateDbUpdateException(PostgresErrorCodes.RestrictViolation, "fk_other_table");

        var matched = PersistenceHelpers.IsPostgresConstraintViolation(
            ex,
            DeleteSqlStates,
            "fk_subscriptions_account");

        Assert.False(matched);
    }

    [Fact]
    public void SingleSqlStateOverload_ShouldPreserveExistingBehavior()
    {
        var matchingEx = CreateDbUpdateException(PostgresErrorCodes.UniqueViolation, "uq_accounts_tenant_external");
        var nonMatchingEx = CreateDbUpdateException(PostgresErrorCodes.RestrictViolation, "uq_accounts_tenant_external");

        Assert.True(PersistenceHelpers.IsPostgresConstraintViolation(
            matchingEx,
            PostgresErrorCodes.UniqueViolation,
            "uq_accounts_tenant_external"));

        Assert.False(PersistenceHelpers.IsPostgresConstraintViolation(
            nonMatchingEx,
            PostgresErrorCodes.UniqueViolation,
            "uq_accounts_tenant_external"));
    }
}
