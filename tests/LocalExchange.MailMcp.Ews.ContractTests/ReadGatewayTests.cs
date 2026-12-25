using System.Net;
using System.Text;
using System.Xml.Linq;
using LocalExchange.MailMcp.Application.Exchange;
using LocalExchange.MailMcp.Infrastructure.Ews;
using Microsoft.Extensions.Options;
using Xunit;
using static LocalExchange.MailMcp.Infrastructure.Ews.EwsXml;

namespace LocalExchange.MailMcp.Ews.ContractTests;

public sealed class ReadGatewayTests
{
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task MailboxInfoUsesAuthenticatedRootAndExactDirectoryMatch()
    {
        using var exchange = new FixtureExchange(Xml("get-folder"), Xml("resolve-names"));

        var mailbox = await exchange.Gateway.GetMailboxInfoAsync(exchange.Credential, TestToken);

        Assert.Equal("Fixture Account", mailbox.DisplayName);
        Assert.Equal("fixture-user@example.invalid", mailbox.Email);
        Assert.Equal(new Version(15, 2, 999, 1), mailbox.ServerVersion.Build);
        Assert.Equal("Exchange2016", mailbox.ServerVersion.Schema);
        var getFolder = AssertRequest(exchange, 0, "GetFolder");
        Assert.Equal("IdOnly", (string?)getFolder.Element(Messages + "FolderShape")?.Element(Types + "BaseShape"));
        Assert.Equal("msgfolderroot", FolderId(getFolder, "FolderIds"));
        var names = AssertRequest(exchange, 1, "ResolveNames");
        Assert.Equal("fixture-user", (string?)names.Element(Messages + "UnresolvedEntry"));
    }

    [Fact]
    public async Task MailboxInfoSupportsExactDirectoryAliasWhenPrimaryAddressDiffers()
    {
        using var exchange = new FixtureExchange(Xml("get-folder"), Xml("resolve-names", fixture =>
        {
            var resolution = fixture.Descendants(Types + "Resolution").First();
            resolution.Descendants(Types + "EmailAddress").Single().Value = "primary@example.invalid";
            resolution.Element(Types + "Contact")!.Add(new XElement(Types + "Alias", "fixture-user"));
        }));

        var mailbox = await exchange.Gateway.GetMailboxInfoAsync(exchange.Credential, TestToken);

        Assert.Equal("primary@example.invalid", mailbox.Email);
    }

    [Fact]
    public async Task FoldersFollowServerOffsetAndExcludeNonMailFolders()
    {
        using var exchange = new FixtureExchange(Xml("find-folders-first"), Xml("find-folders-last"));

        var result = await exchange.Gateway.ListFoldersAsync(exchange.Credential, TestToken);

        Assert.Collection(result,
            inbox => Assert.Equal(new FolderInfo("fixture-inbox", "fixture-root", "نمونه ورودی", 7, 2, 1), inbox),
            child => Assert.Equal("fixture-inbox", child.ParentId));
        for (var index = 0; index < 2; index++)
        {
            var operation = AssertRequest(exchange, index, "FindFolder");
            Assert.Equal("Deep", (string?)operation.Attribute("Traversal"));
            Assert.Equal("msgfolderroot", FolderId(operation, "ParentFolderIds"));
            Assert.Equal(index * 2, (int?)operation.Element(Messages + "IndexedPageFolderView")?.Attribute("Offset"));
            Assert.Contains("folder:FolderClass", Fields(operation));
        }
    }

    [Fact]
    public async Task MessageListUsesRestrictionsPagingAndLiteralXml()
    {
        using var exchange = new FixtureExchange(Xml("find-messages"));
        const string literal = "علی <tag> & \"quoted\"";
        var since = new DateTimeOffset(2026, 11, 28, 9, 0, 0, TimeSpan.FromMinutes(210));
        var query = new MessageQuery(FolderReference.Inbox, 1, UnreadOnly: true, From: literal,
            Since: since, Until: since.AddHours(1), HasAttachments: true, Importance: MessageImportance.High);

        var result = await exchange.Gateway.FindMessagesAsync(exchange.Credential, query, TestToken);

        Assert.Equal(1, result.NextOffset);
        Assert.Equal(3, result.TotalInView);
        var message = Assert.Single(result.Items);
        Assert.Equal("fixture-message", message.Id);
        Assert.Equal("fixture-change", message.ChangeKey);
        Assert.Equal("fixture-thread", message.ConversationId);
        Assert.Equal("sender@example.invalid", message.From?.Email);
        Assert.Equal("پیش‌نمایش ساختگی", message.Preview);
        Assert.Equal(MessageImportance.High, message.Importance);
        Assert.True(message.HasAttachments);
        Assert.False(message.IsRead);
        var operation = AssertRequest(exchange, 0, "FindItem");
        Assert.Contains("item:Preview", Fields(operation));
        Assert.Equal("inbox", FolderId(operation, "ParentFolderIds"));
        Assert.Null(operation.Element(Messages + "QueryString"));
        var page = operation.Element(Messages + "IndexedPageItemView");
        Assert.Equal("1", (string?)page?.Attribute("MaxEntriesReturned"));
        Assert.Equal("0", (string?)page?.Attribute("Offset"));
        Assert.Equal("Descending",
            (string?)operation.Element(Messages + "SortOrder")?.Element(Types + "FieldOrder")?.Attribute("Order"));
        var restriction = operation.Element(Messages + "Restriction")!;
        Assert.Equal(2, restriction.Descendants(Types + "Contains").Count());
        Assert.All(restriction.Descendants(Types + "Contains"),
            contains => Assert.Equal(literal, (string?)contains.Element(Types + "Constant")?.Attribute("Value")));
        Assert.Contains(restriction.Descendants(Types + "Constant"),
            value => (string?)value.Attribute("Value") == "2026-11-28T05:30:00Z");
        Assert.Empty(operation.Descendants(Types + "tag"));
    }

