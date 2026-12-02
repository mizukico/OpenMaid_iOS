namespace Ome.Platform.Ios.Diagnostics;

/// <summary>
/// The limits and switches of the diagnostics package (`内部文档 DIAGNOSTICS-SCHEMA.md（本仓库不含文档）` v1 §6).
/// </summary>
/// <remarks>
/// The defaults are the contract's values, so a host that passes nothing gets the documented behaviour. A device
/// build keeps them; a development host may tighten them (a few frames, a small log) so a test runs in a second.
/// </remarks>
public sealed record DiagnosticsOptions
{
    /// <summary>The folder under the app's Documents that holds Diagnostics; Files-App visible.</summary>
    public string DocumentsFolderName { get; init; } = "OpenMaidLogs";

    /// <summary>Whether the package is produced at all. Off means the whole feature costs nothing.</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>Frames kept; the oldest is dropped when a new one makes the count exceed it.</summary>
    public int MaxFrames { get; init; } = 20;

    /// <summary>All diagnostics log files together, at most (`§6`: 20 MB).</summary>
    public long MaxLogBytes { get; init; } = 20L * 1024 * 1024;

    /// <summary>The number of <c>log-NNNN.txt</c> files the log rotates through.</summary>
    public int LogGenerations { get; init; } = 8;

    /// <summary>A bundle at most, before frames or log generations are left out (`§6`: 50 MB).</summary>
    public long MaxBundleBytes { get; init; } = 50L * 1024 * 1024;

    /// <summary>Scene changes kept in <c>scene.txt</c>.</summary>
    public int SceneLines { get; init; } = 200;

    /// <summary>One frame is captured per this many scene changes; 0 disables the sampling (§6 default: every 50).</summary>
    public int SceneSamplesEvery { get; init; } = 50;

    /// <summary>Whether a save's name, size and hash are written to <c>index.json</c> (never its content).</summary>
    public bool FingerprintSaves { get; init; } = true;

    /// <summary>Throws when a value cannot be honoured, rather than silently clamping the contract.</summary>
    public DiagnosticsOptions Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(DocumentsFolderName);
        if (MaxFrames < 1) throw new ArgumentOutOfRangeException(nameof(MaxFrames), MaxFrames, "at least one frame");
        if (MaxLogBytes < 64 * 1024) throw new ArgumentOutOfRangeException(nameof(MaxLogBytes), MaxLogBytes, "at least 64 KiB");
        if (LogGenerations < 1) throw new ArgumentOutOfRangeException(nameof(LogGenerations), LogGenerations, "at least one");
        if (MaxBundleBytes < 1024 * 1024) throw new ArgumentOutOfRangeException(nameof(MaxBundleBytes), MaxBundleBytes, "at least 1 MiB");
        if (SceneLines < 1) throw new ArgumentOutOfRangeException(nameof(SceneLines), SceneLines, "at least one");
        if (SceneSamplesEvery < 0) throw new ArgumentOutOfRangeException(nameof(SceneSamplesEvery), SceneSamplesEvery, "not negative");
        return this;
    }
}
