namespace Canopy.App;

// Session-only LRU storage. No serialization or disk files; used on the UI thread.
internal sealed class SessionCache<TKey, TValue>(long byteLimit, int countLimit, TimeSpan lifetime, Func<long>? clock = null) where TKey : notnull
{
    private sealed record Entry(TValue Value, long Bytes, LinkedListNode<TKey> Node) { public long Touched; }
    private readonly Dictionary<TKey, Entry> entries = [];
    private readonly LinkedList<TKey> recent = [];
    private readonly Func<long> now = clock ?? (() => Environment.TickCount64);
    internal long EstimatedBytes { get; private set; }
    internal int Count => entries.Count;
    internal bool TryGet(TKey key, out TValue value)
    {
        TrimExpired();
        if (!entries.TryGetValue(key, out var entry)) { value = default!; return false; }
        entry.Touched = now(); recent.Remove(entry.Node); recent.AddFirst(entry.Node);
        value = entry.Value; return true;
    }
    internal void Set(TKey key, TValue value, long bytes)
    {
        Remove(key); TrimExpired();
        if (bytes < 0 || bytes > byteLimit) return;
        while (recent.Last is { } oldest && (entries.Count >= countLimit || EstimatedBytes + bytes > byteLimit)) Remove(oldest.Value);
        var node = recent.AddFirst(key);
        entries[key] = new(value, bytes, node) { Touched = now() }; EstimatedBytes += bytes;
    }
    private void Remove(TKey key)
    {
        if (!entries.Remove(key, out var entry)) return;
        recent.Remove(entry.Node); EstimatedBytes -= entry.Bytes;
    }
    internal void TrimExpired()
    {
        long cutoff = now() - (long)lifetime.TotalMilliseconds;
        while (recent.Last is { } oldest && entries[oldest.Value].Touched <= cutoff) Remove(oldest.Value);
    }
    internal void Clear() { entries.Clear(); recent.Clear(); EstimatedBytes = 0; }
}
