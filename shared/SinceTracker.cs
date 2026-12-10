namespace EsSoftware.MacDev;

public sealed class SinceTracker
{
    private readonly Dictionary<string, DateTimeOffset> _since = new(StringComparer.Ordinal);

    public void Retain(IEnumerable<string> keys, DateTimeOffset now)
    {
        var active = keys.ToHashSet(StringComparer.Ordinal);
        foreach (var gone in _since.Keys.Where(key => !active.Contains(key)).ToList())
        {
            _since.Remove(gone);
        }

        foreach (var key in active)
        {
            _since.TryAdd(key, now);
        }
    }

    public DateTimeOffset Since(string key, DateTimeOffset fallback) =>
        _since.TryGetValue(key, out var since) ? since : fallback;
}
