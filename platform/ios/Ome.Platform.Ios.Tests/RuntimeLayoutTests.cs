using Ome.Platform.Ios;

namespace Ome.Platform.Ios.Tests;

/// <summary>
/// The layout rules, with the exact strings the device reported — a plain SideStore install, the measured LiveContainer
/// shape, and the simulator.
/// </summary>
public sealed class RuntimeLayoutTests
{
    // The device's own values (iPhone 17 / iOS 27.2.1, reported by the spike).
    private const string DeviceHome = "/private/var/mobile/Containers/Data/Application/E9BB12CD-0000-0000-0000-000000000000";
    private const string LiveContainerBundle =
        DeviceHome + "/Documents/Applications/org.openmaid.spike.app/";
    private const string SystemBundle =
        "/private/var/containers/Bundle/Application/AAAA1111-BBBB-2222-CCCC-333344445555/OpenMaid.app";

    [Fact]
    public void APlainSystemInstallIsRecognised()
    {
        RuntimeLayout layout = RuntimeLayoutDetector.Detect(DeviceHome, SystemBundle);

        Assert.Equal(RuntimeLayoutKind.SystemInstall, layout.Kind);
        Assert.Contains("Data/Application", layout.Evidence, StringComparison.Ordinal);
        Assert.Equal(DeviceHome + "/Documents", layout.Documents);
        Assert.Equal(SystemBundle, layout.BundleAppPath);
        Assert.False(layout.BundleIsWritable);
    }

    [Fact]
    public void LiveContainersUnpackedBundleIsRecognised()
    {
        // Measured: baseDir was the host's Documents/Applications/<bundle>.app and the bundle was writable.
        RuntimeLayout layout = RuntimeLayoutDetector.Detect(DeviceHome, LiveContainerBundle);

        Assert.Equal(RuntimeLayoutKind.LiveContainer, layout.Kind);
        Assert.Contains("Documents/Applications", layout.Evidence, StringComparison.Ordinal);
        Assert.Equal(DeviceHome + "/Documents", layout.Documents);
        Assert.Equal(LiveContainerBundle.TrimEnd('/'), layout.BundleAppPath);
        // The layout's bundle is writable, but the policy never writes it: the same build must run where it is not.
        Assert.True(layout.BundleIsWritable);
    }

    [Fact]
    public void LiveContainerIsAlsoRecognisedFromTheContainerAlone()
    {
        RuntimeLayout layout = RuntimeLayoutDetector.Detect(
            "/private/var/mobile/Containers/Data/Application/ABC/Documents/Applications/x.app",
            bundleDirectory: null);

        Assert.Equal(RuntimeLayoutKind.LiveContainer, layout.Kind);
        Assert.Contains("container", layout.Evidence, StringComparison.Ordinal);
    }

    [Fact]
    public void TheSimulatorIsItsOwnLayout()
    {
        RuntimeLayout layout = RuntimeLayoutDetector.Detect(
            "/Users/dev/Library/Developer/CoreSimulator/Devices/1234/data/Containers/Data/Application/ABCD",
            "/Users/dev/Library/Developer/CoreSimulator/Devices/1234/data/Containers/Bundle/Application/EFGH/ome.app");

        Assert.Equal(RuntimeLayoutKind.Simulator, layout.Kind);
        Assert.False(layout.BundleIsWritable);
    }

    [Fact]
    public void AnUnrecognisedLayoutStillYieldsWritablePaths()
    {
        RuntimeLayout layout = RuntimeLayoutDetector.Detect("/home/dev/ome-container", null);

        Assert.Equal(RuntimeLayoutKind.Unknown, layout.Kind);
        Assert.Contains("no layout rule matched", layout.Evidence, StringComparison.Ordinal);
        // Documents is derived from the container in every layout, so the app can still write where the Files app looks.
        Assert.Equal("/home/dev/ome-container/Documents", layout.Documents);
    }

    [Fact]
    public void WindowsSeparatorsAreNormalisedBeforeMatching()
    {
        RuntimeLayout layout = RuntimeLayoutDetector.Detect(
            @"C:\container\Documents\Applications\org.openmaid.app",
            @"C:\container\Documents\Applications\org.openmaid.app\");

        Assert.Equal(RuntimeLayoutKind.LiveContainer, layout.Kind);
    }

    [Fact]
    public void TheAppPathIsTrimmedToTheBundle()
    {
        Assert.Equal("/x/y/ome.app", RuntimeLayoutDetector.AppBundlePath("/x/y/ome.app/sub/dir"));
        Assert.Equal("/x/y/ome.app", RuntimeLayoutDetector.AppBundlePath("/x/y/ome.app"));
        Assert.Null(RuntimeLayoutDetector.AppBundlePath("/x/y/ome.appx"));
        Assert.Null(RuntimeLayoutDetector.AppBundlePath(null));
    }

    [Fact]
    public void DescribeReportsTheEvidenceForASupportReport()
    {
        RuntimeLayout layout = RuntimeLayoutDetector.Detect(DeviceHome, LiveContainerBundle);

        string[] lines = layout.Describe().ToArray();
        Assert.Contains("layout=LiveContainer", lines);
        Assert.Contains(lines, line => line.StartsWith("layout-evidence=", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.StartsWith("bundle-writable=True", StringComparison.Ordinal));
    }

    [Fact]
    public void TheBundleProbeMeasuresRatherThanAssumes()
    {
        using var container = new TestContainer();

        (bool writable, string evidence) = RuntimeLayoutDetector.ProbeBundleWritable(container.Bundle);
        Assert.True(writable);
        Assert.Contains("accepted", evidence, StringComparison.Ordinal);
        // Nothing is left behind by the probe.
        Assert.Empty(Directory.EnumerateFileSystemEntries(container.Bundle));

        (bool absentWritable, string absentEvidence) = RuntimeLayoutDetector.ProbeBundleWritable(
            Path.Combine(container.BaseDirectory, "no-such-bundle"));
        Assert.False(absentWritable);
        Assert.Contains("absent", absentEvidence, StringComparison.Ordinal);
    }
}
