using System.Net;
using Microsoft.AspNetCore.HttpOverrides;

namespace LocalExchange.MailMcp.Server;

internal static class RequestSecurity
{
    public static void AddMailRequestSecurity(this WebApplicationBuilder builder)
    {
        var trusted = builder.Configuration.GetSection("Security:KnownProxyAddresses").Get<string[]>() ?? [];
        if (trusted.Length == 0)
        {
            return;
        }
        builder.Services.Configure<ForwardedHeadersOptions>(options =>
        {
            options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            options.KnownIPNetworks.Clear();
            options.KnownProxies.Clear();
            foreach (var value in trusted)
            {
                if (System.Net.IPNetwork.TryParse(value, out var network))
                {
                    options.KnownIPNetworks.Add(network);
                }
                else
                {
                    options.KnownProxies.Add(IPAddress.Parse(value));
                }
            }
        });
    }

    public static void UseMailRequestSecurity(this WebApplication app, bool oauthEnabled)
    {
        if (app.Configuration.GetSection("Security:KnownProxyAddresses").GetChildren().Any())
        {
            app.UseForwardedHeaders();
        }
        if (!app.Environment.IsDevelopment())
        {
            app.UseHsts();
        }
        app.UseExceptionHandler(handler => handler.Run(context =>
        {
            context.Response.StatusCode = 500;
            return context.Response.WriteAsJsonAsync(new { error = "server_error" }, context.RequestAborted);
        }));
        var publicOrigin = new Uri(app.Configuration["Server:PublicBaseUrl"]!);
        var allowed = app.Configuration.GetSection("Security:AllowedOrigins").Get<string[]>() ?? [];
        var endpoint = app.Configuration["Server:McpPath"]!;
        app.Use(async (context, next) =>
        {
            var path = context.Request.Path;
            var mcp = path.StartsWithSegments(endpoint);
            var auth = path.StartsWithSegments("/oauth") || path.StartsWithSegments("/account")
                || path.StartsWithSegments("/.well-known");
            if (oauthEnabled && (mcp || auth) && (!context.Request.IsHttps
                || !string.Equals(context.Request.Host.Host, publicOrigin.Host, StringComparison.OrdinalIgnoreCase)))
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }
            var origin = context.Request.Headers.Origin.ToString();
            if (mcp && origin.Length > 0 && origin != publicOrigin.GetLeftPart(UriPartial.Authority)
                && !allowed.Contains(origin, StringComparer.Ordinal))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
            await next(context);
        });
    }
}
