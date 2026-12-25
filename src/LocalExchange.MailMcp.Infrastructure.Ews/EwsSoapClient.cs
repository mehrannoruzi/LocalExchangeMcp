using System.Buffers;
using System.Diagnostics;
using System.Net;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using LocalExchange.MailMcp.Application.Exchange;
using Microsoft.Extensions.Options;
using Polly;
using Polly.CircuitBreaker;
using Polly.Retry;
using Polly.Timeout;

namespace LocalExchange.MailMcp.Infrastructure.Ews;

internal sealed class EwsSoapClient
{
    private readonly EwsOptions _options;
    private readonly EwsHttpClientFactory _clients;
    private readonly string _windowsTimeZone;
    private readonly ResiliencePipeline<EwsResponse> _reads;

    public EwsSoapClient(IOptions<EwsOptions> options, IOptions<EwsTimeZoneOptions> timeZone, EwsHttpClientFactory clients)
    {
        _options = options.Value;
        _clients = clients;
        if (!TimeZoneInfo.TryConvertIanaIdToWindowsId(timeZone.Value.TimeZone, out var windowsTimeZone))
        {
            throw new InvalidOperationException("The default time zone has no EWS equivalent.");
        }

        _windowsTimeZone = windowsTimeZone;
        _reads = CreateReadPipeline();
    }

    private ResiliencePipeline<EwsResponse> CreateReadPipeline()
    {
        var builder = new ResiliencePipelineBuilder<EwsResponse>()
            .AddTimeout(TimeSpan.FromSeconds(_options.TotalTimeoutSeconds));
        if (_options.MaxReadRetries > 0)
        {
            builder.AddRetry(new RetryStrategyOptions<EwsResponse>
            {
                MaxRetryAttempts = _options.MaxReadRetries,
                Delay = TimeSpan.FromMilliseconds(_options.ReadRetryBaseDelayMilliseconds),
                BackoffType = DelayBackoffType.Exponential,
                ShouldHandle = new PredicateBuilder<EwsResponse>()
                    .Handle<ExchangeException>(error => error.IsTransient),
                DelayGenerator = args =>
                {
                    if (args.Outcome.Exception is not ExchangeException { RetryAfter: { } serverDelay })
                    {
                        return new ValueTask<TimeSpan?>((TimeSpan?)null);
                    }

                    var localDelay = TimeSpan.FromMilliseconds(
                        _options.ReadRetryBaseDelayMilliseconds * Math.Pow(2, args.AttemptNumber));
                    return new ValueTask<TimeSpan?>(serverDelay > localDelay ? serverDelay : localDelay);
                }
            });
        }

        return builder.AddCircuitBreaker(new CircuitBreakerStrategyOptions<EwsResponse>
            {
                FailureRatio = _options.CircuitFailureRatio,
                SamplingDuration = TimeSpan.FromSeconds(_options.CircuitSamplingSeconds),
                MinimumThroughput = _options.CircuitMinimumThroughput,
                BreakDuration = TimeSpan.FromSeconds(_options.CircuitBreakSeconds),
                ShouldHandle = new PredicateBuilder<EwsResponse>()
                    .Handle<ExchangeException>(error => error.IsTransient)
                    .Handle<TimeoutRejectedException>()
            })
            .AddTimeout(TimeSpan.FromSeconds(_options.RequestTimeoutSeconds))
            .Build();
    }

