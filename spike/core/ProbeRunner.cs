namespace SpikeCore;

/// <summary>
/// One run of every probe, in the order a reader wants them: what the device is, how the app was
/// installed, what the file system allows, what the engine's own VFS can read, what JSON survives,
/// what the threads do, and what the lifecycle notifications actually did.
/// </summary>
public static class ProbeRunner
{
    /// <param name="sandboxRoot">Writable directory (Godot's <c>user://</c>, globalised).</param>
    /// <param name="reportPath">Where the report itself will be written, recorded in the report.</param>
    /// <param name="godotVersion">The engine string the app was built with.</param>
    /// <param name="reason">Why this run happened.</param>
    /// <param name="location">
    /// The app directory and the executable it was derived from. A location that could not be resolved is reported as a
    /// failed <c>layout.detected</c> probe with the reason, never as an empty path that reads like a normal answer.
    /// </param>
    /// <param name="engineProbes">
    /// Probes that need the engine (the bundle/VFS ones); the platform-independent half cannot run them.
    /// </param>
    /// <param name="trace">Per-type lifecycle notification counters collected since launch.</param>
    public static async Task<SpikeReport> RunAllAsync(
        string sandboxRoot,
        string reportPath,
        string godotVersion,
        string reason,
        AppLocation location,
        IReadOnlyList<ProbeResult> engineProbes,
        LifecycleTrace trace)
    {
        ArgumentNullException.ThrowIfNull(location);
        AppLayout layout = LayoutDetector.Detect(location.ExecutablePath, location.Directory);
        var results = new List<ProbeResult>();

        results.AddRange(EnvironmentProbe.Run());
        results.Add(new ProbeResult
        {
            Name = "layout.detected",
            Ok = location.Resolved,
            Detail = location.Resolved
                ? $"{layout}: {LayoutDetector.Describe(layout)}; appDir={location.Directory}; "
                  + $"engine res:// answered '{location.EngineReportedResDirectory}'; executable={location.ExecutablePath}"
                : $"{layout}: {LayoutDetector.Describe(layout)}; appDir UNRESOLVED: {location.Problem}; "
                  + $"engine res:// answered '{location.EngineReportedResDirectory}'; executable={location.ExecutablePath}",
        });
        results.AddRange(engineProbes);
        results.AddRange(FileProbe.Run(sandboxRoot));
        results.AddRange(JsonProbe.Run(results));
        results.AddRange(await ThreadProbe.RunAsync().ConfigureAwait(false));
        results.Add(LifecycleProbe.RoundTrip(trace));
        results.Add(LifecycleProbe.Trace(trace));
        results.Add(LifecycleProbe.Order(trace));

        return new SpikeReport
        {
            Reason = reason,
            GeneratedAtUtc = DateTime.UtcNow.ToString("O"),
            ReportPath = reportPath,
            Layout = layout.ToString(),
            GodotVersion = godotVersion,
            AppVersion = typeof(ProbeRunner).Assembly.GetName().Version?.ToString() ?? "unknown",
            Results = results,
        };
    }
}
