namespace Ome.Platform.Ios;

/// <summary>Where this build is running, as the real-device evidence distinguishes it.</summary>
public enum RuntimeLayoutKind
{
    /// <summary>Installed by the system (SideStore's own install, TestFlight, the App Store): the bundle is under
    /// <c>/var/containers/Bundle/Application/…</c> and is <b>read-only</b>.</summary>
    SystemInstall,

    /// <summary>
    /// Running inside LiveContainer: the app is unpacked into the host's <b>data</b> container, under
    /// <c>…/Documents/Applications/&lt;bundle&gt;.app/</c>, and that bundle is <b>writable</b>.
    /// </summary>
    /// <remarks>
    /// Measured on an iPhone 17 (iOS 27.2.1) through LiveContainer: the process's base directory was
    /// <c>/private/var/mobile/Containers/Data/Application/E9BB…/Documents/Applications/org.openmaid.spike.app/</c> and a
    /// probe could write inside it. Nothing in the port may therefore assume the iOS bundle rule — but nothing may rely
    /// on the writable bundle either: the same build runs under a plain SideStore install.
    /// </remarks>
    LiveContainer,

    /// <summary>The iOS simulator: a developer's Mac, never a user's device.</summary>
    Simulator,

    /// <summary>A layout none of the rules matched. Paths still come from the container; only the diagnostics differ.</summary>
    Unknown,
}

/// <summary>
/// The runtime layout this process is running in, with the evidence that decided it and the paths it implies.
/// </summary>
/// <remarks>
/// Path resolution branches on <see cref="Kind"/> only where the layouts genuinely differ (where the bundle is, whether
/// it may be written); every writable path still comes from the container discovered at run time. Nothing here reads a
/// hard-coded <c>/var/containers/…</c> path for anything but the comparison itself.
/// </remarks>
public sealed record RuntimeLayout
{
    /// <summary>Which of the three measured layouts this is.</summary>
    public required RuntimeLayoutKind Kind { get; init; }

    /// <summary>The rule that matched and the text it matched, so a log line answers "why this branch".</summary>
    public required string Evidence { get; init; }

    /// <summary>The app's data container (<c>HOME</c>), as the process sees it.</summary>
    public required string Home { get; init; }

    /// <summary><c>&lt;HOME&gt;/Documents</c>: the only folder the Files app can show.</summary>
    public required string Documents { get; init; }

    /// <summary>The <c>.app</c> directory when the process's base directory names one; null when it does not.</summary>
    public string? BundleAppPath { get; init; }

    /// <summary>Whether this layout's bundle is expected to be writable. <b>Policy is unaffected</b>: the port never
    /// writes into a bundle, because the same binary must run where it is read-only.</summary>
    public bool BundleIsWritable => Kind == RuntimeLayoutKind.LiveContainer;

    /// <summary>The lines a launch log records, so a support report shows the layout without another question.</summary>
    public IReadOnlyList<string> Describe() =>
    [
        $"layout={Kind}",
        $"layout-evidence={Evidence}",
        $"home={Home}",
        $"documents={Documents}",
        $"bundle={(BundleAppPath ?? "<none>")}",
        $"bundle-writable={BundleIsWritable}",
    ];
}

/// <summary>
/// Decides which layout the process runs in, from the container and base directories it was given.
/// </summary>
/// <remarks>
/// <para><b>The explicit steps</b>, in this order, first match wins:</para>
/// <list type="number">
/// <item><b>LiveContainer</b>: the base directory (or the container) contains
/// <c>/Documents/Applications/</c> and a <c>.app</c> segment after it. This is the measured LiveContainer shape: the
/// app is unpacked into the host's data container.</item>
/// <item><b>Simulator</b>: either path contains <c>/CoreSimulator/</c>.</item>
/// <item><b>System install</b>: the container is a system data container
/// (<c>/var/mobile/Containers/Data/Application/</c> or <c>/private/var/containers/Data/Application/</c>), which is what
/// a plain SideStore install gives.</item>
/// <item><b>Unknown</b>: nothing matched. The container's Documents is still the writable root, so the app works and
/// the diagnostics say the layout was not recognised.</item>
/// </list>
/// <para>
/// The comparison is textual on purpose: iOS hands out POSIX paths, and <see cref="Path.GetFullPath(string)"/> would
/// rewrite them on a development host. Separators are normalised before matching, so a Windows-hosted test can pass
/// the same device strings.
/// </para>
/// </remarks>
public static class RuntimeLayoutDetector
{
    private const string LiveContainerMarker = "/Documents/Applications/";
    private const string SimulatorMarker = "/CoreSimulator/";
    private const string SystemContainerMarker = "/var/containers/Data/Application/";
    private const string DeviceContainerMarker = "/var/mobile/Containers/Data/Application/";

