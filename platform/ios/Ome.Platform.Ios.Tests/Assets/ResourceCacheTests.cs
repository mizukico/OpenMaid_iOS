namespace Ome.Platform.Ios.Tests.Assets;

using Ome.Platform.Ios;
using Ome.Platform.Ios.Media;

/// <summary>
/// The resource cache: a byte ceiling (not an entry count), LRU eviction, refusal of anything larger than the whole budget,
/// case-insensitive keys, honest hit/eviction counters — and its own pool, so a raw resource can never evict a decoded
/// picture.
/// </summary>
public sealed class ResourceCacheTests
{
    private const int KiB = 1024;

    private static byte[] Bytes(int size, byte fill = 1)
    {
        var bytes = new byte[size];
        Array.Fill(bytes, fill);
        return bytes;
    }

    [Fact]
    public void TheCeilingIsBytesAndEvictionKeepsTheUsageUnderIt()
    {
        var cache = new ResourceCache(3 * KiB);
        cache.Put("A", Bytes(KiB));
        cache.Put("B", Bytes(KiB));
        cache.Put("C", Bytes(KiB));

        cache.Put("D", Bytes(KiB));      // the fourth KiB cannot fit: "A" is the oldest

        Assert.Equal(3 * KiB, cache.UsedBytes);
        Assert.False(cache.TryGet("A", out _));
        Assert.True(cache.TryGet("B", out _));
        Assert.Equal(1, cache.Evictions);
    }

    [Fact]
    public void AHitMakesAResourceTheMostRecentlyUsed()
    {
        var cache = new ResourceCache(2 * KiB);
        cache.Put("A", Bytes(KiB));
        cache.Put("B", Bytes(KiB));

        Assert.True(cache.TryGet("A", out _));   // A is now newest, so B goes
        cache.Put("C", Bytes(KiB));

        Assert.True(cache.TryGet("A", out _));
        Assert.False(cache.TryGet("B", out _));
    }

    [Fact]
    public void AResourceLargerThanTheWholeBudgetIsRefusedAndCounted()
    {
        var cache = new ResourceCache(KiB);

        cache.Put("HUGE", Bytes(2 * KiB));

        Assert.Equal(0, cache.UsedBytes);
        Assert.Equal(0, cache.Count);
        Assert.Equal(1, cache.Refused);
    }

    [Fact]
    public void KeysAreCaseInsensitive()
    {
        var cache = new ResourceCache();
        cache.Put("init2.bin", Bytes(16));

        Assert.True(cache.TryGet("INIT2.BIN", out byte[] bytes));
        Assert.Equal(16, bytes.Length);
        // Storing the same resource under another case replaces it instead of doubling the usage.
        cache.Put("Init2.Bin", Bytes(16));
        Assert.Equal(1, cache.Count);
        Assert.Equal(16, cache.UsedBytes);
    }

    [Fact]
    public void HitsAndMissesAreCounted()
    {
        var cache = new ResourceCache();
        cache.Put("A", Bytes(8));

        Assert.True(cache.TryGet("A", out _));
        Assert.False(cache.TryGet("B", out _));

        CacheStats stats = cache.Stats();
        Assert.Equal(1, stats.Hits);
        Assert.Equal(1, stats.Misses);
        Assert.Equal(0.5, stats.HitRate);
    }

    [Fact]
    public void TheCountersReachThePerformanceLineAtTheEnd()
    {
        var cache = new ResourceCache();
        cache.Put("A", Bytes(1024));
        Assert.True(cache.TryGet("A", out _));
        Assert.False(cache.TryGet("B", out _));

        var counters = new Ome.Platform.Ios.Diagnostics.PerformanceCounters();
        counters.AttachResourceCache(cache.Stats);
        string line = counters.Summary();

        Assert.Contains("res_used_mb=0", line);
        Assert.Contains("res_hits=1", line);
        Assert.Contains("res_misses=1", line);
        Assert.Contains("res_refused=0", line);
        Assert.EndsWith($" {cache.Stats().Fields("res")}", line);   // appended, not interleaved
    }

    [Fact]
    public void TheDefaultBudgetIsTheCarvedOutTwoHundredFiftySixMebibytes()
    {
        Assert.Equal(256L * 1024 * 1024, ResourceCache.DefaultBudgetBytes);
        Assert.Same(ResourceCache.Default, ResourceCache.Default);
    }

    [Fact]
    public void TheTwoPoolsAreSeparate()
    {
        // The decision under test: pictures and raw bytes do not share a ceiling. A maxed-out resource cache must leave the
        // picture cache untouched (and vice versa), or a 9 MB OGG read would evict decoded textures and force re-decodes.
        var pictures = new Ome.Platform.Ios.Media.ImageCache<string>(2 * ImageBudget.RgbaBytes(1024, 576));
        pictures.TryAdd("SO020A.AGF", ImageBudget.RgbaBytes(1024, 576));

        var resources = new ResourceCache(KiB);
        resources.Put("BIG.OGG", Bytes(KiB));          // fills the resource pool
        resources.Put("BIG2.OGG", Bytes(KiB));         // evicts nothing in the picture pool

        Assert.Equal(1, resources.Evictions);
        Assert.True(pictures.Contains("SO020A.AGF"), "the picture cache must not be touched by resource pressure");
        Assert.Equal(ImageBudget.RgbaBytes(1024, 576), pictures.CurrentBytes);
    }

    [Fact]
    public void RemoveAndClearKeepTheUsageHonest()
    {
        var cache = new ResourceCache(4 * KiB);
        cache.Put("A", Bytes(KiB));
        cache.Put("B", Bytes(KiB));

        Assert.True(cache.Remove("a"));
        Assert.False(cache.Remove("a"));
        Assert.Equal(KiB, cache.UsedBytes);

        cache.Clear();
        Assert.Equal(0, cache.UsedBytes);
        Assert.Equal(0, cache.Count);
    }

    [Fact]
    public void AnEmptyResourceIsIgnoredAndANonPositiveBudgetIsRefused()
    {
        var cache = new ResourceCache();
        cache.Put("A", []);
        Assert.Equal(0, cache.Count);

        Assert.Throws<ArgumentOutOfRangeException>(() => new ResourceCache(0));
    }

    [Fact]
    public void EvictionsAndRefusalsAreLogged()
    {
        var lines = new List<string>();
        var cache = new ResourceCache(KiB, lines.Add);
        cache.Put("A", Bytes(KiB));
        cache.Put("B", Bytes(KiB));
        cache.Put("HUGE", Bytes(2 * KiB));

        Assert.Contains(lines, line => line.Contains("resource-cache evict A"));
        Assert.Contains(lines, line => line.Contains("resource-cache refuse HUGE"));
    }
}
