using System.Xml.Linq;
using LocalExchange.MailMcp.Infrastructure.Ews;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;

namespace LocalExchange.MailMcp.McpTests;

internal sealed class SyntheticEwsServer : IDisposable
{
    private const string ServicePath = "/EWS/Exchange.asmx";
    private const string FailurePath = "/denied";
    private const string SoapAction = "http://schemas.microsoft.com/exchange/services/2006/messages/";
    private readonly WireMockServer _mock = WireMockServer.Start();

    public SyntheticEwsServer()
    {
        var root = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "get-folder.xml"));
        var names = XDocument.Load(Path.Combine(AppContext.BaseDirectory, "Fixtures", "resolve-names.xml"));
        XNamespace types = "http://schemas.microsoft.com/exchange/services/2006/types";
        var first = names.Descendants(types + "Resolution").First();
        first.Descendants(types + "EmailAddress").Single().Value = "fixture@example.invalid";
        first.Element(types + "Contact")!.Add(new XElement(types + "Alias", "synthetic-mailbox"));
        Configure("GetFolder", root);
        Configure("ResolveNames", names.ToString());
        _mock.Given(Request.Create().WithPath(FailurePath).UsingPost())
            .RespondWith(Response.Create().WithStatusCode(401));
    }

    public void Bind(IServiceCollection services)
    {
        services.RemoveAll<EwsHttpClientFactory>();
        var host = new Uri(_mock.Urls.Single());
        services.AddSingleton(provider => new EwsHttpClientFactory(provider.GetRequiredService<IOptions<EwsOptions>>().Value,
            provider.GetRequiredService<TimeProvider>(), credential =>
            {
                var uri = new Uri(host, credential.Username.EndsWith("synthetic-lockout", StringComparison.Ordinal) ? FailurePath : ServicePath);
                return new HttpClient(new LoopbackOnly(uri)) { Timeout = Timeout.InfiniteTimeSpan };
            }));
    }

    public int DeniedRequests => _mock.LogEntries.Count(entry => entry.RequestMessage?.Path == FailurePath);

    private void Configure(string operation, string body) => _mock.Given(Request.Create().WithPath(ServicePath).UsingPost()
        .WithHeader("SOAPAction", "\"" + SoapAction + operation + "\""))
        .RespondWith(Response.Create().WithStatusCode(200).WithHeader("Content-Type", "text/xml").WithBody(body));

    public void Dispose() => _mock.Dispose();

    private sealed class LoopbackOnly(Uri uri) : DelegatingHandler(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (!uri.IsLoopback)
            {
                throw new InvalidOperationException("Tests may only use loopback.");
            }
            request.RequestUri = uri;
            return base.SendAsync(request, cancellationToken);
        }
    }
}