    [Fact]
    public async Task SearchUsesAqsWithoutRestrictionAndKeepsInputLiteral()
    {
        using var exchange = new FixtureExchange(Xml("find-messages"));
        var query = new MessageQuery(new FolderReference("fixture-custom", false), 1,
            From: "علی", HasAttachments: false, SearchText: "sample \"عبارت قرارداد\" OR", To: "target@example.invalid");

        await exchange.Gateway.FindMessagesAsync(exchange.Credential, query, TestToken);

        var operation = AssertRequest(exchange, 0, "FindItem");
        Assert.Null(operation.Element(Messages + "Restriction"));
        Assert.Equal("fixture-custom", (string?)operation.Element(Messages + "ParentFolderIds")?
            .Element(Types + "FolderId")?.Attribute("Id"));
        Assert.Equal("\"sample\" AND \"عبارت قرارداد\" AND \"OR\" AND from:\"علی\" AND to:\"target@example.invalid\" AND hasattachment:false",
            (string?)operation.Element(Messages + "QueryString"));
    }

    [Theory]
    [InlineData(BodyFormat.Unique, "<p>متن ساختگی</p>")]
    [InlineData(BodyFormat.Html, "<p>Fixture full content</p>")]
    [InlineData(BodyFormat.Text, "<p>Fixture full content</p>")]
    public async Task GetItemRequestsSelectedBodyAndParsesInvitation(BodyFormat format, string html)
    {
        using var exchange = new FixtureExchange(Xml("get-message"));

        var message = await exchange.Gateway.GetMessageAsync(exchange.Credential, "fixture-invitation", format, TestToken);

        Assert.Equal(html, message.BodyHtml);
        Assert.True(message.IsMeetingRequest);
        Assert.True(message.Summary.IsRead);
        Assert.Equal(TimeSpan.FromMinutes(210), message.Summary.Received.Offset);
        Assert.Equal("recipient@example.invalid", Assert.Single(message.To).Email);
        Assert.Empty(message.Cc);
        Assert.Empty(message.Bcc);
        Assert.Equal(new AttachmentInfo("fixture-attachment", "fixture.txt", "text/plain", 12),
            Assert.Single(message.Attachments));
        var operation = AssertRequest(exchange, 0, "GetItem");
        Assert.Equal("fixture-invitation",
            (string?)operation.Element(Messages + "ItemIds")?.Element(Types + "ItemId")?.Attribute("Id"));
        Assert.Equal("HTML", (string?)operation.Element(Messages + "ItemShape")?.Element(Types + "BodyType"));
        Assert.Equal(format == BodyFormat.Unique, Fields(operation).Contains("item:UniqueBody", StringComparer.Ordinal));
        Assert.DoesNotContain("item:InternetMessageHeaders", Fields(operation));
    }

