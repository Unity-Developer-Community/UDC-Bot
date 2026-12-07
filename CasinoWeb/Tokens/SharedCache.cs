namespace CasinoWeb.Tokens;

/// <summary>
/// One value computed at most once per <paramref name="lifetime"/>, however many requests ask for it: a request that arrives
/// while the value is being computed waits for that computation instead of starting another. A computation that fails is not
/// kept, so the next request tries again.
/// </summary>
public sealed class SharedCache<T>(TimeProvider time, TimeSpan lifetime)
{
    private readonly object _gate = new();
    private Task<T>? _current;
    private DateTimeOffset _expires;

    public Task<T> GetAsync(Func<Task<T>> compute)
    {
        lock (_gate)
        {
            if (_current is { } current && (!current.IsCompleted || (current.IsCompletedSuccessfully && time.GetUtcNow() < _expires)))
                return current;

            return _current = ComputeAsync(compute);
        }
    }

    private async Task<T> ComputeAsync(Func<Task<T>> compute)
    {
        // Yield first so the lock is never held while the computation starts running.
        await Task.Yield();
        var value = await compute();
        lock (_gate)
            _expires = time.GetUtcNow() + lifetime;
        return value;
    }
}
