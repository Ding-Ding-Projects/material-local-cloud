namespace LocalCloud.Services.Lambda;

/// <summary>Counts running invocations and refuses new ones past the reserved or the shared limit.</summary>
internal sealed class ConcurrencyGate
{
    private readonly object _lock = new();
    private readonly Dictionary<string, int> _running = new(StringComparer.Ordinal);

    public sealed class Lease(ConcurrencyGate owner, string[] keys) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0) owner.Leave(keys);
        }
    }

    /// <summary>A lease when the invocation may run, otherwise the reason it is throttled.</summary>
    public (Lease? Lease, string? Reason) TryEnter(string account, string region, string function, int? reserved, int reservedSum, int accountLimit)
    {
        var own = $"{account}/{region}/{function}";
        var pool = $"{account}/{region}/*";
        lock (_lock)
        {
            var ownCount = _running.GetValueOrDefault(own);
            if (reserved is { } limit)
            {
                if (ownCount >= limit) return (null, "ReservedFunctionConcurrentInvocationLimitExceeded");
                _running[own] = ownCount + 1;
                return (new Lease(this, [own]), null);
            }
            var poolCount = _running.GetValueOrDefault(pool);
            if (poolCount >= accountLimit - reservedSum) return (null, "ConcurrentInvocationLimitExceeded");
            _running[own] = ownCount + 1;
            _running[pool] = poolCount + 1;
            return (new Lease(this, [own, pool]), null);
        }
    }

    public int Running(string account, string region, string function)
    {
        lock (_lock) return _running.GetValueOrDefault($"{account}/{region}/{function}");
    }

    private void Leave(string[] keys)
    {
        lock (_lock)
            foreach (var key in keys)
                if (_running.TryGetValue(key, out var n)) { if (n <= 1) _running.Remove(key); else _running[key] = n - 1; }
    }
}
