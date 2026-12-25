using System.Globalization;
using System.Xml.Linq;
using LocalExchange.MailMcp.Application.Exchange;

namespace LocalExchange.MailMcp.Infrastructure.Ews;

internal static class EwsErrorMapper
{
    public static ExchangeException FromResponse(string? code, XElement details)
    {
        return code switch
        {
            "ErrorAccessDenied" or "ErrorSendAsDenied" => new(ExchangeFailure.AccessDenied, code),
            "ErrorItemNotFound" or "ErrorFolderNotFound" or "ErrorInvalidIdMalformed"
                or "ErrorInvalidIdNotAnItemAttachmentId" => new(ExchangeFailure.NotFound, code),
            "ErrorIrresolvableConflict" or "ErrorStaleObject" => new(ExchangeFailure.Conflict, code),
            "ErrorServerBusy" => new(ExchangeFailure.Throttled, code, RetryAfter(details), isTransient: true),
            "ErrorQuotaExceeded" => new(ExchangeFailure.QuotaExceeded, code),
            "ErrorInvalidRecipients" or "ErrorInvalidPropertyRequest"
                or "ErrorInvalidServerVersion" or "ErrorIncorrectSchemaVersion" or "ErrorInvalidRequest"
                or "ErrorInvalidOperation" or "ErrorNotSupported" => new(ExchangeFailure.Validation, code),
            _ => new(ExchangeFailure.Unexpected)
        };
    }

    private static TimeSpan? RetryAfter(XElement details)
    {
        var values = details.Descendants(EwsXml.Types + "Value")
            .Concat(details.Descendants(EwsXml.Errors + "Value"))
            .Concat(details.Descendants(EwsXml.Messages + "Value"));
        var raw = values.FirstOrDefault(value => (string?)value.Attribute("Name") == "BackOffMilliseconds")?.Value;
        return int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var milliseconds)
            ? TimeSpan.FromMilliseconds(milliseconds)
            : null;
    }
}
