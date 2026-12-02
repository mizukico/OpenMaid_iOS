namespace Ome.Platform.Ios;

/// <summary>
/// A count of what a byte-bounded cache did, for the <c>[perf]</c> line: what it holds, how often it hit, and how much it
/// threw away.
/// </summary>
/// <param name="UsedBytes">What the cache holds now.</param>
/// <param name="BudgetBytes">Its ceiling.</param>
/// <param name="Entries">How many items it holds.</param>
/// <param name="Hits">Lookups that found an item.</param>
/// <param name="Misses">Lookups that did not.</param>
/// <param name="Evictions">Items dropped to stay under the ceiling.</param>
/// <param name="Refused">Items that could not fit even in an empty cache.</param>
public readonly record struct CacheStats(
    long UsedBytes,
    long BudgetBytes,
    int Entries,
    long Hits,
    long Misses,
    long Evictions,
    long Refused)
{
    /// <summary>Hits over all lookups; 0 before the first lookup.</summary>
    public double HitRate => Hits + Misses == 0 ? 0 : Hits / (double)(Hits + Misses);

    /// <summary>The tokens a log line carries; a cache that is not attached contributes nothing.</summary>
    /// <param name="prefix">The prefix for the fields, e.g. <c>res</c>.</param>
    public string Fields(string prefix) =>
        $"{prefix}_used_mb={UsedBytes / (1024 * 1024)} {prefix}_budget_mb={BudgetBytes / (1024 * 1024)} "
        + $"{prefix}_entries={Entries} {prefix}_hits={Hits} {prefix}_misses={Misses} "
        + $"{prefix}_hit_rate={HitRate:0.###} {prefix}_evictions={Evictions} {prefix}_refused={Refused}";
}

/// <summary>
/// The resource cache: raw file bytes (a whole AGF/OGG/script) under a <b>byte</b> ceiling with least-recently-used
/// eviction, keyed by the catalog name in upper case.
/// </summary>
/// <remarks>
/// <para>
/// <b>Its own pool, not the picture cache's.</b> A decoded picture is an RGBA buffer that costs ~135 ms to rebuild on a
/// device; raw resource bytes are the compressed file and cost only a disk read. Sharing one ceiling would let a large raw
/// load (a 9 MB OGG, a 5 MB script table) evict decoded textures, which are then re-decoded during play — the exact
/// stutter the budget forbids. The budget document gives pictures their own 1,500 MB line, so the raw-bytes cache is
/// carved out of the safety margin instead: <see cref="DefaultBudgetBytes"/> = 256 MiB, which leaves 2,144 MiB of the
/// conservative 2,400 MiB margin untouched.
/// </para>
/// <para>
/// <b>Key case.</b> The catalog stores names upper case, but a loose file or a caller may not; the cache normalises the key
/// on both sides (upper case, ordinal-ignore-case comparer) so <c>init2.bin</c> and <c>INIT2.BIN</c> are one entry.
/// </para>
/// <para>
/// <b>Contract.</b> <c>TryGet</c>/<c>Put</c> are the two methods the frontend's <c>ResourceProvider</c> calls (W115). The
/// interface itself lives with the provider, so the class only declares it once that file is in the tree
/// (<c>OME_RESOURCE_PROVIDER_PRESENT</c>); the two methods below are the contract either way.
/// </para>
/// </remarks>
public sealed class ResourceCache
#if OME_RESOURCE_PROVIDER_PRESENT
    : IResourceCache
