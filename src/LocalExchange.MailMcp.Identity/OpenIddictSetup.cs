using System.Security.Cryptography.X509Certificates;
using LocalExchange.MailMcp.Application.Abstractions;
using LocalExchange.MailMcp.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OpenIddict.Server;
using OpenIddict.Validation.AspNetCore;

namespace LocalExchange.MailMcp.Identity;

public static class OpenIddictSetup
{
    public const string ValidationScheme = OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme;
    public const string BrowserScheme = "mailbox-session";
    public static readonly string[] MailScopes =
        ["mail.read", "mail.write", "mail.send", "calendar.read", "calendar.write", "directory.read"];

    public static IServiceCollection AddMailIdentity(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        var sql = configuration.GetConnectionString("Sql");
        if (string.IsNullOrWhiteSpace(sql) || string.IsNullOrWhiteSpace(configuration.GetConnectionString("Redis")))
        {
            throw new InvalidOperationException("OAuth requires SQL Server and Redis.");
        }
        var issuer = HttpsUri(configuration["OAuth:Issuer"]);
        var resource = new Uri(HttpsUri(configuration["Server:PublicBaseUrl"]), configuration["Server:McpPath"]);
        var ephemeral = environment.IsDevelopment() && configuration.GetValue<bool>("OAuth:UseEphemeralKeys");

        services.AddDbContext<MailMcpDbContext>(options =>
        {
            options.UseSqlServer(sql);
            options.UseOpenIddict();
        });
        var protection = services.AddDataProtection()
            .SetApplicationName(configuration["DataProtection:ApplicationName"] ?? "LocalExchange.MailMcp");
        if (!ephemeral)
        {
            protection.PersistKeysToDbContext<MailMcpDbContext>()
                .ProtectKeysWithCertificate(LoadCertificate(configuration, "DataProtection:KeyProtectionCertificate"));
        }
        else
        {
            protection.UseEphemeralDataProtectionProvider();
        }

        services.AddHttpContextAccessor();
        services.AddAntiforgery(options =>
        {
            options.Cookie.Name = "__Host-localexchange-mail-csrf";
            options.Cookie.SecurePolicy = Microsoft.AspNetCore.Http.CookieSecurePolicy.Always;
        });
        services.AddAuthentication().AddCookie(BrowserScheme, options =>
        {
            options.Cookie.Name = "__Host-localexchange-mail-login";
            options.Cookie.SecurePolicy = Microsoft.AspNetCore.Http.CookieSecurePolicy.Always;
            options.Cookie.HttpOnly = true;
            options.ExpireTimeSpan = TimeSpan.FromMinutes(15);
            options.SlidingExpiration = false;
        });
        services.AddScoped<MailboxCredentials>();
        services.AddScoped<IMailboxSessionSource, OAuthMailboxSession>();
        services.AddSingleton<OAuthRateLimits>();
        services.AddOpenIddict()
            .AddCore(options => options.UseEntityFrameworkCore().UseDbContext<MailMcpDbContext>())
            .AddServer(options =>
            {
                options.SetIssuer(issuer)
                    .SetAuthorizationEndpointUris("oauth/authorize")
                    .SetTokenEndpointUris("oauth/token")
                    .SetRevocationEndpointUris("oauth/revoke")
                    .SetConfigurationEndpointUris(".well-known/oauth-authorization-server")
                    .AllowAuthorizationCodeFlow().AllowRefreshTokenFlow()
                    .RequireProofKeyForCodeExchange()
                    .RegisterScopes(MailScopes)
                    .RegisterResources(resource)
                    .SetAuthorizationCodeLifetime(TimeSpan.FromSeconds(configuration.GetValue<int>("OAuth:AuthorizationCodeSeconds")))
                    .SetAccessTokenLifetime(TimeSpan.FromMinutes(configuration.GetValue<int>("OAuth:AccessTokenMinutes")))
                    .SetRefreshTokenLifetime(TimeSpan.FromDays(configuration.GetValue<int>("OAuth:RefreshTokenDays")))
                    .UseReferenceRefreshTokens();

                options.Configure(settings =>
                {
                    settings.CodeChallengeMethods.Clear();
                    settings.CodeChallengeMethods.Add(OpenIddict.Abstractions.OpenIddictConstants.CodeChallengeMethods.Sha256);
                });
                if (ephemeral)
                {
                    options.AddEphemeralEncryptionKey().AddEphemeralSigningKey();
                }
                else
                {
                    options.AddEncryptionCertificate(LoadCertificate(configuration, "OAuth:EncryptionCertificate"));
                    options.AddSigningCertificate(LoadCertificate(configuration, "OAuth:SigningCertificate"));
                }
                options.AddEventHandler<OpenIddictServerEvents.ApplyConfigurationResponseContext>(handler =>
                    handler.UseInlineHandler(context =>
                    {
                        context.Response["registration_endpoint"] = new Uri(issuer, "oauth/register").AbsoluteUri;
                        return default;
                    }));
                options.UseAspNetCore().EnableAuthorizationEndpointPassthrough().EnableTokenEndpointPassthrough();
            })
            .AddValidation(options =>
            {
                options.UseLocalServer();
                options.AddAudiences(resource.AbsoluteUri);
                options.EnableTokenEntryValidation();
                options.UseAspNetCore();
            });
        return services;
    }

    private static Uri HttpsUri(string? value)
    {
        if (Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == "https"
            && uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0)
        {
            return uri;
        }
        throw new InvalidOperationException("OAuth issuer and resource must use HTTPS.");
    }

    private static X509Certificate2 LoadCertificate(IConfiguration configuration, string prefix) =>
        X509CertificateLoader.LoadPkcs12FromFile(configuration[prefix + "Path"]!, configuration[prefix + "Password"],
            X509KeyStorageFlags.EphemeralKeySet);
}
