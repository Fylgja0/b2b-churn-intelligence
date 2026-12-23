namespace ChurnIntelligence.Infrastructure.Authentication;

public sealed class DataProtectionOptions
{
    public const string SectionName = "DataProtection";

    public bool PersistKeysToDatabase { get; set; } = true;

    public string? CertificateBase64 { get; set; }

    public string? CertificatePassword { get; set; }

    public string? PreviousCertificateBase64 { get; set; }

    public string? PreviousCertificatePassword { get; set; }
}
