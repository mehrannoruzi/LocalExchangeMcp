using System.Collections.Concurrent;
using System.Net.Http.Headers;
using LocalExchange.MailMcp.Application.Abstractions;
using LocalExchange.MailMcp.Application.Exchange;
using LocalExchange.MailMcp.Infrastructure.Redis;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using StackExchange.Redis;
using Testcontainers.Redis;
using Xunit;

namespace LocalExchange.MailMcp.McpTests;

public sealed class ConfirmationTests
{
    private static readonly string[] Recipients = ["synthetic@example.invalid"];
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ConfirmationIsAtomicAndBindsTheEntireDraftAndExpiry()
    {
        await using var redis = new RedisBuilder("redis:7").Build();
        await redis.StartAsync(TestToken);
        using var connection = await ConnectionMultiplexer.ConnectAsync(redis.GetConnectionString());
        var fixture = new MailWriteFixture();
        var clock = new AdjustableClock();
        var store = new RedisActionStore(connection, clock, TimeSpan.FromHours(1));
        using var root = new WebApplicationFactory<Program>();
        using var server = root.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
                { ["Auth:DevApiKey"] = "synthetic-confirmation-key" }));
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IExchangeGateway>();
                services.RemoveAll<IExchangeMailWriter>();
                services.RemoveAll<IMailboxSessionSource>();
                services.RemoveAll<TimeProvider>();
                services.RemoveAll<IPendingActionStore>();
                services.RemoveAll<IRateWindow>();
                services.AddSingleton<TimeProvider>(clock);
                services.AddSingleton<IPendingActionStore>(store);
                services.AddSingleton<IRateWindow>(store);
                services.AddSingleton<IMailboxSessionSource, MailboxFixture>();
                services.AddSingleton<IExchangeGateway>(fixture);
                services.AddSingleton<IExchangeMailWriter>(fixture);
            });
        });
        using var http = server.CreateClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "synthetic-confirmation-key");
        await using var client = await McpClient.CreateAsync(new HttpClientTransport(
            new HttpClientTransportOptions { Endpoint = new Uri(http.BaseAddress!, "/mcp") }, http), cancellationToken: TestToken);

        var first = await Prepare(client);
        Assert.Equal(0, fixture.SendCount);
        Assert.True(fixture.LastDraftWasRtl);
        var wrong = await client.CallToolAsync("action_confirm", new Dictionary<string, object?>
            { ["confirmationId"] = first, ["body"] = "attempted replacement" }, cancellationToken: TestToken);
        Assert.Equal("VALIDATION", Error(wrong));
        Assert.Equal(0, fixture.SendCount);
        var twins = await Task.WhenAll(Confirm(client, first).AsTask(), Confirm(client, first).AsTask());
        Assert.Single(twins, result => result.IsError != true);
        Assert.Equal("ALREADY_DONE", Error(Assert.Single(twins, result => result.IsError == true)));
        Assert.Equal(1, fixture.SendCount);

        var changed = await Prepare(client);
        fixture.ChangeLastDraft();
        Assert.Equal("PREVIEW_CHANGED", Error(await Confirm(client, changed)));
        Assert.Equal(1, fixture.SendCount);
        var expired = await Prepare(client);
        clock.Advance(TimeSpan.FromMinutes(11));
        Assert.Equal("CONFIRMATION_EXPIRED", Error(await Confirm(client, expired)));
        Assert.Equal(1, fixture.SendCount);
        var local = await client.CallToolAsync("mail_create_draft", new Dictionary<string, object?>
            { ["subject"] = "synthetic local draft", ["body"] = "content" }, cancellationToken: TestToken);
        Assert.False(local.IsError ?? false);
        var localId = local.StructuredContent!.Value.GetProperty("draftId").GetString();
        var stagedForward = await client.CallToolAsync("mail_forward", new Dictionary<string, object?>
            { ["messageId"] = "synthetic-message", ["to"] = Recipients }, cancellationToken: TestToken);
        Assert.False(stagedForward.IsError ?? false);
        var forwardId = stagedForward.StructuredContent!.Value.GetProperty("confirmationId").GetString();
        var pending = await client.CallToolAsync("action_list_pending", cancellationToken: TestToken);
        Assert.Contains(pending.StructuredContent!.Value.GetProperty("pending").EnumerateArray(),
            item => item.GetProperty("confirmationId").GetString() == forwardId);
        var cancel = await client.CallToolAsync("action_cancel", new Dictionary<string, object?>
            { ["confirmationId"] = forwardId, ["keepDraft"] = true }, cancellationToken: TestToken);
        Assert.True(cancel.StructuredContent!.Value.GetProperty("draftKept").GetBoolean());
        var reply = await client.CallToolAsync("mail_reply", new Dictionary<string, object?>
            { ["messageId"] = "synthetic-message", ["body"] = "synthetic reply" }, cancellationToken: TestToken);
        Assert.False(reply.IsError ?? false);
        var noRecipients = await client.CallToolAsync("mail_send_draft", new Dictionary<string, object?>
            { ["draftId"] = localId }, cancellationToken: TestToken);
        Assert.Equal("SEND_POLICY", Error(noRecipients));
        foreach (var tool in new[] { "mail_mark_read", "mail_move", "mail_delete" })
        {
            var values = new Dictionary<string, object?> { ["ids"] = new string[] { "synthetic-message" } };
            if (tool == "mail_move") values["destination"] = "archive";
            var result = await client.CallToolAsync(tool, values, cancellationToken: TestToken);
            Assert.False(result.IsError ?? false);
            Assert.Empty(result.StructuredContent!.Value.GetProperty("failed").EnumerateArray());
        }
        Assert.Equal(1, fixture.SendCount);
    }

    private static async Task<string> Prepare(McpClient client)
    {
        var result = await client.CallToolAsync("mail_send", new Dictionary<string, object?>
        {
            ["to"] = Recipients, ["subject"] = "عنوان ساختگی",
            ["body"] = new string('م', 550)
        }, cancellationToken: TestToken);
        Assert.False(result.IsError ?? false);
        return result.StructuredContent!.Value.GetProperty("confirmationId").GetString()!;
    }

    private static ValueTask<CallToolResult> Confirm(McpClient client, string id) => client.CallToolAsync(
        "action_confirm", new Dictionary<string, object?> { ["confirmationId"] = id }, cancellationToken: TestToken);

    private static string? Error(CallToolResult result) =>
        result.StructuredContent!.Value.GetProperty("error").GetProperty("code").GetString();

    private sealed class AdjustableClock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan by) => _now += by;
    }

    private sealed class MailWriteFixture : ReadGatewayFixture, IExchangeMailWriter
    {
        private readonly ConcurrentDictionary<string, MessageDetail> _drafts = new(StringComparer.Ordinal);
        private int _sends;
        private string _last = "";

        public int SendCount => Volatile.Read(ref _sends);
        public bool LastDraftWasRtl => _drafts[_last].BodyHtml.Contains("dir=\"rtl\"", StringComparison.Ordinal);

        public Task<ItemVersion> CreateDraftAsync(EwsCredential credential, DraftRequest draft, CancellationToken cancellationToken)
        {
            var id = "draft-" + Guid.NewGuid().ToString("N");
            _last = id;
            var to = draft.Action is "ReplyToItem" or "ReplyAllToItem" ? Recipients : draft.To;
            _drafts[id] = new MessageDetail(new MessageSummary(id, "revision", null, null, draft.Subject, "",
                DateTimeOffset.UtcNow, true, false, MessageImportance.Normal), to.Select(value => new MailboxAddress("", value, "SMTP")).ToArray(),
                [], [], draft.Html, false, [], true);
            return Task.FromResult(new ItemVersion(id, "revision"));
        }

        public override Task<MessageDetail> GetMessageAsync(EwsCredential credential, string itemId, BodyFormat format,
            CancellationToken cancellationToken) => _drafts.TryGetValue(itemId, out var draft)
            ? Task.FromResult(draft) : base.GetMessageAsync(credential, itemId, format, cancellationToken);

        public void ChangeLastDraft()
        {
            var draft = _drafts[_last];
            _drafts[_last] = draft with { BodyHtml = draft.BodyHtml + "<p>extra after preview</p>" };
        }

        public Task SendDraftAsync(EwsCredential credential, ItemVersion draft, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _sends);
            _drafts.TryRemove(draft.Id, out _);
            return Task.CompletedTask;
        }
        public Task<string> MoveAsync(EwsCredential credential, string id, FolderReference destination, CancellationToken cancellationToken) =>
            Task.FromResult(id);
        public Task DeleteAsync(EwsCredential credential, string id, CancellationToken cancellationToken)
        {
            _drafts.TryRemove(id, out _);
            return Task.CompletedTask;
        }
    }
}
