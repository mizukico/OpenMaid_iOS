namespace SpikeCore;

/// <summary>
/// Where this run's own app lives: the directory the executable sits in.
/// </summary>
/// <remarks>
/// <para>
/// The spike used to take the app directory from <c>ProjectSettings.GlobalizePath("res://")</c>. That returns an empty
/// string for an exported iOS build, because <c>res://</c> is inside the pack and has no directory of its own; the device
/// report of 2026-12-02 showed <c>appDir=</c> with nothing after it, and every probe that combined it with a file name
/// then either threw (<c>Directory.GetFiles("")</c> is an <see cref="ArgumentException"/>) or wrote into the process's
/// current directory and reported a false success.
/// </para>
/// <para>
/// So the directory is derived from the executable instead — the one path the runtime always reports — and the engine's
/// own answer is kept as evidence beside it, not as the value. A path that cannot be derived is <b>not</b> replaced by an
/// empty string: the location records why it is unknown, and a probe that needs it fails with that reason.
/// </para>
/// </remarks>
public sealed class AppLocation
{
    private readonly string? _problem;

    private AppLocation(string executablePath, string directory, string engineReportedResDirectory, string? problem)
    {
        ExecutablePath = executablePath;
        Directory = directory;
        EngineReportedResDirectory = engineReportedResDirectory;
        _problem = problem;
    }

    /// <summary>The running executable as the runtime reported it (may be empty when it reported nothing).</summary>
    public string ExecutablePath { get; }

    /// <summary>The executable's directory, without a trailing separator; empty when unresolved.</summary>
    public string Directory { get; }

    /// <summary>
    /// What <c>ProjectSettings.GlobalizePath("res://")</c> answered. Recorded for the report and never used as the app
    /// directory: on an exported iOS build it is empty, which is exactly the observation that made this type exist.
    /// </summary>
    public string EngineReportedResDirectory { get; }

    /// <summary>True when <see cref="Directory"/> names a directory.</summary>
    public bool Resolved => _problem is null;

    /// <summary>Why the directory is unknown, or null when it is known.</summary>
    public string? Problem => _problem;

    /// <summary>True when the directory is an <c>.app</c> bundle (an iOS install, or LiveContainer's unpacked copy).</summary>
    public bool IsAppBundle => Resolved && Directory.EndsWith(".app", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Resolves the app directory from the executable path, keeping the engine's own answer as evidence.
    /// </summary>
    /// <param name="executablePath">The path the runtime reported for itself (<c>OS.GetExecutablePath()</c>).</param>
    /// <param name="engineReportedResDirectory">What the engine answered for <c>res://</c>; may be empty.</param>
    public static AppLocation Resolve(string? executablePath, string? engineReportedResDirectory)
    {
        string engine = engineReportedResDirectory ?? "";
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            return new AppLocation(executablePath ?? "", "", engine,
                "the runtime reported no executable path, so the app directory cannot be derived");
        }

        string executable = executablePath;
        string? directory = ParentOf(executable);
        if (directory is null)
        {
            return new AppLocation(executable, "", engine,
                $"the executable path '{executable}' names no directory");
        }

        return new AppLocation(executable, directory, engine, problem: null);
    }

    /// <summary>A location that is known to be unknown, for a caller that never resolved one.</summary>
    public static AppLocation Unresolved(string problem)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(problem);
        return new AppLocation("", "", "", problem);
    }

    /// <summary>The one line a log or a probe detail shows: the directory, plus the engine's answer for comparison.</summary>
    public string Describe() => Resolved
        ? $"{Directory} (from the executable; engine res:// answered '{EngineReportedResDirectory}')"
        : $"UNRESOLVED: {Problem}";

    /// <summary>The directory, or an exception that says why there is none.</summary>
    public string Require() => Resolved
        ? Directory
        : throw new InvalidOperationException($"the app directory is unknown: {Problem}");

    /// <summary>
    /// The parent of a POSIX or Windows path, without a trailing separator; null when the path has no parent
    /// (a bare file name, or a root). Written by hand because <see cref="Path.GetDirectoryName(string)"/> rewrites
    /// separators for the host OS, and the device's paths must survive being read on a Windows development host.
    /// </summary>
    private static string? ParentOf(string path)
    {
        string slashed = path.Replace('\\', '/');
        string trimmed = slashed.TrimEnd('/');
        if (trimmed.Length == 0) return null;
        int separator = trimmed.LastIndexOf('/');
        if (separator < 0) return null;                 // "OpenMaidSpike": a bare name, no directory
        if (separator == 0) return null;                // "/exe": the root is not an app directory
        string parent = trimmed[..separator];
        // A Windows drive root ("C:") alone is not an app directory either.
        return parent.Length == 2 && parent[1] == ':' ? null : parent;
    }
}
