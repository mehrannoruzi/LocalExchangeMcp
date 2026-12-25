using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LocalExchange.MailMcp.Application.Abstractions;
using StackExchange.Redis;

namespace LocalExchange.MailMcp.Infrastructure.Redis;

public sealed class RedisActionStore(IConnectionMultiplexer connection, TimeProvider clock, TimeSpan retention)
    : IPendingActionStore, IRateWindow
{
    private const string Put = """
        if redis.call('SET', KEYS[1], ARGV[1], 'PX', ARGV[2], 'NX') == false then return 0 end
        redis.call('ZREMRANGEBYSCORE', KEYS[2], '-inf', ARGV[3])
        redis.call('ZADD', KEYS[2], ARGV[4], ARGV[5])
        redis.call('PEXPIRE', KEYS[2], ARGV[2])
        return 1
        """;
    private const string Window = """
        redis.call('ZREMRANGEBYSCORE', KEYS[1], '-inf', ARGV[1])
        if redis.call('ZCARD', KEYS[1]) >= tonumber(ARGV[2]) then return 0 end
        redis.call('ZADD', KEYS[1], ARGV[3], ARGV[4])
        redis.call('PEXPIRE', KEYS[1], ARGV[5])
        return 1
        """;

    public async Task PutAsync(Guid user, PendingAction action, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var result = await connection.GetDatabase().ScriptEvaluateAsync(Put, [Action(user, action.Id), Index(user)],
            [JsonSerializer.Serialize(action), (long)(action.ExpiresAt - now + retention).TotalMilliseconds,
             now.ToUnixTimeMilliseconds(), action.ExpiresAt.ToUnixTimeMilliseconds(), action.Id])
            .WaitAsync(cancellationToken).ConfigureAwait(false);
        if ((int)result != 1)
        {
            throw new InvalidOperationException("Confirmation allocation failed.");
        }
    }

    public async Task<PendingAction?> GetAsync(Guid user, string id, CancellationToken cancellationToken)
    {
        var value = await connection.GetDatabase().StringGetAsync(Action(user, id)).WaitAsync(cancellationToken).ConfigureAwait(false);
        return value.HasValue ? JsonSerializer.Deserialize<PendingAction>((string)value!) : null;
    }

    public async Task<bool> ClaimAsync(Guid user, PendingAction action, CancellationToken cancellationToken)
    {
        var remaining = action.ExpiresAt - clock.GetUtcNow();
        return remaining > TimeSpan.Zero && await connection.GetDatabase().StringSetAsync(
            Claim(user, action.Id), "1", remaining + retention, when: When.NotExists)
            .WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<PendingAction>> ListAsync(Guid user, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var database = connection.GetDatabase();
        var ids = await database.SortedSetRangeByScoreAsync(Index(user), now.ToUnixTimeMilliseconds(), double.PositiveInfinity)
            .WaitAsync(cancellationToken).ConfigureAwait(false);
        var result = new List<PendingAction>();
        foreach (var value in ids)
        {
            var id = (string)value!;
            if (!await database.KeyExistsAsync(Claim(user, id)).WaitAsync(cancellationToken).ConfigureAwait(false)
                && await GetAsync(user, id, cancellationToken).ConfigureAwait(false) is { } action)
            {
                result.Add(action);
            }
        }
        return result;
    }

    public async Task<bool> TakeAsync(string bucket, string identity, int limit, TimeSpan window, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().ToUnixTimeMilliseconds();
        var milliseconds = (long)window.TotalMilliseconds;
        var key = $"mailmcp:rate:{bucket}:{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)))}";
        var result = await connection.GetDatabase().ScriptEvaluateAsync(Window, [key],
            [now - milliseconds, limit, now, Guid.NewGuid().ToString("N"), milliseconds])
            .WaitAsync(cancellationToken).ConfigureAwait(false);
        return (int)result == 1;
    }

    private static string Index(Guid user) => $"mailmcp:{{{user:N}}}:pending-actions";
    private static string Action(Guid user, string id) => $"mailmcp:{{{user:N}}}:pa:{id}";
    private static string Claim(Guid user, string id) => $"mailmcp:{{{user:N}}}:claim:{id}";
}

public sealed class LocalActionStore(TimeProvider clock, TimeSpan retention) : IPendingActionStore, IRateWindow
{
    private readonly ConcurrentDictionary<(Guid User, string Id), PendingAction> _actions = new();
    private readonly ConcurrentDictionary<(Guid User, string Id), DateTimeOffset> _claims = new();
    private readonly Dictionary<(string Bucket, string Identity), Queue<DateTimeOffset>> _windows = [];
    private readonly Lock _sync = new();

    public Task PutAsync(Guid user, PendingAction action, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var now = clock.GetUtcNow();
        foreach (var (key, stale) in _actions)
        {
            if (stale.ExpiresAt + retention <= now)
            {
                _actions.TryRemove(key, out _);
                _claims.TryRemove(key, out _);
            }
        }
        if (!_actions.TryAdd((user, action.Id), action))
        {
            throw new InvalidOperationException("Confirmation allocation failed.");
        }
        return Task.CompletedTask;
    }

    public Task<PendingAction?> GetAsync(Guid user, string id, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(_actions.GetValueOrDefault((user, id)));
    }

    public Task<bool> ClaimAsync(Guid user, PendingAction action, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(action.ExpiresAt > clock.GetUtcNow() &&
            _claims.TryAdd((user, action.Id), action.ExpiresAt + retention));
    }

    public Task<IReadOnlyList<PendingAction>> ListAsync(Guid user, DateTimeOffset now, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<IReadOnlyList<PendingAction>>(_actions.Where(pair => pair.Key.User == user
            && pair.Value.ExpiresAt > now && !_claims.ContainsKey(pair.Key)).Select(pair => pair.Value).ToArray());
    }

    public Task<bool> TakeAsync(string bucket, string identity, int limit, TimeSpan window, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_sync)
        {
            var key = (bucket, identity);
            if (!_windows.TryGetValue(key, out var current))
            {
                current = new Queue<DateTimeOffset>();
                _windows.Add(key, current);
            }
            var now = clock.GetUtcNow();
            while (current.TryPeek(out var entry) && entry <= now - window)
            {
                current.Dequeue();
            }
            if (current.Count >= limit)
            {
                return Task.FromResult(false);
            }
            current.Enqueue(now);
            return Task.FromResult(true);
        }
    }
}
