using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using LocalExchange.MailMcp.Application.Abstractions;
using LocalExchange.MailMcp.Application.Exchange;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Xunit;

namespace LocalExchange.MailMcp.McpTests;

public sealed partial class ReadContractTests
{
    private static readonly string[] ExpectedPrompts = ["daily_briefing", "draft_reply", "prepare_meeting", "triage_inbox"];
    private static readonly Dictionary<string, string> Contract = new(StringComparer.Ordinal)
    {
        ["account_whoami"] = "",
        ["mail_list_folders"] = "includeEmpty",
        ["mail_list_messages"] = "folder unreadOnly from since until hasAttachments importance limit cursor",
        ["mail_search"] = "query folder from to since until hasAttachments limit cursor",
        ["mail_get_message"] = "id format maxChars markAsRead",
        ["mail_get_thread"] = "threadId messageId maxCharsPerMessage limit",
        ["mail_get_attachment"] = "id maxChars",
        ["calendar_list_events"] = "start end responseFilter limit",
        ["calendar_get_event"] = "id maxChars",
        ["directory_search"] = "query limit"
    };
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    private static readonly Dictionary<string, (string Fields, bool Read, bool Destructive, bool Idempotent, bool Open)> OtherTools =
        new(StringComparer.Ordinal)
        {
            ["mail_mark_read"] = ("ids isRead", false, false, true, false),
            ["mail_move"] = ("ids destination", false, false, false, false),
            ["mail_delete"] = ("ids", false, true, true, false),
            ["mail_create_draft"] = ("to cc bcc subject body importance includeSignature", false, false, false, false),
            ["mail_send"] = ("to cc bcc subject body importance includeSignature", false, false, false, false),
            ["mail_send_draft"] = ("draftId", false, false, false, false),
            ["mail_reply"] = ("messageId body replyAll addCc", false, false, false, false),
            ["mail_forward"] = ("messageId to cc body", false, false, false, false),
            ["action_confirm"] = ("confirmationId", false, true, true, true),
            ["action_cancel"] = ("confirmationId keepDraft", false, false, true, false),
            ["action_list_pending"] = ("", true, false, true, false),
            ["calendar_find_free_slots"] = ("attendees durationMinutes windowStart windowEnd workHoursStart workHoursEnd workDays maxSuggestions", true, false, true, false),
            ["calendar_create_event"] = ("subject start end attendees optionalAttendees location body isAllDay reminderMinutes showAs", false, false, false, false),
            ["calendar_update_event"] = ("id subject start end location body reminderMinutes addAttendees removeAttendees notifyAttendees occurrence", false, false, false, false),
            ["calendar_cancel_event"] = ("id message occurrence", false, true, false, false),
            ["calendar_respond"] = ("id response message sendResponse", false, false, false, false)
        };

    [Fact]
    public async Task SdkDiscoversAndCallsEveryReadToolOverHttp()
    {
        using var host = CreateHost();
        using var http = host.CreateClient();
        var endpoint = new Uri(http.BaseAddress!, "/mcp");
        using var unauthorized = await http.PostAsync(endpoint, null, TestToken);
        Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "synthetic-development-key");
        await using var client = await McpClient.CreateAsync(
            new HttpClientTransport(new HttpClientTransportOptions { Endpoint = endpoint }, http),
            cancellationToken: TestToken);

