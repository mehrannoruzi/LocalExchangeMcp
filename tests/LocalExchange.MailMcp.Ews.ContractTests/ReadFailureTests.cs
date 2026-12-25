using System.Diagnostics;
using System.Net;
using System.Text;
using System.Xml.Linq;
using LocalExchange.MailMcp.Application.Exchange;
using Xunit;
using static LocalExchange.MailMcp.Ews.ContractTests.ReadGatewayTests;
using static LocalExchange.MailMcp.Infrastructure.Ews.EwsXml;

namespace LocalExchange.MailMcp.Ews.ContractTests;

public sealed class ReadFailureTests
{
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("ErrorAccessDenied", ExchangeFailure.AccessDenied)]
    [InlineData("ErrorSendAsDenied", ExchangeFailure.AccessDenied)]
    [InlineData("ErrorItemNotFound", ExchangeFailure.NotFound)]
    [InlineData("ErrorInvalidIdMalformed", ExchangeFailure.NotFound)]
    [InlineData("ErrorStaleObject", ExchangeFailure.Conflict)]
    [InlineData("ErrorQuotaExceeded", ExchangeFailure.QuotaExceeded)]
    [InlineData("ErrorInvalidRecipients", ExchangeFailure.Validation)]
    [InlineData("ErrorUnexpectedSynthetic", ExchangeFailure.Unexpected)]
    public async Task DomainErrorsAreSanitizedAndDoNotRetry(string code, ExchangeFailure failure)
    {
        using var exchange = new FixtureExchange(FixtureExchange.ReadOptions(retries: 3), Error("GetItem", code));

        var error = await Assert.ThrowsAsync<ExchangeException>(() =>
            exchange.Gateway.GetMessageAsync(exchange.Credential, "fixture-item", BodyFormat.Html, TestToken));

        Assert.Equal(failure, error.Failure);
        Assert.DoesNotContain("Synthetic private detail", error.ToString(), StringComparison.Ordinal);
        Assert.Single(exchange.Transport.Requests);
    }

    [Fact]
    public async Task UnauthorizedMapsToAuthExpiredWithoutRetryOrParsingResponse()
    {
        using var exchange = new FixtureExchange(FixtureExchange.ReadOptions(retries: 3),
            _ => new HttpResponseMessage(HttpStatusCode.Unauthorized));

        var error = await Assert.ThrowsAsync<ExchangeException>(() => FetchPage(exchange));

        Assert.Equal(ExchangeFailure.AuthExpired, error.Failure);
        Assert.Single(exchange.Transport.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task ServerBusyRetriesAfterExchangeBackoff(HttpStatusCode status)
    {
        using var exchange = new FixtureExchange(FixtureExchange.ReadOptions(retries: 1),
            Xml("server-busy", status: status), Xml("find-messages"));
        var start = Stopwatch.GetTimestamp();

        var result = await FetchPage(exchange);

        Assert.Single(result.Items);
        Assert.Equal(2, exchange.Transport.Requests.Count);
        Assert.True(Stopwatch.GetElapsedTime(start) >= TimeSpan.FromMilliseconds(25));
    }

    [Fact]
    public async Task ServerBusyPreservesRetryAfterWhenRetriesAreExhausted()
    {
        using var exchange = new FixtureExchange(FixtureExchange.ReadOptions(retries: 1),
            Xml("server-busy"), Xml("server-busy"));

        var error = await Assert.ThrowsAsync<ExchangeException>(() => FetchPage(exchange));

        Assert.Equal(ExchangeFailure.Throttled, error.Failure);
        Assert.Equal(TimeSpan.FromMilliseconds(25), error.RetryAfter);
        Assert.Equal(2, exchange.Transport.Requests.Count);
    }

    [Fact]
    public async Task CircuitBreakerStopsReadsAfterConsecutiveUpstreamFailures()
    {
        using var exchange = new FixtureExchange(FixtureExchange.ReadOptions(retries: 3, minimumThroughput: 2),
            _ => new HttpResponseMessage(HttpStatusCode.BadGateway),
            _ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));

        var error = await Assert.ThrowsAsync<ExchangeException>(() => FetchPage(exchange));

        Assert.Equal(ExchangeFailure.Unavailable, error.Failure);
        Assert.Equal(2, exchange.Transport.Requests.Count);
    }

    [Fact]
    public async Task NetworkFailureRetriesAndDropsTransportExceptionDetails()
    {
        using var exchange = new FixtureExchange(FixtureExchange.ReadOptions(retries: 1),
            _ => throw new HttpRequestException(HttpRequestError.ConnectionError, "Synthetic internal detail"),
            _ => throw new HttpRequestException(HttpRequestError.ConnectionError, "Synthetic internal detail"));

        var error = await Assert.ThrowsAsync<ExchangeException>(() => FetchPage(exchange));

        Assert.Equal(ExchangeFailure.Unavailable, error.Failure);
        Assert.DoesNotContain("Synthetic internal detail", error.ToString(), StringComparison.Ordinal);
        Assert.Equal(2, exchange.Transport.Requests.Count);
    }

    [Theory]
    [InlineData("<!DOCTYPE envelope [<!ENTITY marker 'synthetic-entity'>]><envelope>&marker;</envelope>")]
    [InlineData("<malformed")]
    [InlineData("<envelope />")]
    public async Task InvalidXmlIsRejectedWithSanitizedError(string xml)
    {
        using var exchange = new FixtureExchange(_ => Body(xml));

        var error = await Assert.ThrowsAsync<ExchangeException>(() => FetchPage(exchange));

        Assert.Equal(ExchangeFailure.Unexpected, error.Failure);
        Assert.Null(error.InnerException);
    }

    [Fact]
    public async Task OversizeResponseIsRejected()
    {
        using var exchange = new FixtureExchange(FixtureExchange.ReadOptions(maxResponseBytes: 1024),
            _ => Body(new string('x', 1025)));

        var error = await Assert.ThrowsAsync<ExchangeException>(() => FetchPage(exchange));

        Assert.Equal(ExchangeFailure.Unexpected, error.Failure);
    }

    [Fact]
    public async Task MalformedTimestampIsRejectedWithoutSystemTimeZoneFallback()
    {
        using var exchange = new FixtureExchange(Xml("find-messages", fixture =>
            fixture.Descendants(Types + "DateTimeReceived").Single().Value = "2026-11-28T05:42:00"));

        var error = await Assert.ThrowsAsync<ExchangeException>(() => FetchPage(exchange));

        Assert.Equal(ExchangeFailure.Unexpected, error.Failure);
    }

    [Fact]
    public async Task MalformedFolderPagingCannotLoop()
    {
        using var exchange = new FixtureExchange(Xml("find-folders-first", fixture =>
            fixture.Descendants(Messages + "RootFolder").Single().SetAttributeValue("IndexedPagingOffset", 0)));

        var error = await Assert.ThrowsAsync<ExchangeException>(() =>
            exchange.Gateway.ListFoldersAsync(exchange.Credential, TestToken));

        Assert.Equal(ExchangeFailure.Unexpected, error.Failure);
        Assert.Single(exchange.Transport.Requests);
    }

    private static Task<PagedResult<MessageSummary>> FetchPage(FixtureExchange exchange) =>
        exchange.Gateway.FindMessagesAsync(exchange.Credential, new MessageQuery(FolderReference.Inbox, 1), TestToken);

    private static HttpResponseMessage Body(string body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body, Encoding.UTF8, "text/xml")
    };
}
