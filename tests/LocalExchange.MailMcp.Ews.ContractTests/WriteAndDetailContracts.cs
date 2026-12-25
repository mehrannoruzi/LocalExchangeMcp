using System.Net;
using System.Text;
using System.Xml.Linq;
using LocalExchange.MailMcp.Application.Abstractions;
using LocalExchange.MailMcp.Application.Exchange;
using Xunit;
using static LocalExchange.MailMcp.Infrastructure.Ews.EwsXml;
using static LocalExchange.MailMcp.Ews.ContractTests.ReadGatewayTests;

namespace LocalExchange.MailMcp.Ews.ContractTests;

public sealed class WriteAndDetailContracts
{
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;
    private static readonly ItemVersion Revision = new("fixture-object", "fixture-revision");
    private static readonly DateTimeOffset Start = new(2026, 11, 28, 8, 0, 0, TimeSpan.Zero);
    private static readonly string[] Attendees = ["fixture@example.invalid"];

    [Fact]
    public async Task MailWritesUseDraftsSentItemsAndRecoverableDelete()
    {
        using var fixture = new FixtureExchange(Ok("CreateItem", Item("Message")), Ok("SendItem"),
            Ok("MoveItem", Item("Message")), Ok("DeleteItem"), Ok("UpdateItem"));
        var cred = fixture.Credential;
        var created = await fixture.Gateway.CreateDraftAsync(cred, new DraftRequest(Attendees, [], [], "synthetic", "<p>م</p>", "High"), TestToken);
        await fixture.Gateway.SendDraftAsync(cred, created, TestToken);
        await fixture.Gateway.MoveAsync(cred, created.Id, FolderReference.Inbox, TestToken);
        await fixture.Gateway.DeleteAsync(cred, created.Id, TestToken);
        await fixture.Gateway.SetReadStateAsync(cred, created.Id, "fixture-revision", true, TestToken);
        Assert.Equal("SaveOnly", (string?)Request(fixture, 0).Attribute("MessageDisposition"));
        Assert.Equal("drafts", (string?)Request(fixture, 0).Descendants(Types + "DistinguishedFolderId").Single().Attribute("Id"));
        Assert.Equal("true", (string?)Request(fixture, 1).Attribute("SaveItemToFolder"));
        Assert.Equal("sentitems", (string?)Request(fixture, 1).Descendants(Types + "DistinguishedFolderId").Single().Attribute("Id"));
        Assert.Equal("fixture-revision", (string?)Request(fixture, 1).Descendants(Types + "ItemId").Single().Attribute("ChangeKey"));
        Assert.Equal("MoveItem", Request(fixture, 2).Name.LocalName);
        Assert.Equal("MoveToDeletedItems", (string?)Request(fixture, 3).Attribute("DeleteType"));
        Assert.Equal("true", (string?)Request(fixture, 4).Descendants(Types + "IsRead").Single());
    }