        var tools = await client.ListToolsAsync(cancellationToken: TestToken);
        AssertReadTools(tools);
        await AssertPrompts(client);
        foreach (var (name, output, arguments) in new (string Name, string Output, Dictionary<string, object?> Args)[]
        {
            ("account_whoami", "email", []),
            ("mail_list_folders", "folders", []),
            ("mail_list_messages", "items", []),
            ("mail_search", "items", new() { ["query"] = "نمونه" }),
            ("mail_get_message", "body", new() { ["id"] = "synthetic-message" }),
            ("mail_get_thread", "messages", new() { ["threadId"] = "synthetic-thread" }),
            ("mail_get_attachment", "text", new() { ["id"] = "synthetic-attachment" }),
            ("calendar_list_events", "events", new() { ["start"] = "2026-11-28", ["end"] = "2026-11-29" }),
            ("calendar_get_event", "attendees", new() { ["id"] = "synthetic-event" }),
            ("directory_search", "results", new() { ["query"] = "نمونه" })
        })
        {
            var result = await client.CallToolAsync(name, arguments, cancellationToken: TestToken);
            Assert.False(result.IsError ?? false, name);
            Assert.True(result.StructuredContent!.Value.TryGetProperty(output, out _), name);
        }
        var body = (await client.CallToolAsync("mail_get_message",
            new Dictionary<string, object?> { ["id"] = "synthetic-message" }, cancellationToken: TestToken))
            .StructuredContent!.Value.GetProperty("body");
        Assert.Equal("untrusted_external_content", body.GetProperty("trust").GetString());
        Assert.Equal("synthetic content", body.GetProperty("text").GetString());
        var invalid = await client.CallToolAsync("mail_list_messages",
            new Dictionary<string, object?> { ["limit"] = 51 }, cancellationToken: TestToken);
        Assert.True(invalid.IsError);
        Assert.Equal("VALIDATION", invalid.StructuredContent!.Value.GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public async Task SdkDiscoversReadToolsThroughTheStdioProcess()
    {
        var configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name;
        var directory = SolutionDirectory();
        var executable = Path.Combine(directory.FullName, "src", "LocalExchange.MailMcp.Stdio", "bin",
            configuration, "net10.0", "LocalExchange.MailMcp.Stdio.dll");
        await using var client = await McpClient.CreateAsync(new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = "localexchange-mail-test", Command = "dotnet", Arguments = [executable]
        }), cancellationToken: TestToken);
        AssertReadTools(await client.ListToolsAsync(cancellationToken: TestToken));
        await AssertPrompts(client);
    }

    private static void AssertReadTools(IList<McpClientTool> tools)
    {
        Assert.Equal(26, tools.Count);
        AssertDocumentedParameters(tools);
        foreach (var (name, parameters) in Contract)
        {
            var tool = Assert.Single(tools, item => item.Name == name).ProtocolTool;
            Assert.Equal(parameters.Split(' ', StringSplitOptions.RemoveEmptyEntries).Order(StringComparer.Ordinal),
                tool.InputSchema.GetProperty("properties").EnumerateObject().Select(item => item.Name).Order(StringComparer.Ordinal));
            Assert.True(tool.Annotations!.ReadOnlyHint);
            Assert.True(tool.Annotations.IdempotentHint);
            Assert.False(tool.Annotations.DestructiveHint);
            Assert.False(tool.Annotations.OpenWorldHint);
            Assert.NotNull(tool.OutputSchema);
        }
        var list = Assert.Single(tools, item => item.Name == "mail_list_messages").ProtocolTool.InputSchema.GetProperty("properties");
        Assert.Equal(20, list.GetProperty("limit").GetProperty("default").GetInt32());
        Assert.Equal("inbox", list.GetProperty("folder").GetProperty("default").GetString());
        Assert.False(list.GetProperty("unreadOnly").GetProperty("default").GetBoolean());
        foreach (var (name, contract) in OtherTools)
        {
            var tool = Assert.Single(tools, item => item.Name == name).ProtocolTool;
            Assert.Equal(contract.Fields.Split(' ', StringSplitOptions.RemoveEmptyEntries).Order(StringComparer.Ordinal),
                tool.InputSchema.GetProperty("properties").EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
            Assert.Equal(contract.Read, tool.Annotations!.ReadOnlyHint);
            Assert.Equal(contract.Destructive, tool.Annotations.DestructiveHint);
            Assert.Equal(contract.Idempotent, tool.Annotations.IdempotentHint);
            Assert.Equal(contract.Open, tool.Annotations.OpenWorldHint);
        }
    }

    private static DirectoryInfo SolutionDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(directory.FullName, "LocalExchange.MailMcp.sln")))
        {
            directory = directory.Parent ?? throw new InvalidOperationException("Solution root is missing.");
        }
        return directory;
    }

    private static void AssertDocumentedParameters(IList<McpClientTool> tools)
    {
        var contract = File.ReadAllText(Path.Combine(SolutionDirectory().FullName, "docs", "02-flows-and-tools.md"));
        var boundary = contract.IndexOf("## ۱۲. ", StringComparison.Ordinal);
        contract = contract[boundary..contract.IndexOf("## ۱۳. ", boundary, StringComparison.Ordinal)];
        var headings = ToolHeadings().Matches(contract);
        Assert.Equal(tools.Count, headings.Count);
        for (var index = 0; index < headings.Count; index++)
        {
            var heading = headings[index];
            var name = heading.Groups[1].Value;
            var end = index + 1 < headings.Count ? headings[index + 1].Index : contract.Length;
            var rows = ParameterRows().Matches(contract[(heading.Index + heading.Length)..end]);
            var input = Assert.Single(tools, tool => tool.Name == name).ProtocolTool.InputSchema;
            var properties = input.GetProperty("properties");
            var parameters = new HashSet<string>(StringComparer.Ordinal);
            var required = new HashSet<string>(StringComparer.Ordinal);
            foreach (Match row in rows)
            {
                var names = InlineCode().Matches(row.Groups[1].Value).Select(match => match.Groups[1].Value).ToArray();
                foreach (var parameter in names)
                {
                    Assert.True(parameters.Add(parameter), $"{name}.{parameter}");
                    var schema = properties.GetProperty(parameter);
                    if (row.Groups[3].Value.Trim() == "بله")
                    {
                        required.Add(parameter);
                    }
                    var kind = row.Groups[2].Value.Trim() switch
                    {
                        "`string`" or "`datetime`" or "`enum`" => "string",
                        "`string[]`" => "array",
                        "`bool`" => "boolean",
                        "`int`" => "integer",
                        _ => null
                    };
                    if (kind is not null)
                    {
                        Assert.Equal(kind, schema.GetProperty("type").GetString());
                    }
                    var documentedDefault = InlineCode().Match(row.Groups[4].Value);
                    if (documentedDefault.Success && (parameter != "cursor" || names.Length == 1))
                    {
                        var expected = documentedDefault.Groups[1].Value;
                        Assert.True(schema.TryGetProperty("default", out var actual), $"{name}.{parameter}");
                        Assert.Equal(expected == "\"\"" ? "" : expected,
                            actual.ValueKind == JsonValueKind.String ? actual.GetString() : actual.GetRawText());
                    }
                }
            }
            Assert.Equal(parameters.Order(StringComparer.Ordinal),
                properties.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
            Assert.Equal(required.Order(StringComparer.Ordinal), input.TryGetProperty("required", out var listed)
                ? listed.EnumerateArray().Select(item => item.GetString()!).Order(StringComparer.Ordinal) : []);
        }
    }

    [GeneratedRegex(@"^### (\w+) — [^\r\n]+", RegexOptions.Multiline)]
    private static partial Regex ToolHeadings();

    [GeneratedRegex(@"^\| (`[^|]+) \| ([^|]+) \| ([^|]+) \| ([^|]+) \|[^\r\n|]*\|\r?$", RegexOptions.Multiline)]
    private static partial Regex ParameterRows();

    [GeneratedRegex(@"`([^`]+)`")]
    private static partial Regex InlineCode();

    private static async Task AssertPrompts(McpClient client)
    {
        var prompts = await client.ListPromptsAsync(new ListPromptsRequestParams(), TestToken);
        Assert.Equal(ExpectedPrompts,
            prompts.Prompts.Select(prompt => prompt.Name).Order(StringComparer.Ordinal));
        var briefing = await client.GetPromptAsync(new GetPromptRequestParams { Name = "daily_briefing" }, TestToken);
        var text = Assert.IsType<TextContentBlock>(Assert.Single(briefing.Messages).Content);
        Assert.StartsWith("Prepare my daily briefing for today in Persian.", text.Text, StringComparison.Ordinal);
    }

    internal static WebApplicationFactory<Program> CreateHost(Action<IServiceCollection>? configure = null) => new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
    {
        builder.UseEnvironment("Development");
        builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
            new Dictionary<string, string?> { ["Auth:DevApiKey"] = "synthetic-development-key", ["ConnectionStrings:Redis"] = "" }));
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<IExchangeGateway>();
            services.RemoveAll<IMailboxSessionSource>();
            services.AddSingleton<IExchangeGateway, ReadGatewayFixture>();
            services.AddSingleton<IMailboxSessionSource, MailboxFixture>();
            configure?.Invoke(services);
        });
    });
}

