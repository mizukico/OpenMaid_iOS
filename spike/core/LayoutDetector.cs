namespace SpikeCore;

/// <summary>
/// How the app ended up on this machine. It decides what the file probes may assert: an app bundle
/// installed by iOS is read-only, while the same bundle run by LiveContainer sits in a writable data
/// container, and a desktop build is writable too. "Writable" is therefore not a defect by itself.
/// </summary>
public enum AppLayout
{
    /// <summary>/var/containers/Bundle/Application/...: a normal install, bundle read-only.</summary>
    SystemBundle,

    /// <summary>LiveContainer's unpacked copy under a writable data container.</summary>
    LiveContainer,

    Simulator,

    Desktop,

    /// <summary>An app path we do not recognise; record the behaviour instead of asserting it.</summary>
    Unknown,
}

/// <summary>Classifies the layout from the paths the runtime reports. Pure string logic, so the
/// classification is unit-tested off-device.</summary>
public static class LayoutDetector
{
    public static AppLayout Detect(string executablePath, string appDirectory)
    {
        var probe = (executablePath + "|" + appDirectory)
            .Replace('\\', '/')
            .ToLowerInvariant();

        // LiveContainer unpacks the .app into the host app's data container before running it, so the
        // executable path carries Documents/Applications/ instead of the system Bundle path.
        if (probe.Contains("/documents/applications/")) return AppLayout.LiveContainer;

        // The simulator's own path also contains Containers/Bundle/Application, so it is checked first.
        if (probe.Contains("coresimulator") || probe.Contains("iphonesimulator")) return AppLayout.Simulator;

        if (probe.Contains("/containers/bundle/application/")) return AppLayout.SystemBundle;
        if (probe.Contains("contents/macos")) return AppLayout.Desktop;
        return AppLayout.Unknown;
    }

    /// <summary>True when this layout is expected to let the app write next to its own bundle.</summary>
    public static bool ExpectsWritableBundle(AppLayout layout) =>
        layout != AppLayout.SystemBundle;

    public static string Describe(AppLayout layout) => layout switch
    {
        AppLayout.SystemBundle =>
            "system install: iOS runs the app from a read-only bundle",
        AppLayout.LiveContainer =>
            "LiveContainer: the app is unpacked into a writable data container, so its bundle is writable",
        AppLayout.Simulator =>
            "iOS simulator: the bundle is writable",
        AppLayout.Desktop =>
            "desktop run: the bundle is writable",
        _ =>
            "unrecognised app layout: writability is recorded, not asserted",
    };
}
