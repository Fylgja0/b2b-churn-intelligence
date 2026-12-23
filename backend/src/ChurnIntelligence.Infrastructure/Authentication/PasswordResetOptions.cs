namespace ChurnIntelligence.Infrastructure.Authentication;

public sealed class PasswordResetOptions
{
    public const string SectionName = "PasswordReset";
    public const string DefaultResetPath = "/reset-password";
    public const int DefaultTokenLifespanMinutes = 60;

    public string? FrontendBaseUrl { get; set; }

    public string ResetPath { get; set; } = DefaultResetPath;

    public int TokenLifespanMinutes { get; set; } = DefaultTokenLifespanMinutes;
}
