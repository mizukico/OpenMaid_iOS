using Ome.Platform.Ios.Media;

namespace Ome.Platform.Ios.Tests.Media;

/// <summary>
/// The picture cache counts bytes, not entries: storing past the ceiling evicts the least recently used picture until the
/// occupancy fits, and the counters say what happened (hits, misses, evictions, refusals).
/// </summary>
public sealed class ImageCacheTests
{
    private const int Ki = 1024;

    [Fact]
    public void StoringPastTheCeilingEvictsTheLeastRecentlyUsed()
    {
        var cache = new ImageCache<string>(3 * Ki);
        cache.TryAdd("a", Ki);
        cache.TryAdd("b", Ki);
        cache.TryAdd("c", Ki);

        cache.TryAdd("d", Ki);           // 4 KiB into a 3 KiB cache: "a" is the oldest

        Assert.Equal(3 * Ki, cache.CurrentBytes);
        Assert.False(cache.Contains("a"));
        Assert.True(cache.Contains("b"));
        Assert.True(cache.Contains("d"));
        Assert.Equal(1, cache.Evictions);
    }

    [Fact]
    public void ARecentHitProtectsAPictureFromEviction()
    {
        var cache = new ImageCache<string>(2 * Ki);
        cache.TryAdd("a", Ki);
        cache.TryAdd("b", Ki);

        Assert.True(cache.Contains("a"));   // a hit makes "a" the most recently used
        cache.TryAdd("c", Ki);              // so "b" goes, not "a"

        Assert.True(cache.Contains("a"));
        Assert.False(cache.Contains("b"));
        Assert.True(cache.Contains("c"));
    }

    [Fact]
    public void OccupancyNeverExceedsTheCeiling()
    {
        var cache = new ImageCache<int>(10 * Ki);
        for (int index = 0; index < 100; index++) cache.TryAdd(index, 3 * Ki);

        Assert.True(cache.CurrentBytes <= cache.BudgetBytes);
        Assert.True(cache.Count <= 3);
    }

    [Fact]
    public void APictureLargerThanTheWholeBudgetIsRefusedAndCounted()
    {
        var cache = new ImageCache<string>(Ki);

        Assert.False(cache.TryAdd("huge", 2 * Ki));
        Assert.Equal(0, cache.CurrentBytes);
        Assert.Equal(1, cache.RejectedTooLarge);
        Assert.Equal(0, cache.Count);
    }

    [Fact]
    public void StoringTheSameKeyReplacesItsSize()
    {
        var cache = new ImageCache<string>(4 * Ki);
        cache.TryAdd("a", Ki);
        cache.TryAdd("a", 2 * Ki);

        Assert.Equal(1, cache.Count);
        Assert.Equal(2 * Ki, cache.CurrentBytes);
    }

    [Fact]
    public void HitsMissesAndTheRateAreCounted()
    {
        var cache = new ImageCache<string>();
        cache.TryAdd("a", 100);

        Assert.True(cache.Contains("a"));
        Assert.True(cache.Contains("a"));
        Assert.False(cache.Contains("b"));
        cache.RecordMiss();

        Assert.Equal(2, cache.Hits);
        Assert.Equal(2, cache.Misses);
        Assert.Equal(0.5, cache.HitRate);
        Assert.Contains("hit_rate=0.5", cache.Summary());
    }

    [Fact]
    public void RemoveAndClearKeepTheBytesHonest()
    {
        var cache = new ImageCache<string>(4 * Ki);
        cache.TryAdd("a", Ki);
        cache.TryAdd("b", Ki);

        Assert.True(cache.Remove("a"));
        Assert.False(cache.Remove("a"));
        Assert.Equal(Ki, cache.CurrentBytes);

        cache.Clear();
        Assert.Equal(0, cache.CurrentBytes);
        Assert.Equal(0, cache.Count);
    }

    [Fact]
    public void TheSummaryIsMachineReadable()
    {
        var cache = new ImageCache<string>(ImageBudget.ConservativeCacheBytes);
        cache.TryAdd("a", ImageBudget.RgbaBytes(1024, 576));

        string summary = cache.Summary();

        Assert.Contains("budget_mb=1500", summary);
        Assert.Contains("used_mb=2", summary);            // 2,359,296 B = 2.25 MiB, reported whole
        Assert.Contains("entries=1", summary);
        Assert.Contains("evictions=0", summary);
    }

    [Fact]
    public void ANonPositiveBudgetIsRefused()
        => Assert.Throws<ArgumentOutOfRangeException>(() => new ImageCache<string>(0));

    [Fact]
    public void EvictionsAreLoggedWithThePictureThatWent()
    {
        var lines = new List<string>();
        var cache = new ImageCache<string>(Ki, lines.Add);
        cache.TryAdd("a", Ki);
        cache.TryAdd("b", Ki);

        Assert.Single(lines);
        Assert.Contains("image-cache evict a", lines[0]);
    }
}
