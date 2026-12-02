namespace SpikeCore;

/// <summary>
/// One run of every probe, in the order a reader wants them: what the device is, what the file
/// system allows, what JSON survives, and what the threads do.
/// </summary>
public static class ProbeRunner
{
    /// <param name="sandboxRoot">Writable directory (Godot's <c>user://</c>, globalised).</param>
    /// <param name="bundleFile">A file inside the read-only app bundle (<c>res://</c>).</param>
    /// <param name="reportPath">Where the report itself will be written, recorded in the report.</param>
    /// <param name="godotVersion">The engine string the app was built with.</param>
    /// <param name="reason">Why this run happened.</param>
    public static async Task<SpikeReport> RunAllAsync(
        string sandboxRoot,
        string bundleFile,
        string reportPath,
        string godotVersion,
        string reason)
    {
        var results = new List<ProbeResult>();

        results.AddRange(EnvironmentProbe.Run());
        results.AddRange(FileProbe.Run(sandboxRoot, bundleFile));
        results.AddRange(JsonProbe.Run(results));
        results.AddRange(await ThreadProbe.RunAsync().ConfigureAwait(false));

        return new SpikeReport
        {
            Reason = reason,
            GeneratedAtUtc = DateTime.UtcNow.ToString("O"),
            ReportPath = reportPath,
            GodotVersion = godotVersion,
            AppVersion = typeof(ProbeRunner).Assembly.GetName().Version?.ToString() ?? "unknown",
            Results = results,
        };
    }
}
