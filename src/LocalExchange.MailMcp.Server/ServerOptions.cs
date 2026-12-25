using System.ComponentModel.DataAnnotations;

namespace LocalExchange.MailMcp.Server;

internal sealed class ServerOptions
{
    public const string SectionName = "Server";

    [Required]
    public string PublicBaseUrl { get; init; } = string.Empty;

    [Required]
    [RegularExpression("^/[a-zA-Z0-9_-]+(?:/[a-zA-Z0-9_-]+)*$")]
    public string McpPath { get; init; } = string.Empty;
}
