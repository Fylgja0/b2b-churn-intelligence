using ChurnIntelligence.E2EBootstrap;
using Xunit;

namespace ChurnIntelligence.Tests.E2EBootstrap;

public sealed class E2EBootstrapValidationTests
{
    [Theory]
    [InlineData("Host=postgres;Port=5432;Database=churn_intelligence_e2e;Username=churn_e2e;Password=secret")]
    [InlineData("Host=POSTGRES;Port=5432;Database=churn_intelligence_e2e;Username=churn_e2e;Password=secret")]
    [InlineData("Host=postgres;Database=churn_intelligence_e2e;Username=churn_e2e;Password=secret")]
    public void TryValidateE2EConnectionString_ShouldAllowExactPostgres5432(string connectionString)
    {
        var ok = E2EBootstrapEntryPoint.TryValidateE2EConnectionString(connectionString, out var reason);

        Assert.True(ok, reason);
        Assert.Equal(string.Empty, reason);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not-a-valid-connection-string")]
    [InlineData("Database=churn_intelligence_e2e;Username=churn_e2e;Password=super-secret-password")]
    [InlineData("Host=;Port=5432;Database=db;Username=u;Password=super-secret-password")]
    [InlineData("Host=localhost;Port=5432;Database=db;Username=u;Password=super-secret-password")]
    [InlineData("Host=host.docker.internal;Port=5432;Database=db;Username=u;Password=super-secret-password")]
    [InlineData("Host=127.0.0.1;Port=5432;Database=db;Username=u;Password=super-secret-password")]
    [InlineData("Host=10.0.0.5;Port=5432;Database=db;Username=u;Password=super-secret-password")]
    [InlineData("Host=::1;Port=5432;Database=db;Username=u;Password=super-secret-password")]
    [InlineData("Host=ep-cool-123.neon.tech;Port=5432;Database=db;Username=u;Password=super-secret-password")]
    [InlineData("Host=db.mycompany.internal;Port=5432;Database=db;Username=u;Password=super-secret-password")]
    [InlineData("Host=postgres.mycompany.com;Port=5432;Database=db;Username=u;Password=super-secret-password")]
    [InlineData("Host=postgres,otherhost;Port=5432;Database=db;Username=u;Password=super-secret-password")]
    [InlineData("Host=postgres;Port=5433;Database=db;Username=u;Password=super-secret-password")]
    public void TryValidateE2EConnectionString_ShouldRejectDisallowedTargets_WithoutLeakingPasswords(
        string? connectionString)
    {
        var ok = E2EBootstrapEntryPoint.TryValidateE2EConnectionString(connectionString, out var reason);

        Assert.False(ok);
        Assert.NotEmpty(reason);
        Assert.DoesNotContain("super-secret-password", reason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("false", false)]
    [InlineData("1", false)]
    [InlineData("true", true)]
    [InlineData("TRUE", true)]
    public void IsBootstrapAllowed_ShouldRequireExplicitTrueFlag(string? flag, bool expected)
    {
        Assert.Equal(expected, E2EBootstrapEntryPoint.IsBootstrapAllowed(flag));
    }

    [Fact]
    public async Task ExecuteBootstrapPrechecksAsync_ShouldAbortWhenFlagMissingOrTargetDisallowed()
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var invoked = false;

        var exitNoFlag = await E2EBootstrapEntryPoint.ExecuteBootstrapPrechecksAsync(
            allowedFlag: null,
            connectionString: "Host=postgres;Port=5432;Database=e2e;Username=u;Password=p",
            metadataPathEnv: null,
            artifactPathEnv: null,
            stdout,
            stderr,
            (_, _, _) =>
            {
                invoked = true;
                return Task.FromResult(0);
            });

        Assert.Equal(1, exitNoFlag);
        Assert.False(invoked);
        Assert.Contains("CHURN_E2E_BOOTSTRAP_ALLOWED=true", stderr.ToString(), StringComparison.Ordinal);

        stderr.GetStringBuilder().Clear();

        var exitBadHost = await E2EBootstrapEntryPoint.ExecuteBootstrapPrechecksAsync(
            allowedFlag: "true",
            connectionString: "Host=db.external.example;Port=5432;Database=e2e;Username=u;Password=secret-pw",
            metadataPathEnv: null,
            artifactPathEnv: null,
            stdout,
            stderr,
            (_, _, _) =>
            {
                invoked = true;
                return Task.FromResult(0);
            });

        Assert.Equal(1, exitBadHost);
        Assert.False(invoked);
        Assert.DoesNotContain("secret-pw", stderr.ToString(), StringComparison.Ordinal);
    }
}
