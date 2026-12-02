using Ome.Platform.Ios;

namespace Ome.Platform.Ios.Tests.GameLibrary;

/// <summary>
/// M1: the green state must be earned by the engine, not by the process being AOT. Godot publishes the game project's own
/// assembly as a NativeAOT image too, so a shell-only build is an AOT process with no engine in it; the rule has to look at
/// the engine image's export table instead.
/// </summary>
public sealed class EngineEvidenceTests
{
    private static EngineImageFacts Facts(
        bool processIsAot = true,
        bool imageExists = true,
        bool exportsEntry = true,
        bool assemblyLoaded = true,
        bool rootExists = true) =>
        new(processIsAot, ".NET 10.0.0 (Arm64)",
            imageExists ? "/app/Frameworks/OME.framework/OME" : "/app/Frameworks/OME.framework/OME",
            imageExists, exportsEntry, assemblyLoaded, rootExists);

    [Fact]
    public void AnEngineImageWithTheEntryPointAndARootStarts()
    {
        EngineStartReport report = EngineEvidence.Decide(Facts(), "/games/arterial");

        Assert.Equal(EngineStartOutcome.Started, report.Outcome);
        Assert.Contains("aot=True", report.Identifier);
        Assert.Contains(EngineEvidence.EntryPoint, report.Identifier);
        Assert.Contains("root=arterial", report.Identifier);
    }

    [Fact]
    public void AnAotProcessWithNoEngineImageIsNotAvailableNotStarted()
    {
        // This is the false green: the Phase-1 shell publishes its own assembly with NativeAOT, so IsNativeAot is true
        // while no engine exists in the package.
        EngineStartReport report = EngineEvidence.Decide(Facts(imageExists: false, exportsEntry: false), "/games/arterial");

        Assert.Equal(EngineStartOutcome.NotAvailable, report.Outcome);
        Assert.Contains("no engine image", report.Detail);
    }

    [Fact]
    public void AManagedProcessIsNotAvailable()
        => Assert.Equal(EngineStartOutcome.NotAvailable,
                        EngineEvidence.Decide(Facts(processIsAot: false), "/games/arterial").Outcome);

    [Fact]
    public void AnImageWithoutTheEntryPointIsAFailureAndNamesTheSymbol()
    {
        EngineStartReport report = EngineEvidence.Decide(Facts(exportsEntry: false), "/games/arterial");

        Assert.Equal(EngineStartOutcome.Failed, report.Outcome);
        Assert.Contains(EngineEvidence.EntryPoint, report.Identifier);
        Assert.Equal("/app/Frameworks/OME.framework/OME", report.Detail);
    }

    [Fact]
    public void AMissingGameRootIsAFailure()
    {
        EngineStartReport report = EngineEvidence.Decide(Facts(rootExists: false), "/games/arterial");

        Assert.Equal(EngineStartOutcome.Failed, report.Outcome);
        Assert.Contains("游戏目录不存在", report.Identifier);
        Assert.Equal("DirectoryNotFound", report.Detail);
    }

    [Fact]
    public void TheEntryPointNameIsTheOneGodotCalls()
        => Assert.Equal("godotsharp_game_main_init", EngineEvidence.EntryPoint);

    [Fact]
    public void TheIdentifiersRuntimeFieldIsTheRuntimeNotTheEngine()
    {
        // M5: `engine=` said "engine" about a runtime version; the field is `runtime=`.
        string id = EngineEvidence.Decide(Facts(), "/games/arterial").Identifier;

        Assert.Contains("runtime=", id);
        Assert.DoesNotContain("engine=", id);
    }
}