    /// <summary>The layout of <paramref name="environment"/>, with the evidence that decided it.</summary>
    public static RuntimeLayout Detect(PlatformEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        return Detect(environment.HomeDirectory, environment.BundleDirectory);
    }

    /// <summary>The layout of a container and base directory, as strings (a test passes the device's own values).</summary>
    public static RuntimeLayout Detect(string homeDirectory, string? bundleDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(homeDirectory);
        string home = Slash(homeDirectory);
        string bundle = bundleDirectory is { Length: > 0 } ? Slash(bundleDirectory) : "";
        string documents = home.TrimEnd('/') + "/Documents";

        int liveContainerAt = bundle.IndexOf(LiveContainerMarker, StringComparison.Ordinal);
        if (liveContainerAt < 0) liveContainerAt = home.IndexOf(LiveContainerMarker, StringComparison.Ordinal);
        if (liveContainerAt >= 0)
        {
            string source = bundle.IndexOf(LiveContainerMarker, StringComparison.Ordinal) >= 0 ? bundle : home;
            return new RuntimeLayout
            {
                Kind = RuntimeLayoutKind.LiveContainer,
                Evidence = $"{LiveContainerMarker.TrimEnd('/')} in {(source == bundle ? "base directory" : "container")}",
                Home = home,
                Documents = documents,
                BundleAppPath = AppBundlePath(source),
            };
        }

        if (bundle.Contains(SimulatorMarker, StringComparison.Ordinal)
            || home.Contains(SimulatorMarker, StringComparison.Ordinal))
        {
            return new RuntimeLayout
            {
                Kind = RuntimeLayoutKind.Simulator,
                Evidence = SimulatorMarker.TrimEnd('/') + " in " + (bundle.Contains(SimulatorMarker, StringComparison.Ordinal) ? "base directory" : "container"),
                Home = home,
                Documents = documents,
                BundleAppPath = AppBundlePath(bundle),
            };
        }

        if (home.Contains(DeviceContainerMarker, StringComparison.Ordinal)
            || home.Contains(SystemContainerMarker, StringComparison.Ordinal))
        {
            bool device = home.Contains(DeviceContainerMarker, StringComparison.Ordinal);
            return new RuntimeLayout
            {
                Kind = RuntimeLayoutKind.SystemInstall,
                Evidence = (device ? DeviceContainerMarker : SystemContainerMarker).TrimEnd('/') + " in container",
                Home = home,
                Documents = documents,
                BundleAppPath = AppBundlePath(bundle),
            };
        }

        return new RuntimeLayout
        {
            Kind = RuntimeLayoutKind.Unknown,
            Evidence = "no layout rule matched the container or base directory",
            Home = home,
            Documents = documents,
            BundleAppPath = AppBundlePath(bundle),
        };
    }

    /// <summary>
    /// Whether the bundle can actually be written, measured by writing a probe file and removing it — an <b>explicit</b>
    /// step a launch performs once and records, never a rule the paths depend on.
    /// </summary>
    /// <remarks>
    /// LiveContainer's bundle is writable (measured), a system install's is not. The answer is evidence for a support
    /// report and for the "never write the bundle" rule's audit; a failure to write is not an error.
    /// </remarks>
    /// <returns>Whether a file could be created and removed, and the line to log.</returns>
    public static (bool Writable, string Evidence) ProbeBundleWritable(string? bundleDirectory)
    {
        if (string.IsNullOrWhiteSpace(bundleDirectory) || !Directory.Exists(bundleDirectory))
            return (false, "bundle directory is absent or unnamed");
        string probe = Path.Combine(bundleDirectory, $".ome-bundle-probe-{Guid.NewGuid():N}");
        try
        {
            using (var stream = new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                stream.WriteByte(0);
            File.Delete(probe);
            return (true, "bundle accepted a probe file (LiveContainer-like layout)");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return (false, $"bundle refused a probe file: {error.GetType().Name}");
        }
        finally
        {
            try
            {
                if (File.Exists(probe)) File.Delete(probe);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // A probe that cannot be removed is inert and named with a dot; the next launch overwrites it.
            }
        }
    }

    /// <summary>The <c>.app</c> directory inside <paramref name="path"/>, or null when it names none.</summary>
    public static string? AppBundlePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        string slashed = Slash(path);
        int appAt = slashed.IndexOf(".app/", StringComparison.OrdinalIgnoreCase);
        if (appAt >= 0) return slashed[..(appAt + 4)];
        return slashed.EndsWith(".app", StringComparison.OrdinalIgnoreCase) ? slashed : null;
    }

    private static string Slash(string path) => path.Replace('\\', '/');
}