    [Fact]
    public async Task CalendarUsesCalendarViewAndKeepsAnOccurrence()
    {
        using var exchange = new FixtureExchange(Xml("find-calendar"));
        var start = new DateTimeOffset(2026, 11, 28, 0, 0, 0, TimeSpan.FromMinutes(210));

        var events = await exchange.Gateway.GetCalendarViewAsync(exchange.Credential, start, start.AddDays(1), 50, TestToken);

        var occurrence = Assert.Single(events);
        Assert.Equal("fixture-event", occurrence.Id);
        Assert.Equal("Organizer", occurrence.MyResponse);
        Assert.Equal("Fixture Organizer", occurrence.Organizer?.Name);
        Assert.Null(occurrence.Organizer?.Email);
        Assert.True(occurrence.IsRecurring);
        Assert.True(occurrence.IsOnline);
        Assert.False(occurrence.IsAllDay);
        Assert.Null(occurrence.AttendeesCount);
        Assert.Equal("Busy", occurrence.ShowAs);
        Assert.Equal(TimeSpan.FromHours(1), occurrence.End - occurrence.Start);
        var operation = AssertRequest(exchange, 0, "FindItem");
        Assert.Equal("calendar", FolderId(operation, "ParentFolderIds"));
        var view = operation.Element(Messages + "CalendarView");
        Assert.Equal("2026-11-27T20:30:00Z", (string?)view?.Attribute("StartDate"));
        Assert.Equal("2026-11-28T20:30:00Z", (string?)view?.Attribute("EndDate"));
        Assert.Equal("50", (string?)view?.Attribute("MaxEntriesReturned"));
        Assert.Null(operation.Element(Messages + "IndexedPageItemView"));
    }

    [Fact]
    public async Task DirectoryAcceptsMultipleResultsAndUsesActiveDirectory()
    {
        using var exchange = new FixtureExchange(Xml("resolve-names"), Error("ResolveNames", "ErrorNameResolutionNoResults"));

        var entries = await exchange.Gateway.ResolveNamesAsync(exchange.Credential, "نمونه & test", TestToken);
        var empty = await exchange.Gateway.ResolveNamesAsync(exchange.Credential, "different", TestToken);

        Assert.Collection(entries,
            entry => Assert.Equal(new DirectoryEntry(
                new MailboxAddress("Fixture Account", "fixture-user@example.invalid", "SMTP"),
                "Fixture Title", "Fixture Department", "0000"), entry),
            entry => Assert.Null(entry.Department));
        Assert.Empty(empty);
        var operation = AssertRequest(exchange, 0, "ResolveNames");
        Assert.Equal("ActiveDirectory", (string?)operation.Attribute("SearchScope"));
        Assert.Equal("true", (string?)operation.Attribute("ReturnFullContactData"));
        Assert.Equal("نمونه & test", (string?)operation.Element(Messages + "UnresolvedEntry"));
    }

    [Fact]
    public async Task MissingPreviewPropertyRetriesWithoutPreview()
    {
        using var exchange = new FixtureExchange(Error("FindItem", "ErrorInvalidPropertyRequest"),
            Xml("find-messages", document => document.Descendants(Types + "Preview").Remove()));

        var result = await exchange.Gateway.FindMessagesAsync(exchange.Credential, new(FolderReference.Inbox, 1), TestToken);

        Assert.Empty(Assert.Single(result.Items).Preview);
        Assert.Contains("item:Preview", Fields(AssertRequest(exchange, 0, "FindItem")));
        Assert.DoesNotContain("item:Preview", Fields(AssertRequest(exchange, 1, "FindItem")));
    }

    [Fact]
    public async Task EmptyFolderPageCanOmitTheItemsElement()
    {
        using var exchange = new FixtureExchange(Xml("find-messages", document =>
        {
            var root = document.Descendants(Messages + "RootFolder").Single();
            root.SetAttributeValue("TotalItemsInView", 0);
            root.SetAttributeValue("IncludesLastItemInRange", true);
            root.Element(Types + "Items")!.Remove();
        }));

        var result = await exchange.Gateway.FindMessagesAsync(exchange.Credential, new(FolderReference.Inbox, 5), TestToken);

        Assert.Empty(result.Items);
        Assert.Equal(0, result.TotalInView);
        Assert.Null(result.NextOffset);
    }

    [Fact]
    public async Task InvalidSchemaRetriesWithDocumentedCompatibilityVersion()
    {
        using var exchange = new FixtureExchange(Xml("schema-fault", status: HttpStatusCode.InternalServerError),
            Xml("find-messages"));

        await exchange.Gateway.FindMessagesAsync(exchange.Credential, new(FolderReference.Inbox, 1), TestToken);

        AssertRequest(exchange, 0, "FindItem");
        AssertRequest(exchange, 1, "FindItem", "Exchange2013_SP1");
    }

    private static XElement AssertRequest(
        FixtureExchange exchange, int index, string operationName, string version = "Exchange2016")
    {
        var request = exchange.Transport.Requests[index];
        Assert.Equal(FixtureExchange.Endpoint, request.Uri);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal($"\"{Messages}/{operationName}\"", request.Action);
        Assert.Equal("text/xml; charset=utf-8", request.ContentType);
        Assert.Equal(Soap + "Envelope", request.Xml.Name);
        var header = request.Xml.Element(Soap + "Header")!;
        Assert.Equal(version, (string?)header.Element(Types + "RequestServerVersion")?.Attribute("Version"));
        Assert.Equal("Iran Standard Time", (string?)header.Element(Types + "TimeZoneContext")?
            .Element(Types + "TimeZoneDefinition")?.Attribute("Id"));
        var operation = Assert.Single(request.Xml.Element(Soap + "Body")!.Elements());
        Assert.Equal(Messages + operationName, operation.Name);
        return operation;
    }

