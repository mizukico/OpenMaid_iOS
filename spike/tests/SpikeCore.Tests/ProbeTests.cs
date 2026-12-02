using SpikeCore;

namespace SpikeCore.Tests;

/// <summary>
/// What must hold on any platform: the source-generated JSON path works, the file probes work in a
/// writable directory, the thread probes complete, and the two judgement probes (layout, lifecycle)
/// say the right thing from paths and counters alone. These run on the Linux runner; the device run
/// repeats them under AOT.
/// </summary>
public sealed class ProbeTests
{
    [Fact]
    public void ReportRoundTripsThroughSourceGeneratedJson()
    {
        var report = new SpikeReport
        {
            Reason = "test",
            GeneratedAtUtc = "2026-12-02T00:00:00.0000000Z",
            ReportPath = "/tmp/spike_report.json",
            Layout = "LiveContainer",
            GodotVersion = "4.7.stable.mono",
            AppVersion = "0.1.0.0",
            Results =
            [
                new ProbeResult { Name = "a", Ok = true, Detail = "fine", ElapsedMs = 3 },
                new ProbeResult { Name = "b", Ok = false, Diagnostic = true, Detail = "noted" },
                new ProbeResult { Name = "c", Ok = false, Detail = "broken" },
            ],
        };

        var json = SpikeReport.ToJson(report);
        var back = SpikeReport.FromJson(json);

        Assert.NotNull(back);
        Assert.Equal(report.Schema, back.Schema);
        Assert.Equal("LiveContainer", back.Layout);
        Assert.Equal(3, back.Results.Count);
        Assert.Equal("a", back.Results[0].Name);
        Assert.True(back.Results[1].Diagnostic);
        Assert.Equal(1, back.FailedCount); // only the non-diagnostic failure
        Assert.False(back.Passed);
    }

    [Fact]
    public void FailingDiagnosticProbeDoesNotFailTheRun()
    {
        var report = new SpikeReport
        {
            Results = [new ProbeResult { Name = "d", Ok = false, Diagnostic = true, Detail = "expected" }],
        };

        Assert.Equal(0, report.FailedCount);
        Assert.True(report.Passed);
    }

