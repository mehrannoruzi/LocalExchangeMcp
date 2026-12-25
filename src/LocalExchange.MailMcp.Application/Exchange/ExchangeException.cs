namespace LocalExchange.MailMcp.Application.Exchange;

public enum ExchangeFailure
{
    AuthExpired,
    AccessDenied,
    NotFound,
    Conflict,
    Throttled,
    QuotaExceeded,
    Validation,
    Unavailable,
    Unexpected,
    InsufficientScope,
    SendPolicy,
    ConfirmationExpired,
    AlreadyDone,
    PreviewChanged,
    NotOrganizer,
    RateLimited
}

public sealed class ExchangeException(
    ExchangeFailure failure,
    string? serverCode = null,
    TimeSpan? retryAfter = null,
    bool isTransient = false) : Exception($"Exchange request failed ({failure}).")
{
    public ExchangeFailure Failure { get; } = failure;
    public string? ServerCode { get; } = serverCode;
    public TimeSpan? RetryAfter { get; } = retryAfter;
    public bool IsTransient { get; } = isTransient;
}