internal sealed class MailboxFixture : IMailboxSessionSource
{
    private readonly MailboxSession _session = new(
        new EwsCredential(Guid.NewGuid(), Guid.NewGuid(), "synthetic-user", "synthetic-only"),
        "synthetic-client", new HashSet<string>(StringComparer.Ordinal) { "mail.read", "mail.write", "mail.send", "directory.read", "calendar.read", "calendar.write" },
        TimeZoneInfo.FindSystemTimeZoneById("Asia/Tehran"));

    public ValueTask<MailboxSession> GetAsync(CancellationToken cancellationToken) => ValueTask.FromResult(_session);
}

internal class ReadGatewayFixture : IExchangeGateway
{
    private static readonly DateTimeOffset Received = new(2026, 11, 28, 5, 42, 0, TimeSpan.Zero);
    private static readonly MailboxAddress Sender = new("Synthetic sender", "sender@example.invalid", "SMTP");
    private static readonly MessageSummary Message = new("synthetic-message", "revision", "synthetic-thread", Sender,
        "عنوان ساختگی", "synthetic preview", Received, false, true, MessageImportance.Normal);
    private static readonly MessageDetail Detail = new(Message, [], [], [],
        "<p>synthetic content</p><div style=\"display:none\">hidden payload</div><script>bad()</script>", false,
        [new AttachmentInfo("synthetic-attachment", "fixture.txt", "text/plain", 3)]);
    private static readonly EventSummary Event = new("synthetic-event", "revision", "synthetic event",
        Received, Received.AddHours(1), false, null, Sender, "Organizer", false, false, 1, "Busy");

