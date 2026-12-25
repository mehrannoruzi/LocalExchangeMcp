using System.Xml.Linq;
using LocalExchange.MailMcp.Application.Abstractions;
using LocalExchange.MailMcp.Application.Exchange;
using static LocalExchange.MailMcp.Infrastructure.Ews.EwsXml;

namespace LocalExchange.MailMcp.Infrastructure.Ews;

internal sealed partial class ExchangeGateway : IExchangeMailWriter
{
    public async Task<ItemVersion> CreateDraftAsync(EwsCredential credential, DraftRequest draft, CancellationToken cancellationToken)
    {
        var fields = draft.SourceId is null ? new XElement(Types + "Message",
            new XElement(Types + "Subject", draft.Subject), FormatBody("Body", draft.Html),
            new XElement(Types + "Importance", draft.Importance),
            Recipients("ToRecipients", draft.To), Recipients("CcRecipients", draft.Cc), Recipients("BccRecipients", draft.Bcc))
            : new XElement(Types + draft.Action!,
                draft.Action == "ForwardItem" ? Recipients("ToRecipients", draft.To) : null,
                draft.Action == "ForwardItem" ? Recipients("CcRecipients", draft.Cc) : null,
                new XElement(Types + "ReferenceItemId", new XAttribute("Id", draft.SourceId),
                    draft.SourceChangeKey is null ? null : new XAttribute("ChangeKey", draft.SourceChangeKey)),
                FormatBody("NewBodyContent", draft.Html));
        var response = await soap.WriteAsync(credential, new XElement(Messages + "CreateItem",
            new XAttribute("MessageDisposition", "SaveOnly"), StoredFolder("drafts"),
            new XElement(Messages + "Items", fields)), cancellationToken).ConfigureAwait(false);
        var created = ReadItemVersion(response);
        if (draft.SourceId is not null && draft.Action != "ForwardItem" && draft.Cc.Length > 0)
        {
            var current = await GetMessageAsync(credential, created.Id, BodyFormat.Html, cancellationToken).ConfigureAwait(false);
            var addresses = current.Cc.Select(person => person.Email).OfType<string>().Concat(draft.Cc)
                .Distinct(StringComparer.OrdinalIgnoreCase);
            var change = new XElement(Types + "SetItemField", Field("message:CcRecipients"),
                new XElement(Types + "Message", Recipients("CcRecipients", addresses)));
            var updated = await soap.WriteAsync(credential, new XElement(Messages + "UpdateItem",
                new XAttribute("ConflictResolution", "NeverOverwrite"), new XAttribute("MessageDisposition", "SaveOnly"),
                new XElement(Messages + "ItemChanges", new XElement(Types + "ItemChange",
                    ItemId(created.Id, current.Summary.ChangeKey), new XElement(Types + "Updates", change)))),
                cancellationToken).ConfigureAwait(false);
            created = ReadItemVersion(updated);
        }
        return created;
    }

    public async Task SendDraftAsync(EwsCredential credential, ItemVersion draft, CancellationToken cancellationToken)
    {
        await soap.WriteAsync(credential, new XElement(Messages + "SendItem", new XAttribute("SaveItemToFolder", true),
            new XElement(Messages + "ItemIds", ItemId(draft.Id, draft.ChangeKey)), StoredFolder("sentitems")), cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<string> MoveAsync(EwsCredential credential, string id, FolderReference destination, CancellationToken cancellationToken)
    {
        var response = await soap.WriteAsync(credential, new XElement(Messages + "MoveItem",
            new XElement(Messages + "ToFolderId",
                new XElement(Types + (destination.IsDistinguished ? "DistinguishedFolderId" : "FolderId"), new XAttribute("Id", destination.Id))),
            new XElement(Messages + "ItemIds", ItemId(id))), cancellationToken).ConfigureAwait(false);
        return ReadItemVersion(response).Id;
    }

    public async Task DeleteAsync(EwsCredential credential, string id, CancellationToken cancellationToken)
    {
        await soap.WriteAsync(credential, new XElement(Messages + "DeleteItem",
            new XAttribute("DeleteType", "MoveToDeletedItems"),
            new XAttribute("SendMeetingCancellations", "SendToNone"),
            new XElement(Messages + "ItemIds", ItemId(id))), cancellationToken).ConfigureAwait(false);
    }

    private static XElement StoredFolder(string id) =>
        new(Messages + "SavedItemFolderId", new XElement(Types + "DistinguishedFolderId", new XAttribute("Id", id)));
    private static XElement FormatBody(string name, string html) => new(Types + name, new XAttribute("BodyType", "HTML"), html);
    private static XElement? Recipients(string name, IEnumerable<string> addresses)
    {
        var mailboxes = addresses.Select(Mailbox).ToArray();
        return mailboxes.Length == 0 ? null : new XElement(Types + name, mailboxes);
    }
    private static XElement Mailbox(string address) => new(Types + "Mailbox", new XElement(Types + "EmailAddress", address));

    private static ItemVersion ReadItemVersion(EwsResponse response)
    {
        var item = response.Message.Element(Messages + "Items")?.Elements().FirstOrDefault()?.Element(Types + "ItemId");
        return item?.Attribute("Id")?.Value is { Length: > 0 } id
            ? new ItemVersion(id, (string?)item.Attribute("ChangeKey"))
            : throw new ExchangeException(ExchangeFailure.Unexpected);
    }
}
