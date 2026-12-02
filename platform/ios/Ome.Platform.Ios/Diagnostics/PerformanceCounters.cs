namespace Ome.Platform.Ios.Diagnostics;

/// <summary>
/// A fixed-bucket millisecond histogram: enough for a p95 to be measured on a phone without keeping every sample.
/// </summary>
/// <remarks>
/// One bucket per millisecond up to <c>maxMs</c>, plus a final overflow bucket, so memory is a few kilobytes however long
/// the game runs. A percentile is the <b>nearest-rank</b> bucket edge: for a budget check that is the number to compare
/// with "≤16.7 ms", and it is deterministic, which is what the tests need.
/// </remarks>
public sealed class MillisecondHistogram
{
    private readonly long[] _buckets;

    /// <summary>Creates a histogram with one bucket per millisecond up to <paramref name="maxMs"/>.</summary>
    /// <param name="maxMs">The largest value kept in its own bucket (default 2000 ms, far above any frame).</param>
    public MillisecondHistogram(int maxMs = 2_000)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxMs);
        MaxMs = maxMs;
        _buckets = new long[maxMs + 1];   // the last one is the overflow bucket
    }

    /// <summary>The largest value with its own bucket; larger samples land in the overflow bucket.</summary>
    public int MaxMs { get; }

    /// <summary>How many samples were added.</summary>
    public long Count { get; private set; }

    /// <summary>Adds one sample in milliseconds.</summary>
    /// <param name="milliseconds">A non-negative duration; negatives are ignored rather than corrupting the spread.</param>
    public void Add(double milliseconds)
    {
        if (double.IsNaN(milliseconds) || milliseconds < 0) return;
        int bucket = milliseconds >= MaxMs ? MaxMs : (int)Math.Round(milliseconds);
        _buckets[bucket]++;
        Count++;
    }

    /// <summary>
    /// The <paramref name="percentile"/> percentile (0–100) as a millisecond bucket edge; 0 when there are no samples.
    /// </summary>
    /// <param name="percentile">The percentile to read, e.g. 95 for p95.</param>
    public double Percentile(double percentile)
    {
        if (Count == 0) return 0;
        double clamped = Math.Clamp(percentile, 0, 100);
        long rank = (long)Math.Ceiling(clamped / 100.0 * Count);
        if (rank < 1) rank = 1;
        long seen = 0;
        for (int bucket = 0; bucket < _buckets.Length; bucket++)
        {
            seen += _buckets[bucket];
            if (seen >= rank) return bucket;
        }

        return MaxMs;
    }

    /// <summary>Forgets every sample (the counters of a new round).</summary>
    public void Reset()
    {
        Array.Clear(_buckets);
        Count = 0;
    }
}

/// <summary>
/// The three device numbers `PERF-BUDGET-2026-12-02.md` §3/§5/§7 ask for, counted in the process and printed as one line.
/// </summary>
/// <remarks>
/// <para>
/// Nothing here samples on its own: the host feeds it what it already knows (a frame's total time, the decode part, a
/// texture upload's cost, the current physical-memory reading). That keeps the measurement inside the app — no probe for the
/// user to run — and keeps the percentages testable with fixed inputs.
/// </para>
/// <para>
/// <b>Units.</b> Memory is reported in decimal MB (<c>bytes / 1_000_000</c>) so the number compares directly with the
/// budget's "≤4.4 GB"; durations are milliseconds. The log line is
/// <c>mem_peak_mb=… frame_p95_ms=… decode_p95_ms=… tex_p50_ms=… tex_p95_ms=…</c>, followed by the counters and a verdict.
/// </para>
/// </remarks>
public sealed class PerformanceCounters
{
    /// <summary>Longest frame the port must hold: 60 fps.</summary>
    public const double FrameBudgetMs = 16.7;

    /// <summary>How much of a frame the movie decode may take.</summary>
    public const double DecodeBudgetMs = 8.0;

    /// <summary>Conservative peak-memory ceiling: 4.4 GB, in decimal MB.</summary>
    public const long PeakMemoryCeilingBytes = 4_400L * 1_000_000;

    /// <summary>Texture upload target for a 1024×576 picture (p50).</summary>
    public const double TextureUploadP50Ms = 40.0;

    /// <summary>Texture upload limit for a 1024×576 picture (p95).</summary>
    public const double TextureUploadP95Ms = 60.0;

    private Func<CacheStats>? _resourceCache;
    private Func<ResourceSourceStats>? _resourceProvenance;

    /// <summary>The largest physical-memory reading seen, in bytes.</summary>
    public long PeakMemoryBytes { get; private set; }

    /// <summary>Whole-frame times, fed by the host each rendered frame.</summary>
    public MillisecondHistogram FrameTimesMs { get; } = new(200);

