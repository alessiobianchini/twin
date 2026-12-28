namespace Twin.Brain;

/// <summary>
/// Locks a client out after repeated wrong keys: 10 failures within a minute lock it for 1 minute, then 2, 4, 8, up to 15 while it
/// keeps failing. A correct key (from an unlocked client) resets the count. In memory: a restart clears it, which is fine for a
/// single-user Brain. Keyed by client address, so behind a reverse proxy configure forwarded headers or every client shares one key.
/// </summary>
public sealed class AuthThrottle(TimeProvider time)
{
    public const int MaxFailures = 10;
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan FirstLock = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan MaxLock = TimeSpan.FromMinutes(15);
    private const int MaxTracked = 10_000;

    private readonly object _gate = new();
    private readonly Dictionary<string, State> _clients = [];

    public int TrackedClients { get { lock (_gate) { return _clients.Count; } } }

    /// <summary>How long the client must wait, or null when it may try.</summary>
    public TimeSpan? RetryAfter(string client)
    {
        lock (_gate)
        {
            if (_clients.TryGetValue(client, out var s) && s.LockedUntil > time.GetUtcNow())
            {
                return s.LockedUntil - time.GetUtcNow();
            }

            return null;
        }
    }

    /// <returns>True when this failure started a lock.</returns>
    public bool RecordFailure(string client)
    {
        lock (_gate)
        {
            var now = time.GetUtcNow();
            if (_clients.Count >= MaxTracked)
            {
                Sweep(now);
            }

            if (!_clients.TryGetValue(client, out var s))
            {
                s = new State();
                _clients[client] = s;
            }

            s.Failures.RemoveAll(t => now - t > Window);
            s.Failures.Add(now);
            s.LastSeen = now;
            if (s.Failures.Count < MaxFailures)
            {
                return false;
            }

            var length = TimeSpan.FromTicks(Math.Min(MaxLock.Ticks, FirstLock.Ticks << Math.Min(s.Locks, 10)));
            s.Locks++;
            s.LockedUntil = now + length;
            s.Failures.Clear();
            return true;
        }
    }

    public void RecordSuccess(string client)
    {
        lock (_gate)
        {
            _clients.Remove(client);
        }
    }

    private void Sweep(DateTimeOffset now)
    {
        foreach (var key in _clients.Where(c => c.Value.LockedUntil < now && now - c.Value.LastSeen > Window * 15).Select(c => c.Key).ToList())
        {
            _clients.Remove(key);
        }
    }

    private sealed class State
    {
        public List<DateTimeOffset> Failures { get; } = [];
        public DateTimeOffset LockedUntil { get; set; }
        public DateTimeOffset LastSeen { get; set; }
        public int Locks { get; set; }
    }
}