    [Fact]
    public async Task AttachmentAndConversationParseEwsResponses()
    {
        using var fixture = new FixtureExchange(Ok("GetAttachment", new XElement(Messages + "Attachments",
                new XElement(Types + "FileAttachment", new XElement(Types + "Name", "fixture.txt"),
                    new XElement(Types + "ContentType", "text/plain"), new XElement(Types + "Size", 3),
                    new XElement(Types + "Content", "YWJj")))),
            Ok("GetConversationItems", new XElement(Messages + "Conversation", new XElement(Types + "ConversationNodes",
                new XElement(Types + "ConversationNode", new XElement(Types + "Items", new XElement(Types + "Message", Id())))))),
            Xml("get-message"));
        var attachment = await fixture.Gateway.GetAttachmentAsync(fixture.Credential, "fixture-attachment", 10, TestToken);
        var thread = await fixture.Gateway.GetConversationAsync(fixture.Credential, "fixture-thread", 20, TestToken);
        Assert.Equal("abc", Encoding.UTF8.GetString(attachment.Bytes!));
        Assert.Equal("GetAttachment", Request(fixture, 0).Name.LocalName);
        Assert.Equal("fixture-thread", (string?)Request(fixture, 1).Descendants(Types + "ConversationId").Single().Attribute("Id"));
        Assert.Contains("متن", Assert.Single(thread).BodyHtml, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CalendarWritesEncodeNotificationChoiceAndAvailabilityOrder()
    {
        using var fixture = new FixtureExchange(_ => Response(new XElement(Messages + "GetUserAvailabilityResponse",
            new XElement(Messages + "FreeBusyResponseArray", new XElement(Messages + "FreeBusyResponse",
                new XElement(Messages + "ResponseMessage", new XElement(Messages + "ResponseCode", "NoError")),
                new XElement(Messages + "FreeBusyView", new XElement(Types + "MergedFreeBusy", "0123")))))),
            Ok("GetItem", new XElement(Messages + "Items", new XElement(Types + "CalendarItem", Id(),
                new XElement(Types + "Start", "2026-11-28T08:00:00Z"), new XElement(Types + "End", "2026-11-28T09:00:00Z")))),
            Ok("CreateItem", Item("CalendarItem")), Ok("UpdateItem", Item("CalendarItem")), Ok("CreateItem"), Ok("CreateItem"));
        var cred = fixture.Credential;
        var availability = await fixture.Gateway.AvailabilityAsync(cred, Attendees, Start, Start.AddHours(1), 15, TestToken);
        var detail = await fixture.Gateway.GetEventAsync(cred, Revision.Id, false, TestToken);
        var change = new CalendarChange("synthetic", Start, Start.AddHours(1), null, null, false, 15, "busy", Attendees, []);
        var created = await fixture.Gateway.CreateEventAsync(cred, change, true, TestToken);
        await fixture.Gateway.UpdateEventAsync(cred, created, change, false, TestToken);
        await fixture.Gateway.CancelEventAsync(cred, created, "synthetic", true, TestToken);
        await fixture.Gateway.RespondAsync(cred, created, "accept", null, false, TestToken);
        Assert.Equal("0123", Assert.Single(availability));
        Assert.Equal(Start, detail.Summary.Start);
        Assert.Equal("15", (string?)Request(fixture, 0).Descendants(Types + "MergedFreeBusyIntervalInMinutes").Single());
        Assert.Equal("SendToAllAndSaveCopy", (string?)Request(fixture, 2).Attribute("SendMeetingInvitations"));
        Assert.Equal("SendToNone", (string?)Request(fixture, 3).Attribute("SendMeetingInvitationsOrCancellations"));
        Assert.Single(Request(fixture, 4).Descendants(Types + "CancelCalendarItem"));
        Assert.Single(Request(fixture, 5).Descendants(Types + "AcceptItem"));
        Assert.Equal("SaveOnly", (string?)Request(fixture, 5).Attribute("MessageDisposition"));
    }

    private static XElement Request(FixtureExchange fixture, int index) =>
        fixture.Transport.Requests[index].Xml.Element(Soap + "Body")!.Elements().Single();

    private static XElement Id() => new(Types + "ItemId", new XAttribute("Id", Revision.Id), new XAttribute("ChangeKey", Revision.ChangeKey!));

    private static XElement Item(string type) => new(Messages + "Items", new XElement(Types + type, Id()));

    private static Func<FixtureRequest, HttpResponseMessage> Ok(string operation, XElement? content = null) =>
        _ => Response(new XElement(Messages + (operation + "Response"), new XElement(Messages + "ResponseMessages",
            new XElement(Messages + (operation + "ResponseMessage"), new XAttribute("ResponseClass", "Success"),
                new XElement(Messages + "ResponseCode", "NoError"), content))));

    private static HttpResponseMessage Response(XElement value) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(Envelope(value, "Exchange2016", "Iran Standard Time").ToString(), Encoding.UTF8, "text/xml")
    };
}
