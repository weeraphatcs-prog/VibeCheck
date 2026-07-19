using System.Collections.Concurrent;

namespace KahootClone.Hubs;

// In-memory sliding-window rate limiter keyed by SignalR ConnectionId.
// Single-VM only; state is lost on restart and not shared across instances.
public sealed class ConnectionRateLimiter
{
    private readonly ConcurrentDictionary<string, Queue<DateTime>> _hits = new();
    private readonly int _limit;
    private readonly TimeSpan _window;

    public ConnectionRateLimiter(int limit, TimeSpan window)
    {
        _limit = limit;
        _window = window;
    }

    public bool TryAcquire(string connectionId)
    {
        var now = DateTime.UtcNow;
        var q = _hits.GetOrAdd(connectionId, _ => new Queue<DateTime>());
        lock (q)
        {
            while (q.Count > 0 && now - q.Peek() > _window) q.Dequeue();
            if (q.Count >= _limit) return false;
            q.Enqueue(now);
            return true;
        }
    }

    public void Forget(string connectionId) => _hits.TryRemove(connectionId, out _);
}
