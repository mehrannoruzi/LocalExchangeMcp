using System.Net;
using System.Net.Http.Headers;
using System.Text;
using LocalExchange.MailMcp.Application.Exchange;
using Microsoft.Extensions.Options;

namespace LocalExchange.MailMcp.Infrastructure.Ews;

internal sealed class EwsHttpClientFactory : IDisposable
{
    private readonly EwsOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _lifetime;
    private readonly ITimer _cleanup;
    private readonly Func<EwsCredential, HttpClient> _create;
    private readonly Lock _gate = new();
    private readonly Dictionary<(Guid User, Guid Version), LinkedListNode<Entry>> _clients = [];
    private readonly LinkedList<Entry> _lru = [];
    private bool _disposed;

    public EwsHttpClientFactory(IOptions<EwsOptions> options, TimeProvider timeProvider)
        : this(options.Value, timeProvider, null)
    {
    }

    internal EwsHttpClientFactory(EwsOptions options, TimeProvider timeProvider, Func<EwsCredential, HttpClient>? create)
    {
        _options = options;
        _timeProvider = timeProvider;
        _lifetime = TimeSpan.FromMinutes(options.HandlerLifetimeMinutes);
        _create = create ?? CreateClient;
        var cleanupInterval = TimeSpan.FromMinutes(1);
        _cleanup = timeProvider.CreateTimer(_ => RemoveExpired(), null, cleanupInterval, cleanupInterval);
    }

    public Lease Rent(EwsCredential credential)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var key = (credential.UserId, credential.Version);
            var now = _timeProvider.GetUtcNow();
            if (_clients.TryGetValue(key, out var node) && node.Value.ExpiresAt <= now)
            {
                Remove(node);
                node = null;
            }

            if (node is null)
            {
                var client = _create(credential);
                if (_clients.Count >= _options.HandlerCacheCapacity)
                {
                    Remove(_lru.Last!);
                }

                node = _lru.AddFirst(new Entry(key, client, now + _lifetime));
                _clients.Add(key, node);
            }
            else
            {
                _lru.Remove(node);
                _lru.AddFirst(node);
            }

            var entry = node.Value;
            entry.ActiveLeases++;
            return new Lease(entry.Client, () => Release(entry));
        }
    }

    public void Invalidate(EwsCredential credential)
    {
        lock (_gate)
        {
            if (_clients.TryGetValue((credential.UserId, credential.Version), out var node))
            {
                Remove(node);
            }
        }
    }

    private void RemoveExpired()
    {
        lock (_gate)
        {
            var now = _timeProvider.GetUtcNow();
            for (var node = _lru.First; node is not null;)
            {
                var next = node.Next;
                if (node.Value.ExpiresAt <= now)
                {
                    Remove(node);
                }

                node = next;
            }
        }
    }

    private void Remove(LinkedListNode<Entry> node)
    {
        var entry = node.Value;
        _lru.Remove(node);
        _clients.Remove(entry.Key);
        entry.Retired = true;
        if (entry.ActiveLeases == 0)
        {
            entry.Client.Dispose();
        }
    }

    private void Release(Entry entry)
    {
        lock (_gate)
        {
            if (--entry.ActiveLeases == 0 && entry.Retired)
            {
                entry.Client.Dispose();
            }
        }
    }

    private HttpClient CreateClient(EwsCredential credential)
    {
        var account = credential.Username;
        var separator = account.IndexOf('\\');
        var domain = separator >= 0
            ? account[..separator]
            : account.Contains('@', StringComparison.Ordinal) ? string.Empty : _options.DefaultDomain;
        var username = account[(separator + 1)..];
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false,
            PooledConnectionLifetime = _lifetime
        };
        if (_options.AuthMode is not EwsAuthMode.Basic)
        {
            var scheme = _options.AuthMode == EwsAuthMode.Ntlm ? "NTLM" : "Negotiate";
            handler.Credentials = new CredentialCache
            {
                { _options.Url, scheme, new NetworkCredential(username, credential.Password, domain) }
            };
        }

        var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        if (_options.AuthMode == EwsAuthMode.Basic)
        {
            var principal = domain.Length == 0 ? username : $@"{domain}\{username}";
            var bytes = Encoding.UTF8.GetBytes($"{principal}:{credential.Password}");
            try
            {
                client.DefaultRequestHeaders.Authorization =
                    new AuthenticationHeaderValue("Basic", Convert.ToBase64String(bytes));
            }
            finally
            {
                Array.Clear(bytes);
            }
        }

        return client;
    }

    public void Dispose()
    {
        _cleanup.Dispose();
        lock (_gate)
        {
            _disposed = true;
            while (_lru.First is { } node)
            {
                Remove(node);
            }
        }
    }

    private sealed class Entry((Guid User, Guid Version) key, HttpClient client, DateTimeOffset expiresAt)
    {
        public (Guid User, Guid Version) Key { get; } = key;
        public HttpClient Client { get; } = client;
        public DateTimeOffset ExpiresAt { get; } = expiresAt;
        public int ActiveLeases { get; set; }
        public bool Retired { get; set; }
    }

    internal sealed class Lease(HttpClient client, Action release) : IDisposable
    {
        private Action? _release = release;

        public HttpClient Client { get; } = client;

        public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke();
    }
}
