namespace Twin.Brain.Agent;

/// <summary>
/// One turn at a time per conversation: two messages sent together (Telegram and CLI) would otherwise pick the same
/// message sequence and interleave their tool calls in the history. The Brain runs as one instance.
/// </summary>
public sealed class ConversationLocks
{
    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, (SemaphoreSlim Semaphore, int Users)> _locks = [];

    public async Task<IDisposable> AcquireAsync(Guid conversationId, CancellationToken cancellationToken)
    {
        SemaphoreSlim semaphore;
        lock (_gate)
        {
            var entry = _locks.TryGetValue(conversationId, out var existing) ? existing : (new SemaphoreSlim(1, 1), 0);
            _locks[conversationId] = (entry.Item1, entry.Item2 + 1);
            semaphore = entry.Item1;
        }

        try
        {
            await semaphore.WaitAsync(cancellationToken);
        }
        catch
        {
            Release(conversationId, semaphore, held: false);
            throw;
        }

        return new Handle(() => Release(conversationId, semaphore, held: true));
    }

    private void Release(Guid conversationId, SemaphoreSlim semaphore, bool held)
    {
        if (held)
        {
            semaphore.Release();
        }

        lock (_gate)
        {
            var (_, users) = _locks[conversationId];
            if (users <= 1)
            {
                _locks.Remove(conversationId);
                semaphore.Dispose();
            }
            else
            {
                _locks[conversationId] = (semaphore, users - 1);
            }
        }
    }

    private sealed class Handle(Action release) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                release();
            }
        }
    }
}
