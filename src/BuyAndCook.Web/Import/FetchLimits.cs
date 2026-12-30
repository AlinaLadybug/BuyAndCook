namespace BuyAndCook.Web.Import;

/// <summary>Per user and total limits, in memory: the app runs as one instance.</summary>
internal sealed class FetchLimits(TimeProvider time)
{
    public const int PerUser = 10;
    public const int AtOnce = 2;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(10);

    private readonly Dictionary<string, Queue<DateTimeOffset>> _users = new(StringComparer.Ordinal);
    private int _running;

    /// <summary>A slot to dispose after the fetch, or null when a limit is reached. A refusal is not counted.</summary>
    public IDisposable? TryEnter(string userId)
    {
        lock (_users)
        {
            var now = time.GetUtcNow();
            foreach (var (user, starts) in _users)
            {
                while (starts.TryPeek(out var start) && now - start >= Window)
                {
                    starts.Dequeue();
                }

                if (starts.Count == 0)
                {
                    _users.Remove(user);
                }
            }

            if (_running >= AtOnce || (_users.TryGetValue(userId, out var mine) && mine.Count >= PerUser))
            {
                return null;
            }

            if (mine is null)
            {
                _users[userId] = mine = new Queue<DateTimeOffset>();
            }

            mine.Enqueue(now);
            _running++;
            return new Slot(this);
        }
    }

    private sealed class Slot(FetchLimits limits) : IDisposable
    {
        private bool _released;

        public void Dispose()
        {
            lock (limits._users)
            {
                if (!_released)
                {
                    _released = true;
                    limits._running--;
                }
            }
        }
    }
}
