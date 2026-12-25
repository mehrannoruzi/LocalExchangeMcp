using System.Diagnostics;
using System.Text;
using System.Text.Json;
using LocalExchange.MailMcp.Application.Abstractions;
using LocalExchange.MailMcp.Application.Content;
using LocalExchange.MailMcp.Application.Exchange;
using LocalExchange.MailMcp.Application.Mail;
using LocalExchange.MailMcp.Identity;
using LocalExchange.MailMcp.Server.Observability;
using ModelContextProtocol.Protocol;

namespace LocalExchange.MailMcp.Server.Tools;

internal sealed partial class ToolPipeline(IMailboxSessionSource sessions, MailboxReader reader, IConfiguration configuration,
    IServiceProvider services)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly Dictionary<string, ToolDefinition> ByName = ToolCatalog.All.ToDictionary(
        tool => tool.Protocol.Name, StringComparer.Ordinal);

    public async ValueTask<CallToolResult> InvokeAsync(CallToolRequestParams request, CancellationToken token)
    {
        var tool = ByName.ContainsKey(request.Name) ? request.Name : "unknown";
        using var activity = Diagnostics.Traces.StartActivity("mcp.tool/" + tool);
        var start = Stopwatch.GetTimestamp();
        var userId = Guid.Empty;
        var correlation = Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString("N");
        CallToolResult result;
        try
        {
            result = await InvokeCoreAsync(request, correlation, id =>
            {
                userId = id;
                if (id != Guid.Empty)
                {
                    Diagnostics.StartUser(id);
                }
            }, token).ConfigureAwait(false);
        }
        finally
        {
            if (userId != Guid.Empty)
            {
                Diagnostics.FinishUser(userId);
            }
        }
        var outcome = result.IsError == true
            ? result.StructuredContent?.GetProperty("error").GetProperty("code").GetString() ?? "EWS_ERROR" : "OK";
        activity?.SetTag("mailmcp.outcome", outcome);
        if (services.GetService<SafeTelemetry>() is { } telemetry)
        {
            await telemetry.RecordAsync(tool, userId, outcome, correlation,
                (long)Stopwatch.GetElapsedTime(start).TotalMilliseconds, token).ConfigureAwait(false);
        }
        return result;
    }

    private async ValueTask<CallToolResult> InvokeCoreAsync(CallToolRequestParams request, string correlation,
        Action<Guid> setUser, CancellationToken token)
    {
        MailboxSession? session = null;
        try
        {
            if (!ByName.TryGetValue(request.Name, out var definition))
            {
                return Error("NOT_FOUND", "ابزار پیدا نشد.", correlation);
            }
            session = await sessions.GetAsync(token).ConfigureAwait(false);
            setUser(session.UserId);
            var args = new ToolArguments(definition.Protocol.InputSchema, request.Arguments);
            if ((definition.Scope.Length != 0 && !session.Scopes.Contains(definition.Scope))
                || (request.Name == "mail_get_message" && args.Bool("markAsRead") && !session.Scopes.Contains("mail.write")))
            {
                return Error("INSUFFICIENT_SCOPE", "دسترسی لازم به این عملیات داده نشده است.", correlation);
            }
            await EnforceRateAsync(session, request.Name, token).ConfigureAwait(false);
            if (request.Name == "mail_get_attachment")
            {
                return await AttachmentAsync(session, args, token).ConfigureAwait(false);
            }
            var value = await ExecuteAsync(request.Name, args, session, token).ConfigureAwait(false);
            return Result(value);
        }
        catch (ExchangeException error)
        {
            if (error.Failure == ExchangeFailure.AuthExpired &&
                services.GetService<IHttpContextAccessor>()?.HttpContext is { } http)
            {
                if (session is not null && services.GetService<MailboxCredentials>() is { } credentials)
                {
                    await credentials.InvalidateAsync(session.UserId, session.Credential.Version, token).ConfigureAwait(false);
                }
                http.Response.StatusCode = StatusCodes.Status401Unauthorized;
            }
            var (code, message, hint) = Map(error.Failure);
            return Error(code, message, correlation, hint, error.RetryAfter);
        }
        catch (Exception error) when (error is ArgumentException or FormatException or OverflowException)
        {
            return Error("VALIDATION", "ورودی ابزار معتبر نیست.", correlation);
        }
        catch (Exception) when (!token.IsCancellationRequested)
        {
            return Error("EWS_ERROR", "عملیات انجام نشد.", correlation);
        }
    }

    private async Task EnforceRateAsync(MailboxSession session, string tool, CancellationToken token)
    {
        var rate = services.GetRequiredService<IRateWindow>();
        var actor = session.UserId.ToString("N");
        var minute = TimeSpan.FromMinutes(1);
        if (!await rate.TakeAsync("all", actor, configuration.GetValue<int>("RateLimits:ToolsPerMinute"), minute, token)
            .ConfigureAwait(false) || (tool is "mail_get_message" or "mail_get_thread" or "mail_get_attachment" or "calendar_get_event"
                && !await rate.TakeAsync("bodies", actor, configuration.GetValue<int>("RateLimits:BodiesPerMinute"), minute, token)
                    .ConfigureAwait(false)))
        {
            throw new ExchangeException(ExchangeFailure.RateLimited, retryAfter: minute);
        }
    }

    private Task<object> ExecuteAsync(string name, ToolArguments args, MailboxSession session, CancellationToken token) => name switch
    {
        "account_whoami" => reader.AccountAsync(session, token),
        "mail_list_folders" => reader.FoldersAsync(session, args.Bool("includeEmpty"), token),
        "mail_list_messages" or "mail_search" => ListAsync(name == "mail_search", session, args, token),
        "mail_get_message" => reader.MessageAsync(session, Nonempty(args.String("id")), args.String("format"),
            args.Int("maxChars"), args.Bool("markAsRead"), token),
        "mail_get_thread" => ThreadAsync(session, args, token),
        "calendar_list_events" => EventsAsync(session, args, token),
        "calendar_get_event" => reader.EventAsync(session, Nonempty(args.String("id")), args.Int("maxChars"), token),
        "directory_search" => reader.DirectoryAsync(session, Nonempty(args.String("query")), args.Int("limit"), token),
        _ => ExecuteWriteAsync(name, args, session, token)
    };

    private Task<object> ListAsync(bool search, MailboxSession session, ToolArguments args, CancellationToken token)
    {
        var since = args.Date("since", session.TimeZone);
        var until = args.Date("until", session.TimeZone);
        if (since > until)
        {
            throw new ExchangeException(ExchangeFailure.Validation);
        }
        MessageImportance? importance = Enum.TryParse<MessageImportance>(args.Optional("importance"), true, out var level)
            ? level : null;
        var query = new MessageQuery(FolderReference.Inbox, args.Int("limit"), UnreadOnly: args.Bool("unreadOnly"),
            From: args.Optional("from"), Since: since, Until: until, HasAttachments: args.MaybeBool("hasAttachments"),
            Importance: importance, SearchText: search ? Nonempty(args.String("query")) : null, To: args.Optional("to"));
        return reader.ListAsync(session, Nonempty(args.String("folder")), query, args.Optional("cursor"), search, token);
    }

    private Task<object> ThreadAsync(MailboxSession session, ToolArguments args, CancellationToken token)
    {
        var thread = args.Optional("threadId");
        var message = args.Optional("messageId");
        if (string.IsNullOrWhiteSpace(thread) == string.IsNullOrWhiteSpace(message))
        {
            throw new ExchangeException(ExchangeFailure.Validation);
        }
        return reader.ThreadAsync(session, thread, message, args.Int("maxCharsPerMessage"), args.Int("limit"), token);
    }

    private Task<object> EventsAsync(MailboxSession session, ToolArguments args, CancellationToken token)
    {
        var start = args.Date("start", session.TimeZone)!.Value;
        var end = args.Date("end", session.TimeZone)!.Value;
        if (end <= start || end - start > TimeSpan.FromDays(configuration.GetValue<int>("Limits:MaxCalendarRangeDays")))
        {
            throw new ExchangeException(ExchangeFailure.Validation);
        }
        return reader.EventsAsync(session, start, end, args.String("responseFilter"), args.Int("limit"), token);
    }

    private async Task<CallToolResult> AttachmentAsync(MailboxSession session, ToolArguments args, CancellationToken token)
    {
        var attachment = await reader.AttachmentAsync(session, Nonempty(args.String("id")),
            configuration.GetValue<int>("Limits:MaxAttachmentBytes"), token).ConfigureAwait(false);
        var type = attachment.ContentType?.Split(';', 2)[0].Trim().ToLowerInvariant();
        var result = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["name"] = attachment.Name, ["contentType"] = attachment.ContentType, ["sizeBytes"] = attachment.SizeBytes,
            ["trust"] = BodyRenderer.ExternalContent, ["contentAvailable"] = false
        };
        if (attachment.Bytes is { } bytes)
        {
            if (type?.StartsWith("text/", StringComparison.Ordinal) is true || type is "application/json")
            {
                result["contentAvailable"] = true;
                result["text"] = BodyRenderer.Bound(Encoding.UTF8.GetString(bytes), "text", args.Int("maxChars"));
                return Result(result);
            }
            if (bytes.Length < configuration.GetValue<int>("Limits:MaxInlineImageBytes") && IsSupportedImage(type, bytes))
            {
                result["contentAvailable"] = true;
                var response = Result(result);
                response.Content.Add(new ImageContentBlock { Data = bytes, MimeType = type! });
                return response;
            }
        }
        result["reason"] = "نمایش محتوا برای این نوع یا اندازه در دسترس نیست.";
        return Result(result);
    }

    private static bool IsSupportedImage(string? type, ReadOnlySpan<byte> bytes) => type switch
    {
        "image/png" => bytes.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }),
        "image/jpeg" => bytes.StartsWith(new byte[] { 255, 216, 255 }),
        "image/gif" => bytes.StartsWith("GIF87a"u8) || bytes.StartsWith("GIF89a"u8),
        _ => false
    };

    private static string Nonempty(string value) => !string.IsNullOrWhiteSpace(value)
        ? value : throw new ExchangeException(ExchangeFailure.Validation);

    private static CallToolResult Result(object value, bool error = false)
    {
        var json = JsonSerializer.SerializeToElement(value, Json);
        return new CallToolResult
        {
            IsError = error, StructuredContent = json,
            Content = [new TextContentBlock { Text = json.GetRawText() }]
        };
    }

    private static CallToolResult Error(string code, string message, string correlation, string? hint = null, TimeSpan? retry = null)
    {
        var error = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["code"] = code, ["message"] = message, ["correlationId"] = correlation
        };
        if (hint is not null)
        {
            error["hint"] = hint;
        }
        if (retry is { } value)
        {
            error["retryAfterSeconds"] = Math.Ceiling(value.TotalSeconds);
        }
        return Result(new { error }, error: true);
    }

    private static (string Code, string Message, string? Hint) Map(ExchangeFailure failure) => failure switch
    {
        ExchangeFailure.AuthExpired => ("AUTH_EXPIRED", "دوباره وارد شوید.", null),
        ExchangeFailure.AccessDenied => ("ACCESS_DENIED", "Exchange اجازهٔ این عملیات را نمی‌دهد.", null),
        ExchangeFailure.NotFound => ("NOT_FOUND", "مورد پیدا نشد.", "List the mailbox items again to obtain a fresh id."),
        ExchangeFailure.Conflict => ("CONFLICT", "مورد هم‌زمان تغییر کرده است.", null),
        ExchangeFailure.Throttled => ("EWS_THROTTLED", "سرور ایمیل شلوغ است.", null),
        ExchangeFailure.QuotaExceeded => ("QUOTA_EXCEEDED", "ظرفیت صندوق پر است.", null),
        ExchangeFailure.Validation => ("VALIDATION", "ورودی ابزار معتبر نیست.", null),
        ExchangeFailure.Unavailable => ("EWS_UNAVAILABLE", "سرور ایمیل در دسترس نیست.", null),
        ExchangeFailure.InsufficientScope => ("INSUFFICIENT_SCOPE", "دسترسی لازم داده نشده است.", null),
        ExchangeFailure.RateLimited => ("RATE_LIMITED", "تعداد فراخوانی‌ها از سقف مجاز گذشته است.", null),
        ExchangeFailure.SendPolicy => ("SEND_POLICY", "سیاست ارسال اجازهٔ این عملیات را نمی‌دهد.", null),
        ExchangeFailure.ConfirmationExpired => ("CONFIRMATION_EXPIRED", "مهلت تأیید پایان یافته است.", null),
        ExchangeFailure.AlreadyDone => ("ALREADY_DONE", "عملیات قبلاً تعیین تکلیف شده است.", null),
        ExchangeFailure.PreviewChanged => ("PREVIEW_CHANGED", "پیش‌نمایش تغییر کرده است. پیش‌نمایش تازه بگیرید.", null),
        ExchangeFailure.NotOrganizer => ("NOT_ORGANIZER", "این اقدام فقط برای برگزارکنندهٔ جلسه مجاز است.", null),
        _ => ("EWS_ERROR", "عملیات انجام نشد.", null)
    };
}
