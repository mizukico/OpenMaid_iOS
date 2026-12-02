#if OME_IOS_PLATFORM
using System;
using System.Diagnostics;
using Ome.Platform.Ios.Diagnostics;

namespace Ome.Platform.Ios.Host;

/// <summary>
/// Feeds and prints the three device numbers the memory budget is judged by: peak physical memory, movie frame/decode time,
/// and the decode+upload cost of a 1024×576 picture.
/// </summary>
/// <remarks>
/// <para>
/// The numbers are counted in-process and written as one line — <c>[perf] mem_peak_mb=… frame_p95_ms=… decode_p95_ms=…
/// tex_p50_ms=… tex_p95_ms=…</c> — so a device report can be grepped instead of asking anyone to run a probe. It prints at
/// startup, when a capture/export is asked for (<see cref="IosHost.RequestCapture"/>), and when the host stops; the interval
/// keeps a busy capture loop from flooding the log.
/// </para>
/// <para>
/// <b>Reading physical memory on iOS.</b> <see cref="Process.WorkingSet64"/> is the number when the platform fills it in;
/// the GC's committed bytes are the fallback. A zero reading is reported as zero rather than guessed: a made-up peak is
/// worse than a missing one.
/// </para>
/// </remarks>
public static class PerformanceReporter
{
    /// <summary>Don't print more often than this unless forced.</summary>
    private static readonly TimeSpan MinimumInterval = TimeSpan.FromSeconds(60);

    private static DateTimeOffset _lastLogged = DateTimeOffset.MinValue;

    /// <summary>The counters the whole app shares; the resource cache's numbers ride on its line.</summary>
    public static PerformanceCounters Counters { get; } = CreateCounters();

    private static PerformanceCounters CreateCounters()
    {
        var counters = new PerformanceCounters();
        counters.AttachResourceCache(ResourceCache.Default.Stats);
        return counters;
    }

    /// <summary>Takes one memory reading into the peak.</summary>
    public static void SampleMemory() => Counters.ObserveMemory(ReadMemoryBytes());

    /// <summary>The current physical-memory reading in bytes, or 0 when the platform will not say.</summary>
    public static long ReadMemoryBytes()
    {
        try
        {
            using Process process = Process.GetCurrentProcess();
            long workingSet = process.WorkingSet64;
            if (workingSet > 0) return workingSet;
        }
        catch (Exception)
        {
            // Some platforms refuse; the GC's view is the fallback.
        }

        try
        {
            long committed = GC.GetGCMemoryInfo().TotalCommittedBytes;
            if (committed > 0) return committed;
        }
        catch (Exception)
        {
            // Nothing to report then; zero means "unmeasured", not "small".
        }

        return 0;
    }

    /// <summary>
    /// Writes the performance line to the app log, at most once a minute unless <paramref name="force"/>.
    /// </summary>
    /// <param name="log">The platform log.</param>
    /// <param name="force">Print even when the interval has not passed (startup, capture, stop).</param>
    public static void Log(PlatformLog log, bool force = false)
    {
        ArgumentNullException.ThrowIfNull(log);
        SampleMemory();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        if (!force && now - _lastLogged < MinimumInterval) return;
        _lastLogged = now;
        log.Info("perf", Counters.Summary());
    }
}
#endif
