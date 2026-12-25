using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json.Serialization;
using LocalExchange.MailMcp.Application.Exchange;
using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using OpenIddict.Abstractions;
using OpenIddict.Server.AspNetCore;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace LocalExchange.MailMcp.Identity;

public static class OAuthEndpoints
{
    private const string OAuthScheme = OpenIddictServerAspNetCoreDefaults.AuthenticationScheme;
    private static readonly string[] Parameters =
        ["client_id", "redirect_uri", "response_type", "scope", "state", "code_challenge", "code_challenge_method", "resource"];
    private static readonly string[] BearerMethods = ["header"];
    private static readonly string[] RegistrationGrants = ["authorization_code", "refresh_token"];
    private static readonly string[] RegistrationResponses = ["code"];

    public static void MapMailIdentity(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/.well-known/oauth-protected-resource", Metadata);
        endpoints.MapGet("/.well-known/oauth-protected-resource/{**resourcePath}", Metadata);
        endpoints.MapPost("/oauth/register", RegisterAsync);
        endpoints.MapMethods("/oauth/authorize", ["GET", "POST"], AuthorizeAsync);
        endpoints.MapPost("/oauth/token", ExchangeAsync);
        endpoints.MapGet("/account", AccountAsync);
        endpoints.MapPost("/account", DisconnectAsync);
    }

    private static IResult Metadata(IConfiguration config) => Results.Json(new
    {
        resource = Resource(config), authorization_servers = new[] { config["OAuth:Issuer"] },
        scopes_supported = OpenIddictSetup.MailScopes.Append(Scopes.OfflineAccess),
        bearer_methods_supported = BearerMethods
    });

    private static async Task<IResult> RegisterAsync(Registration request, HttpContext context,
        IConfiguration config, OAuthRateLimits rate, IOpenIddictApplicationManager applications, CancellationToken token)
    {
        if (!await rate.AllowRegistrationAsync(Ip(context), token).ConfigureAwait(false))
        {
            return Results.Json(new { error = "slow_down" }, statusCode: 429);
        }
        var name = string.IsNullOrWhiteSpace(request.ClientName) ? "MCP client" : request.ClientName.Trim();
        if (name.Length > 100 || name.Any(char.IsControl) || request.RedirectUris is not { Length: > 0 and <= 5 }
            || request.Method is not (null or "none")
            || request.GrantTypes?.Any(value => value is not ("authorization_code" or "refresh_token")) == true
            || request.ResponseTypes?.Any(value => value != "code") == true
            || request.RedirectUris.Any(value => !IsAllowedRedirect(value, config)))
        {
            return Results.BadRequest(new { error = "invalid_client_metadata" });
        }
        var client = new OpenIddictApplicationDescriptor
            { ClientId = "mcp-" + Guid.NewGuid().ToString("N"), DisplayName = name, ClientType = ClientTypes.Public,
              ConsentType = ConsentTypes.Explicit };
        foreach (var redirect in request.RedirectUris)
        {
            client.RedirectUris.Add(new Uri(redirect));
        }
        client.Permissions.UnionWith([Permissions.Endpoints.Authorization, Permissions.Endpoints.Token,
            Permissions.Endpoints.Revocation, Permissions.GrantTypes.AuthorizationCode, Permissions.GrantTypes.RefreshToken,
            Permissions.ResponseTypes.Code]);
        client.Permissions.UnionWith(OpenIddictSetup.MailScopes.Select(scope => Permissions.Prefixes.Scope + scope));
        client.AddResourcePermissions(Resource(config));
        await applications.CreateAsync(client, token).ConfigureAwait(false);
        OAuthMetrics.Increment("register");
        return Results.Json(new { client_id = client.ClientId, client_name = name, redirect_uris = request.RedirectUris,
            token_endpoint_auth_method = "none", grant_types = RegistrationGrants,
            response_types = RegistrationResponses }, statusCode: 201);
    }

