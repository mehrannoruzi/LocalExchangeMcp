using System.Globalization;
using System.Net;
using System.Text;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using Ganss.Xss;

namespace LocalExchange.MailMcp.Application.Content;

public sealed record UntrustedBody(string Trust, string Format, string Text, bool Truncated, int TotalChars);

public sealed class BodyRenderer
{
    public const string ExternalContent = "untrusted_external_content";

    public static UntrustedBody Render(string html, string format, int maximum)
    {
        using var document = new HtmlParser().ParseDocument(html);
        foreach (var element in document.QuerySelectorAll("script,style,head,template,iframe,object,embed,[hidden],[aria-hidden='true']"))
        {
            element.Remove();
        }
        foreach (var element in document.QuerySelectorAll("[style]"))
        {
            var style = string.Concat((element.GetAttribute("style") ?? string.Empty).Where(c => !char.IsWhiteSpace(c)));
            if (style.Contains("display:none", StringComparison.OrdinalIgnoreCase)
                || style.Contains("visibility:hidden", StringComparison.OrdinalIgnoreCase)
                || style.Contains("font-size:0", StringComparison.OrdinalIgnoreCase))
            {
                element.Remove();
            }
        }

        var sanitizer = new HtmlSanitizer();
        sanitizer.AllowedTags.Remove("img");
        sanitizer.AllowedTags.Remove("style");
        sanitizer.AllowedAttributes.Remove("style");
        var sanitized = sanitizer.Sanitize(document.Body?.InnerHtml ?? string.Empty);
        using var body = new HtmlParser().ParseDocument(sanitized);
        var text = new StringBuilder();
        foreach (var child in body.Body?.ChildNodes ?? Enumerable.Empty<INode>())
        {
            RenderNode(child, text);
        }

        var plain = string.Join('\n', text.ToString().Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
        if (format == "html")
        {
            if (sanitized.Length <= maximum)
            {
                return Bound(sanitized, format, maximum);
            }
            var length = Math.Min(plain.Length, maximum);
            while (length > 0 && WebUtility.HtmlEncode(plain[..length]).Length > maximum)
            {
                length /= 2;
            }
            return new UntrustedBody(ExternalContent, format, WebUtility.HtmlEncode(Prefix(plain, length)), true, sanitized.Length);
        }
        return Bound(plain, format, maximum);
    }

    public static UntrustedBody Bound(string text, string format, int maximum) =>
        new(ExternalContent, format, Prefix(text, maximum), text.Length > maximum, text.Length);

    public static string Prefix(string text, int maximum)
    {
        if (text.Length <= maximum)
        {
            return text;
        }
        if (maximum > 0 && char.IsHighSurrogate(text[maximum - 1]))
        {
            maximum--;
        }
        return text[..maximum];
    }

    private static void RenderNode(INode node, StringBuilder text)
    {
        if (node is IText value)
        {
            text.Append(value.Data);
            return;
        }
        if (node is not IElement element)
        {
            return;
        }
        var tag = element.LocalName;
        var block = tag is "p" or "div" or "li" or "tr" or "blockquote" or "br" or "h1" or "h2" or "h3";
        if (block)
        {
            text.AppendLine();
        }
        foreach (var child in element.ChildNodes)
        {
            RenderNode(child, text);
        }
        if (tag == "a" && Uri.TryCreate(element.GetAttribute("href"), UriKind.Absolute, out var url)
            && url.Scheme is "http" or "https")
        {
            text.Append(" (").Append(url.AbsoluteUri).Append(')');
        }
        if (tag is "td" or "th")
        {
            text.Append(" | ");
        }
        if (block)
        {
            text.AppendLine();
        }
    }
}

public static class PersianDate
{
    public static string Format(DateTimeOffset value)
    {
        var calendar = new PersianCalendar();
        var date = value.DateTime;
        var result = FormattableString.Invariant(
            $"{calendar.GetYear(date):0000}/{calendar.GetMonth(date):00}/{calendar.GetDayOfMonth(date):00} {value:HH:mm}");
        return string.Concat(result.Select(c => char.IsAsciiDigit(c) ? (char)('۰' + c - '0') : c));
    }
}
