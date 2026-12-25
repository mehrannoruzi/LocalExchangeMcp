using System.Security.Cryptography;
using System.Text;
using LocalExchange.MailMcp.Application.Abstractions;
using StackExchange.Redis;

namespace LocalExchange.MailMcp.Infrastructure.Redis;

public sealed class RedisIdShortener(IConnectionMultiplexer redis, TimeSpan lifetime) : IIdShortener
{
    private const string CreateScript = """
        local previous = redis.call('GET', KEYS[1])
        if previous then
          redis.call('PEXPIRE', KEYS[1], ARGV[3])
          redis.call('PEXPIRE', ARGV[4] .. previous, ARGV[3])
          return previous
        end
        if redis.call('EXISTS', KEYS[2]) == 1 then return false end
        redis.call('SET', KEYS[2], ARGV[1], 'PX', ARGV[3])
        redis.call('SET', KEYS[1], ARGV[2], 'PX', ARGV[3])
        return ARGV[2]
        """;

    private const string ResolveScript = """
        local full = redis.call('GET', KEYS[1])
        if not full then return false end
        redis.call('PEXPIRE', KEYS[1], ARGV[1])
        local entry = cjson.decode(full)
        redis.call('PEXPIRE', entry[2], ARGV[1])
        return entry[1]
        """;

    public async ValueTask<string> GetOrCreateAsync(Guid userId, string prefix, string fullId, CancellationToken cancellationToken)
    {
        var database = redis.GetDatabase();
        var stem = $"mailmcp:{{{userId:N}}}:";
        var reverse = stem + "idr:" + prefix + ":" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fullId)));
        var entry = System.Text.Json.JsonSerializer.Serialize(new[] { fullId, reverse });
        for (var attempt = 0; attempt < 8; attempt++)
        {
            var shortId = LocalIdShortener.Generate(prefix);
            var found = await database.ScriptEvaluateAsync(CreateScript, [reverse, stem + "id:" + shortId],
                [entry, shortId, (long)lifetime.TotalMilliseconds, stem + "id:"]).WaitAsync(cancellationToken).ConfigureAwait(false);
            if (!found.IsNull)
            {
                return (string)found!;
            }
        }
        throw new InvalidOperationException("Short identifier allocation failed.");
    }

    public async ValueTask<string?> ResolveAsync(Guid userId, string shortId, CancellationToken cancellationToken)
    {
        var stem = $"mailmcp:{{{userId:N}}}:";
        var found = await redis.GetDatabase().ScriptEvaluateAsync(ResolveScript, [stem + "id:" + shortId],
            [(long)lifetime.TotalMilliseconds]).WaitAsync(cancellationToken).ConfigureAwait(false);
        return (string?)found;
    }
}

public sealed class LocalIdShortener(TimeProvider clock, TimeSpan lifetime) : IIdShortener
{
    private readonly Lock _sync = new();
    private readonly Dictionary<(Guid User, string Short), Entry> _forward = [];
    private readonly Dictionary<(Guid User, string Prefix, string Full), string> _reverse = [];
    private DateTimeOffset _nextSweep;

    public ValueTask<string> GetOrCreateAsync(Guid userId, string prefix, string fullId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_sync)
        {
            var now = clock.GetUtcNow();
            if (now >= _nextSweep)
            {
                foreach (var (key, entry) in _forward.Where(pair => pair.Value.ExpiresAt <= now).ToArray())
                {
                    _forward.Remove(key);
                    _reverse.Remove((key.User, entry.Prefix, entry.Full));
                }
                _nextSweep = now.AddMinutes(1);
            }
            var reverseKey = (userId, prefix, fullId);
            if (!_reverse.TryGetValue(reverseKey, out var shortId) || _forward[(userId, shortId)].ExpiresAt <= now)
            {
                if (shortId is not null)
                {
                    _forward.Remove((userId, shortId));
                }
                if (_forward.Count >= 100000)
                {
                    throw new InvalidOperationException("Local identifier capacity reached.");
                }
                do
                {
                    shortId = Generate(prefix);
                } while (_forward.ContainsKey((userId, shortId)));
                _reverse[reverseKey] = shortId;
            }
            _forward[(userId, shortId)] = new Entry(prefix, fullId, now + lifetime);
            return ValueTask.FromResult(shortId);
        }
    }

    public ValueTask<string?> ResolveAsync(Guid userId, string shortId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_sync)
        {
            var key = (userId, shortId);
            var now = clock.GetUtcNow();
            if (!_forward.TryGetValue(key, out var entry) || entry.ExpiresAt <= now)
            {
                return ValueTask.FromResult<string?>(null);
            }
            _forward[key] = entry with { ExpiresAt = now + lifetime };
            return ValueTask.FromResult<string?>(entry.Full);
        }
    }

    internal static string Generate(string prefix) =>
        prefix + "_" + RandomNumberGenerator.GetString("0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz", 6);

    private sealed record Entry(string Prefix, string Full, DateTimeOffset ExpiresAt);
}
