using Ome.Platform.Ios.Diagnostics;

namespace Ome.Platform.Ios.Tests;

/// <summary>
/// The two diagnostics buttons (#W110): a capture request reaches the host exactly once with its reason, an export
/// returns the zip path (or the failure reason), and the layer-name list matches what the engine really composes.
/// </summary>
public sealed class DiagnosticsActionsTests
{
    [Fact]
    public void CaptureRequestReachesTheActionsOnceWithItsReason()
    {
        var actions = new FakeActions();
        try
        {
            DiagnosticsActionResult result = DiagnosticsActionsBridge.RequestCapture("user", actions);

            Assert.True(result.Ok);
            Assert.Equal(1, actions.Captures);
            Assert.Equal("user", actions.LastReason);
        }
        finally
        {
            DiagnosticsActionsBridge.Current = null;
        }
    }

    [Fact]
    public void CaptureWithoutARegisteredHostSaysSo()
    {
        DiagnosticsActionsBridge.Current = null;

        DiagnosticsActionResult result = DiagnosticsActionsBridge.RequestCapture("user");

        Assert.False(result.Ok);
        Assert.Contains("诊断未接入", result.Message);
    }

    [Fact]
    public void ExportReturnsTheZipPath()
    {
        var actions = new FakeActions { ExportPath = "/tmp/OpenMaid-diag.zip" };

        DiagnosticsActionResult result = DiagnosticsActionsBridge.Export(actions);

        Assert.True(result.Ok);
        Assert.Equal("/tmp/OpenMaid-diag.zip", result.Path);
        Assert.Equal(1, actions.Exports);
    }

    [Fact]
    public void ExportFailureKeepsItsReason()
    {
        var actions = new FakeActions { ExportFailure = "导出失败：磁盘已满" };

        DiagnosticsActionResult result = DiagnosticsActionsBridge.Export(actions);

        Assert.False(result.Ok);
        Assert.Contains("磁盘已满", result.Message);
        Assert.Null(result.Path);
    }

    [Fact]
    public void ExpectedLayersAreTheOneTheEngineReallyHas()
    {
        // The engine composites into one CanvasItem; the shell's overlays are conditional CanvasLayers. So the
        // expected set is exactly "canvas" — the contract's bg/chara/ui/text/fx do not exist here.
        Assert.Equal(["canvas"], DiagnosticsLayerNames.Expected);
        Assert.Equal("canvas", DiagnosticsLayerNames.Canvas);
        Assert.DoesNotContain("bg", DiagnosticsLayerNames.Expected);
        Assert.DoesNotContain("chara", DiagnosticsLayerNames.Expected);
    }

    private sealed class FakeActions : IDiagnosticsActions
    {
        public int Captures { get; private set; }
        public int Exports { get; private set; }
        public string? LastReason { get; private set; }
        public string? ExportPath { get; init; }
        public string? ExportFailure { get; init; }

        public bool IsAvailable => true;

        public DiagnosticsActionResult RequestCapture(string reason)
        {
            Captures++;
            LastReason = reason;
            return DiagnosticsActionResult.Success("已请求抓帧");
        }

        public DiagnosticsActionResult Export()
        {
            Exports++;
            return ExportFailure is null
                ? DiagnosticsActionResult.Success("已导出", ExportPath)
                : DiagnosticsActionResult.Failure(ExportFailure);
        }
    }
}
