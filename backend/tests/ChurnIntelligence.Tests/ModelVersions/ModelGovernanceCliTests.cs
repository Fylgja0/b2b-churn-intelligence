using ChurnIntelligence.Application.Abstractions.ModelVersions;
using ChurnIntelligence.Domain.Modeling;
using ChurnIntelligence.ModelGovernance;
using Xunit;

namespace ChurnIntelligence.Tests.ModelVersions;

public sealed class ModelGovernanceCliTests
{
    [Fact]
    public void Parse_ShouldSucceed_ForValidPromoteCommandWithConfirm()
    {
        var options = CliArguments.Parse(["promote", "--version", "1.0.1", "--confirm"]);

        Assert.Equal("promote", options.Command);
        Assert.Equal("1.0.1", options.Version);
        Assert.True(options.Confirm);
        Assert.False(options.ShowHelp);
    }

    [Fact]
    public void Parse_ShouldReturnShowHelp_ForHelpFlag()
    {
        var options = CliArguments.Parse(["--help"]);
        Assert.True(options.ShowHelp);
    }

    public static TheoryData<string[]> InvalidArgsCases => new()
    {
        Array.Empty<string>(),
        new[] { "activate", "--version", "1.0.1", "--confirm" },
        new[] { "promote", "--confirm" },
        new[] { "promote", "--version" },
        new[] { "promote", "--version", "1.0.1", "--unknown" }
    };

    [Theory]
    [MemberData(nameof(InvalidArgsCases))]
    public void Parse_ShouldThrow_ForInvalidArguments(string[] args)
    {
        Assert.Throws<ModelGovernanceCliException>(() => CliArguments.Parse(args));
    }

    [Fact]
    public async Task ExecuteAsync_ShouldAbortWithoutCallingPromotion_WhenConfirmIsMissing()
    {
        var called = false;
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        var exitCode = await ModelGovernanceEntryPoint.ExecuteAsync(
            ["promote", "--version", "1.0.1"],
            (_, _) =>
            {
                called = true;
                return Task.FromResult(new ModelVersionPromotionResult(ModelVersionPromotionStatus.Promoted, "1.0.1"));
            },
            stdout,
            stderr);

        Assert.Equal(1, exitCode);
        Assert.False(called);
        Assert.Contains("--confirm", stderr.ToString());
        Assert.Contains("No database changes were made", stderr.ToString());
    }

    [Fact]
    public async Task ExecuteAsync_ShouldPrintPreviousAndNewVersions_WhenPromoted()
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        var exitCode = await ModelGovernanceEntryPoint.ExecuteAsync(
            ["promote", "--version", "1.0.1", "--confirm"],
            (version, _) => Task.FromResult(new ModelVersionPromotionResult(
                ModelVersionPromotionStatus.Promoted,
                TargetVersion: version,
                PreviousActiveVersion: "1.0.0",
                TargetValidationStatus: ModelValidationStatuses.Validated)),
            stdout,
            stderr);

        Assert.Equal(0, exitCode);
        var output = stdout.ToString();
        Assert.Contains("Previous Active Version  : 1.0.0", output);
        Assert.Contains("New Active Version       : 1.0.1", output);
        Assert.Empty(stderr.ToString());
    }

    [Fact]
    public async Task ExecuteAsync_ShouldReturnZero_ForAlreadyActive()
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        var exitCode = await ModelGovernanceEntryPoint.ExecuteAsync(
            ["promote", "--version", "1.0.1", "--confirm"],
            (version, _) => Task.FromResult(new ModelVersionPromotionResult(
                ModelVersionPromotionStatus.AlreadyActive,
                TargetVersion: version,
                PreviousActiveVersion: version,
                TargetValidationStatus: ModelValidationStatuses.Validated)),
            stdout,
            stderr);

        Assert.Equal(0, exitCode);
        Assert.Contains("ALREADY ACTIVE", stdout.ToString());
        Assert.Empty(stderr.ToString());
    }

    [Theory]
    [InlineData(ModelVersionPromotionStatus.NotFound)]
    [InlineData(ModelVersionPromotionStatus.NotEligible)]
    public async Task ExecuteAsync_ShouldReturnNonZero_ForNotFoundOrNotEligible(ModelVersionPromotionStatus status)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        var exitCode = await ModelGovernanceEntryPoint.ExecuteAsync(
            ["promote", "--version", "1.0.1", "--confirm"],
            (version, _) => Task.FromResult(new ModelVersionPromotionResult(
                status,
                TargetVersion: version,
                TargetValidationStatus: "prototype_historical_demo_candidate",
                Message: "Detailed reason")),
            stdout,
            stderr);

        Assert.Equal(1, exitCode);
        Assert.Contains("Detailed reason", stderr.ToString());
    }

    [Fact]
    public async Task ExecuteAsync_ShouldNotLeakUnexpectedExceptionDetailsOrConnectionStrings()
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        var exitCode = await ModelGovernanceEntryPoint.ExecuteAsync(
            ["promote", "--version", "1.0.1", "--confirm"],
            (_, _) => throw new InvalidOperationException("Host=secret-host;Password=super-secret-password"),
            stdout,
            stderr);

        Assert.Equal(2, exitCode);
        var err = stderr.ToString();
        Assert.Contains("Promotion failed (InvalidOperationException)", err);
        Assert.DoesNotContain("super-secret-password", err);
        Assert.DoesNotContain("secret-host", err);
    }
}
