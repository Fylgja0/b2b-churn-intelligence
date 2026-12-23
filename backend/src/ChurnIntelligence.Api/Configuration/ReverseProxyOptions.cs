namespace ChurnIntelligence.Api.Configuration;

public sealed class ReverseProxyOptions
{
    public const string SectionName = "ReverseProxy";
    public const string DefaultTrustedBffClientIpHeader = "X-Churn-Client-Ip";
    public const string DefaultTrustedBffSecretHeader = "X-Churn-Bff-Secret";

    public bool Enabled { get; set; }

    public int ForwardLimit { get; set; } = 1;

    public string[] KnownProxies { get; set; } = [];

    public string[] KnownNetworks { get; set; } = [];

    public string TrustedBffClientIpHeader { get; set; } = DefaultTrustedBffClientIpHeader;

    public string TrustedBffSecretHeader { get; set; } = DefaultTrustedBffSecretHeader;

    public string? TrustedBffSharedSecret { get; set; }
}
