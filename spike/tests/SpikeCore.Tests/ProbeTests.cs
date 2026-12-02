using System.Text.Json;
using SpikeCore;

namespace SpikeCore.Tests;

/// <summary>
/// What must hold on any platform: the source-generated JSON path works, the file probes work in a
/// writable directory, and the thread probes complete. These run on the Linux runner; the device
/// run repeats them under AOT.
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
        var bundle = Path.Combine(root, "bundle.txt");
        Directory.CreateDirectory(root);
        File.WriteAllText(bundle, "res:// stand-in");

        try
        {
            var results = FileProbe.Run(root, bundle);

            Assert.All(
                results.Where(r => !r.Diagnostic),
                r => Assert.True(r.Ok, $"{r.Name}: {r.Detail}"));
            Assert.Contains(results, r => r.Name == "file.bundle-read" && r.Ok);
            Assert.Contains(results, r => r.Diagnostic && r.Name == "file.bundle-write-refused");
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
        var bundle = Path.Combine(root, "bundle.txt");
        var reportPath = Path.Combine(root, "spike_report.json");
        Directory.CreateDirectory(root);
        File.WriteAllText(bundle, "res:// stand-in");

        try
        {
            var report = await ProbeRunner.RunAllAsync(root, bundle, reportPath, "4.7.stable.mono", "test");

            Assert.False(string.IsNullOrWhiteSpace(report.GeneratedAtUtc));
            Assert.Equal("test", report.Reason);
            Assert.Equal(reportPath, report.ReportPath);
            Assert.True(report.Results.Count >= 10, $"only {report.Results.Count} probes");
            Assert.All(
                report.Results.Where(r => !r.Diagnostic),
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
}
