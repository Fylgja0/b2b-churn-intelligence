namespace ChurnIntelligence.Infrastructure.Email;

public sealed class EmailOptions
{
    public const string SectionName = "Email";
    public const string DefaultResendBaseAddress = "https://api.resend.com/";
    public const string DefaultFromName = "B2B Churn Intelligence";

    public bool Enabled { get; set; }

    public string? ResendApiKey { get; set; }

    public string ResendBaseAddress { get; set; } = DefaultResendBaseAddress;

    public string? FromAddress { get; set; }

    public string FromName { get; set; } = DefaultFromName;

    public int TimeoutSeconds { get; set; } = 15;
}
