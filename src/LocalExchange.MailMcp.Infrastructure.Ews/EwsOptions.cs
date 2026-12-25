using System.ComponentModel.DataAnnotations;

namespace LocalExchange.MailMcp.Infrastructure.Ews;

public enum EwsAuthMode
{
    Ntlm,
    Negotiate,
    Basic
}

public sealed class EwsOptions
{
    public const string SectionName = "Ews";

    [Required]
    public Uri Url { get; init; } = null!;

    public EwsAuthMode AuthMode { get; init; }

    [Required]
    public string DefaultDomain { get; init; } = string.Empty;

    [Required]
    [RegularExpression("^Exchange201(?:3_SP1|6)$")]
    public string ServerVersion { get; init; } = string.Empty;

    [Range(1, 300)]
    public int RequestTimeoutSeconds { get; init; }

    [Range(1, 600)]
    public int TotalTimeoutSeconds { get; init; }

    [Range(1, 60)]
    public int HandlerLifetimeMinutes { get; init; }

    [Range(1, 4096)]
    public int HandlerCacheCapacity { get; init; }

    [Range(0, 3)]
    public int MaxReadRetries { get; init; }

    [Range(1, 30000)]
    public int ReadRetryBaseDelayMilliseconds { get; init; }

    [Range(1, 600)]
    public int CircuitSamplingSeconds { get; init; }

    [Range(0.01, 1)]
    public double CircuitFailureRatio { get; init; }

    [Range(2, 10000)]
    public int CircuitMinimumThroughput { get; init; }

    [Range(1, 600)]
    public int CircuitBreakSeconds { get; init; }

    [Range(1024, 134217728)]
    public int MaxResponseBytes { get; init; }

    [Range(1, 1000)]
    public int FolderPageSize { get; init; }

    [Range(1, 1000)]
    public int MaxFolderPages { get; init; }

    [Range(1, 20)]
    public int DirectoryResultLimit { get; init; }

    public bool LogSoapBodies { get; init; }
}
