using System.Xml.Linq;

namespace LocalExchange.MailMcp.Infrastructure.Ews;

internal static class EwsXml
{
    public static readonly XNamespace Soap = "http://schemas.xmlsoap.org/soap/envelope/";
    public static readonly XNamespace Messages = "http://schemas.microsoft.com/exchange/services/2006/messages";
    public static readonly XNamespace Types = "http://schemas.microsoft.com/exchange/services/2006/types";
    public static readonly XNamespace Errors = "http://schemas.microsoft.com/exchange/services/2006/errors";

    public static XElement Envelope(XElement operation, string schemaVersion, string windowsTimeZone) =>
        new(Soap + "Envelope",
            new XAttribute(XNamespace.Xmlns + "soap", Soap),
            new XAttribute(XNamespace.Xmlns + "m", Messages),
            new XAttribute(XNamespace.Xmlns + "t", Types),
            new XElement(Soap + "Header",
                new XElement(Types + "RequestServerVersion", new XAttribute("Version", schemaVersion)),
                new XElement(Types + "TimeZoneContext",
                    new XElement(Types + "TimeZoneDefinition", new XAttribute("Id", windowsTimeZone)))),
            new XElement(Soap + "Body", operation));
}
