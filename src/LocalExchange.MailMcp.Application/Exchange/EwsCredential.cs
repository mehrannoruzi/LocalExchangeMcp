namespace LocalExchange.MailMcp.Application.Exchange;

public sealed class EwsCredential(Guid userId, Guid version, string username, string password)
{
    public Guid UserId { get; } = userId;
    public Guid Version { get; } = version;
    public string Username { get; } = username;
    public string Password { get; } = password;
}