    public Task<MailboxInfo> GetMailboxInfoAsync(EwsCredential credential, CancellationToken cancellationToken) =>
        credential.Username.EndsWith("synthetic-lockout", StringComparison.Ordinal)
            ? Task.FromException<MailboxInfo>(new ExchangeException(ExchangeFailure.AuthExpired))
            : Task.FromResult(new MailboxInfo("Synthetic mailbox", "fixture@example.invalid",
                new ServerVersionInfo("Exchange2016", new Version(15, 2))));
    public Task<IReadOnlyList<FolderInfo>> ListFoldersAsync(EwsCredential credential, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<FolderInfo>>([new FolderInfo("synthetic-inbox", null, "Inbox", 1, 1, 0)]);
    public Task<PagedResult<MessageSummary>> FindMessagesAsync(EwsCredential credential, MessageQuery query, CancellationToken cancellationToken) =>
        Task.FromResult(new PagedResult<MessageSummary>([Message], null, 1));
    public virtual Task<MessageDetail> GetMessageAsync(EwsCredential credential, string itemId, BodyFormat format, CancellationToken cancellationToken) =>
        Task.FromResult(Detail);
    public Task<IReadOnlyList<EventSummary>> GetCalendarViewAsync(EwsCredential credential, DateTimeOffset start, DateTimeOffset endTime,
        int max, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<EventSummary>>([Event]);
    public Task<IReadOnlyList<DirectoryEntry>> ResolveNamesAsync(EwsCredential credential, string query, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<DirectoryEntry>>([new DirectoryEntry(Sender, null, null, null)]);
    public Task<IReadOnlyList<MessageDetail>> GetConversationAsync(EwsCredential credential, string conversationId, int limit,
        CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<MessageDetail>>([Detail]);
    public Task<AttachmentData> GetAttachmentAsync(EwsCredential credential, string attachmentId, int maxBytes, CancellationToken cancellationToken) =>
        Task.FromResult(new AttachmentData("fixture.txt", "text/plain", 3, "abc"u8.ToArray()));
    public virtual Task<EventDetail> GetEventAsync(EwsCredential credential, string id, bool invitation, CancellationToken cancellationToken) =>
        Task.FromResult(new EventDetail(Event, [new EventAttendee(Sender, "required", "accept")], "<p>agenda</p>", null, null, 15));
    public Task SetReadStateAsync(EwsCredential credential, string id, string? changeKey, bool isRead, CancellationToken cancellationToken) =>
        Task.CompletedTask;
}
