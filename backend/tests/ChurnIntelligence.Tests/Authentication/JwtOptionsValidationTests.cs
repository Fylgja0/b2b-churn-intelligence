using System.Security.Cryptography;
using ChurnIntelligence.Infrastructure.Authentication;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Xunit;

namespace ChurnIntelligence.Tests.Authentication;

public sealed class JwtOptionsValidationTests
{
    [Fact]
    public void Validator_ShouldSucceed_WhenOptionsAreValid()
    {
        var validator = new JwtOptionsValidator();
        var options = new JwtOptions
        {
            Issuer = "https://auth.churn-intelligence.test",
            Audience = "churn-intelligence-api",
            SigningKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
            AccessTokenMinutes = 15
        };

        var result = validator.Validate(Options.DefaultName, options);

        Assert.True(result.Succeeded);
    }

    [Theory]
    [InlineData("", "aud", "valid", 15)]
    [InlineData("iss", "", "valid", 15)]
    [InlineData("iss", "aud", "", 15)]
    [InlineData("iss", "aud", "not-base64!!!", 15)]
    [InlineData("iss", "aud", "short", 15)]
    [InlineData("iss", "aud", "valid", 0)]
    public void Validator_ShouldFail_WhenOptionsAreMissingOrInvalid(
        string issuer,
        string audience,
        string keyMode,
        int minutes)
    {
        var signingKey = keyMode switch
        {
            "valid" => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
            "short" => Convert.ToBase64String(RandomNumberGenerator.GetBytes(16)),
            _ => keyMode
        };

        var validator = new JwtOptionsValidator();
        var options = new JwtOptions
        {
            Issuer = issuer,
            Audience = audience,
            SigningKey = signingKey,
            AccessTokenMinutes = minutes
        };

        var result = validator.Validate(Options.DefaultName, options);

        Assert.True(result.Failed);
    }

    [Fact]
    public void ApplicationStartup_ShouldFail_WhenJwtConfigurationIsMissing()
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting(
                "ConnectionStrings:DefaultConnection",
                "Host=localhost;Database=test;Username=test;Password=test");
            builder.UseSetting("Jwt:Issuer", "");
            builder.UseSetting("Jwt:Audience", "");
            builder.UseSetting("Jwt:SigningKey", "");
        });

        Assert.Throws<OptionsValidationException>(() => factory.CreateClient());
    }
}