    /// <summary>The decode part of a movie frame.</summary>
    public MillisecondHistogram DecodeTimesMs { get; } = new(200);

    /// <summary>Decode + texture upload for one picture (the 1024×576 measurement).</summary>
    public MillisecondHistogram TextureUploadMs { get; } = new(2_000);

    /// <summary>Records a physical-memory reading; the peak is what matters.</summary>
    /// <param name="bytes">The reading in bytes; non-positive readings are ignored.</param>
    public void ObserveMemory(long bytes)
    {
        if (bytes > PeakMemoryBytes) PeakMemoryBytes = bytes;
    }

    /// <summary>Records one rendered frame's total time.</summary>
    /// <param name="milliseconds">Frame time.</param>
    public void RecordFrame(double milliseconds) => FrameTimesMs.Add(milliseconds);

    /// <summary>Records the decode part of one movie frame.</summary>
    /// <param name="milliseconds">Decode time.</param>
    public void RecordMovieDecode(double milliseconds) => DecodeTimesMs.Add(milliseconds);

    /// <summary>Records one picture's decode + upload time (the 1024×576 path).</summary>
    /// <param name="milliseconds">Decode plus upload.</param>
    public void RecordTextureUpload(double milliseconds) => TextureUploadMs.Add(milliseconds);

    /// <summary>Whether the peak memory is inside the conservative ceiling.</summary>
    public bool MemoryWithinBudget => PeakMemoryBytes <= PeakMemoryCeilingBytes;

    /// <summary>The resource cache's counters, when the host attached one; null otherwise.</summary>
    public CacheStats? ResourceCacheStats => _resourceCache?.Invoke();

    /// <summary>
    /// Attaches the resource cache's numbers to the line. Appended at the end so a reader of the older fields is unaffected.
    /// </summary>
    /// <param name="stats">Returns the cache's current counters; null detaches.</param>
    public void AttachResourceCache(Func<CacheStats>? stats) => _resourceCache = stats;

    /// <summary>
    /// Attaches the read-provenance counters (loose vs archive). Also appended at the end: this field set grew after the
    /// cache's, and a reader of the older tokens keeps working.
    /// </summary>
    /// <param name="stats">Returns the provenance counters; null detaches.</param>
    public void AttachResourceProvenance(Func<ResourceSourceStats>? stats) => _resourceProvenance = stats;

    /// <summary>The one machine-readable line the log carries.</summary>
    public string Summary()
    {
        double memMb = PeakMemoryBytes / 1_000_000.0;
        string line = $"mem_peak_mb={memMb:0.0} frame_p95_ms={FrameTimesMs.Percentile(95):0.###} "
                      + $"decode_p95_ms={DecodeTimesMs.Percentile(95):0.###} tex_p50_ms={TextureUploadMs.Percentile(50):0.###} "
                      + $"tex_p95_ms={TextureUploadMs.Percentile(95):0.###} "
                      + $"frames={FrameTimesMs.Count} decodes={DecodeTimesMs.Count} textures={TextureUploadMs.Count} "
                      + $"mem_budget_mb={PeakMemoryCeilingBytes / 1_000_000} {Verdict()}";
        // New fields go last: the tokens above keep their positions for anything that already parses them.
        if (_resourceCache?.Invoke() is { } cache) line += " " + cache.Fields("res");
        if (_resourceProvenance?.Invoke() is { } provenance) line += " " + provenance.Fields();
        return line;
    }

    /// <summary>The pass/fail part, naming every number that is over its budget.</summary>
    public string Verdict()
    {
        var over = new List<string>(4);
        if (!MemoryWithinBudget) over.Add("mem_peak_mb");
        if (FrameTimesMs.Count > 0 && FrameTimesMs.Percentile(95) > FrameBudgetMs) over.Add("frame_p95_ms");
        if (DecodeTimesMs.Count > 0 && DecodeTimesMs.Percentile(95) > DecodeBudgetMs) over.Add("decode_p95_ms");
        if (TextureUploadMs.Count > 0 && TextureUploadMs.Percentile(50) > TextureUploadP50Ms) over.Add("tex_p50_ms");
        if (TextureUploadMs.Count > 0 && TextureUploadMs.Percentile(95) > TextureUploadP95Ms) over.Add("tex_p95_ms");
        return over.Count == 0 ? "verdict=ok" : "verdict=over:" + string.Join(",", over);
    }

    /// <summary>Forgets every sample and the peak (a new game session).</summary>
    public void Reset()
    {
        FrameTimesMs.Reset();
        DecodeTimesMs.Reset();
        TextureUploadMs.Reset();
        PeakMemoryBytes = 0;
    }
}
