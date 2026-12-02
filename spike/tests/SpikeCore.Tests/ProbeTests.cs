using SpikeCore;

namespace SpikeCore.Tests;

/// <summary>
/// What must hold on any platform: the source-generated JSON path works, the file probes work in a
/// writable directory, the thread probes complete, and the judgement probes (layout, lifecycle) say
/// the right thing from paths and counters alone. These run on the Linux runner; the device run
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
            // The real engine half adds four bundle probes; mirror that count so the total is the
            // same as on the device.
            var engineProbes = new List<ProbeResult>
            {
                new() { Name = "bundle.read-vfs", Ok = true, Detail = "fake engine probe" },
                new() { Name = "bundle.pack-present", Ok = true, Detail = "fake engine probe" },
                new() { Name = "bundle.loose-file-view", Ok = true, Diagnostic = true, Detail = "fake" },
                new() { Name = "bundle.write-per-layout", Ok = true, Detail = "fake engine probe" },
            };

            var report = await ProbeRunner.RunAllAsync(
                root,
                reportPath,
                "4.7.stable.mono",
                "test",
                AppLocation.Resolve(
                    "/private/var/containers/Bundle/Application/ABC/OpenMaidSpike.app/OpenMaidSpike",
                    "/private/var/containers/Bundle/Application/ABC/OpenMaidSpike.app/"),
                engineProbes,
                new LifecycleTrace());

            Assert.False(string.IsNullOrWhiteSpace(report.GeneratedAtUtc));
            Assert.Equal("test", report.Reason);
            Assert.Equal(reportPath, report.ReportPath);
            Assert.Equal("SystemBundle", report.Layout);
            Assert.Contains(report.Results, r => r.Name == "layout.detected");
            Assert.Contains(report.Results, r => r.Name == "bundle.read-vfs");
            Assert.True(report.Results.Count >= 18, $"only {report.Results.Count} probes");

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
            var trace = new LifecycleTrace();
            trace.Touch("APPLICATION_PAUSED", DateTime.UtcNow);
            trace.Touch("APPLICATION_RESUMED", DateTime.UtcNow);

            var report = await ProbeRunner.RunAllAsync(
                root,
                Path.Combine(root, "spike_report.json"),
                "4.7.stable.mono",
                "resume",
                AppLocation.Resolve(
                    "/private/var/mobile/Containers/Data/Application/E9BB/Documents/Applications/org.openmaid.spike.app/OpenMaidSpike",
                    "/private/var/mobile/Containers/Data/Application/E9BB/Documents/Applications/org.openmaid.spike.app/"),
                [],
                trace);

            Assert.Equal("LiveContainer", report.Layout);
            var lifecycle = Assert.Single(report.Results, r => r.Name == "lifecycle.background-roundtrip");
            Assert.True(lifecycle.Ok, lifecycle.Detail);
            Assert.Contains("APPLICATION_PAUSED x1", lifecycle.Detail);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}

/// <summary>
/// The lifecycle counters decide whether saving may hang off PAUSED and whether restoring may hang
/// off RESUMED, so the counting and the verdict are pinned here, including the asymmetry the device
/// actually showed (paused 4, resumed 3).
/// </summary>
public sealed class LifecycleTests
{
    [Fact]
    public void CountsEachKindSeparatelyWithTimestamps()
    {
        var trace = new LifecycleTrace();
        var first = new DateTime(2026, 12, 2, 8, 10, 11, DateTimeKind.Utc);
        var second = first.AddSeconds(7);

        trace.Touch("APPLICATION_PAUSED", first);
        trace.Touch("WM_WINDOW_FOCUS_OUT", first);
        trace.Touch("WM_WINDOW_FOCUS_IN", second);
        trace.Touch("NOT_A_TRACKED_KIND", second);

        Assert.Equal(1, trace.CountOf("APPLICATION_PAUSED"));
        Assert.Equal(1, trace.CountOf("WM_WINDOW_FOCUS_OUT"));
        Assert.Equal(1, trace.CountOf("WM_WINDOW_FOCUS_IN"));
        Assert.Equal(0, trace.CountOf("APPLICATION_RESUMED"));
        Assert.Equal(2, trace.PauseSideCount);   // APPLICATION_PAUSED + WM_WINDOW_FOCUS_OUT
        Assert.Equal(1, trace.ResumeSideCount);  // WM_WINDOW_FOCUS_IN
        Assert.Equal(3, trace.Recent.Count);     // the untracked kind is ignored, not recorded
        Assert.Contains("2026-12-02T08:10:11", trace.Types.Single(t => t.Name == "APPLICATION_PAUSED").LastUtc);
    }

    [Fact]
    public void ReportsTheAsymmetryTheDeviceShowed()
    {
        var trace = new LifecycleTrace();
        for (var i = 0; i < 4; i++)
        {
            trace.Touch("APPLICATION_PAUSED", DateTime.UtcNow);
        }

        for (var i = 0; i < 3; i++)
        {
            trace.Touch("APPLICATION_RESUMED", DateTime.UtcNow);
        }

        var result = LifecycleProbe.RoundTrip(trace);

        Assert.True(result.Ok);
        Assert.Contains("ASYMMETRIC", result.Detail);
        Assert.Contains("APPLICATION_PAUSED x4", result.Detail);
        Assert.Contains("APPLICATION_RESUMED x3", result.Detail);
    }

    [Fact]
    public void MissingResumeSideIsAFailure()
    {
        var trace = new LifecycleTrace();
        trace.Touch("APPLICATION_PAUSED", DateTime.UtcNow);
        trace.Touch("APPLICATION_PAUSED", DateTime.UtcNow);

        var result = LifecycleProbe.RoundTrip(trace);

        Assert.False(result.Ok);
        Assert.Contains("resume side 0", result.Detail);
        Assert.Contains("Run probes again", result.Detail);
    }

    [Fact]
    public void WindowFocusInCountsAsTheResumeSide()
    {
        // The device loses APPLICATION_RESUMED sometimes; a focus notification must still complete
        // the round trip, otherwise the probe would report a broken lifecycle that is really a
        // missing notification.
        var trace = new LifecycleTrace();
        trace.Touch("APPLICATION_PAUSED", DateTime.UtcNow);
        trace.Touch("WM_WINDOW_FOCUS_IN", DateTime.UtcNow);

        var result = LifecycleProbe.RoundTrip(trace);

        Assert.True(result.Ok);
        Assert.Contains("resume side 1", result.Detail);
        Assert.DoesNotContain("ASYMMETRIC", result.Detail);
    }

    [Fact]
    public void TraceAndOrderListEveryKind()
    {
        var trace = new LifecycleTrace();
        trace.Touch("APPLICATION_PAUSED", DateTime.UtcNow);

        var traceResult = LifecycleProbe.Trace(trace);
        var orderResult = LifecycleProbe.Order(trace);

        Assert.True(traceResult.Diagnostic);
        Assert.Contains("APPLICATION_RESUMED: x0 (never)", traceResult.Detail);
        Assert.Contains("APPLICATION_PAUSED: x1 @", traceResult.Detail);
        Assert.True(orderResult.Diagnostic);
        Assert.Contains("APPLICATION_PAUSED", orderResult.Detail);
    }

    [Fact]
    public void EmptyTraceSaysNothingHappened()
    {
        var order = LifecycleProbe.Order(new LifecycleTrace());

        Assert.Equal("no lifecycle events recorded", order.Detail);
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
