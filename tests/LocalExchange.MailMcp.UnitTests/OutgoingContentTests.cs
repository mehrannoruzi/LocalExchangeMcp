using LocalExchange.MailMcp.Application.Mail;
using Xunit;

namespace LocalExchange.MailMcp.UnitTests;

public sealed class OutgoingContentTests
{
    [Fact]
    public void RendersMarkdownAndSignatureWithoutActiveContent()
    {
        var html = MailboxWriter.Html("""
            **درود دوست عزیز**

            - آزمایش اول
            - [راهنما](https://example.test/guide)

            ![tracking](https://example.test/image.png)
            <script>unsafe</script>
            """, "<p>امضا</p><img src='https://example.test/signature.png'>");

        Assert.Contains("dir=\"rtl\"", html);
        Assert.Contains("<strong>درود دوست عزیز</strong>", html);
        Assert.Contains("<ul>", html);
        Assert.Contains("href=\"https://example.test/guide\"", html);
        Assert.Contains("<p>امضا</p>", html);
        Assert.DoesNotContain("<script", html);
        Assert.DoesNotContain("<img", html);
    }
}