#endif
{
    private const int MiB = 1024 * 1024;

    private sealed record Entry(string Key, byte[] Bytes);

    private readonly Dictionary<string, LinkedListNode<Entry>> _index =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly LinkedList<Entry> _order = new();
    private readonly Action<string>? _log;
    private long _used;

    /// <summary>Creates a cache; the port uses <see cref="Default"/>.</summary>
    /// <param name="budgetBytes">The ceiling in bytes; must be positive.</param>
    /// <param name="log">Receives one line per eviction or refusal.</param>
    public ResourceCache(long budgetBytes = DefaultBudgetBytes, Action<string>? log = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(budgetBytes);
        BudgetBytes = budgetBytes;
        _log = log;
    }

    /// <summary>The conservative allowance for raw resource bytes: 256 MiB, carved from the safety margin.</summary>
    public const long DefaultBudgetBytes = 256L * MiB;

    /// <summary>The cache the app shares: created on first use, conservative budget.</summary>
    public static ResourceCache Default { get; } = new();

    /// <summary>The ceiling in bytes.</summary>
    public long BudgetBytes { get; }

    /// <summary>What the cache holds now.</summary>
    public long UsedBytes => _used;

    /// <summary>How many resources are cached.</summary>
    public int Count => _index.Count;

    /// <summary>Lookups that found a resource.</summary>
    public long Hits { get; private set; }

    /// <summary>Lookups that did not.</summary>
    public long Misses { get; private set; }

    /// <summary>Resources dropped to stay under the ceiling.</summary>
    public long Evictions { get; private set; }

    /// <summary>Resources too large for the whole ceiling; they were used and released.</summary>
    public long Refused { get; private set; }

    /// <summary>
    /// Looks a resource up by its name; a hit makes it the most recently used, a miss is counted.
    /// </summary>
    /// <param name="key">The resource name (any case).</param>
    /// <param name="bytes">The cached bytes when found; null when not.</param>
    /// <returns>Whether it was cached.</returns>
    public bool TryGet(string key, out byte[] bytes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        if (!_index.TryGetValue(Normalize(key), out LinkedListNode<Entry>? node))
        {
            Misses++;
            bytes = null!;
            return false;
        }

        _order.Remove(node);
        _order.AddFirst(node);
        Hits++;
        bytes = node.Value.Bytes;
        return true;
    }

    /// <summary>Stores the bytes just read, evicting the least recently used resources until it fits.</summary>
    /// <param name="key">The resource name (any case).</param>
    /// <param name="bytes">The bytes; a null or empty array is ignored.</param>
    public void Put(string key, byte[] bytes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        if (bytes is null || bytes.Length == 0) return;

        string normalized = Normalize(key);
        if (bytes.Length > BudgetBytes)
        {
            Refused++;
            _log?.Invoke($"resource-cache refuse {normalized} {bytes.Length} bytes > budget {BudgetBytes}");
            return;
        }

        if (_index.TryGetValue(normalized, out LinkedListNode<Entry>? existing))
        {
            _used -= existing.Value.Bytes.Length;
            _order.Remove(existing);
            _index.Remove(normalized);
        }

        while (_used + bytes.Length > BudgetBytes && _order.Last is { } oldest)
        {
            _order.RemoveLast();
            _index.Remove(oldest.Value.Key);
            _used -= oldest.Value.Bytes.Length;
            Evictions++;
            _log?.Invoke($"resource-cache evict {oldest.Value.Key} {oldest.Value.Bytes.Length} bytes");
        }

        var node = new LinkedListNode<Entry>(new Entry(normalized, bytes));
        _order.AddFirst(node);
        _index[normalized] = node;
        _used += bytes.Length;
    }

    /// <summary>Drops one resource (nothing happens when it is not cached).</summary>
    /// <param name="key">The resource name.</param>
    public bool Remove(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        if (!_index.TryGetValue(Normalize(key), out LinkedListNode<Entry>? node)) return false;
        _index.Remove(Normalize(key));
        _order.Remove(node);
        _used -= node.Value.Bytes.Length;
        return true;
    }

    /// <summary>Drops everything (a game switch, or a memory warning); the counters are kept.</summary>
    public void Clear()
    {
        _index.Clear();
        _order.Clear();
        _used = 0;
    }

    /// <summary>A snapshot for the <c>[perf]</c> line.</summary>
    public CacheStats Stats() => new(_used, BudgetBytes, _index.Count, Hits, Misses, Evictions, Refused);

    private static string Normalize(string key) => key.ToUpperInvariant();
}
