using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using LocalExchange.MailMcp.Application.Abstractions;
using LocalExchange.MailMcp.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ModelContextProtocol.Client;
using Testcontainers.MsSql;
using Testcontainers.Redis;
using Xunit;

namespace LocalExchange.MailMcp.McpTests;

[CollectionDefinition("OAuth environment", DisableParallelization = true)]
public sealed class OAuthProcessIsolation;

[Collection("OAuth environment")]
public sealed partial class OAuthFlowTests
{
    private static readonly Uri Issuer = new("https://localhost/");
    private static readonly string[] RedirectUris = ["http://127.0.0.1:49153/callback"];
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task DynamicRegistrationPkceLoginMcpAndRefreshUseAnIsolatedMailbox()
    {
        await using var sql = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-latest").Build();
        await using var redis = new RedisBuilder("redis:7").Build();
        await Task.WhenAll(sql.StartAsync(TestToken), redis.StartAsync(TestToken));
        var sqlSettings = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(sql.GetConnectionString()) { InitialCatalog = "LocalExchangeMailMcpTest" };
        var certificates = Directory.CreateTempSubdirectory("localexchange-mail-tls-test-");
        using var certificateFiles = new TestCertificateDirectory(certificates);
        var certificatePassword = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        using var environment = new OAuthEnvironment(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["OAuth__Enabled"] = "true", ["OAuth__UseEphemeralKeys"] = "false", ["OAuth__Issuer"] = Issuer.AbsoluteUri,
            ["Server__PublicBaseUrl"] = Issuer.AbsoluteUri, ["ConnectionStrings__Sql"] = sqlSettings.ConnectionString,
            ["ConnectionStrings__Redis"] = redis.GetConnectionString(),
            ["OAuth__SigningCertificatePath"] = certificateFiles.Create("signing", X509KeyUsageFlags.DigitalSignature, certificatePassword),
            ["OAuth__SigningCertificatePassword"] = certificatePassword,
            ["OAuth__EncryptionCertificatePath"] = certificateFiles.Create("encryption", X509KeyUsageFlags.KeyEncipherment, certificatePassword),
            ["OAuth__EncryptionCertificatePassword"] = certificatePassword,
            ["DataProtection__KeyProtectionCertificatePath"] = certificateFiles.Create("dp", X509KeyUsageFlags.KeyEncipherment, certificatePassword),
            ["DataProtection__KeyProtectionCertificatePassword"] = certificatePassword
        });
        await ApplyMigrationsAsync();
        using var exchange = new SyntheticEwsServer();
        using var factory = new WebApplicationFactory<Program>();
        using var host = factory.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Production");
            builder.ConfigureServices(exchange.Bind);
        });
        using var http = host.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = Issuer, AllowAutoRedirect = false });
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var identifiers = scope.ServiceProvider.GetRequiredService<IIdShortener>();
            var left = Guid.NewGuid();
            var right = Guid.NewGuid();
            var id = await identifiers.GetOrCreateAsync(left, "m", "synthetic-full", TestToken);
            Assert.Equal("synthetic-full", await identifiers.ResolveAsync(left, id, TestToken));
            Assert.Null(await identifiers.ResolveAsync(right, id, TestToken));
        }

        using var unauthorized = await http.PostAsync(new Uri(Issuer, "/mcp"), null, TestToken);
        Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
        Assert.Contains("resource_metadata", unauthorized.Headers.GetValues("WWW-Authenticate").Single(), StringComparison.Ordinal);
        var metadata = await http.GetFromJsonAsync<JsonElement>(new Uri(Issuer, "/.well-known/oauth-authorization-server"), TestToken);
        var protectedResource = await http.GetFromJsonAsync<JsonElement>(new Uri(Issuer, "/.well-known/oauth-protected-resource"), TestToken);
        Assert.Equal(metadata.GetProperty("issuer").GetString(), protectedResource.GetProperty("authorization_servers")[0].GetString());
        Assert.True(metadata.GetProperty("authorization_response_iss_parameter_supported").GetBoolean());
        Assert.Equal("S256", Assert.Single(metadata.GetProperty("code_challenge_methods_supported").EnumerateArray()).GetString());
        using var registration = await http.PostAsJsonAsync(new Uri(Issuer, "/oauth/register"),
            new { client_name = "Synthetic client", redirect_uris = RedirectUris, token_endpoint_auth_method = "none" }, TestToken);
        Assert.Equal(HttpStatusCode.Created, registration.StatusCode);
        var registrationData = await registration.Content.ReadFromJsonAsync<JsonElement>(TestToken);
        var idValue = registrationData.GetProperty("client_id").GetString()!;
        var verifier = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var challenge = WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var arguments = new Dictionary<string, string?>
        {
            ["client_id"] = idValue, ["redirect_uri"] = RedirectUris[0], ["response_type"] = "code",
            ["scope"] = "mail.read offline_access", ["state"] = "synthetic-state",
            ["code_challenge"] = challenge, ["code_challenge_method"] = "S256",
            ["resource"] = new Uri(Issuer, "/mcp").AbsoluteUri
        };
        var authorize = new Uri(Issuer, QueryHelpers.AddQueryString("/oauth/authorize", arguments));
        var login = await http.GetStringAsync(authorize, TestToken);
        Assert.Contains("name=\"password\"", login, StringComparison.Ordinal);
        var decline = Form(login);
        decline.RemoveAll(field => field.Key == "step");
        decline.Add(new("step", "deny"));
        using var declined = await PostForm(http, "/oauth/authorize", decline);
        Assert.Equal(HttpStatusCode.Redirect, declined.StatusCode);
        var rejection = QueryHelpers.ParseQuery(declined.Headers.Location!.Query);
        Assert.Equal("access_denied", rejection["error"].ToString());
        Assert.Equal(Issuer.AbsoluteUri, rejection["iss"].ToString());
        for (var attempt = 0; attempt < 4; attempt++)
        {
            var fields = Form(login);
            fields.Add(new("username", "synthetic-lockout"));
            fields.Add(new("password", "synthetic-invalid"));
            using var locked = await PostForm(http, "/oauth/authorize", fields);
            Assert.Equal(attempt == 3 ? HttpStatusCode.TooManyRequests : HttpStatusCode.OK, locked.StatusCode);
        }
        Assert.Equal(3, exchange.DeniedRequests);
        const string fakePassword = "synthetic-credential-for-flow";
        var first = Form(login);
        first.Add(new("username", "synthetic-mailbox"));
        first.Add(new("password", fakePassword));
        using var consent = await PostForm(http, "/oauth/authorize", first);
        Assert.Equal(HttpStatusCode.OK, consent.StatusCode);
        var second = Form(await consent.Content.ReadAsStringAsync(TestToken));
        second.Add(new("step", "consent"));
        second.Add(new("approved", "mail.read"));
        second.Add(new("approved", "offline_access"));
        using var authorized = await PostForm(http, "/oauth/authorize", second);
        Assert.Equal(HttpStatusCode.Redirect, authorized.StatusCode);
        var redirect = QueryHelpers.ParseQuery(authorized.Headers.Location!.Query);
        Assert.Equal("synthetic-state", redirect["state"].ToString());
        Assert.Equal(Issuer.AbsoluteUri, redirect["iss"].ToString());
        var token = await GetToken(http, new()
        {
            ["grant_type"] = "authorization_code", ["code"] = redirect["code"].ToString(),
            ["code_verifier"] = verifier, ["client_id"] = idValue, ["redirect_uri"] = RedirectUris[0],
            ["resource"] = new Uri(Issuer, "/mcp").AbsoluteUri
        });
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.GetProperty("access_token").GetString());
        await using (var client = await McpClient.CreateAsync(new HttpClientTransport(
            new HttpClientTransportOptions { Endpoint = new Uri(Issuer, "/mcp") }, http), cancellationToken: TestToken))
        {
            var call = await client.CallToolAsync("account_whoami", cancellationToken: TestToken);
            Assert.False(call.IsError ?? false);
            Assert.Equal("fixture@example.invalid", call.StructuredContent!.Value.GetProperty("email").GetString());
        }
        http.DefaultRequestHeaders.Authorization = null;
        var firstRefresh = token.GetProperty("refresh_token").GetString();
        var refreshed = await GetToken(http, new()
        {
            ["grant_type"] = "refresh_token", ["refresh_token"] = firstRefresh!, ["client_id"] = idValue
        });
        Assert.NotEqual(firstRefresh, refreshed.GetProperty("refresh_token").GetString());
        await using var verification = host.Services.CreateAsyncScope();
        var database = verification.ServiceProvider.GetRequiredService<MailMcpDbContext>();
        var stored = await database.MailboxUsers.SingleAsync(TestToken);
        Assert.DoesNotContain(fakePassword, stored.PasswordCiphertext, StringComparison.Ordinal);
        Assert.Contains("encryptedSecret", (await database.DataProtectionKeys.SingleAsync(TestToken)).Xml, StringComparison.Ordinal);
    }

    private sealed class TestCertificateDirectory(DirectoryInfo directory) : IDisposable
    {
        public string Create(string name, X509KeyUsageFlags keyUsage, string password)
        {
            using var key = RSA.Create(2048);
            var request = new CertificateRequest("CN=localexchange-mail-test-" + name, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            request.CertificateExtensions.Add(new X509KeyUsageExtension(keyUsage, critical: true));
            var now = DateTimeOffset.UtcNow;
            using var certificate = request.CreateSelfSigned(now.AddMinutes(-1), now.AddDays(1));
            var file = Path.Combine(directory.FullName, name + ".pfx");
            File.WriteAllBytes(file, certificate.Export(X509ContentType.Pkcs12, password));
            return file;
        }

        public void Dispose()
        {
            foreach (var file in directory.EnumerateFiles("*.pfx"))
            {
                file.Delete();
            }
            directory.Delete();
        }
    }

    private static async Task ApplyMigrationsAsync()
    {
        var start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.ArgumentList.Add(typeof(Program).Assembly.Location);
        start.ArgumentList.Add("--migrate");
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync(TestToken);
        var errors = process.StandardError.ReadToEndAsync(TestToken);
        await process.WaitForExitAsync(TestToken);
        Assert.True(process.ExitCode == 0, await errors);
        Assert.Contains("Database migrations applied.", await output, StringComparison.Ordinal);
    }

    private static async Task<JsonElement> GetToken(HttpClient http, Dictionary<string, string> values)
    {
        using var response = await PostForm(http, "/oauth/token", values);
        var data = await response.Content.ReadFromJsonAsync<JsonElement>(TestToken);
        Assert.True(response.IsSuccessStatusCode, data.TryGetProperty("error", out var error) ? error.GetString() : null);
        return data;
    }

    private static Task<HttpResponseMessage> PostForm(HttpClient http, string path, IEnumerable<KeyValuePair<string, string>> fields) =>
        http.PostAsync(new Uri(Issuer, path), new FormUrlEncodedContent(fields), TestToken);

    private static List<KeyValuePair<string, string>> Form(string html) =>
        HiddenInputs().Matches(html).Select(input => new KeyValuePair<string, string>(
            WebUtility.HtmlDecode(input.Groups[1].Value), WebUtility.HtmlDecode(input.Groups[2].Value))).ToList();

    [GeneratedRegex("<input type=\"hidden\" name=\"([^\"]+)\" value=\"([^\"]*)\">")]
    private static partial Regex HiddenInputs();

    private sealed class OAuthEnvironment : IDisposable
    {
        private readonly Dictionary<string, string?> _previous = new(StringComparer.Ordinal);

        public OAuthEnvironment(Dictionary<string, string> values)
        {
            foreach (var (key, value) in values)
            {
                _previous[key] = Environment.GetEnvironmentVariable(key);
                Environment.SetEnvironmentVariable(key, value);
            }
        }

        public void Dispose()
        {
            foreach (var (key, value) in _previous)
            {
                Environment.SetEnvironmentVariable(key, value);
            }
        }
    }
}