    public async Task<EwsResponse> ReadAsync(EwsCredential credential, XElement operation, CancellationToken cancellationToken)
    {
        try
        {
            return await ReadVersionAsync(credential, operation, _options.ServerVersion, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (ExchangeException error) when (_options.ServerVersion == "Exchange2016"
            && error.ServerCode is "ErrorInvalidServerVersion" or "ErrorIncorrectSchemaVersion")
        {
            return await ReadVersionAsync(credential, operation, "Exchange2013_SP1", cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private async Task<EwsResponse> ReadVersionAsync(
        EwsCredential credential, XElement operation, string schemaVersion, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var lease = _clients.Rent(credential);
        var envelope = EwsXml.Envelope(operation, schemaVersion, _windowsTimeZone);
        ExchangeException? lastThrottle = null;
        try
        {
            return await _reads.ExecuteAsync(async token =>
            {
                lastThrottle = null;
                try
                {
                    return await SendOnceAsync(lease.Client, operation.Name.LocalName, envelope, token)
                        .ConfigureAwait(false);
                }
                catch (ExchangeException error) when (error.Failure == ExchangeFailure.Throttled)
                {
                    lastThrottle = error;
                    throw;
                }
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (ExchangeException error) when (error.Failure == ExchangeFailure.AuthExpired)
        {
            _clients.Invalidate(credential);
            throw;
        }
        catch (TimeoutRejectedException)
        {
            throw lastThrottle ?? new ExchangeException(ExchangeFailure.Unavailable);
        }
        catch (BrokenCircuitException)
        {
            throw lastThrottle ?? new ExchangeException(ExchangeFailure.Unavailable);
        }
    }

    public async Task<EwsResponse> WriteAsync(EwsCredential credential, XElement operation, CancellationToken cancellationToken)
    {
        using var lease = _clients.Rent(credential);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(_options.RequestTimeoutSeconds));
        try
        {
            return await SendOnceAsync(lease.Client, operation.Name.LocalName,
                EwsXml.Envelope(operation, _options.ServerVersion, _windowsTimeZone), timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ExchangeException(ExchangeFailure.Unavailable);
        }
        catch (ExchangeException error) when (error.Failure == ExchangeFailure.AuthExpired)
        {
            _clients.Invalidate(credential);
            throw;
        }
    }

    private async ValueTask<EwsResponse> SendOnceAsync(
        HttpClient client, string operationName, XElement envelope, CancellationToken cancellationToken)
    {
        using var trace = EwsTelemetry.Source.StartActivity("ews/" + operationName);
        var started = Stopwatch.GetTimestamp();
        var status = "transport_error";
        using var request = new HttpRequestMessage(HttpMethod.Post, _options.Url);
        var action = operationName == "GetUserAvailabilityRequest" ? "GetUserAvailability" : operationName;
        request.Headers.Add("SOAPAction", $"\"{EwsXml.Messages}/{action}\"");
        request.Content = new StringContent(envelope.ToString(SaveOptions.DisableFormatting), Encoding.UTF8, "text/xml");
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            status = ((int)response.StatusCode).ToString(System.Globalization.CultureInfo.InvariantCulture);
            switch (response.StatusCode)
            {
                case HttpStatusCode.Unauthorized:
                    throw new ExchangeException(ExchangeFailure.AuthExpired);
                case HttpStatusCode.Forbidden:
                    throw new ExchangeException(ExchangeFailure.AccessDenied);
                case HttpStatusCode.BadGateway:
                case HttpStatusCode.ServiceUnavailable:
                    throw new ExchangeException(ExchangeFailure.Unavailable, isTransient: true);
            }

            if (!response.IsSuccessStatusCode
                && response.StatusCode is not (HttpStatusCode.InternalServerError or HttpStatusCode.BadRequest))
            {
                throw new ExchangeException(ExchangeFailure.Unexpected);
            }

            var root = await ReadXmlAsync(response.Content, cancellationToken).ConfigureAwait(false);
            return ParseResponse(root, operationName, response.IsSuccessStatusCode);
        }
        catch (XmlException)
        {
            throw new ExchangeException(ExchangeFailure.Unexpected);
        }
        catch (HttpRequestException error)
        {
            var transient = error.HttpRequestError is HttpRequestError.ConnectionError or HttpRequestError.NameResolutionError
                or HttpRequestError.ResponseEnded or HttpRequestError.Unknown;
            throw new ExchangeException(ExchangeFailure.Unavailable, isTransient: transient);
        }
        catch (IOException)
        {
            throw new ExchangeException(ExchangeFailure.Unavailable, isTransient: true);
        }
        finally
        {
            EwsTelemetry.Requests.Add(1, new("operation", operationName), new("response_code", status));
            EwsTelemetry.Duration.Record(Stopwatch.GetElapsedTime(started).TotalSeconds,
                new KeyValuePair<string, object?>("operation", operationName));
        }
    }

    private async Task<XElement> ReadXmlAsync(HttpContent content, CancellationToken cancellationToken)
    {
        if (content.Headers.ContentLength > _options.MaxResponseBytes)
        {
            throw new ExchangeException(ExchangeFailure.Unexpected);
        }

        await using var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = ArrayPool<byte>.Shared.Rent(81920);
        try
        {
            int read;
            while ((read = await stream.ReadAsync(chunk.AsMemory(), cancellationToken).ConfigureAwait(false)) != 0)
            {
                if (buffer.Length + read > _options.MaxResponseBytes)
                {
                    throw new ExchangeException(ExchangeFailure.Unexpected);
                }

                buffer.Write(chunk, 0, read);
            }

            buffer.Position = 0;
            using var reader = XmlReader.Create(buffer, new XmlReaderSettings
            {
                Async = true,
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = _options.MaxResponseBytes
            });
            var document = await XDocument.LoadAsync(reader, LoadOptions.PreserveWhitespace, cancellationToken)
                .ConfigureAwait(false);
            return document.Root ?? throw new ExchangeException(ExchangeFailure.Unexpected);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(chunk, clearArray: true);
        }
    }

    private static EwsResponse ParseResponse(XElement root, string operationName, bool httpSuccess)
    {
        if (root.Name != EwsXml.Soap + "Envelope" || root.Element(EwsXml.Soap + "Body") is not { } body)
        {
            throw new ExchangeException(ExchangeFailure.Unexpected);
        }

        if (body.Element(EwsXml.Soap + "Fault") is { } fault)
        {
            throw EwsErrorMapper.FromResponse((string?)fault.Descendants(EwsXml.Errors + "ResponseCode").FirstOrDefault(), fault);
        }

        if (operationName == "GetUserAvailabilityRequest" && httpSuccess
            && body.Element(EwsXml.Messages + "GetUserAvailabilityResponse") is { } availability)
        {
            return new EwsResponse(availability, null);
        }

        var messages = body.Element(EwsXml.Messages + (operationName + "Response"))
            ?.Element(EwsXml.Messages + "ResponseMessages");
        if (messages?.Element(EwsXml.Messages + (operationName + "ResponseMessage")) is not { } message)
        {
            throw new ExchangeException(ExchangeFailure.Unexpected);
        }

        var responseClass = (string?)message.Attribute("ResponseClass");
        var code = (string?)message.Element(EwsXml.Messages + "ResponseCode");
        var isNameResolutionResult = operationName == "ResolveNames"
            && code is "ErrorNameResolutionNoResults" or "ErrorNameResolutionMultipleResults";
        if (!(responseClass == "Success" && code == "NoError") && !isNameResolutionResult)
        {
            throw EwsErrorMapper.FromResponse(code, message);
        }

        if (!httpSuccess)
        {
            throw new ExchangeException(ExchangeFailure.Unexpected);
        }

        var version = root.Element(EwsXml.Soap + "Header")?.Element(EwsXml.Types + "ServerVersionInfo");
        return new EwsResponse(message, version);
    }
}

internal sealed record EwsResponse(XElement Message, XElement? VersionHeader);