    private static bool IsAllowedRedirect(string value, IConfiguration config)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0)
        {
            return false;
        }
        var allowed = config.GetSection("OAuth:AllowedRedirectUriPrefixes").Get<string[]>() ?? [];
        return uri.Scheme == "https" ? allowed.Contains(value, StringComparer.Ordinal)
            : uri.Scheme == "http" && !uri.IsDefaultPort && uri.Host is "127.0.0.1" or "localhost"
              && allowed.Contains("http://" + uri.Host + ":", StringComparer.Ordinal);
    }

    private static async Task<IResult> AuthorizeAsync(HttpContext context, IConfiguration config, IAntiforgery csrf,
        MailboxCredentials credentials, OAuthRateLimits rate, IDataProtectionProvider protection,
        IOpenIddictApplicationManager applications, CancellationToken token)
    {
        var request = context.GetOpenIddictServerRequest();
        if (request?.ClientId is not { } clientId || request.CodeChallengeMethod != CodeChallengeMethods.Sha256
            || (request.GetParameter("resource").ToString() is { Length: > 0 } target && target != Resource(config)))
        {
            return Results.BadRequest(new { error = "invalid_request" });
        }
        var registration = await applications.FindByClientIdAsync(clientId, token).ConfigureAwait(false);
        var client = registration is null ? "MCP" : await applications.GetDisplayNameAsync(registration, token).ConfigureAwait(false);
        var values = string.Concat(Parameters.Select(name => Hidden(name, request.GetParameter(name).ToString())));
        if (HttpMethods.IsGet(context.Request.Method))
        {
            return LoginPage(context, csrf, values, client, null);
        }
        if (!await csrf.IsRequestValidAsync(context).ConfigureAwait(false))
        {
            return Results.BadRequest("درخواست ورود معتبر نیست.");
        }
        var form = await context.Request.ReadFormAsync(token).ConfigureAwait(false);
        var binding = string.Join('|', Parameters.Select(name => Enc(request.GetParameter(name).ToString())));
        var ticket = protection.CreateProtector("LocalExchange.MailMcp.Consent.v1", binding).ToTimeLimitedDataProtector();
        if (form["step"] == "login")
        {
            var username = Normalize(form["username"].ToString(), config);
            var password = form["password"].ToString();
            if (username is null || password.Length is < 1 or > 1024)
            {
                return LoginPage(context, csrf, values, client, "نام کاربری یا رمز معتبر نیست.");
            }
            if (!await rate.AllowLoginAsync(username, Ip(context), token).ConfigureAwait(false))
            {
                return Results.StatusCode(429);
            }
            try
            {
                var user = await credentials.LoginAsync(username, password, token).ConfigureAwait(false);
                OAuthMetrics.Increment("login_success");
                await rate.ClearUserAsync(username, token).ConfigureAwait(false);
                var proof = ticket.Protect(user.Id.ToString("N") + ":" + user.Revision.ToString("N"), TimeSpan.FromMinutes(5));
                return Page("تأیید دسترسی", "<form method=\"post\">" + Csrf(context, csrf) + values + Hidden("ticket", proof)
                    + string.Concat(request.GetScopes().Select(scope => $"<p><label><input type=\"checkbox\" name=\"approved\" value=\"{Enc(scope)}\" checked>{Enc(scope)}</label></p>"))
                    + "<button name=\"step\" value=\"consent\">تأیید</button> <button name=\"step\" value=\"deny\">رد</button></form>");
            }
            catch (ExchangeException)
            {
                OAuthMetrics.Increment("login_fail");
                return LoginPage(context, csrf, values, client, "ورود به Exchange انجام نشد.");
            }
        }
        if (form["step"] == "deny")
        {
            return Reject(Errors.AccessDenied);
        }
        if (form["step"] != "consent")
        {
            return Results.BadRequest();
        }
        string[] proofParts;
        try { proofParts = ticket.Unprotect(form["ticket"].ToString()).Split(':'); }
        catch (CryptographicException) { return Results.BadRequest("زمان تأیید پایان یافته است."); }
        if (proofParts.Length != 2 || !Guid.TryParseExact(proofParts[0], "N", out var id))
        {
            return Results.BadRequest();
        }
        var current = await credentials.GetAsync(id, token).ConfigureAwait(false);
        if (current.Version.ToString("N") != proofParts[1])
        {
            return Results.BadRequest();
        }
        var browser = new ClaimsIdentity([new Claim(Claims.Subject, proofParts[0])], OpenIddictSetup.BrowserScheme);
        await context.SignInAsync(OpenIddictSetup.BrowserScheme, new ClaimsPrincipal(browser)).ConfigureAwait(false);
        var identity = new ClaimsIdentity(OAuthScheme);
        identity.SetClaim(Claims.Subject, proofParts[0]);
        identity.SetClaim("mailmcp_client", clientId);
        identity.SetClaim("mailmcp_revision", proofParts[1]);
        identity.SetScopes(request.GetScopes().Where(scope => form["approved"].Contains(scope)));
        identity.SetResources(Resource(config));
        identity.SetDestinations(_ => [Destinations.AccessToken]);
        return Results.SignIn(new ClaimsPrincipal(identity), authenticationScheme: OAuthScheme);
    }

    private static async Task<IResult> ExchangeAsync(HttpContext context, MailboxCredentials credentials, CancellationToken token)
    {
        var result = await context.AuthenticateAsync(OAuthScheme).ConfigureAwait(false);
        var principal = result.Principal;
        if (!Guid.TryParseExact(principal?.GetClaim(Claims.Subject), "N", out var id))
        {
            return Reject(Errors.InvalidGrant);
        }
        try
        {
            var current = await credentials.GetAsync(id, token).ConfigureAwait(false);
            if (context.GetOpenIddictServerRequest()?.IsRefreshTokenGrantType() == true)
            {
                OAuthMetrics.Increment("refresh");
            }
            return current.Version.ToString("N") == principal!.GetClaim("mailmcp_revision")
                ? Results.SignIn(principal, authenticationScheme: OAuthScheme) : Reject(Errors.InvalidGrant);
        }
        catch (ExchangeException)
        {
            return Reject(Errors.InvalidGrant);
        }
    }

    private static IResult Reject(string code) => Results.Forbid(authenticationSchemes: [OAuthScheme],
        properties: new AuthenticationProperties(new Dictionary<string, string?>
            { [OpenIddictServerAspNetCoreConstants.Properties.Error] = code }));

    private static async Task<IResult> AccountAsync(HttpContext context, IAntiforgery csrf) =>
        (await context.AuthenticateAsync(OpenIddictSetup.BrowserScheme).ConfigureAwait(false)).Succeeded
            ? Page("مدیریت اتصال", "<form method=\"post\">" + Csrf(context, csrf) + "<button>قطع همهٔ اتصال‌ها</button></form>")
            : Results.Unauthorized();

    private static async Task<IResult> DisconnectAsync(HttpContext context, IAntiforgery csrf,
        MailboxCredentials credentials, CancellationToken token)
    {
        var auth = await context.AuthenticateAsync(OpenIddictSetup.BrowserScheme).ConfigureAwait(false);
        if (!Guid.TryParseExact(auth.Principal?.GetClaim(Claims.Subject), "N", out var id)
            || !await csrf.IsRequestValidAsync(context).ConfigureAwait(false))
        {
            return Results.Unauthorized();
        }
        await credentials.RevokeTokensAsync(id, null, token).ConfigureAwait(false);
        OAuthMetrics.Increment("revoke");
        await context.SignOutAsync(OpenIddictSetup.BrowserScheme).ConfigureAwait(false);
        return Page("قطع اتصال", "<p>اتصال‌ها قطع شدند.</p>");
    }

    private static IResult LoginPage(HttpContext context, IAntiforgery csrf, string values, string? client, string? error) =>
        Page("ورود به حساب سازمانی", $"<p>کلاینت {Enc(client)} درخواست اتصال دارد.</p><p>{Enc(error)}</p>" +
            "<form method=\"post\">" + Csrf(context, csrf) + values + Hidden("step", "login") +
            "<p><label>نام کاربری <input name=\"username\" autocomplete=\"username\" required></label></p>" +
            "<p><label>رمز عبور <input name=\"password\" type=\"password\" autocomplete=\"current-password\" required></label></p>" +
            "<button>ورود</button></form>");

    private static IResult Page(string title, string body) => Results.Content(
        $"<!doctype html><html lang=\"fa\" dir=\"rtl\"><head><meta charset=\"utf-8\"><title>{Enc(title)}</title></head><body><main><h1>{Enc(title)}</h1>{body}</main></body></html>",
        "text/html; charset=utf-8");

    private static string Csrf(HttpContext context, IAntiforgery csrf)
    {
        var token = csrf.GetAndStoreTokens(context);
        return Hidden(token.FormFieldName, token.RequestToken);
    }

    private static string Hidden(string name, string? value) => string.IsNullOrEmpty(value) ? "" :
        $"<input type=\"hidden\" name=\"{Enc(name)}\" value=\"{Enc(value)}\">";
    private static string Enc(string? value) => HtmlEncoder.Default.Encode(value ?? "");
    private static string Ip(HttpContext context) => context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
    private static string Resource(IConfiguration config) =>
        new Uri(new Uri(config["Server:PublicBaseUrl"]!), config["Server:McpPath"]).AbsoluteUri;

    private static string? Normalize(string value, IConfiguration config)
    {
        value = value.Trim();
        var domain = config["Ews:DefaultDomain"]!;
        var upn = config["OAuth:UpnDomain"]!;
        if (value.StartsWith(domain + "\\", StringComparison.OrdinalIgnoreCase))
        {
            value = value[(domain.Length + 1)..];
        }
        else if (value.EndsWith("@" + upn, StringComparison.OrdinalIgnoreCase))
        {
            value = value[..^(upn.Length + 1)];
        }
        return value.Length is > 0 and <= 128 && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_')
            ? domain + "\\" + value.ToLowerInvariant() : null;
    }

    internal sealed record Registration(
        [property: JsonPropertyName("client_name")] string? ClientName,
        [property: JsonPropertyName("redirect_uris")] string[]? RedirectUris,
        [property: JsonPropertyName("token_endpoint_auth_method")] string? Method,
        [property: JsonPropertyName("grant_types")] string[]? GrantTypes,
        [property: JsonPropertyName("response_types")] string[]? ResponseTypes);
}
