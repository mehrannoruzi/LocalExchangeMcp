using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using LocalExchange.MailMcp.Application.Abstractions;
using LocalExchange.MailMcp.Application.Exchange;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ModelContextProtocol.Client;
using Serilog.Core;
using Serilog.Events;
using Xunit;

namespace LocalExchange.MailMcp.McpTests;

[CollectionDefinition("Isolated performance measurements", DisableParallelization = true)]
public sealed class IsolatedPerformanceMeasurements;

[Collection("Isolated performance measurements")]
public sealed class SafeLoadTests(ITestOutputHelper output)
{
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;
    private static readonly string[] Forbidden =
        ["synthetic-private-password-marker", "synthetic-development-key", "synthetic content",
         "عنوان ساختگی", "sender@example.invalid", "hidden payload"];

    [Fact]
    public async Task FiftySyntheticMailboxesReadWithoutLeakingSensitiveValues()
    {
        var capture = new EventCapture();
        using var host = ReadContractTests.CreateHost(services =>
        {
            services.AddHttpContextAccessor();
            services.RemoveAll<IMailboxSessionSource>();
            services.AddScoped<IMailboxSessionSource, TestSessions>();
            services.AddSingleton<ILogEventSink>(capture);
        });
        using (var blockedBrowser = host.CreateClient())
        {
            blockedBrowser.DefaultRequestHeaders.Add("Origin", "https://blocked.example.invalid");
            using var denied = await blockedBrowser.PostAsync(new Uri(blockedBrowser.BaseAddress!, "/mcp"), null, TestToken);
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        }
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestToken);
        var token = cancellation.Token;
        var clients = await Task.WhenAll(Enumerable.Range(0, 50).Select(async _ =>
        {
            var http = host.CreateClient();
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "synthetic-development-key");
            http.DefaultRequestHeaders.Add("X-Synthetic-Mailbox", Guid.NewGuid().ToString("N"));
            try
            {
                var client = await McpClient.CreateAsync(new HttpClientTransport(
                    new HttpClientTransportOptions { Endpoint = new Uri(http.BaseAddress!, "/mcp") }, http),
                    cancellationToken: token);
                return (client, http);
            }
            catch
            {
                http.Dispose();
                throw;
            }
        }));
        try
        {
            var warmup = await clients[0].client.CallToolAsync("mail_get_message", new Dictionary<string, object?>
                { ["id"] = "synthetic-message" }, cancellationToken: token);
            Assert.False(warmup.IsError ?? false);
            capture.Entries.Clear();
            var timings = await Task.WhenAll(clients.Select(async state =>
            {
                var started = Stopwatch.GetTimestamp();
                var result = await state.client.CallToolAsync("mail_get_message", new Dictionary<string, object?>
                    { ["id"] = "synthetic-message" }, cancellationToken: token);
                var duration = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                Assert.False(result.IsError ?? false);
                var body = result.StructuredContent!.Value.GetProperty("body");
                Assert.Equal("untrusted_external_content", body.GetProperty("trust").GetString());
                return duration;
            }));
            Array.Sort(timings);
            var p95 = timings[47];
            output.WriteLine("Synthetic readers: 50. p95: {0:F1} ms.", p95);
            Assert.True(p95 < 2000, $"p95 elapsed milliseconds: {p95:F1}");
            Assert.True(capture.Entries.Count >= 50, $"Captured only {capture.Entries.Count} log events.");
            var logs = string.Join('\n', capture.Entries);
            foreach (var sample in Forbidden)
            {
                Assert.DoesNotContain(sample, logs, StringComparison.Ordinal);
            }
        }
        finally
        {
            foreach (var (client, http) in clients)
            {
                await client.DisposeAsync();
                http.Dispose();
            }
        }
    }

    private sealed class EventCapture : ILogEventSink
    {
        public ConcurrentQueue<string> Entries { get; } = new();
        public void Emit(LogEvent logEvent) => Entries.Enqueue(logEvent.RenderMessage(System.Globalization.CultureInfo.InvariantCulture));
    }

    private sealed class TestSessions(IHttpContextAccessor http) : IMailboxSessionSource
    {
        public ValueTask<MailboxSession> GetAsync(CancellationToken cancellationToken)
        {
            var id = Guid.ParseExact(http.HttpContext!.Request.Headers["X-Synthetic-Mailbox"].ToString(), "N");
            return ValueTask.FromResult(new MailboxSession(new EwsCredential(id, id, "synthetic", "synthetic-private-password-marker"),
                "synthetic-load", new HashSet<string>(StringComparer.Ordinal) { "mail.read" },
                TimeZoneInfo.FindSystemTimeZoneById("Asia/Tehran")));
        }
    }
}
