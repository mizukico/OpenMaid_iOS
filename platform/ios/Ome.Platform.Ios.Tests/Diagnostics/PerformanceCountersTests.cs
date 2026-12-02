using Ome.Platform.Ios.Diagnostics;

namespace Ome.Platform.Ios.Tests.Diagnostics;

/// <summary>
/// The three device numbers of the memory budget: a fixed-bucket histogram gives a deterministic p95, the peak memory is a
/// high-water mark compared with the conservative 4.4 GB, and the one log line carries every token the budget names.
/// </summary>
public sealed class PerformanceCountersTests
{
    [Fact]
    public void ThePercentileIsTheNearestRankBucket()
    {
        var histogram = new MillisecondHistogram();
        for (int value = 1; value <= 100; value++) histogram.Add(value);

        Assert.Equal(100, histogram.Count);
        Assert.Equal(50, histogram.Percentile(50));
        Assert.Equal(95, histogram.Percentile(95));
        Assert.Equal(100, histogram.Percentile(100));
        Assert.Equal(1, histogram.Percentile(1));
    }

    [Fact]
    public void AnEmptyHistogramReadsZero()
        => Assert.Equal(0, new MillisecondHistogram().Percentile(95));

    [Fact]
    public void AFixedSetGivesTheExactP50AndP95()
    {
        var histogram = new MillisecondHistogram();
        double[] samples = [39, 41, 40, 40, 41, 59, 60, 61, 39, 40, 41, 42, 43, 44, 45, 46, 47, 48, 49, 50];
        foreach (double sample in samples) histogram.Add(sample);

        // 20 samples: p50 is rank 10 → the 10th smallest is 43; p95 is rank 19 → 60.
        Assert.Equal(43, histogram.Percentile(50));
        Assert.Equal(60, histogram.Percentile(95));
    }

    [Fact]
    public void ValuesBeyondTheRangeLandInTheOverflowBucket()
    {
        var histogram = new MillisecondHistogram(10);
        histogram.Add(500);

        Assert.Equal(10, histogram.Percentile(95));   // reported as the top of the range
    }

    [Fact]
    public void NegativeAndNaNSamplesAreIgnored()
    {
        var histogram = new MillisecondHistogram();
        histogram.Add(-1);
        histogram.Add(double.NaN);
        histogram.Add(4);

        Assert.Equal(1, histogram.Count);
        Assert.Equal(4, histogram.Percentile(95));
    }

    [Fact]
    public void ThePeakMemoryIsTheHighWaterMarkAndIsComparedWithTheConservativeCeiling()
    {
        var counters = new PerformanceCounters();
        counters.ObserveMemory(1_000_000_000);
        counters.ObserveMemory(3_000_000_000);
        counters.ObserveMemory(2_000_000_000);   // lower readings do not lower the peak

        Assert.Equal(3_000_000_000, counters.PeakMemoryBytes);
        Assert.True(counters.MemoryWithinBudget);

        counters.ObserveMemory(PerformanceCounters.PeakMemoryCeilingBytes + 1);
        Assert.False(counters.MemoryWithinBudget);
    }

    [Fact]
    public void TheLogLineCarriesEveryTokenTheBudgetNames()
    {
        var counters = new PerformanceCounters();
        counters.ObserveMemory(2_500_000_000);
        counters.RecordFrame(15.0);
        counters.RecordFrame(16.0);
        counters.RecordFrame(30.0);              // one slow frame among fast ones
        counters.RecordMovieDecode(5.5);
        counters.RecordTextureUpload(38.0);
        counters.RecordTextureUpload(55.0);

        string line = counters.Summary();

        Assert.Contains("mem_peak_mb=2500.0", line);
        Assert.Contains("frame_p95_ms=30", line);
        Assert.Contains("decode_p95_ms=6", line);    // 5.5 rounds to bucket 6
        Assert.Contains("tex_p50_ms=38", line);
        Assert.Contains("tex_p95_ms=55", line);
        Assert.Contains("mem_budget_mb=4400", line);
        Assert.Contains("verdict=over:frame_p95_ms", line);
    }

    [Fact]
    public void AnEmptyRunVerdictsOKButReportsThePeakItSaw()
    {
        var counters = new PerformanceCounters();
        counters.ObserveMemory(100_000_000);

        string line = counters.Summary();

        Assert.Contains("verdict=ok", line);
        Assert.Contains("frame_p95_ms=0", line);
        Assert.Contains("tex_p50_ms=0", line);
    }

    [Fact]
    public void TheBudgetConstantsAreTheDocumentedOnes()
    {
        Assert.Equal(4_400L * 1_000_000, PerformanceCounters.PeakMemoryCeilingBytes);
        Assert.Equal(16.7, PerformanceCounters.FrameBudgetMs);
        Assert.Equal(8.0, PerformanceCounters.DecodeBudgetMs);
        Assert.Equal(40.0, PerformanceCounters.TextureUploadP50Ms);
        Assert.Equal(60.0, PerformanceCounters.TextureUploadP95Ms);
    }

    [Fact]
    public void ResetForgetsEverything()
    {
        var counters = new PerformanceCounters();
        counters.ObserveMemory(2_000_000_000);
        counters.RecordFrame(10);

        counters.Reset();

        Assert.Equal(0, counters.PeakMemoryBytes);
        Assert.Equal(0, counters.FrameTimesMs.Count);
        Assert.Contains("verdict=ok", counters.Summary());
    }
}