    [Fact]
    public void FileProbesWorkInAWritableDirectory()
    {
        var root = Path.Combine(Path.GetTempPath(), "openmaid-ios-spike-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        try
        {
            var results = FileProbe.Run(root);

            Assert.Equal(2, results.Count);
            Assert.All(results, r => Assert.True(r.Ok, $"{r.Name}: {r.Detail}"));
            Assert.Contains(results, r => r.Name == "file.write-read-delete");
            Assert.Contains(results, r => r.Name == "file.append-enumerate");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ThreadProbesAllComplete()
    {
        var results = await ThreadProbe.RunAsync();

        Assert.Equal(3, results.Count);
        Assert.All(results, r => Assert.True(r.Ok, $"{r.Name}: {r.Detail}"));
        Assert.Contains(results, r => r.Name == "thread.background-task");
        Assert.Contains(results, r => r.Name == "thread.parallel-for");
    }

    [Fact]
    public void EnvironmentProbeReportsRuntimeFacts()
    {
        var results = EnvironmentProbe.Run();

        Assert.Equal(3, results.Count);
        var runtime = Assert.Single(results, r => r.Name == "environment.runtime");
        Assert.True(runtime.Ok, runtime.Detail);
        Assert.Contains("framework=", runtime.Detail);
        Assert.Contains("processArch=", runtime.Detail);
        Assert.Contains(results, r => r.Name == "environment.aot");
        Assert.Contains(results, r => r.Name == "environment.dynamic-assembly" && r.Diagnostic);
    }

    [Fact]
    public async Task RunnerProducesACompleteReport()
    {
        var root = Path.Combine(Path.GetTempPath(), "openmaid-ios-spike-" + Guid.NewGuid().ToString("N"));
        var reportPath = Path.Combine(root, "spike_report.json");
        Directory.CreateDirectory(root);

        try
        {
            var engineProbes = new List<ProbeResult>
            {
                new() { Name = "bundle.read-vfs", Ok = true, Detail = "fake engine probe" },
            };

            var report = await ProbeRunner.RunAllAsync(
                root,
                reportPath,
                "4.7.stable.mono",
                "test",
                "/private/var/containers/Bundle/Application/ABC/OpenMaidSpike.app/OpenMaidSpike",
                "/private/var/containers/Bundle/Application/ABC/OpenMaidSpike.app/",
                engineProbes,
                paused: 0,
                resumed: 0);

            Assert.False(string.IsNullOrWhiteSpace(report.GeneratedAtUtc));
            Assert.Equal("test", report.Reason);
            Assert.Equal(reportPath, report.ReportPath);
            Assert.Equal("SystemBundle", report.Layout);
            Assert.Contains(report.Results, r => r.Name == "layout.detected");
            Assert.Contains(report.Results, r => r.Name == "bundle.read-vfs");
            Assert.True(report.Results.Count >= 13, $"only {report.Results.Count} probes");

            // No background round trip happened, so the lifecycle probe must say so, not pass.
            var lifecycle = Assert.Single(report.Results, r => r.Name == "lifecycle.background-roundtrip");
            Assert.False(lifecycle.Ok);
            Assert.Contains("Run probes again", lifecycle.Detail);

            Assert.All(
                report.Results.Where(r => !r.Diagnostic && r.Name != "lifecycle.background-roundtrip"),
                r => Assert.True(r.Ok, $"{r.Name}: {r.Detail}"));

            // The report must be plain ASCII: it is written into the app sandbox and read back
            // wherever the evidence is collected.
            var json = SpikeReport.ToJson(report);
            Assert.All(json, c => Assert.True(c < 128, $"non-ASCII character {c} in report"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task RunnerMarksLifecyclePassAfterABackgroundRoundTrip()
    {
        var root = Path.Combine(Path.GetTempPath(), "openmaid-ios-spike-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        try
        {
            var report = await ProbeRunner.RunAllAsync(
                root,
                Path.Combine(root, "spike_report.json"),
                "4.7.stable.mono",
                "resume",
                "/private/var/mobile/Containers/Data/Application/E9BB/Documents/Applications/org.openmaid.spike.app/OpenMaidSpike",
                "/private/var/mobile/Containers/Data/Application/E9BB/Documents/Applications/org.openmaid.spike.app/",
                [],
                paused: 1,
                resumed: 1);

            Assert.Equal("LiveContainer", report.Layout);
            var lifecycle = Assert.Single(report.Results, r => r.Name == "lifecycle.background-roundtrip");
            Assert.True(lifecycle.Ok, lifecycle.Detail);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}

/// <summary>
/// The layout decides what "the bundle is writable" means, so it is pinned by the paths the device
/// actually reported (LiveContainer) and by the system-install path iOS uses otherwise.
/// </summary>
public sealed class LayoutTests
{
    private const string LiveContainerAppDir =
        "/private/var/mobile/Containers/Data/Application/E9BB3970-E894-4AB8-AD97-3132C884913A/Documents/Applications/org.openmaid.spike.app/";

    [Fact]
    public void RecognisesTheLayoutTheDeviceReported()
    {
        var layout = LayoutDetector.Detect(LiveContainerAppDir + "OpenMaidSpike", LiveContainerAppDir);

        Assert.Equal(AppLayout.LiveContainer, layout);
        Assert.True(LayoutDetector.ExpectsWritableBundle(layout));
        Assert.Contains("writable data container", LayoutDetector.Describe(layout));
    }

    [Fact]
    public void SystemInstallIsExpectedToBeReadOnly()
    {
        const string appDir = "/private/var/containers/Bundle/Application/0F2C-4E31/OpenMaidSpike.app/";
        var layout = LayoutDetector.Detect(appDir + "OpenMaidSpike", appDir);

        Assert.Equal(AppLayout.SystemBundle, layout);
        Assert.False(LayoutDetector.ExpectsWritableBundle(layout));
    }

    [Fact]
    public void RecognisesSimulatorAndDesktop()
    {
        var simulator = "/Users/x/Library/Developer/CoreSimulator/Devices/ABC/data/Containers/Bundle/Application/DEF/OpenMaidSpike.app/";
        Assert.Equal(AppLayout.Simulator, LayoutDetector.Detect(simulator + "OpenMaidSpike", simulator));

        var desktop = "/Users/x/build/Godot.app/Contents/MacOS/Godot";
        Assert.Equal(AppLayout.Desktop, LayoutDetector.Detect(desktop, desktop));
    }

    [Fact]
    public void UnknownLayoutDoesNotPretendToKnow()
    {
        var layout = LayoutDetector.Detect("", "");

        Assert.Equal(AppLayout.Unknown, layout);
        Assert.Contains("not asserted", LayoutDetector.Describe(layout));
    }
}