    private static string? FolderId(XElement operation, string field) =>
        (string?)operation.Element(Messages + field)?.Element(Types + "DistinguishedFolderId")?.Attribute("Id");

    private static string[] Fields(XElement operation) =>
        operation.Descendants(Types + "FieldURI").Select(field => (string)field.Attribute("FieldURI")!).ToArray();

    internal static Func<FixtureRequest, HttpResponseMessage> Xml(
        string name, Action<XDocument>? modify = null, HttpStatusCode status = HttpStatusCode.OK) =>
        _ =>
        {
            var fixture = XDocument.Load(Path.Combine(AppContext.BaseDirectory, "Fixtures", $"{name}.xml"));
            modify?.Invoke(fixture);
            return new HttpResponseMessage(status)
            {
                Content = new StringContent(fixture.ToString(SaveOptions.DisableFormatting), Encoding.UTF8, "text/xml")
            };
        };

    internal static Func<FixtureRequest, HttpResponseMessage> Error(string operation, string code) =>
        _ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(Envelope(
                new XElement(Messages + (operation + "Response"),
                    new XElement(Messages + "ResponseMessages",
                        new XElement(Messages + (operation + "ResponseMessage"),
                            new XAttribute("ResponseClass", "Error"),
                            new XElement(Messages + "ResponseCode", code),
                            new XElement(Messages + "MessageText", "Synthetic private detail")))),
                "Exchange2016", "Iran Standard Time").ToString(), Encoding.UTF8, "text/xml")
        };
}

internal sealed class FixtureExchange : IDisposable
{
    private readonly EwsHttpClientFactory _factory;
    public static Uri Endpoint { get; } = new("https://exchange.example.invalid/EWS/Exchange.asmx");

    public FixtureExchange(params Func<FixtureRequest, HttpResponseMessage>[] responses)
        : this(ReadOptions(), responses)
    {
    }

    public FixtureExchange(EwsOptions options, params Func<FixtureRequest, HttpResponseMessage>[] responses)
    {
        Transport = new FixtureTransport(responses);
        _factory = new EwsHttpClientFactory(options, TimeProvider.System,
            _ => new HttpClient(Transport, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan });
        var configured = Options.Create(options);
        var soap = new EwsSoapClient(configured, Options.Create(new EwsTimeZoneOptions { TimeZone = "Asia/Tehran" }), _factory);
        Gateway = new ExchangeGateway(soap, configured);
    }

    public EwsCredential Credential { get; } = new(Guid.NewGuid(), Guid.NewGuid(), @"EXAMPLE\fixture-user", "fixture-credential");
    public FixtureTransport Transport { get; }
    public ExchangeGateway Gateway { get; }

    public static EwsOptions ReadOptions(int retries = 0, int minimumThroughput = 10, int maxResponseBytes = 16384) =>
        new()
        {
            Url = Endpoint,
            DefaultDomain = "EXAMPLE",
            ServerVersion = "Exchange2016",
            RequestTimeoutSeconds = 2,
            TotalTimeoutSeconds = 5,
            HandlerLifetimeMinutes = 10,
            HandlerCacheCapacity = 2,
            MaxReadRetries = retries,
            ReadRetryBaseDelayMilliseconds = 1,
            CircuitSamplingSeconds = 30,
            CircuitFailureRatio = 0.5,
            CircuitMinimumThroughput = minimumThroughput,
            CircuitBreakSeconds = 15,
            MaxResponseBytes = maxResponseBytes,
            FolderPageSize = 2,
            MaxFolderPages = 3,
            DirectoryResultLimit = 20
        };

    public void Dispose()
    {
        _factory.Dispose();
        Transport.Dispose();
    }
}

internal sealed record FixtureRequest(Uri? Uri, HttpMethod Method, string Action, string? ContentType, XElement Xml);

internal sealed class FixtureTransport(Func<FixtureRequest, HttpResponseMessage>[] responses) : HttpMessageHandler
{
    public List<FixtureRequest> Requests { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var xml = XElement.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
        var captured = new FixtureRequest(request.RequestUri, request.Method, request.Headers.GetValues("SOAPAction").Single(),
            request.Content.Headers.ContentType?.ToString(), xml);
        var index = Requests.Count;
        Requests.Add(captured);
        Assert.True(index < responses.Length, "The EWS client made an unexpected request.");
        return responses[index](captured);
    }
}
