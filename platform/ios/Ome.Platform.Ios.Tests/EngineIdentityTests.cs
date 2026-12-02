using Ome.Platform.Ios.Engine;

namespace Ome.Platform.Ios.Tests;

/// <summary>
/// The lines a device launch records: "the engine was never loaded" (no <c>engine</c> lines) has to be tellable from "it
/// loaded and then failed", and the AOT fact is the one that says the process is the shape the port requires.
/// </summary>
public class EngineIdentityTests
{
    [Fact]
    public void TheRecordedLinesAreStable()
    {
        var identity = new EngineIdentity(isNativeAot: true, runtime: ".NET 10.0.0 (Arm64)", entryAssemblyLocation: "");

        Assert.Equal(
        [
            "aot=True",
            "runtime=.NET 10.0.0 (Arm64)",
            "entry=godotsharp_game_main_init",
            "assembly-location=<none: code is in the native library>",
            "engine-version=<unknown>",
        ], identity.Describe());
    }

    [Fact]
    public void AVersionTheHostKnowsIsQuoted()
    {
        var identity = new EngineIdentity(true, ".NET 10.0.0 (Arm64)", "");
        Assert.EndsWith("engine-version=v0.14.0", identity.Describe("v0.14.0")[^1]);
    }

    [Fact]
    public void AnAotImageHasNoAssemblyFile()
    {
        var identity = new EngineIdentity(isNativeAot: true, runtime: "x", entryAssemblyLocation: "");
        Assert.True(identity.EntryAssemblyHasNoFile);
        Assert.Null(identity.Warning);
        Assert.Contains("NativeAOT", identity.Summary);
    }

    [Fact]
    public void AJitHostIsWarnedAbout()
    {
        var identity = new EngineIdentity(isNativeAot: false, runtime: "x", entryAssemblyLocation: "/tmp/OME.dll");
        Assert.False(identity.EntryAssemblyHasNoFile);
        Assert.Contains("PublishAot", identity.Warning);
        Assert.Contains("/tmp/OME.dll", identity.Describe()[3]);
        Assert.Contains("managed", identity.Summary);
    }

    [Fact]
    public void ThisJustInTimeHostIsNotAnAotImage()
    {
        EngineIdentity identity = EngineIdentity.FromProcess();
        Assert.True(System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported);
        Assert.False(identity.IsNativeAot);
        Assert.NotEmpty(identity.Runtime);
        // A development run loads an assembly from a file; the device run is the case with no file.
        Assert.False(identity.EntryAssemblyHasNoFile);
    }

    [Fact]
    public void AnEmptyRuntimeIsRefused()
    {
        Assert.ThrowsAny<ArgumentException>(() => new EngineIdentity(true, "  ", ""));
        Assert.Throws<ArgumentNullException>(() => new EngineIdentity(true, "x", null!));
    }
}
