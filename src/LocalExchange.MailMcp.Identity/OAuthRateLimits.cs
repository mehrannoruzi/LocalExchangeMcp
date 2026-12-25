using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;
using StackExchange.Redis;

namespace LocalExchange.MailMcp.Identity;

internal sealed class OAuthRateLimits(IConnectionMultiplexer redis, IConfiguration config)
{
    private const string Script = """
        for i, key in ipairs(KEYS) do
            if tonumber(redis.call('GET', key) or '0') >= tonumber(ARGV[i]) then return 0 end
        end
        for _, key in ipairs(KEYS) do
            if redis.call('INCR', key) == 1 then redis.call('EXPIRE', key, ARGV[#KEYS + 1]) end
        end
        return 1
        """;

    public async Task<bool> AllowLoginAsync(string user, string address, CancellationToken token)
    {
        var result = await redis.GetDatabase().ScriptEvaluateAsync(Script,
            [Key("login-user", user), Key("login-ip", address)], [config.GetValue<int>("OAuth:LoginAttemptsPerUser"),
                config.GetValue<int>("OAuth:LoginAttemptsPerIp"), config.GetValue<int>("OAuth:LoginWindowSeconds")])
            .WaitAsync(token).ConfigureAwait(false);
        return (int)result == 1;
    }

    public async Task<bool> AllowRegistrationAsync(string address, CancellationToken token)
    {
        var result = await redis.GetDatabase().ScriptEvaluateAsync(Script, [Key("dcr-ip", address)],
            [config.GetValue<int>("OAuth:RegistrationsPerHour"), 3600]).WaitAsync(token).ConfigureAwait(false);
        return (int)result == 1;
    }

    public Task ClearUserAsync(string user, CancellationToken token) =>
        redis.GetDatabase().KeyDeleteAsync(Key("login-user", user)).WaitAsync(token);

    private static RedisKey Key(string bucket, string value) =>
        "mailmcp:{identity}:" + bucket + ":" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
