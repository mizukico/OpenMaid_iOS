namespace Ome.Platform.Ios.Media;

/// <summary>
/// A decoded-picture cache with a <b>byte</b> ceiling and least-recently-used eviction: storing a picture evicts the
/// oldest ones until it fits, so the ceiling is a fact rather than an average.
/// </summary>
/// <remarks>
/// <para>
/// The budget is bytes, not entries (see <see cref="ImageBudget"/>): 1,500 MiB holds 666 pictures at 1024×576 but only 166
/// at 2048×1152, and an entry count could not tell the two apart. What is observable — current occupancy, evictions, hit
/// rate, refusals — is exposed as counters, because "the app was killed for memory" needs numbers, not a reproduction.
/// </para>
/// <para>
/// A picture larger than the whole budget is <b>refused</b> (and counted) rather than evicting everything: it could not be
/// cached anyway, so the caller decodes it, uses it and lets it go.
/// </para>
/// <para>
/// Not thread-safe: the engine's cache lives on the scene thread, and the port does not decode on other threads (the
/// budget document's rule is that a 135 ms decode during playback would drop frames — decodes happen on transitions).
/// </para>
/// </remarks>
/// <typeparam name="TKey">The key: for this port, the AGF entry's resource name.</typeparam>
public sealed class ImageCache<TKey> where TKey : notnull
{
    private sealed record Entry(TKey Key, int Bytes);

    private readonly Dictionary<TKey, LinkedListNode<Entry>> _index = [];
    private readonly LinkedList<Entry> _order = new();   // most recently used at the head
    private readonly Action<string>? _log;
    private long _currentBytes;

    /// <summary>Creates a cache with a byte ceiling.</summary>
    /// <param name="budgetBytes">The ceiling; default is the conservative 1,500 MiB.</param>
    /// <param name="log">Receives eviction/refusal lines (one line each), for the app log.</param>
    public ImageCache(long budgetBytes = ImageBudget.ConservativeCacheBytes, Action<string>? log = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(budgetBytes);
        BudgetBytes = budgetBytes;
        _log = log;
    }

    /// <summary>The ceiling in bytes.</summary>
    public long BudgetBytes { get; }

    /// <summary>What the cached pictures currently occupy.</summary>
    public long CurrentBytes => _currentBytes;

    /// <summary>How many pictures are cached.</summary>
    public int Count => _index.Count;

    /// <summary>Lookups that found a picture.</summary>
    public long Hits { get; private set; }

    /// <summary>Lookups that did not.</summary>
    public long Misses { get; private set; }

    /// <summary>Pictures dropped to stay under the ceiling.</summary>
    public long Evictions { get; private set; }

    /// <summary>Pictures that would not have fitted even in an empty cache.</summary>
    public long RejectedTooLarge { get; private set; }

    /// <summary>Hits over all lookups; 0 before the first lookup.</summary>
    public double HitRate => Hits + Misses == 0 ? 0 : Hits / (double)(Hits + Misses);

    /// <summary>Whether the cache holds <paramref name="key"/>; a hit marks it as the most recently used, a miss is counted.</summary>
    /// <param name="key">The picture's key.</param>
    public bool Contains(TKey key)
    {
        if (!_index.TryGetValue(key, out LinkedListNode<Entry>? node))
        {
            Misses++;
            return false;
        }

        _order.Remove(node);
        _order.AddFirst(node);
        Hits++;
        return true;
    }

    /// <summary>
    /// Records a cache hit for a key the caller already validated, refreshing its position.
    /// </summary>
    /// <param name="key">The picture's key.</param>
    /// <returns>Whether the key was present.</returns>
    public bool Touch(TKey key) => Contains(key);

    /// <summary>Records a miss (a lookup the caller found nothing for).</summary>
    public void RecordMiss() => Misses++;

    /// <summary>
    /// Adds a decoded picture of <paramref name="bytes"/>, evicting the least recently used entries until it fits.
    /// </summary>
    /// <param name="key">The picture's key; storing it again replaces the old size.</param>
    /// <param name="bytes">The decoded size (<c>width * height * 4</c>).</param>
    /// <returns>Whether the picture is cached; false means it was too large for the whole budget.</returns>
    public bool TryAdd(TKey key, int bytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bytes);
        if (bytes > BudgetBytes)
        {
            RejectedTooLarge++;
            _log?.Invoke($"image-cache refuse {key} {bytes} bytes > budget {BudgetBytes}");
            return false;
        }

        if (_index.TryGetValue(key, out LinkedListNode<Entry>? existing))
        {
            _currentBytes -= existing.Value.Bytes;
            _order.Remove(existing);
            _index.Remove(key);
        }

        while (_currentBytes + bytes > BudgetBytes)
        {
            LinkedListNode<Entry> oldest = _order.Last!;
            _order.RemoveLast();
            _index.Remove(oldest.Value.Key);
            _currentBytes -= oldest.Value.Bytes;
            Evictions++;
            _log?.Invoke($"image-cache evict {oldest.Value.Key} {oldest.Value.Bytes} bytes");
        }

        var node = new LinkedListNode<Entry>(new Entry(key, bytes));
        _order.AddFirst(node);
        _index[key] = node;
        _currentBytes += bytes;
        return true;
    }

    /// <summary>Removes one picture (nothing happens when it is not cached).</summary>
    /// <param name="key">The picture's key.</param>
    public bool Remove(TKey key)
    {
        if (!_index.TryGetValue(key, out LinkedListNode<Entry>? node)) return false;
        _index.Remove(key);
        _order.Remove(node);
        _currentBytes -= node.Value.Bytes;
        return true;
    }

    /// <summary>Drops everything (a game switch, or a memory warning); the counters are kept.</summary>
    public void Clear()
    {
        _index.Clear();
        _order.Clear();
        _currentBytes = 0;
    }

    /// <summary>The counters as one machine-readable line.</summary>
    public string Summary() =>
        $"budget_mb={BudgetBytes / (1024 * 1024)} used_mb={_currentBytes / (1024 * 1024)} entries={Count} "
        + $"hits={Hits} misses={Misses} hit_rate={HitRate:0.###} evictions={Evictions} refused={RejectedTooLarge}";
}
